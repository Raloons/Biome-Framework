using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

public static class Fixtures
{
    public static string RepoRoot([CallerFilePath] string sourceFile = "")
    {
        string dir = Path.GetDirectoryName(sourceFile)!;
        return Path.GetFullPath(Path.Combine(dir, "..", ".."));
    }

    public static string ExampleRoot => Path.Combine(RepoRoot(), "tests", "BiomeFramework.Tests", "Fixtures", "ExampleBiomeFixture");

    public static void HasError(ValidationReport report, string code, string? messageContains = null)
    {
        bool found = report.Issues.Any(i => i.Severity == IssueSeverity.Error && i.Code == code &&
            (messageContains is null || i.Message.Contains(messageContains, StringComparison.OrdinalIgnoreCase)));
        Check.True(found, $"expected error {code} {messageContains}; got:\n{report.Format()}");
    }

    public static void HasWarning(ValidationReport report, string code)
    {
        Check.True(report.Issues.Any(i => i.Severity == IssueSeverity.Warning && i.Code == code), $"expected warning {code}; got:\n{report.Format()}");
    }

    public static void Clean(ValidationReport report)
    {
        Check.True(report.IsValid, "expected a valid report:\n" + report.Format());
        Check.Equal(0, report.WarningCount, "expected no warnings:\n" + report.Format());
    }

    public static string[] SimpleRoomRows(int width = 20, int height = 16, int floor = 8)
    {
        var rows = new List<string>();
        for (int y = 0; y < height; y++) rows.Add(new string(y < floor ? '.' : '#', width));
        return [.. rows];
    }

    public static string RoomJson(
        int width = 20, int height = 16, int west = 8, int east = 8,
        string[]? rows = null, int[]? mass = null, int[][]? indoors = null, object[]? markers = null)
    {
        var doc = new Dictionary<string, object?>
        {
            ["width"] = width,
            ["height"] = height,
            ["west"] = west,
            ["east"] = east,
            ["rows"] = rows ?? SimpleRoomRows(width, height, Math.Min(west, east)),
        };
        if (mass is not null) doc["mass"] = mass;
        if (indoors is not null) doc["indoors"] = indoors;
        if (markers is not null) doc["markers"] = markers;
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}

/// <summary>A temporary biome project folder with a minimal valid floor, background and three rooms.</summary>
public sealed class TestProject : IDisposable
{
    public string Root { get; }

    public TestProject()
    {
        Root = Path.Combine(Path.GetTempPath(), "bf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        WritePng("assets/floor.png", 24, 24, (104, 108, 114, 255));
        WritePng("assets/bg.png", 64, 64, (48, 60, 72, 255));
        WriteText("rooms/a.json", Fixtures.RoomJson());
        WriteText("rooms/b.json", Fixtures.RoomJson());
        WriteText("rooms/c.json", Fixtures.RoomJson());
        WriteText("data/enemies.json", EnemyCatalogJson);
    }

    public const string EnemyCatalogJson = """
{
  "schema": "bf-enemy-catalog/1",
  "enemies": {
    "Zombie": { "active": true, "dlc": false, "genTags": 0, "minPfSize": 8, "pfCost": 0.5, "maxPerRoom": 0, "maxPerPlatform": 3 },
    "Archer": { "active": true, "dlc": false, "genTags": 0, "minPfSize": 6, "pfCost": 1.0, "maxPerRoom": 0, "maxPerPlatform": 0 },
    "Shield": { "active": true, "dlc": false, "genTags": 0, "minPfSize": 8, "pfCost": 1.2, "maxPerRoom": 0, "maxPerPlatform": 0 },
    "InactiveMob": { "active": false, "dlc": false, "genTags": 0, "minPfSize": 8, "pfCost": 1.0, "maxPerRoom": 0, "maxPerPlatform": 0 },
    "DlcMob": { "active": true, "dlc": true, "genTags": 0, "minPfSize": 8, "pfCost": 1.0, "maxPerRoom": 0, "maxPerPlatform": 0 },
    "GiantMob": { "active": true, "dlc": false, "genTags": 0, "minPfSize": 400, "pfCost": 1.0, "maxPerRoom": 0, "maxPerPlatform": 0 }
  }
}
""";

    public void WriteText(string relative, string text)
    {
        string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
    }

    public void WriteBytes(string relative, byte[] bytes)
    {
        string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    public void WritePng(string relative, int width, int height, (byte R, byte G, byte B, byte A) colour)
    {
        var image = new PngImage(width, height);
        image.Fill(colour.R, colour.G, colour.B, colour.A);
        WriteBytes(relative, image.Encode());
    }

    public Biome BaseBiome() => new("TestBiome")
    {
        DisplayName = "Test Biome",
        FloorPattern = "assets/floor.png",
        Background = "assets/bg.png",
        EnemyCatalog = "data/enemies.json",
    };

    public Biome MinimalBiome()
    {
        var biome = BaseBiome();
        biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddRoom("C", "rooms/c.json");
        biome.AddPool("p", "A", "B", "C");
        biome.AddWay("p", "p");
        biome.ConnectFrom("PrisonStart");
        biome.ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie");
        return biome;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { }
    }
}
