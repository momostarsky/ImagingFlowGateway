using System.Globalization;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public static class SyncWindowReasons
{
    public const string Open = "OPEN";
    public const string OutsideWindow = "OUTSIDE_WINDOW";
    public const string InvalidConfig = "INVALID_WINDOW_CONFIG";
}

public sealed record SyncWindowDecision(
    bool IsOpen,
    DateTimeOffset? WindowStartUtc,
    DateTimeOffset? WindowEndUtc,
    string? WindowKey,
    string Reason)
{
    public bool IsClosed => !IsOpen;
}

/// <summary>
/// 计算本地时区下的同步窗口（左闭右开），支持跨午夜窗口与 DST 边界。
/// </summary>
public static class SyncWindow
{
    public static SyncWindowDecision Evaluate(
        DateTimeOffset utcNow,
        TimeOnly start,
        TimeOnly end,
        TimeZoneInfo? timeZone = null)
    {
        if (start == end)
        {
            return new SyncWindowDecision(false, null, null, null, SyncWindowReasons.InvalidConfig);
        }

        var zone = timeZone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        var localDate = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified);
        var localTime = TimeOnly.FromDateTime(local.DateTime);

        DateTime startLocal;
        DateTime endLocal;
        if (start < end)
        {
            if (localTime < start || localTime >= end)
            {
                return new SyncWindowDecision(false, null, null, null, SyncWindowReasons.OutsideWindow);
            }

            startLocal = localDate.Add(start.ToTimeSpan());
            endLocal = localDate.Add(end.ToTimeSpan());
        }
        else
        {
            if (localTime >= start)
            {
                startLocal = localDate.Add(start.ToTimeSpan());
                endLocal = localDate.AddDays(1).Add(end.ToTimeSpan());
            }
            else if (localTime < end)
            {
                startLocal = localDate.AddDays(-1).Add(start.ToTimeSpan());
                endLocal = localDate.Add(end.ToTimeSpan());
            }
            else
            {
                return new SyncWindowDecision(false, null, null, null, SyncWindowReasons.OutsideWindow);
            }
        }

        var startUtc = ToUtc(startLocal, zone);
        var endUtc = ToUtc(endLocal, zone);
        var windowKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{startLocal:yyyy-MM-dd HH:mm}-{end.ToTimeString()}");
        return new SyncWindowDecision(true, startUtc, endUtc, windowKey, SyncWindowReasons.Open);
    }

    public static SyncWindowDecision Evaluate(DateTimeOffset utcNow, StorageArchiveOptions options, TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.TryGetWindow(out var start, out var end))
        {
            return new SyncWindowDecision(false, null, null, null, SyncWindowReasons.InvalidConfig);
        }

        return Evaluate(utcNow, start, end, timeZone);
    }

    public static SyncWindowDecision Evaluate(
        DateTimeOffset utcNow,
        StorageArchiveOptions options,
        StoragePolicySnapshot policy,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.SyncWindowStart.HasValue && policy.SyncWindowEnd.HasValue)
        {
            return Evaluate(utcNow, policy.SyncWindowStart.Value, policy.SyncWindowEnd.Value, timeZone);
        }

        return Evaluate(utcNow, options, timeZone);
    }

    private static string ToTimeString(this TimeOnly time)
        => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo timeZone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // DST 春季跳变导致的不存在本地时间：顺延到合法时间，避免窗口边界抛异常。
        for (var index = 0; index < 12 && timeZone.IsInvalidTime(unspecified); index++)
        {
            unspecified = unspecified.AddMinutes(30);
        }

        var utc = timeZone.IsInvalidTime(unspecified)
            ? unspecified
            : TimeZoneInfo.ConvertTimeToUtc(unspecified, timeZone);
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }
}
