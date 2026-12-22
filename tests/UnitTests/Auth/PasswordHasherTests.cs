using ImagingFlow.Gateway.Auth;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class PasswordHasherTests
{
    [Fact]
    public void Hash_UsesVersionedFormatAndRandomSalt()
    {
        var first = PasswordHasher.Hash("Correct-Horse-1");
        var second = PasswordHasher.Hash("Correct-Horse-1");

        Assert.NotEqual(first, second);
        Assert.True(PasswordHasher.IsValidHashFormat(first));
        Assert.True(PasswordHasher.IsValidHashFormat(second));
        Assert.StartsWith("PBKDF2$SHA256$210000$", first, StringComparison.Ordinal);
        var parts = first.Split('$');
        Assert.Equal(5, parts.Length);
        Assert.Equal(PasswordHasher.SaltSize, Convert.FromBase64String(parts[3]).Length);
        Assert.Equal(PasswordHasher.HashSize, Convert.FromBase64String(parts[4]).Length);
    }

    [Fact]
    public void Verify_ReturnsTrueForMatchingPasswordAndFalseForWrongPassword()
    {
        var hash = PasswordHasher.Hash("Correct-Horse-1", iterations: PasswordHasher.MinIterations);

        Assert.True(PasswordHasher.Verify("Correct-Horse-1", hash));
        Assert.False(PasswordHasher.Verify("correct-horse-1", hash));
        Assert.False(PasswordHasher.Verify("Correct-Horse-1 ", hash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Verify_ReturnsFalseForMissingInputs(string? value)
    {
        var hash = PasswordHasher.Hash("Correct-Horse-1", iterations: PasswordHasher.MinIterations);

        if (value is null || value.Length == 0)
        {
            Assert.False(PasswordHasher.Verify(value, hash));
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            Assert.False(PasswordHasher.Verify("Correct-Horse-1", value));
        }
    }

    [Fact]
    public void Verify_ReturnsFalseForMalformedHashes()
    {
        var valid = PasswordHasher.Hash("Correct-Horse-1", iterations: PasswordHasher.MinIterations);
        var parts = valid.Split('$');

        var candidates = new[]
        {
            "not-a-hash",
            string.Join('$', parts[0], "SHA1", parts[2], parts[3], parts[4]),
            string.Join('$', "PBKDF3", parts[1], parts[2], parts[3], parts[4]),
            string.Join('$', parts[0], parts[1], "abc", parts[3], parts[4]),
            string.Join('$', parts[0], parts[1], "9999", parts[3], parts[4]),
            string.Join('$', parts[0], parts[1], "1000001", parts[3], parts[4]),
            string.Join('$', parts[0], parts[1], parts[2], "!!!", parts[4]),
            string.Join('$', parts[0], parts[1], parts[2], parts[3], "!!!"),
            string.Join('$', parts[0], parts[1], parts[2], Convert.ToBase64String(new byte[8]), parts[4]),
            string.Join('$', parts[0], parts[1], parts[2], parts[3], Convert.ToBase64String(new byte[8])),
        };

        foreach (var candidate in candidates)
        {
            Assert.False(PasswordHasher.IsValidHashFormat(candidate), candidate);
            Assert.False(PasswordHasher.Verify("Correct-Horse-1", candidate), candidate);
        }
    }

    [Fact]
    public void IsValidHashFormat_ReturnsFalseForNullOrBlank()
    {
        Assert.False(PasswordHasher.IsValidHashFormat(null));
        Assert.False(PasswordHasher.IsValidHashFormat(string.Empty));
        Assert.False(PasswordHasher.IsValidHashFormat("   "));
    }

    [Fact]
    public void Hash_ValidatesPasswordAndIterations()
    {
        Assert.Throws<ArgumentNullException>(() => PasswordHasher.Hash(null!));
        Assert.Throws<ArgumentException>(() => PasswordHasher.Hash(string.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordHasher.Hash("x", PasswordHasher.MinIterations - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordHasher.Hash("x", PasswordHasher.MaxIterations + 1));
    }
}
