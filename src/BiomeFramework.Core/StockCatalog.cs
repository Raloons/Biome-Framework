using System.Text.Json;

namespace BiomeFramework;

/// <summary>
/// Stock level and passage identifiers used to validate connections and entrance/passage ids.
/// The standard catalog is bundled at data/stock-levels.json and embedded into Core; override it
/// by setting BIOME_FRAMEWORK_STOCK_LEVELS to a local JSON string array. Enemy names are NOT
/// bundled: the user supplies an explicit enemy catalog file.
/// </summary>
public static class StockCatalog
{
    private static readonly Lazy<IReadOnlySet<string>> Levels = new(LoadCatalog);

    public static IReadOnlySet<string> LevelIds => Levels.Value;

    public static bool IsAvailable
    {
        get { try { _ = Levels.Value; return true; } catch (InvalidDataException) { return false; } }
    }

    public static string AvailabilityError
    {
        get
        {
            try { _ = Levels.Value; return ""; }
            catch (InvalidDataException ex) { return ex.Message; }
        }
    }

    public static bool IsStockLevel(string? id) => id is not null && LevelIds.Contains(id);
    public static bool IsStockPassage(string? id) => id is not null && id.StartsWith("T_", StringComparison.Ordinal) && LevelIds.Contains(id);

    private static IReadOnlySet<string> LoadCatalog()
    {
        string? overridePath = Environment.GetEnvironmentVariable("BIOME_FRAMEWORK_STOCK_LEVELS");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string full;
            try { full = Path.GetFullPath(overridePath); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidDataException($"stock-level identifier catalog path '{overridePath}' is invalid: {ex.Message}");
            }
            if (!File.Exists(full))
                throw new InvalidDataException($"stock-level identifier catalog '{full}' (from BIOME_FRAMEWORK_STOCK_LEVELS) was not found.");
            string text;
            try { text = File.ReadAllText(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException($"stock-level identifier catalog '{full}' could not be read: {ex.Message}");
            }
            return ParseCatalog(text, full);
        }

        using var stream = typeof(StockCatalog).Assembly.GetManifestResourceStream("stock-levels.json");
        if (stream is null)
            throw new InvalidDataException(
                "the bundled stock-level identifier catalog (data/stock-levels.json) is missing from this build. " +
                "Restore data/stock-levels.json at the framework root and rebuild, or set BIOME_FRAMEWORK_STOCK_LEVELS " +
                "to a local JSON file containing an array of stock level/passage ids.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return ParseCatalog(System.Text.Encoding.UTF8.GetString(memory.ToArray()), "embedded stock-levels.json");
    }

    private static IReadOnlySet<string> ParseCatalog(string text, string source)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(text)
                ?? throw new InvalidDataException("catalog JSON must be an array of strings");
            if (values.Length == 0)
                throw new InvalidDataException("catalog contains no identifiers");
            return new HashSet<string>(values.Where(v => !string.IsNullOrWhiteSpace(v)), StringComparer.Ordinal);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"stock-level identifier catalog '{source}' is not valid JSON: {ex.Message}");
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"stock-level identifier catalog '{source}' is invalid: {ex.Message}");
        }
    }
}
