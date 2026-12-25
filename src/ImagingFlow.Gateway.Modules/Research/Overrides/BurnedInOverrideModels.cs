using System.Text.Json;

namespace ImagingFlow.Gateway.Research.OverridePolicy;

public sealed record BurnedInOverrideGrant(
    Guid ExportJobId,
    string Actor,
    string Role,
    DateTimeOffset ApprovedAt)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static BurnedInOverrideGrant? TryParse(string? json, Guid expectedJobId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var grant = JsonSerializer.Deserialize<BurnedInOverrideGrant>(json, JsonOptions);
            if (grant is null || grant.ExportJobId != expectedJobId || string.IsNullOrWhiteSpace(grant.Actor))
            {
                return null;
            }

            return grant;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public sealed record BurnedInOverrideResult(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    BurnedInOverrideGrant? Grant)
{
    public static BurnedInOverrideResult Succeeded(BurnedInOverrideGrant grant)
        => new(true, null, null, grant);

    public static BurnedInOverrideResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, null);
}
