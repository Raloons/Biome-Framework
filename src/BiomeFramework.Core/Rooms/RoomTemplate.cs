using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiomeFramework.Rooms;

public sealed class RoomTemplate
{
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("west")] public int West { get; init; }
    [JsonPropertyName("east")] public int East { get; init; }
    [JsonPropertyName("rows")] public string[] Rows { get; init; } = [];
    [JsonPropertyName("markers")] public RoomMarker[] Markers { get; init; } = [];
    [JsonPropertyName("mass")] public int[]? Mass { get; init; }
    [JsonPropertyName("indoors")] public int[][]? Indoors { get; init; }
    /// <summary>Allows overhead/decorative solid caps whose top surfaces are intentionally not reachable.</summary>
    [JsonPropertyName("allowUnreachablePlatforms")] public bool AllowUnreachablePlatforms { get; init; }
}

public sealed class RoomMarker
{
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("x")] public int X { get; init; }
    [JsonPropertyName("y")] public int Y { get; init; }
    [JsonPropertyName("w")] public int W { get; init; } = 1;
    [JsonPropertyName("h")] public int H { get; init; } = 1;
    [JsonPropertyName("properties")] public Dictionary<string, string>? Properties { get; init; }
}

public static class RoomTemplateLoader
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly JsonSerializerOptions SerializeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static bool TryParse(string json, out RoomTemplate? template, out string error)
    {
        template = null;
        error = "";
        try
        {
            template = JsonSerializer.Deserialize<RoomTemplate>(json, JsonOptions);
            if (template is null)
            {
                error = "room template is empty";
                return false;
            }
            return true;
        }
        catch (JsonException ex)
        {
            string where = ex.LineNumber is { } line ? $" at line {line + 1}" : "";
            string property = string.IsNullOrEmpty(ex.Path) ? "" : $" (property {ex.Path})";
            error = $"invalid room template JSON{where}{property}: {ex.Message}";
            return false;
        }
    }

    public static string Serialize(RoomTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return JsonSerializer.Serialize(template, SerializeOptions).Replace("\r\n", "\n") + "\n";
    }
}
