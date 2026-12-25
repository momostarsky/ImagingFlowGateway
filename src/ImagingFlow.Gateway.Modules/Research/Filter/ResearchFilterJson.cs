using System.Text.Json;
using System.Text.Json.Serialization;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Research.Filter;

/// <summary>科研筛选条件的规范化 JSON 表示。</summary>
public static class ResearchFilterJson
{
    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(ResearchFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return JsonSerializer.Serialize(filter, SerializerOptions);
    }

    public static ResearchFilter? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ResearchFilter>(json, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
