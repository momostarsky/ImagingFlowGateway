using System.Security.Cryptography;
using System.Text;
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
    private static readonly string[] AllowedFields =
    [
        "sourceAeTitle",
        "sopClassUid",
        "modality",
        "studyDescription",
        "default",
    ];

    public static RouteRuleCondition Empty { get; } = new(null, null, null, null, false);

    public static RouteRuleCondition Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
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

    public static bool TryValidate(
        string? json,
        out RouteRuleCondition condition,
        out IReadOnlyList<string> errors)
    {
        condition = Empty;
        var validationErrors = new List<string>();

        if (string.IsNullOrWhiteSpace(json))
        {
            validationErrors.Add("Route rule conditions must be a JSON object.");
            errors = validationErrors;
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            validationErrors.Add("Route rule conditions must be valid JSON.");
            errors = validationErrors;
            return false;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                validationErrors.Add("Route rule conditions must be a JSON object.");
                errors = validationErrors;
                return false;
            }

            var root = document.RootElement;
            string? sourceAeTitle = null;
            string? sopClassUid = null;
            string? modality = null;
            string? studyDescription = null;
            var isDefault = false;

            foreach (var property in root.EnumerateObject())
            {
                if (!AllowedFields.Contains(property.Name, StringComparer.Ordinal))
                {
                    validationErrors.Add($"Unsupported route condition field '{property.Name}'.");
                    continue;
                }

                switch (property.Name)
                {
                    case "sourceAeTitle":
                        if (!TryReadOptionalString(property.Value, property.Name, validationErrors, out sourceAeTitle))
                        {
                            continue;
                        }

                        break;
                    case "sopClassUid":
                        if (!TryReadOptionalString(property.Value, property.Name, validationErrors, out sopClassUid))
                        {
                            continue;
                        }

                        break;
                    case "modality":
                        if (!TryReadOptionalString(property.Value, property.Name, validationErrors, out modality))
                        {
                            continue;
                        }

                        break;
                    case "studyDescription":
                        if (!TryReadOptionalString(property.Value, property.Name, validationErrors, out studyDescription))
                        {
                            continue;
                        }

                        break;
                    case "default":
                        if (!TryReadOptionalBool(property.Value, property.Name, validationErrors, out isDefault))
                        {
                            continue;
                        }

                        break;
                }
            }

            if (validationErrors.Count > 0)
            {
                errors = validationErrors;
                return false;
            }

            var normalized = new RouteRuleCondition(
                Normalize(sourceAeTitle),
                Normalize(sopClassUid),
                Normalize(modality),
                Normalize(studyDescription),
                isDefault);

            var hasCondition = normalized.SourceAeTitle is not null
                || normalized.SopClassUid is not null
                || normalized.Modality is not null
                || normalized.StudyDescription is not null;
            if (!normalized.IsDefault && !hasCondition)
            {
                validationErrors.Add("At least one route condition or default flag is required.");
            }

            if (normalized.IsDefault && hasCondition)
            {
                validationErrors.Add("A default route rule cannot be combined with other conditions.");
            }

            if (validationErrors.Count > 0)
            {
                errors = validationErrors;
                return false;
            }

            condition = normalized;
            errors = [];
            return true;
        }
    }

    public string ToCanonicalJson()
    {
        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (SourceAeTitle is not null)
        {
            values["sourceAeTitle"] = SourceAeTitle;
        }

        if (SopClassUid is not null)
        {
            values["sopClassUid"] = SopClassUid;
        }

        if (Modality is not null)
        {
            values["modality"] = Modality;
        }

        if (StudyDescription is not null)
        {
            values["studyDescription"] = StudyDescription;
        }

        if (IsDefault)
        {
            values["default"] = true;
        }

        return JsonSerializer.Serialize(values);
    }

    public string ComputeSnapshotHash()
    {
        var canonicalJson = ToCanonicalJson();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));
    }

    private static bool TryReadOptionalString(
        JsonElement value,
        string name,
        List<string> errors,
        out string? result)
    {
        result = null;
        if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined)
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add($"Route condition '{name}' must be a string.");
            return false;
        }

        result = value.GetString();
        return true;
    }

    private static bool TryReadOptionalBool(
        JsonElement value,
        string name,
        List<string> errors,
        out bool result)
    {
        result = false;
        if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined)
        {
            return true;
        }

        if (value.ValueKind == JsonValueKind.True)
        {
            result = true;
            return true;
        }

        if (value.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        errors.Add($"Route condition '{name}' must be a boolean.");
        return false;
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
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
