using System.Text.Json;

namespace ImagingFlow.Gateway.Routing;

/// <summary>
/// Parsed routing rule conditions. V1.0 supports source AE title, SOP Class UID,
/// modality, optional study description, and a default-rule flag.
/// </summary>
public sealed record RouteRuleCondition(
    string? SourceAeTitle,
    string? SopClassUid,
    string? Modality,
    string? StudyDescription,
    bool IsDefault)
{
    public static RouteRuleCondition Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RouteRuleCondition(null, null, null, null, false);
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Route rule conditions must be a JSON object.");
        }

        var root = document.RootElement;
        return new RouteRuleCondition(
            ReadString(root, "sourceAeTitle"),
            ReadString(root, "sopClassUid"),
            ReadString(root, "modality"),
            ReadString(root, "studyDescription"),
            ReadBool(root, "default"));
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static bool ReadBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false,
        };
    }
}
