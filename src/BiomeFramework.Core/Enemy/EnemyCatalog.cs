using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiomeFramework;

public sealed class EnemyCatalogEntry
{
    [JsonPropertyName("active"), JsonRequired] public bool Active { get; init; }
    [JsonPropertyName("dlc"), JsonRequired] public bool Dlc { get; init; }
    [JsonPropertyName("genTags")] public int GenTags { get; init; }
    [JsonPropertyName("minPfSize"), JsonRequired] public int MinPfSize { get; init; }
    [JsonPropertyName("pfCost"), JsonRequired] public double PfCost { get; init; }
    [JsonPropertyName("maxPerRoom"), JsonRequired] public int MaxPerRoom { get; init; }
    [JsonPropertyName("maxPerPlatform"), JsonRequired] public int MaxPerPlatform { get; init; }
}

public sealed class EnemyCatalogFile
{
    [JsonPropertyName("schema")] public string Schema { get; init; } = "";
    [JsonPropertyName("note")] public string? Note { get; init; }
    [JsonPropertyName("enemies"), JsonRequired] public Dictionary<string, EnemyCatalogEntry> Enemies { get; init; } = new(StringComparer.Ordinal);
}

public static class EnemyCatalogLoader
{
    public const string SchemaName = "bf-enemy-catalog/1";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static bool TryParse(string json, out EnemyCatalogFile? catalog, out string error)
    {
        catalog = null;
        error = "";
        try
        {
            catalog = JsonSerializer.Deserialize<EnemyCatalogFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            string where = ex.LineNumber is { } line ? $" at line {line + 1}" : "";
            string property = string.IsNullOrEmpty(ex.Path) ? "" : $" (property {ex.Path})";
            error = $"invalid enemy catalog JSON{where}{property}: {ex.Message}";
            return false;
        }
        if (catalog is null) { error = "enemy catalog is empty"; return false; }
        if (catalog.Schema != SchemaName) { error = $"catalog schema must be '{SchemaName}' (got '{catalog.Schema}')"; return false; }
        if (catalog.Enemies is null || catalog.Enemies.Count == 0) { error = "catalog has no enemies"; return false; }
        foreach (var (name, entry) in catalog.Enemies)
        {
            if (string.IsNullOrWhiteSpace(name) || entry is null)
            {
                error = "catalog has an empty enemy name or entry";
                return false;
            }
            if (!double.IsFinite(entry.PfCost) || entry.PfCost <= 0 || entry.PfCost > 100)
            {
                error = $"enemy '{name}': pfCost must be > 0 and <= 100";
                return false;
            }
            if (entry.MinPfSize is < 0 or > 400) { error = $"enemy '{name}': minPfSize must be 0..400"; return false; }
            if (entry.MaxPerRoom is < 0 or > 64) { error = $"enemy '{name}': maxPerRoom must be 0..64 (0 = unlimited)"; return false; }
            if (entry.MaxPerPlatform is < 0 or > 64) { error = $"enemy '{name}': maxPerPlatform must be 0..64 (0 = unlimited)"; return false; }
            if (entry.GenTags < 0) { error = $"enemy '{name}': genTags must be >= 0"; return false; }
        }
        return true;
    }
}
