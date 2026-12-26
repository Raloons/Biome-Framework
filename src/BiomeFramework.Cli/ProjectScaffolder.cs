using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using BiomeFramework.Imaging;

namespace BiomeFramework.Cli;

public sealed record ScaffoldResult(string Name, string BiomeId, string DisplayName, string Destination, string ProjectPath);

public static class ProjectScaffolder
{
    public const string FrameworkVersion = "0.1.0";
    public const string StatusBanner = "RELEASE CANDIDATE — OFFLINE VERIFIED; NATIVE ACCEPTANCE PENDING";

    private static readonly Lazy<string> EmbeddedLicense = new(LoadLicense);

    private static string LicenseText => EmbeddedLicense.Value;

    private static string LoadLicense()
    {
        using var stream = typeof(ProjectScaffolder).Assembly.GetManifestResourceStream("LICENSE.txt")
            ?? throw new InvalidOperationException("Embedded LICENSE.txt resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    private static readonly JsonSerializerOptions RoomJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static bool IsValidProjectName(string? name, out string error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Project name is required (for example MyFirstBiome).";
            return false;
        }
        if (!PathRules.IsIdentifier(name, 3, 40))
        {
            error = $"Invalid project name '{name}'. Use 3-40 letters, digits or '_', starting with a letter (for example MyFirstBiome).";
            return false;
        }
        if (name.StartsWith("BF_", StringComparison.Ordinal) && name.Length <= 3)
        {
            error = $"Invalid project name '{name}'. Add a name after 'BF_' (for example BF_MyBiome) or omit the prefix.";
            return false;
        }
        error = "";
        return true;
    }

    public static string BiomeIdFor(string name)
    {
        if (!IsValidProjectName(name, out string error)) throw new ArgumentException(error, nameof(name));
        return name.StartsWith("BF_", StringComparison.Ordinal) ? name : "BF_" + name;
    }

    public static string DisplayNameFor(string name)
    {
        string stem = name.StartsWith("BF_", StringComparison.Ordinal) ? name[3..] : name;
        string spaced = Regex.Replace(stem, "([a-z0-9])([A-Z])", "$1 $2", RegexOptions.CultureInvariant);
        spaced = Regex.Replace(spaced, "([A-Z]+)([A-Z][a-z])", "$1 $2", RegexOptions.CultureInvariant);
        string words = string.Join(' ', spaced.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return words.Length == 0 ? stem : words;
    }

    public static ScaffoldResult Create(string destination, string name, string frameworkRoot)
    {
        if (!IsValidProjectName(name, out string error)) throw new CliException(error, 2);
        string fullDest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(frameworkRoot));
        if (!File.Exists(Path.Combine(fullRoot, "src", "BiomeFramework.Core", "BiomeFramework.Core.csproj")))
            throw new CliException($"Biome Framework source was not found at '{fullRoot}'.", 1);
        if (Directory.Exists(fullDest) || File.Exists(fullDest))
            throw new CliException($"Destination '{fullDest}' already exists. Choose another project name or move the existing folder first.", 1);

        string parent = Path.GetDirectoryName(fullDest) ?? throw new CliException($"Destination '{fullDest}' has no parent folder.", 1);
        string biomeId = BiomeIdFor(name);
        string displayName = DisplayNameFor(name);
        string temp = Path.Combine(parent, "." + Path.GetFileName(fullDest) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(parent);
            Directory.CreateDirectory(temp);
            string frameworkPath = Path.GetRelativePath(fullDest, fullRoot).Replace('\\', '/');
            if (string.IsNullOrEmpty(frameworkPath)) frameworkPath = ".";
            WriteText(temp, $"{name}.csproj", ProjectFile(name, frameworkPath));
            WriteText(temp, "Program.cs", ProgramFile());
            WriteText(temp, "BiomeDefinition.cs", DefinitionFile(biomeId, displayName));
            WriteText(temp, "biome.project.json", ProjectConfigJson(name, biomeId, displayName, name + ".csproj"));
            WriteText(temp, "README.md", ProjectReadme(name, biomeId, displayName));
            WriteText(temp, "LICENSE", LicenseText);
            WriteText(temp, "build.ps1", BuildScript());
            WriteText(temp, "biome.ps1", CommandScript());
            WriteText(temp, "biome.cmd", CommandCmd());
            WriteText(temp, ".gitignore", "bin/\nobj/\nbuild/\ndist/\n");
            WriteText(temp, "rooms/entrance.json", EntranceRoomJson());
            WriteText(temp, "rooms/courtyard.json", CourtyardRoomJson());
            WriteText(temp, "rooms/hall.json", HallRoomJson());
            WriteText(temp, "rooms/exit.json", ExitRoomJson());
            WriteText(temp, "data/enemy-catalog.json", EnemyCatalogJson());
            WriteBytes(temp, "assets/floor.png", MakeFloorPattern().Encode());
            WriteBytes(temp, "assets/background.png", MakeBackground().Encode());
            WriteBytes(temp, "assets/beacon.png", MakeBeacon().Encode());
            Directory.Move(temp, fullDest);
            string projectPath = Path.Combine(fullDest, name + ".csproj");
            return new ScaffoldResult(name, biomeId, displayName, fullDest, projectPath);
        }
        catch (CliException)
        {
            TryDelete(temp);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            TryDelete(temp);
            throw new CliException($"Could not create project '{fullDest}': {ex.Message}", 1);
        }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }

    private static void WriteText(string root, string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
    }

    private static void WriteBytes(string root, string relative, byte[] bytes)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static string ProjectFile(string name, string frameworkPath)
    {
        string escaped = SecurityElement.Escape(frameworkPath) ?? frameworkPath;
        return $"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>{name}</AssemblyName>
    <RootNamespace>{name}</RootNamespace>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>latest</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <DefaultItemExcludes>$(DefaultItemExcludes);build/**;dist/**</DefaultItemExcludes>
    <BiomeFrameworkRoot Condition="'$(BiomeFrameworkRoot)' == ''">$(BIOME_FRAMEWORK_ROOT)</BiomeFrameworkRoot>
    <BiomeFrameworkRoot Condition="'$(BiomeFrameworkRoot)' == ''">{escaped}</BiomeFrameworkRoot>
  </PropertyGroup>
  <ItemGroup Condition="Exists('$(BiomeFrameworkRoot)/src/BiomeFramework.Core/BiomeFramework.Core.csproj')">
    <ProjectReference Include="$(BiomeFrameworkRoot)/src/BiomeFramework.Core/BiomeFramework.Core.csproj" />
  </ItemGroup>
  <Target Name="CheckBiomeFrameworkRoot" BeforeTargets="PrepareForBuild">
    <Error Condition="!Exists('$(BiomeFrameworkRoot)/src/BiomeFramework.Core/BiomeFramework.Core.csproj')" Text="Biome Framework source was not found at '$(BiomeFrameworkRoot)'. Set BIOME_FRAMEWORK_ROOT (or pass -p:BiomeFrameworkRoot=...) to the framework source root, or run from the framework repository." />
  </Target>
</Project>
""";
    }

    private static string ProgramFile() => """
using System.Runtime.CompilerServices;
using BiomeFramework;

var biome = BiomeDefinition.Create();
try
{
    BiomeRegistry.Register(biome);
}
catch (BiomeValidationException ex)
{
    Console.WriteLine(ex.Report.Format());
    return 1;
}
return BiomeCommandLine.Run(biome, args, FindProjectRoot());

static string FindProjectRoot([CallerFilePath] string sourceFile = "")
{
    foreach (string start in new[] { Directory.GetCurrentDirectory(), Path.GetDirectoryName(sourceFile) ?? "", AppContext.BaseDirectory })
    {
        if (string.IsNullOrWhiteSpace(start)) continue;
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "biome.project.json"))) return dir.FullName;
            dir = dir.Parent;
        }
    }
    return Directory.GetCurrentDirectory();
}
""";

    private static string DefinitionFile(string biomeId, string displayName) => $$"""
using BiomeFramework;

/// <summary>
/// Your biome. Edit names, rooms, pools/ways, enemies, text and decorations here, then run:
///   dotnet run -- validate
///   dotnet run -- build --no-tools
/// </summary>
public static class BiomeDefinition
{
    public static Biome Create()
    {
        var biome = new Biome("{{biomeId}}")
        {
            DisplayName = "{{displayName}}",
            PassageName = "Passage to the {{displayName}}",
            FloorPattern = "assets/floor.png",
            Background = "assets/background.png",
            SkyTop = "#20364a",
            SkyBottom = "#c79b73",
            ModVersion = "0.1.0",
            EnemyCatalog = "data/enemy-catalog.json",
        };

        // Physical entrance: shared late-route adapter (default source PrisonStart).
        // ConnectTo sets the level reached after the run.
        biome.UsePhysicalEntrance();
        biome.ConnectTo("T_Courtyard");

        // Rooms are C# names mapped to relative JSON template paths.
        biome.AddRoom("Entrance", "rooms/entrance.json");
        biome.AddRoom("Courtyard", "rooms/courtyard.json");
        biome.AddRoom("Hall", "rooms/hall.json");
        biome.AddRoom("Exit", "rooms/exit.json");

        // Every room belongs to exactly one pool; a way lists the pools visited in order.
        biome.AddPool("start", "Entrance");
        biome.AddPool("combat", "Courtyard", "Hall");
        biome.AddPool("end", "Exit");
        biome.AddWay("start", "combat", "end");

        // Enemy spawn rules are biome-level (not per-room markers).
        biome.AddEnemy("Zombie", quantityFactor: 1, minCombatRoomsBefore: 1);

        // Text for the Examinable marker in rooms/entrance.json.
        biome.AddText("starter.notice", "A Quiet Beginning",
            "The stone underfoot is old, but the path ahead is yours to shape.");

        // Original placeholder decoration declared in assets/ and stood on a stone floor cell.
        biome.AddPicture("beacon", "assets/beacon.png");
        biome.PlacePictureOnFloor("Entrance", "beacon", column: 8, floorRow: 18);

        return biome;
    }
}
""";

    private static string ProjectConfigJson(string name, string biomeId, string displayName, string project)
    {
        var doc = new Dictionary<string, object?>
        {
            ["schema"] = BiomeProjectConfig.SchemaName,
            ["frameworkVersion"] = FrameworkVersion,
            ["name"] = name,
            ["biomeId"] = biomeId,
            ["displayName"] = displayName,
            ["project"] = project,
            ["entryPoint"] = "Program.cs",
            ["definition"] = "BiomeDefinition.cs",
            ["rooms"] = "rooms/",
            ["assets"] = "assets/",
            ["enemyCatalog"] = "data/enemy-catalog.json",
            ["previewStatus"] = StatusBanner,
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n";
    }

    private static string ProjectReadme(string name, string biomeId, string displayName) => $"""
# {name} — {displayName}

A starter biome project created with the **Dead Cells Biome Framework** (`{biomeId}`).

> **Status: {StatusBanner}**
> The generated starter is verified offline (validation, build and packaging). Native acceptance inside Dead Cells has not been performed yet.

## What is here

| Path | Purpose |
|---|---|
| `BiomeDefinition.cs` | Biome identity, rooms, pools/ways, enemy rules, text and decorations |
| `Program.cs` | Registers the biome and forwards commands to `BiomeCommandLine` |
| `biome.project.json` | Project metadata read by the `biome` CLI (name, biome id, project file) |
| `LICENSE` | MIT License and copyright notice for this generated starter project |
| `rooms/entrance.json` | Flat entrance room with an Examinable notice marker |
| `rooms/courtyard.json` | Combat room with two thin jump-through platforms |
| `rooms/hall.json` | Indoor combat hall with a generated back wall and mass columns |
| `rooms/exit.json` | Flat exit room |
| `assets/floor.png` | Original 48 x 48 opaque floor pattern (multiples of 24 px) |
| `assets/background.png` | Original parallax background layer |
| `assets/beacon.png` | Original floor-anchored decoration |
| `data/enemy-catalog.json` | Planning-only Zombie catalog entry (not a game database) |
| `biome.ps1` / `biome.cmd` | Project-local command wrappers (`.\biome.ps1 validate`, `.\biome.ps1 build`) |
| `build.ps1` | Convenience wrapper for `dotnet run -- build` |

## Commands

Run these in this folder:

```powershell
.\biome.ps1 validate
.\biome.ps1 build --no-tools
.\biome.ps1 package --no-tools
```

`dotnet run -- validate` and `dotnet run -- build --no-tools` are equivalent if you prefer the
plain .NET CLI. `biome.ps1` runs the project in PowerShell; `biome.cmd` does the same in
`cmd.exe`.
`build` validates, generates `build/` and writes `dist/{biomeId}-0.1.0.zip`.
With the local Dead Cells Core Modding MDK configured (`DCCM_MDK_ROOT`), build the `.pak`
files and compiled game modules too:

```powershell
.\biome.ps1 build --require-tools
.\biome.ps1 package --compile --require-tools
```

If the project is moved away from the framework source folder, set `BIOME_FRAMEWORK_ROOT`
to the folder containing `src/BiomeFramework.Core` before running `dotnet` or the wrappers.

Read `QUICKSTART.md`, `BUILD_AND_TEST.md`, `ROOM_AUTHORING.md`, `ASSET_GUIDE.md` and
`TROUBLESHOOTING.md` in the framework documentation for the full workflow. All paths in this
project are relative to the project folder; no game or research-project assets are included.

## License

The generated starter project templates are provided under the MIT License; see `LICENSE`.
This covers original project material only. Dead Cells, DCCM, `DeadCellsCoreModding.MDK` and
third-party content/tools remain under their own terms and are not included or relicensed here.
The framework bundles the standard stock identifier catalog; this generated project does not need
to copy it. A project can still set `BIOME_FRAMEWORK_STOCK_LEVELS` to override the catalog.
""";

    private static string BuildScript() => """
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$BuildArgs = @()
)
$ErrorActionPreference = 'Stop'
$project = Get-ChildItem -LiteralPath $PSScriptRoot -Filter *.csproj | Select-Object -First 1
if (-not $project) {
    Write-Error 'No .csproj file found next to build.ps1.'
    exit 1
}
& dotnet run --project $project.FullName -c Release -- build @BuildArgs
exit $LASTEXITCODE
""";

    private static string CommandScript() => """
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$CommandArgs = @()
)
$ErrorActionPreference = 'Stop'
$project = Get-ChildItem -LiteralPath $PSScriptRoot -Filter *.csproj | Select-Object -First 1
if (-not $project) {
    Write-Error 'No .csproj file found next to biome.ps1.'
    exit 1
}
& dotnet run --project $project.FullName -c Release --no-launch-profile -- @CommandArgs
exit $LASTEXITCODE
""";

    private static string CommandCmd() => """
@echo off
setlocal
set "PROJECT="
for %%F in ("%~dp0*.csproj") do if not defined PROJECT set "PROJECT=%%~fF"
if not defined PROJECT (
  echo No .csproj file found next to biome.cmd. 1>&2
  exit /b 1
)
dotnet run --project "%PROJECT%" -c Release --no-launch-profile -- %*
exit /b %ERRORLEVEL%
""";

    private static string EntranceRoomJson() =>
        RoomJson(48, 30, 18, 18, FlatRows(48, 30, 18),
            markers:
            [
                new Dictionary<string, object?>
                {
                    ["type"] = "Examinable",
                    ["x"] = 24,
                    ["y"] = 17,
                    ["properties"] = new Dictionary<string, string> { ["customId"] = "starter.notice" },
                },
            ]);

    private static string CourtyardRoomJson()
    {
        var rows = FlatRows(56, 30, 18);
        var platform = rows[14].ToCharArray();
        for (int x = 12; x <= 19; x++) platform[x] = '=';
        for (int x = 34; x <= 41; x++) platform[x] = '=';
        rows[14] = new string(platform);
        return RoomJson(56, 30, 18, 18, rows);
    }

    private static string HallRoomJson()
    {
        var rows = new string[30];
        for (int y = 0; y < rows.Length; y++) rows[y] = new string(y < 8 || y >= 18 ? '#' : '.', 48);
        return RoomJson(48, 30, 18, 18, rows, indoors: [[0, 8, 47, 17]], mass: [0, 47]);
    }

    private static string ExitRoomJson() => RoomJson(48, 30, 18, 18, FlatRows(48, 30, 18));

    private static string[] FlatRows(int width, int height, int floorRow) =>
        [.. Enumerable.Range(0, height).Select(y => new string(y < floorRow ? '.' : '#', width))];

    private static string RoomJson(int width, int height, int west, int east, string[] rows,
        object[]? markers = null, int[][]? indoors = null, int[]? mass = null)
    {
        var doc = new Dictionary<string, object?>
        {
            ["width"] = width,
            ["height"] = height,
            ["west"] = west,
            ["east"] = east,
            ["rows"] = rows,
        };
        if (markers is not null) doc["markers"] = markers;
        if (indoors is not null) doc["indoors"] = indoors;
        if (mass is not null) doc["mass"] = mass;
        return JsonSerializer.Serialize(doc, RoomJsonOptions).Replace("\r\n", "\n") + "\n";
    }

    private static string EnemyCatalogJson() => """
{
  "schema": "bf-enemy-catalog/1",
  "note": "Starter planning catalog: authored example values for the Zombie entry only. It is not an exported game database; replace or extend values from your own local game data. It drives validation and the planning estimate, not native spawning.",
  "enemies": {
    "Zombie": {
      "active": true,
      "dlc": false,
      "genTags": 0,
      "minPfSize": 8,
      "pfCost": 0.5,
      "maxPerRoom": 0,
      "maxPerPlatform": 3
    }
  }
}
""";


    private static PngImage MakeFloorPattern()
    {
        const int size = 48;
        var image = new PngImage(size, size);
        for (int y = 0; y < size; y++)
        {
            int band = y / 24;
            for (int x = 0; x < size; x++)
            {
                int bx = (x + (band == 0 ? 0 : 24)) % size;
                int by = y % 24;
                bool alternate = ((bx / 24) + band) % 2 == 0;
                (byte r, byte g, byte b) colour = alternate ? ((byte)70, (byte)104, (byte)92) : ((byte)58, (byte)88, (byte)80);
                if (by is 0 or 1 || bx is 0 or 1) colour = (42, 66, 58);
                else if (by == 2 || bx == 2) colour = (104, 136, 118);
                else if (by >= 22 || bx >= 22) colour = (46, 72, 64);
                else if ((x * 13 + y * 29) % 37 == 0) colour = (92, 126, 104);
                image.SetPixel(x, y, colour.r, colour.g, colour.b, 255);
            }
        }
        return image;
    }

    private static PngImage MakeBackground()
    {
        const int width = 480, height = 270;
        var image = new PngImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double dx = x - 118, dy = y - 86;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= 30)
                {
                    byte alpha = d <= 24 ? (byte)150 : (byte)90;
                    image.SetPixel(x, y, 255, 218, 150, alpha);
                }
            }
        }
        for (int x = 0; x < width; x++)
        {
            double angle = x / (double)width * Math.PI * 2;
            int farTop = (int)Math.Round(180 + 12 * Math.Sin(angle * 2) + 7 * Math.Cos(angle * 3 + 0.8));
            int nearTop = (int)Math.Round(218 + 10 * Math.Sin(angle * 3 + 1.7) + 5 * Math.Cos(angle * 5));
            for (int y = Math.Max(0, farTop); y < height; y++)
            {
                double t = (y - farTop) / (double)Math.Max(1, height - farTop);
                byte r = (byte)Math.Round(46 - 18 * t), g = (byte)Math.Round(78 - 24 * t), b = (byte)Math.Round(84 - 22 * t);
                image.SetPixel(x, y, r, g, b, 255);
            }
            for (int y = Math.Max(0, nearTop); y < height; y++)
            {
                double t = (y - nearTop) / (double)Math.Max(1, height - nearTop);
                byte r = (byte)Math.Round(30 - 12 * t), g = (byte)Math.Round(52 - 16 * t), b = (byte)Math.Round(60 - 16 * t);
                image.SetPixel(x, y, r, g, b, 255);
            }
        }
        foreach (int px in new[] { 70, 250, 390 })
        {
            for (int y = 150; y < 222; y++)
                for (int x = px; x < px + 6; x++)
                    if (y < 190 || (Math.Abs(x - px - 2) <= 2))
                        image.SetPixel(x, y, 42, 68, 72, 255);
            for (int x = px - 3; x < px + 9; x++)
            {
                image.SetPixel(x, 146, 52, 80, 82, 255);
                image.SetPixel(x, 147, 52, 80, 82, 255);
            }
        }
        return image;
    }

    private static PngImage MakeBeacon()
    {
        const int width = 24, height = 48;
        var image = new PngImage(width, height);
        for (int y = 42; y <= 46; y++)
            for (int x = 6; x <= 17; x++)
                image.SetPixel(x, y, 66, 80, 84, 255);
        for (int y = 26; y <= 42; y++)
        {
            image.SetPixel(10, y, 84, 100, 102, 255);
            image.SetPixel(11, y, 104, 122, 122, 255);
            image.SetPixel(12, y, 84, 100, 102, 255);
            image.SetPixel(13, y, 62, 78, 80, 255);
        }
        double cx = 11.5, cy = 17.0;
        for (int y = 4; y < 34; y++)
        {
            for (int x = 2; x < 22; x++)
            {
                double dx = Math.Abs(x - cx) / 9.0, dy = Math.Abs(y - cy) / 13.0;
                double shape = dx + dy;
                if (shape > 1.0) continue;
                (byte r, byte g, byte b) colour = shape > 0.88 ? ((byte)116, (byte)86, (byte)54)
                    : dx + dy * 0.5 < 0.34 ? ((byte)255, (byte)242, (byte)190)
                    : dx + dy * 0.5 < 0.62 ? ((byte)248, (byte)196, (byte)104)
                    : ((byte)214, (byte)146, (byte)72);
                image.SetPixel(x, y, colour.r, colour.g, colour.b, 255);
            }
        }
        for (int x = 7; x <= 16; x++)
        {
            image.SetPixel(x, 3, 60, 76, 80, 255);
            image.SetPixel(x, 31, 60, 76, 80, 255);
            image.SetPixel(x, 32, 74, 90, 94, 255);
        }
        return image;
    }
}
