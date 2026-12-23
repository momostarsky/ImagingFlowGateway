using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ImagingFlow.Gateway.TestSupport;

public sealed record Ed25519TestKey(byte[] Seed, byte[] PublicKey)
{
    public string PublicKeyBase64 => Convert.ToBase64String(PublicKey);
}

public sealed record LicenseTestDocument(
    string Json,
    string PayloadJson,
    string PublicKeyBase64,
    string SignatureBase64);

/// <summary>
/// 仅测试使用的 RFC 8032 Ed25519 签名辅助；生产代码只包含验签逻辑。
/// </summary>
public sealed class Ed25519TestSigner
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger L =
        BigInteger.Pow(2, 252)
        + BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    private static readonly Point BasePoint = CreateBasePoint();

    private readonly Ed25519TestKey _key;
    private readonly BigInteger _scalar;
    private readonly byte[] _prefix;

    public Ed25519TestSigner(Ed25519TestKey key)
    {
        _key = key ?? throw new ArgumentNullException(nameof(key));
        var digest = SHA512.HashData(key.Seed);
        var scalarBytes = digest.AsSpan(0, 32).ToArray();
        scalarBytes[0] &= 248;
        scalarBytes[31] &= 127;
        scalarBytes[31] |= 64;
        _scalar = new BigInteger(scalarBytes, isUnsigned: true, isBigEndian: false);
        _prefix = digest.AsSpan(32, 32).ToArray();
    }

    public static Ed25519TestKey CreateKey(byte seedValue = 1)
    {
        var seed = new byte[32];
        for (var index = 0; index < seed.Length; index++)
        {
            seed[index] = (byte)(seedValue + index);
        }

        return CreateKey(seed);
    }

    public static Ed25519TestKey CreateKey(byte[] seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (seed.Length != 32)
        {
            throw new ArgumentException("Ed25519 seed must be 32 bytes.", nameof(seed));
        }

        var signer = new Ed25519TestSignerCore(seed);
        return new Ed25519TestKey(seed.ToArray(), signer.PublicKey);
    }

    public byte[] Sign(byte[] message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var nonceInput = new byte[_prefix.Length + message.Length];
        _prefix.CopyTo(nonceInput, 0);
        message.CopyTo(nonceInput, _prefix.Length);
        var r = new BigInteger(
            SHA512.HashData(nonceInput),
            isUnsigned: true,
            isBigEndian: false) % L;
        var rEncoded = EncodePoint(Multiply(BasePoint, r));

        var challengeInput = new byte[32 + 32 + message.Length];
        rEncoded.CopyTo(challengeInput, 0);
        _key.PublicKey.CopyTo(challengeInput, 32);
        message.CopyTo(challengeInput, 64);
        var k = new BigInteger(
            SHA512.HashData(challengeInput),
            isUnsigned: true,
            isBigEndian: false) % L;
        var s = (r + (k * _scalar)) % L;

        var signature = new byte[64];
        rEncoded.CopyTo(signature, 0);
        Copy32(s, signature.AsSpan(32, 32));
        return signature;
    }

    public static LicenseTestDocument CreateLicense(
        Ed25519TestKey key,
        string licenseId,
        string customer,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        string[]? features = null,
        int maxNodes = 10,
        int maxInstances = 2,
        int? gracePeriodDays = null,
        bool corruptSignature = false,
        string? payloadJsonOverride = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var payload = new Dictionary<string, object?>
        {
            ["license_id"] = licenseId,
            ["customer"] = customer,
            ["issued_at"] = issuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["expires_at"] = expiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["features"] = features ?? ["batch_export_concurrency", "ui_branding", "sla_support"],
            ["max_nodes"] = maxNodes,
            ["max_instances"] = maxInstances,
        };
        if (gracePeriodDays.HasValue)
        {
            payload["grace_period_days"] = gracePeriodDays.Value;
        }

        var payloadJson = payloadJsonOverride ?? JsonSerializer.Serialize(payload);
        var signer = new Ed25519TestSigner(key);
        var signature = signer.Sign(Encoding.UTF8.GetBytes(payloadJson));
        if (corruptSignature)
        {
            signature[0] ^= 0x5A;
        }

        var signatureBase64 = Convert.ToBase64String(signature);
        var json = $"{{\"payload\":{payloadJson},\"signature\":\"{signatureBase64}\"}}";
        return new LicenseTestDocument(json, payloadJson, key.PublicKeyBase64, signatureBase64);
    }

    private sealed class Ed25519TestSignerCore
    {
        public Ed25519TestSignerCore(byte[] seed)
        {
            var digest = SHA512.HashData(seed);
            var scalarBytes = digest.AsSpan(0, 32).ToArray();
            scalarBytes[0] &= 248;
            scalarBytes[31] &= 127;
            scalarBytes[31] |= 64;
            var scalar = new BigInteger(scalarBytes, isUnsigned: true, isBigEndian: false);
            PublicKey = EncodePoint(Multiply(BasePoint, scalar));
        }

        public byte[] PublicKey { get; }
    }

    private static Point CreateBasePoint()
    {
        var y = Mod(4 * Inverse(5));
        var compressed = new byte[32];
        Copy32(y, compressed);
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
        var sqrtMinusOne = BigInteger.ModPow(2, (P - 1) / 4, P);
        if (vx2 == Mod(-u))
        {
            x = Mod(x * sqrtMinusOne);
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

    private static byte[] EncodePoint(Point point)
    {
        var zInverse = BigInteger.ModPow(point.Z, P - 2, P);
        var x = Mod(point.X * zInverse);
        var y = Mod(point.Y * zInverse);
        var encoded = new byte[32];
        Copy32(y, encoded);
        if (!x.IsEven)
        {
            encoded[31] |= 0x80;
        }

        return encoded;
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
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point Multiply(Point point, BigInteger scalar)
    {
        var result = new Point(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);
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

    private static BigInteger Mod(BigInteger value)
    {
        var remainder = value % P;
        return remainder.Sign < 0 ? remainder + P : remainder;
    }

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(value, P - 2, P);

    private static void Copy32(BigInteger value, Span<byte> destination)
    {
        destination.Clear();
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        bytes.AsSpan(0, Math.Min(bytes.Length, destination.Length)).CopyTo(destination);
    }

    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);
}
