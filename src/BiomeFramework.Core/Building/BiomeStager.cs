using System.Text;
using System.Text.Json;

namespace BiomeFramework.Building;

public sealed record BiomeStageResult(
    string ModsDirectory,
    string PlayableDirectory,
    string EnvironmentDirectory,
    string ContentDirectory,
    string ContentModInfoPath,
    string ContentPakPath,
    IReadOnlyList<string> Files);

/// <summary>
/// Stages a compiled biome build into three DCCM mod folders and generates the content-only
/// modinfo.json. DCCM mounts res-type paks through <c>sys.io.File.read</c> with the path stored
/// verbatim in modinfo.json, so the content descriptor is written at staging time with the
/// absolute path of the installed pak. Nothing outside <c>modsDirectory</c> is modified.
/// </summary>
public static class BiomeStager
{
    public static BiomeStageResult Stage(string buildDirectory, string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        string build = Path.GetFullPath(buildDirectory);
        string mods = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(build))
            throw new BiomeBuildException($"Build directory '{build}' was not found. Run build or package first.");

        string profilePath = Path.Combine(build, "game", "biome.json");
        if (!File.Exists(profilePath))
            throw new BiomeBuildException($"Staging needs the built biome profile '{profilePath}'. Run build or package first.");
        string biomeId;
        try
        {
            using var profile = JsonDocument.Parse(File.ReadAllBytes(profilePath));
            biomeId = profile.RootElement.GetProperty("level").GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new BiomeBuildException($"Could not read biome id from '{profilePath}': {ex.Message}", ex);
        }
        if (string.IsNullOrWhiteSpace(biomeId) || biomeId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            biomeId.Contains('/') || biomeId.Contains('\\') || biomeId is "." or "..")
            throw new BiomeBuildException($"Built biome id '{biomeId}' is not a safe mod folder name.");

        string playableSource = Path.Combine(build, "mods", "playable");
        string environmentSource = Path.Combine(build, "mods", "environment");
        string contentSource = Path.Combine(build, "mods", "content");
        var playableInfo = ReadModInfo(Path.Combine(playableSource, "modinfo.json"), "playable");
        var environmentInfo = ReadModInfo(Path.Combine(environmentSource, "modinfo.json"), "environment");

        string playableName = playableInfo.Name;
        string environmentName = environmentInfo.Name;
        string contentName = biomeId + "Content";
        string version = playableInfo.Version;
        string dccmVersion = playableInfo.DccmVersion;

        RequireFile(Path.Combine(playableSource, playableName + ".dll"), "compiled Playable module; build/package with --compile");
        RequireFile(Path.Combine(environmentSource, environmentName + ".dll"), "compiled Environment module; build/package with --compile");
        RequireFile(Path.Combine(environmentSource, "biome_environment.pak"), "environment pak; build/package with --require-tools");
        string contentPakSource = Path.Combine(contentSource, "biome_rooms.pak");
        RequireFile(contentPakSource, "room content pak; build/package with --require-tools");

        Directory.CreateDirectory(mods);
        string playableTarget = Path.Combine(mods, playableName);
        string environmentTarget = Path.Combine(mods, environmentName);
        string contentTarget = Path.Combine(mods, contentName);
        Directory.CreateDirectory(playableTarget);
        Directory.CreateDirectory(environmentTarget);
        Directory.CreateDirectory(contentTarget);

        var files = new List<string>();
        void Copy(string source, string target)
        {
            File.Copy(source, target, overwrite: true);
            files.Add(target);
        }
        Copy(Path.Combine(playableSource, "modinfo.json"), Path.Combine(playableTarget, "modinfo.json"));
        Copy(Path.Combine(playableSource, playableName + ".dll"), Path.Combine(playableTarget, playableName + ".dll"));
        Copy(Path.Combine(environmentSource, "modinfo.json"), Path.Combine(environmentTarget, "modinfo.json"));
        Copy(Path.Combine(environmentSource, environmentName + ".dll"), Path.Combine(environmentTarget, environmentName + ".dll"));
        Copy(Path.Combine(environmentSource, "biome_environment.pak"), Path.Combine(environmentTarget, "biome_environment.pak"));

        string contentPakTarget = Path.Combine(contentTarget, "biome_rooms.pak");
        Copy(contentPakSource, contentPakTarget);
        string contentInfoPath = Path.Combine(contentTarget, "modinfo.json");
        string descriptor = ModuleTemplates.ContentModInfo(contentName, version, dccmVersion, Path.GetFullPath(contentPakTarget));
        File.WriteAllText(contentInfoPath, descriptor, new UTF8Encoding(false));
        files.Add(contentInfoPath);

        return new BiomeStageResult(mods, playableTarget, environmentTarget, contentTarget, contentInfoPath, contentPakTarget, files);
    }

    private sealed record StagedModInfo(string Name, string Version, string DccmVersion);

    private static StagedModInfo ReadModInfo(string path, string kind)
    {
        if (!File.Exists(path))
            throw new BiomeBuildException($"Staging needs the built {kind} mod descriptor '{path}'. Run build or package first.");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            string name = root.GetProperty("name").GetString() ?? "";
            string version = root.GetProperty("version").GetString() ?? "";
            string dccmVersion = root.TryGetProperty("dccmversion", out var dccm) ? dccm.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(dccmVersion))
                throw new BiomeBuildException($"Built {kind} mod descriptor '{path}' is missing name, version or dccmversion.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
                throw new BiomeBuildException($"Built {kind} mod name '{name}' is not a safe folder name.");
            return new StagedModInfo(name, version, dccmVersion);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new BiomeBuildException($"Could not read built {kind} mod descriptor '{path}': {ex.Message}", ex);
        }
    }

    private static void RequireFile(string path, string requirement)
    {
        if (!File.Exists(path))
            throw new BiomeBuildException($"Staging needs {requirement}: missing '{path}'.");
    }
}
