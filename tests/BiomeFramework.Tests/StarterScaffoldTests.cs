using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BiomeFramework.Rooms;

namespace BiomeFramework.Tests;

/// <summary>
/// Scaffold-focused tests for <c>biome new</c>: the generated starter must stay minimal,
/// self-contained and independent of the repository example project, and must validate, build
/// and package from an arbitrary temp folder outside the framework repository.
/// </summary>
public static class StarterScaffoldTests
{
    private const string StarterStatus = "RELEASE CANDIDATE — OFFLINE VERIFIED; NATIVE ACCEPTANCE PENDING";
    private const string OldStatusFragment = "SOURCE PREVIEW";

    private sealed record RunResult(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + "\n" + StdErr;
    }

    private static string CliDll()
    {
        string tfmDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string configuration = Path.GetFileName(Path.GetDirectoryName(tfmDir)!);
        string path = Path.Combine(Fixtures.RepoRoot(), "src", "BiomeFramework.Cli", "bin", configuration, "net10.0", "biome.dll");
        Check.True(File.Exists(path), $"CLI assembly not built: {path}");
        return path;
    }

    private static RunResult RunCli(string workingDirectory, params string[] args) => RunCli(workingDirectory, null, args);

    private static RunResult RunCli(string workingDirectory, IDictionary<string, string?>? environment, params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(CliDll());
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        if (environment is not null)
            foreach (var (key, value) in environment)
            {
                if (value is null) info.Environment.Remove(key);
                else info.Environment[key] = value;
            }
        using var process = Process.Start(info) ?? throw new AssertionException("could not start CLI process");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(240_000))
        {
            try { process.Kill(true); } catch { }
            throw new AssertionException("CLI process timed out: " + string.Join(' ', args));
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static void CopySourceTree(string source, string destination)
    {
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(segment => segment is "bin" or "obj" or "build" or "dist")) continue;
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static int Occurrences(string text, string needle)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public static void Register(TestRunner runner)
    {
        runner.Case("starter: biome new writes a minimal release-candidate project with no example references", () =>
        {
            using var temp = new TempDir();
            var result = RunCli(temp.Path, "new", "StarterDemo", "--output", temp.Path, "--framework-root", Fixtures.RepoRoot());
            Check.Equal(0, result.ExitCode, result.All);
            Check.Contains(result.StdOut, "Created StarterDemo");
            Check.Contains(result.StdOut, "BF_StarterDemo");
            Check.Contains(result.StdOut, "status:");
            Check.Contains(result.StdOut, "status:   " + StarterStatus, "new prints the current starter status banner");
            foreach (string stale in new[] { OldStatusFragment, "MERCHANT CLEANUP", "NATIVE PLAYABILITY VERIFIED", "RETEST PENDING" })
                Check.NotContains(result.StdOut, stale, "new output must not repeat the stale status: " + stale);
            string root = Path.Combine(temp.Path, "StarterDemo");
            Check.True(Directory.Exists(root), "starter folder exists");
            Check.False(Directory.Exists(Path.Combine(temp.Path, "examples")), "arbitrary temp parent has no examples directory");

            string[] expectedFiles =
            [
                ".gitignore",
                "BiomeDefinition.cs",
                "LICENSE",
                "Program.cs",
                "README.md",
                "StarterDemo.csproj",
                "assets/background.png",
                "assets/beacon.png",
                "assets/floor.png",
                "biome.cmd",
                "biome.project.json",
                "biome.ps1",
                "build.ps1",
                "data/enemy-catalog.json",
                "rooms/courtyard.json",
                "rooms/entrance.json",
                "rooms/exit.json",
                "rooms/hall.json",
            ];
            string[] actualFiles = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToArray();
            Check.SequenceEqual(expectedFiles, actualFiles, "starter contains only the minimal files");
            string[] actualDirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                .Select(dir => Path.GetRelativePath(root, dir).Replace('\\', '/'))
                .OrderBy(dir => dir, StringComparer.Ordinal)
                .ToArray();
            Check.SequenceEqual(new[] { "assets", "data", "rooms" }, actualDirs, "starter directories");

            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                string text = File.ReadAllText(file);
                foreach (string forbidden in new[]
                         {
                             "ExampleBiome", "Example Boss Arena", "examples/", "examples\\",
                             OldStatusFragment, "MERCHANT CLEANUP", "NATIVE PLAYABILITY VERIFIED", "RETEST PENDING",
                         })
                    Check.False(text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"{relative} must not reference '{forbidden}'");
            }

            using (var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "biome.project.json"))))
            {
                var c = config.RootElement;
                string[] expectedFields =
                [
                    "schema", "frameworkVersion", "name", "biomeId", "displayName", "project",
                    "entryPoint", "definition", "rooms", "assets", "enemyCatalog", "previewStatus",
                ];
                Check.SequenceEqual(expectedFields.OrderBy(field => field, StringComparer.Ordinal),
                    c.EnumerateObject().Select(property => property.Name).OrderBy(field => field, StringComparer.Ordinal),
                    "starter metadata fields are minimal");
                Check.Equal("bf-biome-project/1", c.GetProperty("schema").GetString());
                Check.Equal("0.1.0", c.GetProperty("frameworkVersion").GetString());
                Check.Equal("StarterDemo", c.GetProperty("name").GetString());
                Check.Equal("BF_StarterDemo", c.GetProperty("biomeId").GetString());
                Check.Equal("Starter Demo", c.GetProperty("displayName").GetString());
                Check.Equal("StarterDemo.csproj", c.GetProperty("project").GetString());
                Check.Equal("Program.cs", c.GetProperty("entryPoint").GetString());
                Check.Equal("BiomeDefinition.cs", c.GetProperty("definition").GetString());
                Check.Equal("rooms/", c.GetProperty("rooms").GetString());
                Check.Equal("assets/", c.GetProperty("assets").GetString());
                Check.Equal("data/enemy-catalog.json", c.GetProperty("enemyCatalog").GetString());
                Check.Equal(StarterStatus, c.GetProperty("previewStatus").GetString());
            }

            string readme = File.ReadAllText(Path.Combine(root, "README.md"));
            Check.Contains(readme, StarterStatus);
            Check.NotContains(readme, OldStatusFragment);
            Check.Contains(readme, "under the MIT License");
            Check.Contains(readme, "BIOME_FRAMEWORK_ROOT");

            string definition = File.ReadAllText(Path.Combine(root, "BiomeDefinition.cs"));
            Check.Contains(definition, "new Biome(\"BF_StarterDemo\")");
            Check.Contains(definition, "biome.UsePhysicalEntrance();");
            Check.Contains(definition, "biome.ConnectTo(\"T_Courtyard\");");
            Check.Equal(4, Occurrences(definition, "biome.AddRoom("), "four starter rooms");
            Check.Equal(3, Occurrences(definition, "biome.AddPool("), "three starter pools");
            Check.Equal(1, Occurrences(definition, "biome.AddWay("), "one starter way");
            Check.Equal(1, Occurrences(definition, "biome.AddEnemy("), "one starter enemy rule");
            Check.Equal(1, Occurrences(definition, "biome.AddText("), "one starter notice");
            Check.Equal(1, Occurrences(definition, "biome.AddPicture("), "one starter decoration");
            Check.Equal(1, Occurrences(definition, "biome.PlacePictureOnFloor("), "one starter decoration placement");
            Check.Contains(definition, "\"starter.notice\"");
            Check.Contains(definition, "\"Zombie\"");
            Check.Contains(definition, "\"assets/floor.png\"");
            Check.Contains(definition, "\"assets/background.png\"");
            Check.Contains(definition, "\"assets/beacon.png\"");
            foreach (string forbidden in new[]
                     {
                         "AddProceduralRoom", "AddHybridRoom", "AddRoute", "AddHazard", "AddHazardRule",
                         "AddDecoration", "AddDecorationRule", "AddAtmosphere", "ConfigureRewards", "AddReward",
                         "AddTile", "AddMaterial", "AddEncounter", "AddGameplay", "AddBackgroundLayer",
                         "AddMoving", "AddDrop", "AddRoomEnemyPool", "AddEnemyPool", "AddWarp", "AddRegion",
                         "PlaceDrop", "PlaceMoving", "PlacePicture(",
                     })
                Check.NotContains(definition, forbidden, "starter must not include example subsystems");

            string program = File.ReadAllText(Path.Combine(root, "Program.cs"));
            Check.Contains(program, "BiomeCommandLine.Run(biome, args, FindProjectRoot())");
            Check.NotContains(program, "Example");
            string csproj = File.ReadAllText(Path.Combine(root, "StarterDemo.csproj"));
            Check.Contains(csproj, "BiomeFramework.Core.csproj");
            Check.Contains(csproj, "BIOME_FRAMEWORK_ROOT");

            Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(root, "rooms", "entrance.json")), out var entrance, out string entranceError), entranceError);
            Check.Equal(1, entrance!.Markers.Length, "one entrance notice marker");
            Check.Equal("starter.notice", entrance.Markers[0].Properties!["customId"]);
            foreach (string room in new[] { "courtyard", "hall", "exit" })
            {
                Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(root, "rooms", room + ".json")), out var template, out string roomError), roomError);
                Check.Equal(0, template!.Markers.Length, room + " has no extra markers");
            }

            using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "data", "enemy-catalog.json")));
            Check.Equal("bf-enemy-catalog/1", catalog.RootElement.GetProperty("schema").GetString());
            Check.SequenceEqual(new[] { "Zombie" },
                catalog.RootElement.GetProperty("enemies").EnumerateObject().Select(entry => entry.Name),
                "one planning enemy entry");
        });

        runner.Case("starter: relative framework root and BIOME_FRAMEWORK_ROOT build, validate and package from arbitrary temp folders", () =>
        {
            using var temp = new TempDir();
            string relativeRoot = Path.GetRelativePath(temp.Path, Fixtures.RepoRoot());
            Check.False(Path.IsPathRooted(relativeRoot), "framework root is passed as a relative path");

            var created = RunCli(temp.Path, new Dictionary<string, string?> { ["BIOME_FRAMEWORK_ROOT"] = null },
                "new", "ArbitraryDemo", "--output", temp.Path, "--framework-root", relativeRoot);
            Check.Equal(0, created.ExitCode, created.All);
            string root = Path.Combine(temp.Path, "ArbitraryDemo");
            Check.True(Directory.Exists(root), "project created outside the repository");
            Check.False(Directory.Exists(Path.Combine(temp.Path, "examples")), "temp parent has no examples directory");
            string generatedProject = File.ReadAllText(Path.Combine(root, "ArbitraryDemo.csproj"));
            Check.Contains(generatedProject, relativeRoot.Replace('\\', '/'), "csproj records the relative framework source root fallback");

            // First run uses the embedded relative framework path (no environment override).
            var validate = RunCli(root, new Dictionary<string, string?> { ["BIOME_FRAMEWORK_ROOT"] = null }, "validate");
            Check.Equal(0, validate.ExitCode, validate.All);
            Check.Contains(validate.StdOut, "No issues.");
            Check.Contains(validate.StdOut, "BF_ArbitraryDemo is valid: 4 room(s), 1 way(s), 2 run(s).");

            // Relocate the project source tree. Its embedded relative framework path is now stale,
            // so only BIOME_FRAMEWORK_ROOT can resolve the framework source from the new folder.
            using var relocatedParent = new TempDir();
            string relocated = Path.Combine(relocatedParent.Path, "RelocatedDemo");
            CopySourceTree(root, relocated);
            Check.False(Directory.Exists(Path.Combine(relocatedParent.Path, "examples")), "relocated parent has no examples directory");
            var environment = new Dictionary<string, string?> { ["BIOME_FRAMEWORK_ROOT"] = Fixtures.RepoRoot() };

            var build = RunCli(relocated, environment, "build", "--no-tools");
            Check.Equal(0, build.ExitCode, build.All);
            Check.Contains(build.StdOut, "Built BF_ArbitraryDemo into");
            Check.Contains(build.StdOut, "paks: not built");
            foreach (string relative in new[]
                     {
                         "manifest.json", "plan/biome-plan.json", "game/biome.json",
                         "mods/playable/BF_ArbitraryDemoPlayable.csproj", "mods/environment/BF_ArbitraryDemoEnv.csproj",
                     })
                Check.True(File.Exists(Path.Combine(relocated, "build", relative.Replace('/', Path.DirectorySeparatorChar))), "starter build output " + relative);

            using (var plan = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(relocated, "build", "plan", "biome-plan.json"))))
            {
                Check.Equal(4, plan.RootElement.GetProperty("rooms").EnumerateObject().Count(), "starter plan has four rooms");
                Check.SequenceEqual(
                    new[] { "BF_ArbitraryDemo_Courtyard", "BF_ArbitraryDemo_Entrance", "BF_ArbitraryDemo_Exit", "BF_ArbitraryDemo_Hall" },
                    plan.RootElement.GetProperty("rooms").EnumerateObject().Select(room => room.Name).OrderBy(name => name, StringComparer.Ordinal),
                    "starter plan contains only the four starter rooms");
            }

            string zip = Path.Combine(relocated, "dist", "BF_ArbitraryDemo-0.1.0.zip");
            Check.True(File.Exists(zip), "starter build produced package zip");
            string zipHash = Sha256(zip);

            var package = RunCli(relocated, environment, "package", "--no-tools");
            Check.Equal(0, package.ExitCode, package.All);
            Check.Contains(package.StdOut, "reproducible second build: yes");
            Check.Contains(package.StdOut, "sha256:");
            Check.Equal(zipHash, Sha256(zip), "package command reproduced the same starter zip");
        });
    }
}
