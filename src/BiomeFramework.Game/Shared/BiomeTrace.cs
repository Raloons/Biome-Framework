using System.Text.Json;

namespace BiomeFramework.Game;

/// <summary>Optional diagnostics. Enabled only when BIOME_FRAMEWORK_TRACE points to a folder inside the game copy.</summary>
public static class BiomeTrace
{
    private static readonly object Gate = new();

    public static string? Init(string fileName)
    {
        string? trace = System.Environment.GetEnvironmentVariable("BIOME_FRAMEWORK_TRACE");
        if (string.IsNullOrWhiteSpace(trace)) return null;
        string here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(System.Environment.CurrentDirectory));
        string full = Path.GetFullPath(trace);
        if (!full.StartsWith(here + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("BIOME_FRAMEWORK_TRACE must be inside the working directory of the game copy");
        Directory.CreateDirectory(full);
        return Path.Combine(full, fileName);
    }

    public static void Emit(string? file, string kind, object data)
    {
        if (file is null) return;
        try
        {
            string line = JsonSerializer.Serialize(new { utc = DateTime.UtcNow.ToString("O"), kind, data }) + "\n";
            lock (Gate) File.AppendAllText(file, line);
        }
        catch (IOException) { /* diagnostics must never disturb the game */ }
        catch (UnauthorizedAccessException) { }
    }
}
