using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>日期偏移：纵向前按患者 HMAC 派生固定偏移，严格模式下清零。</summary>
public sealed class DateShiftService
{
    private readonly int? _fixedShiftDays;

    public DateShiftService(int? fixedShiftDays = null)
    {
        _fixedShiftDays = fixedShiftDays;
    }

    public int ComputeShiftDays(byte[] jobKey, string patientSeed)
    {
        ArgumentNullException.ThrowIfNull(jobKey);
        if (_fixedShiftDays is not null)
        {
            return _fixedShiftDays.Value;
        }

        var seed = string.IsNullOrWhiteSpace(patientSeed) ? "anonymous" : patientSeed.Trim();
        var mac = HMACSHA256.HashData(jobKey, Encoding.UTF8.GetBytes("date-shift:" + seed.ToLowerInvariant()));
        var raw = BitConverter.ToInt32(mac, 0);
        var magnitude = Math.Abs((long)raw) % 365;
        return raw >= 0 ? (int)magnitude + 1 : -(int)magnitude - 1;
    }

    public static string ShiftDa(string value, int offsetDays)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var trimmed = value.Trim();
        if (!DateTime.TryParseExact(trimmed, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return ZeroDa(value);
        }

        try
        {
            return date.AddDays(offsetDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return ZeroDa(value);
        }
    }

    public static string ShiftDt(string value, int offsetDays)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < 8)
        {
            return ZeroDt(value);
        }

        if (!DateTime.TryParseExact(trimmed[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return ZeroDt(value);
        }

        try
        {
            var shifted = date.AddDays(offsetDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            return shifted + trimmed[8..];
        }
        catch (ArgumentOutOfRangeException)
        {
            return ZeroDt(value);
        }
    }

    public static string ZeroDa(string? value)
        => string.IsNullOrWhiteSpace(value) ? value ?? string.Empty : "19000101";

    public static string ZeroDt(string? value)
        => string.IsNullOrWhiteSpace(value) ? value ?? string.Empty : "19000101000000";

    public static string ZeroTm(string? value)
        => string.IsNullOrWhiteSpace(value) ? value ?? string.Empty : "000000";
}
