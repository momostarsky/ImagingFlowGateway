using System.Security.Cryptography;
using System.Text;

namespace ImagingFlow.Gateway.Core.Security;

public sealed class MappingKeyUnavailableException : Exception
{
    public MappingKeyUnavailableException(string message)
        : base(message)
    {
    }

    public MappingKeyUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class MappingKeyPermissionException : Exception
{
    public MappingKeyPermissionException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// 映射表字段加密：AES-GCM 加密字段值，HMAC-SHA256 作为查找索引，避免明文入库。
/// </summary>
public static class MappingEncryption
{
    public const int KeySizeBytes = 32;
    public const string CipherPrefix = "v1:";

    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static byte[] GenerateKey()
    {
        var key = new byte[KeySizeBytes];
        RandomNumberGenerator.Fill(key);
        return key;
    }

    public static void WriteKeyFile(string path, byte[] key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != KeySizeBytes)
        {
            throw new ArgumentException("Mapping key must be 32 bytes.", nameof(key));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var content = Convert.ToBase64String(key) + Environment.NewLine;
        File.WriteAllText(path, content, new UTF8Encoding(false));
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead);
        }
    }

    public static byte[] LoadKeyFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new MappingKeyUnavailableException("映射表主密钥文件不存在。");
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var mode = File.GetUnixFileMode(path);
            const UnixFileMode groupOrOther = UnixFileMode.GroupRead
                | UnixFileMode.GroupWrite
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead
                | UnixFileMode.OtherWrite
                | UnixFileMode.OtherExecute;
            if ((mode & groupOrOther) != 0)
            {
                throw new MappingKeyPermissionException("映射表主密钥文件权限必须为 0400，禁止组或其他用户访问。");
            }

            if ((mode & UnixFileMode.UserRead) == 0)
            {
                throw new MappingKeyUnavailableException("映射表主密钥文件不可读。");
            }
        }

        string text;
        try
        {
            text = File.ReadAllText(path, Encoding.UTF8).Trim();
        }
        catch (IOException exception)
        {
            throw new MappingKeyUnavailableException("无法读取映射表主密钥文件。", exception);
        }

        try
        {
            var key = Convert.FromBase64String(text);
            if (key.Length != KeySizeBytes)
            {
                throw new MappingKeyUnavailableException("映射表主密钥长度无效。");
            }

            return key;
        }
        catch (FormatException exception)
        {
            throw new MappingKeyUnavailableException("映射表主密钥格式无效。", exception);
        }
    }

    public static string Encrypt(byte[] key, string plaintext, string associatedData)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(plaintext);
        EnsureKeyLength(key);

        var nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[TagSize];
        var aad = Encoding.UTF8.GetBytes(associatedData);

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plainBytes, cipherBytes, tag, aad);
        }

        var payload = new byte[NonceSize + cipherBytes.Length + TagSize];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(cipherBytes, 0, payload, NonceSize, cipherBytes.Length);
        Buffer.BlockCopy(tag, 0, payload, NonceSize + cipherBytes.Length, TagSize);
        return CipherPrefix + Convert.ToBase64String(payload);
    }

    public static string Decrypt(byte[] key, string ciphertext, string associatedData)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(ciphertext);
        EnsureKeyLength(key);

        if (!ciphertext.StartsWith(CipherPrefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("映射密文格式无效。");
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(ciphertext[CipherPrefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("映射密文格式无效。", exception);
        }

        if (payload.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("映射密文长度无效。");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var cipherSpan = payload.AsSpan(NonceSize, payload.Length - NonceSize - TagSize);
        var tag = payload.AsSpan(payload.Length - TagSize, TagSize);
        var plainBytes = new byte[cipherSpan.Length];
        var aad = Encoding.UTF8.GetBytes(associatedData);

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Decrypt(nonce, cipherSpan, tag, plainBytes, aad);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

    public static string ComputeIndex(byte[] indexKey, string value)
    {
        ArgumentNullException.ThrowIfNull(indexKey);
        ArgumentNullException.ThrowIfNull(value);
        var mac = HMACSHA256.HashData(indexKey, Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static byte[] DeriveSubkey(byte[] key, string purpose)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(purpose));
    }

    public static byte[] DeriveJobKey(byte[] masterKey, Guid exportJobId)
    {
        ArgumentNullException.ThrowIfNull(masterKey);
        return DeriveSubkey(masterKey, $"job:{exportJobId:D}");
    }

    public static string ComputeSha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void EnsureKeyLength(byte[] key)
    {
        if (key.Length != KeySizeBytes)
        {
            throw new ArgumentException("AES-GCM key must be 32 bytes.", nameof(key));
        }
    }
}
