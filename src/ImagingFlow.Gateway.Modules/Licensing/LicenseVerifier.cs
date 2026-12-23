using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Licensing;

/// <summary>
/// RFC 8032 Ed25519 验签器；仅提供验签能力，不包含签名逻辑，也不提供跳过校验的开关。
/// </summary>
public static class LicenseVerifier
{
    public const int PublicKeyBytes = LicensingOptionsValidator.PublicKeyBytes;
    public const int SignatureBytes = 64;

    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger L =
        BigInteger.Pow(2, 252)
        + BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    private static readonly BigInteger SqrtMinusOne = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly Point BasePoint = CreateBasePoint();
    private static readonly Point Identity = new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

    public static bool IsValidPublicKey(ReadOnlySpan<byte> publicKey)
        => TryDecodeValidPublicKey(publicKey, out _);

    public static bool ValidateSignature(LicenseDocument document, ReadOnlySpan<byte> publicKey)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (!TryDecodeValidPublicKey(publicKey, out var publicKeyPoint)
            || document.Signature.Length != SignatureBytes
            || !TryDecodePoint(document.Signature.AsSpan(0, 32), out var rPoint))
        {
            return false;
        }

        var s = new BigInteger(
            document.Signature.AsSpan(32, 32),
            isUnsigned: true,
            isBigEndian: false);
        if (s >= L)
        {
            return false;
        }

        var hashInput = new byte[32 + PublicKeyBytes + document.PayloadBytes.Length];
        document.Signature.AsSpan(0, 32).CopyTo(hashInput);
        publicKey.CopyTo(hashInput.AsSpan(32));
        document.PayloadBytes.CopyTo(hashInput.AsSpan(64));
        var hash = SHA512.HashData(hashInput);
        var k = new BigInteger(hash, isUnsigned: true, isBigEndian: false) % L;

        var left = Multiply(BasePoint, s);
        var right = Add(rPoint, Multiply(publicKeyPoint, k));
        return PointEquals(left, right);
    }

    public static LicenseEvaluation Verify(
        string? json,
        string? publicKeyBase64,
        DateTimeOffset now,
        int defaultGracePeriodDays)
    {
        if (!TryDecodePublicKey(publicKeyBase64, out var publicKey))
        {
            return LicenseStateEvaluator.Invalid(LicenseFailureCodes.PublicKeyInvalid);
        }

        return Verify(json, publicKey, now, defaultGracePeriodDays);
    }

    public static LicenseEvaluation Verify(
        string? json,
        ReadOnlySpan<byte> publicKey,
        DateTimeOffset now,
        int defaultGracePeriodDays)
    {
        if (!IsValidPublicKey(publicKey))
        {
            return LicenseStateEvaluator.Invalid(LicenseFailureCodes.PublicKeyInvalid);
        }

        var parseResult = LicenseDocumentParser.Parse(json);
        if (!parseResult.Success)
        {
            return LicenseStateEvaluator.Invalid(
                parseResult.FailureCode ?? LicenseFailureCodes.FormatInvalid);
        }

        if (!ValidateSignature(parseResult.Document!, publicKey))
        {
            return LicenseStateEvaluator.Invalid(LicenseFailureCodes.SignatureInvalid);
        }

        return LicenseStateEvaluator.Evaluate(
            parseResult.Document!.Payload,
            now,
            defaultGracePeriodDays);
    }

    public static bool TryDecodePublicKey(string? base64, out byte[] publicKey)
        => LicensingOptionsValidator.TryDecodePublicKey(base64 ?? string.Empty, out publicKey);

    private static bool TryDecodeValidPublicKey(ReadOnlySpan<byte> publicKey, out Point point)
    {
        point = default;
        if (publicKey.Length != PublicKeyBytes
            || !TryDecodePoint(publicKey, out point)
            || PointEquals(point, Identity))
        {
            return false;
        }

        return PointEquals(Multiply(point, L), Identity);
    }

    private static Point CreateBasePoint()
    {
        var y = Mod(4 * Inverse(5));
        var compressed = new byte[32];
        CopyLittleEndian(y, compressed);
        if (!TryDecodePoint(compressed, out var point))
        {
            throw new InvalidOperationException("Failed to initialize the Ed25519 base point.");
        }

        return point;
    }

    private static bool TryDecodePoint(ReadOnlySpan<byte> encoded, out Point point)
    {
        point = default;
        if (encoded.Length != 32)
        {
            return false;
        }

        var yBytes = encoded.ToArray();
        var xOdd = (yBytes[31] & 0x80) != 0;
        yBytes[31] &= 0x7F;
        var y = new BigInteger(yBytes, isUnsigned: true, isBigEndian: false);
        if (y >= P)
        {
            return false;
        }

        var y2 = Mod(y * y);
        var u = Mod(y2 - 1);
        var v = Mod(D * y2 + 1);
        var v3 = Mod(v * v * v);
        var v7 = Mod(v3 * v3 * v);
        var x = Mod(u * v3 * BigInteger.ModPow(u * v7, (P - 5) / 8, P));
        var vx2 = Mod(v * x * x);
        if (vx2 == Mod(-u))
        {
            x = Mod(x * SqrtMinusOne);
        }
        else if (vx2 != u)
        {
            return false;
        }

        if (x.IsZero && xOdd)
        {
            return false;
        }

        var xIsOdd = !x.IsEven;
        if (xIsOdd != xOdd)
        {
            x = Mod(P - x);
        }

        point = new Point(x, y, BigInteger.One, Mod(x * y));
        return true;
    }

    private static Point Add(Point left, Point right)
    {
        var a = Mod((left.Y - left.X) * (right.Y - right.X));
        var b = Mod((left.Y + left.X) * (right.Y + right.X));
        var c = Mod(left.T * 2 * D * right.T);
        var d = Mod(left.Z * 2 * right.Z);
        var e = Mod(b - a);
        var f = Mod(d - c);
        var g = Mod(d + c);
        var h = Mod(b + a);
        return new Point(
            Mod(e * f),
            Mod(g * h),
            Mod(f * g),
            Mod(e * h));
    }

    private static Point Multiply(Point point, BigInteger scalar)
    {
        var result = Identity;
        var addend = point;
        while (scalar > 0)
        {
            if (!scalar.IsEven)
            {
                result = Add(result, addend);
            }

            addend = Add(addend, addend);
            scalar >>= 1;
        }

        return result;
    }

    private static bool PointEquals(Point left, Point right)
        => Mod(left.X * right.Z - right.X * left.Z) == 0
            && Mod(left.Y * right.Z - right.Y * left.Z) == 0;

    private static BigInteger Mod(BigInteger value)
    {
        var remainder = value % P;
        return remainder.Sign < 0 ? remainder + P : remainder;
    }

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(value, P - 2, P);

    private static void CopyLittleEndian(BigInteger value, byte[] destination)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        Array.Clear(destination);
        Array.Copy(bytes, destination, Math.Min(bytes.Length, destination.Length));
    }

    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);
}
