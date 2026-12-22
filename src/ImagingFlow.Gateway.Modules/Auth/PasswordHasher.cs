using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ImagingFlow.Gateway.Auth;

public static class PasswordHasher
{
    public const string AlgorithmMarker = "PBKDF2";
    public const string HashAlgorithmIdentifier = "SHA256";
    public const int DefaultIterations = 210_000;
    public const int MinIterations = 10_000;
    public const int MaxIterations = 1_000_000;
    public const int SaltSize = 16;
    public const int HashSize = 32;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 256;

    public static string Hash(string password, int iterations = DefaultIterations)
    {
        ValidatePasswordForHashing(password);
        ValidateIterations(iterations);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            HashSize);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{AlgorithmMarker}${HashAlgorithmIdentifier}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    public static bool Verify(string? password, string? encodedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(encodedHash))
        {
            return false;
        }

        if (!TryParse(encodedHash, out var iterations, out var salt, out var expectedHash))
        {
            return false;
        }

        var actualHash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    public static bool IsValidHashFormat(string? encodedHash)
    {
        return TryParse(encodedHash, out _, out _, out _);
    }

    private static bool TryParse(
        string? encodedHash,
        out int iterations,
        out byte[] salt,
        out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];

        if (string.IsNullOrWhiteSpace(encodedHash))
        {
            return false;
        }

        var parts = encodedHash.Split('$');
        if (parts.Length != 5
            || !string.Equals(parts[0], AlgorithmMarker, StringComparison.Ordinal)
            || !string.Equals(parts[1], HashAlgorithmIdentifier, StringComparison.Ordinal)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            || iterations < MinIterations
            || iterations > MaxIterations)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[3]);
            hash = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length >= SaltSize
            && salt.Length <= 128
            && hash.Length >= HashSize
            && hash.Length <= 128;
    }

    private static void ValidatePasswordForHashing(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        if (password.Length == 0)
        {
            throw new ArgumentException("Password must not be empty.", nameof(password));
        }
    }

    private static void ValidateIterations(int iterations)
    {
        if (iterations < MinIterations || iterations > MaxIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                iterations,
                $"Iterations must be between {MinIterations} and {MaxIterations}.");
        }
    }
}
