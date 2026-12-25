using System.Security.Cryptography;
using System.Text;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>基于任务密钥派生不可逆匿名患者键（HMAC-SHA256 截断）。</summary>
public static class AnonPatientKeyDeriver
{
    public const int KeyHexLength = 32;

    public static string Derive(byte[] jobKey, string patientSeed)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(patientSeed);
        var normalized = patientSeed.Trim().ToLowerInvariant();
        var mac = HMACSHA256.HashData(jobKey, Encoding.UTF8.GetBytes("anon-patient:" + normalized));
        return Convert.ToHexString(mac).ToLowerInvariant()[..KeyHexLength];
    }
}
