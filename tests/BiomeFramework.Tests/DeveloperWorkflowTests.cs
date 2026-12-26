using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Imaging;
using BiomeFramework.Rooms;

namespace BiomeFramework.Tests;

/// <summary>
/// End-to-end developer workflow tests. They spawn the actual built CLI against fresh temporary
/// project folders and exercise project creation, validation, compilation, packaging and failures.
/// </summary>
public static class DeveloperWorkflowTests
{
    private const string StarterStatus = "RELEASE CANDIDATE — OFFLINE VERIFIED; NATIVE ACCEPTANCE PENDING";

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

    private static RunResult RunDotnet(string workingDirectory, IDictionary<string, string?>? environment, int timeoutMs, params string[] args)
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
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        if (environment is not null)
            foreach (var (key, value) in environment)
            {
                if (value is null) info.Environment.Remove(key);
                else info.Environment[key] = value;
            }
        using var process = Process.Start(info) ?? throw new AssertionException("could not start dotnet process");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(true); } catch { }
            throw new AssertionException("dotnet process timed out: " + string.Join(' ', args));
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static RunResult RunPowerShell(string workingDirectory, string scriptPath, params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-ExecutionPolicy");
        info.ArgumentList.Add("Bypass");
        info.ArgumentList.Add("-File");
        info.ArgumentList.Add(scriptPath);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(info) ?? throw new AssertionException("could not start powershell process");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(240_000))
        {
            try { process.Kill(true); } catch { }
            throw new AssertionException("powershell script timed out: " + scriptPath);
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string CreateProject(TempDir temp, string name)
    {
        var result = RunCli(temp.Path, "new", name, "--output", temp.Path, "--framework-root", Fixtures.RepoRoot());
        Check.Equal(0, result.ExitCode, "biome new failed: " + result.All);
        string root = Path.Combine(temp.Path, name);
        Check.True(Directory.Exists(root), "created project folder");
        return root;
    }

    private static string Sha256File(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
    }

    private static void CopyTree(string source, string destination)
    {
        if (File.Exists(source))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, true);
            return;
        }
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(segment => segment is "bin" or "obj" or "build" or "dist")) continue;
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static void ExpectError(RunResult result, string code, params string[] snippets)
    {
        Check.True(result.ExitCode != 0, $"expected failure for {code}, exit was 0:\n{result.All}");
        Check.Contains(result.All, code, "diagnostic code");
        foreach (string snippet in snippets) Check.Contains(result.All, snippet, code + " context");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("api: simplified entrance helper and sensible BF_ defaults", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.UsePhysicalEntrance();
            Check.True(biome.Entrance is not null, "entrance set");
            Check.Equal("PrisonStart", biome.Entrance!.SourceLevel);
            Check.Equal(biome.PassageId, biome.Entrance.Destination);
            Check.Equal(biome.EntranceUid, biome.EntranceUid);
            Fixtures.Clean(biome.Validate(p.Root));

            var prefixed = new Biome("BF_DemoBiome");
            Check.Equal("BF_DemoBiome_", prefixed.RoomPrefix, "BF_ prefix is not doubled");
            Check.Equal("biomes/demobiome/", prefixed.PicturesFolder, "pictures folder strips BF_");
            var plain = new Biome("DemoBiome");
            Check.Equal("BF_DemoBiome_", plain.RoomPrefix, "plain id gets BF_ room prefix");
            Check.Equal("biomes/demobiome/", plain.PicturesFolder, "plain id pictures folder");

            var supported = p.MinimalBiome();
            supported.ConnectFrom("PrisonCourtyard");
            supported.UsePhysicalEntrance("PrisonCourtyard");
            Fixtures.Clean(supported.Validate(p.Root));

            var unsupported = p.MinimalBiome();
            unsupported.UsePhysicalEntrance("ClockTower");
            Fixtures.HasError(unsupported.Validate(p.Root), ValidationCodes.EntranceSourceUnsupported, "ClockTower map builder");

            var logicalSpecial = p.MinimalBiome();
            logicalSpecial.ConnectFrom("ClockTower");
            Fixtures.Clean(logicalSpecial.Validate(p.Root));
        });

        runner.Case("workflow: cli new validates names and scaffolds a complete buildable starter", () =>
        {
            using var temp = new TempDir();
            var noName = RunCli(temp.Path, "new");
            Check.Equal(2, noName.ExitCode, "missing name");
            Check.Contains(noName.All, "Project name is required");

            foreach (string bad in new[] { "ab", "bad name", "1Bad", "BF_", "a-very-long-project-name-that-exceeds-forty-characters" })
            {
                var invalid = RunCli(temp.Path, "new", bad, "--output", temp.Path);
                Check.Equal(2, invalid.ExitCode, "invalid name " + bad);
                Check.Contains(invalid.All, "Invalid project name");
            }
            var unknown = RunCli(temp.Path, "new", "DemoBiome", "--bogus");
            Check.Equal(2, unknown.ExitCode, "unknown option");
            Check.Contains(unknown.All, "Unknown option '--bogus'");
            var missingParent = RunCli(temp.Path, "new", "DemoBiome", "--output", Path.Combine(temp.Path, "does-not-exist"));
            Check.Equal(1, missingParent.ExitCode, "missing output parent");
            Check.Contains(missingParent.All, "does not exist");
            var badRoot = RunCli(temp.Path, "new", "DemoBiome", "--output", temp.Path, "--framework-root", Path.Combine(temp.Path, "missing"));
            Check.Equal(1, badRoot.ExitCode, "missing framework root");
            Check.Contains(badRoot.All, "Biome Framework source was not found");

            Check.Equal("0.1.0", File.ReadAllText(Path.Combine(Fixtures.RepoRoot(), "VERSION")).Trim(), "framework VERSION matches starter version");
            using (var exampleConfig = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.ExampleRoot, "biome.project.json"))))
            {
                Check.Equal("ExampleBiome.csproj", exampleConfig.RootElement.GetProperty("project").GetString(), "ExampleBiome config resolves to its project");
                Check.Equal("Example Biome", exampleConfig.RootElement.GetProperty("displayName").GetString(), "ExampleBiome config display name");
            }
            Check.False(Directory.Exists(Path.Combine(Fixtures.RepoRoot(), "examples")), "SDK does not bundle an examples directory");
            string rootLicense = File.ReadAllText(Path.Combine(Fixtures.RepoRoot(), "LICENSE")).Replace("\r\n", "\n");
            Check.True(rootLicense.StartsWith("MIT License\n\nCopyright (c) 2026 Raloons <raloonsdev@gmail.com>\n\n", StringComparison.Ordinal), "root LICENSE is standard MIT with confirmed attribution");
            Check.Contains(rootLicense, "Permission is hereby granted, free of charge, to any person obtaining a copy");
            Check.Contains(rootLicense, "THE SOFTWARE IS PROVIDED \"AS IS\"");
            foreach (var (label, licensePath) in new[]
                     {
                         ("LICENSE", Path.Combine(Fixtures.RepoRoot(), "LICENSE")),
                         ("tests/BiomeFramework.Tests/Fixtures/ExampleBiomeFixture/LICENSE", Path.Combine(Fixtures.ExampleRoot, "LICENSE")),
                     })
                Check.Equal(rootLicense, File.ReadAllText(licensePath).Replace("\r\n", "\n"), "MIT LICENSE preserved at " + label);

            var created = RunCli(temp.Path, "new", "DemoBiome", "--output", temp.Path, "--framework-root", Fixtures.RepoRoot());
            Check.Equal(0, created.ExitCode, created.All);
            Check.Contains(created.StdOut, "Created DemoBiome");
            Check.Contains(created.StdOut, "BF_DemoBiome");
            Check.Contains(created.StdOut, "status:");
            string root = Path.Combine(temp.Path, "DemoBiome");
            Check.True(Directory.Exists(root), "project exists");

            var duplicate = RunCli(temp.Path, "new", "DemoBiome", "--output", temp.Path, "--framework-root", Fixtures.RepoRoot());
            Check.Equal(1, duplicate.ExitCode, "existing destination");
            Check.Contains(duplicate.All, "already exists");

            foreach (string relative in new[]
                     {
                         "DemoBiome.csproj", "Program.cs", "BiomeDefinition.cs", "biome.project.json", "README.md",
                         "LICENSE", "build.ps1", "biome.ps1", "biome.cmd", ".gitignore", "data/enemy-catalog.json",
                         "rooms/entrance.json", "rooms/courtyard.json", "rooms/hall.json", "rooms/exit.json",
                         "assets/floor.png", "assets/background.png", "assets/beacon.png",
                     })
                Check.True(File.Exists(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))), "missing generated " + relative);
            Check.False(File.Exists(Path.Combine(root, "data", "stock-levels.json")), "generated starter must not bundle stock-levels.json");
            Check.Equal(rootLicense, File.ReadAllText(Path.Combine(root, "LICENSE")).Replace("\r\n", "\n"), "generated starter LICENSE preserves MIT notice");
            Check.Contains(File.ReadAllText(Path.Combine(root, "README.md")), "## License");
            Check.Contains(File.ReadAllText(Path.Combine(root, "README.md")), "MIT License");

            using (var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "biome.project.json"))))
            {
                var c = config.RootElement;
                Check.Equal("bf-biome-project/1", c.GetProperty("schema").GetString());
                Check.Equal("0.1.0", c.GetProperty("frameworkVersion").GetString());
                Check.Equal("DemoBiome", c.GetProperty("name").GetString());
                Check.Equal("BF_DemoBiome", c.GetProperty("biomeId").GetString());
                Check.Equal("Demo Biome", c.GetProperty("displayName").GetString());
                Check.Equal("DemoBiome.csproj", c.GetProperty("project").GetString());
                Check.Equal(StarterStatus, c.GetProperty("previewStatus").GetString());
            }
            string projectFile = File.ReadAllText(Path.Combine(root, "DemoBiome.csproj"));
            Check.Contains(projectFile, "BiomeFramework.Core.csproj");
            Check.Contains(projectFile, "build/**;dist/**");
            Check.Contains(projectFile, "BIOME_FRAMEWORK_ROOT");
            string readme = File.ReadAllText(Path.Combine(root, "README.md"));
            Check.Contains(readme, StarterStatus);
            Check.NotContains(readme, "SOURCE PREVIEW");
            Check.NotContains(readme, "MERCHANT CLEANUP");
            Check.Contains(readme, ".\\biome.ps1 validate");
            Check.Contains(readme, "dotnet run -- validate");
            Check.Contains(readme, "under the MIT License");
            Check.Contains(readme, "bundles the standard stock identifier catalog");
            Check.Contains(readme, "BIOME_FRAMEWORK_STOCK_LEVELS");

            // The generated template must not opt ordinary projects into disposable test/isolation tooling.
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                string text = File.ReadAllText(file);
                foreach (string forbidden in new[] { "BIOME_FRAMEWORK_ISOLATE", "bf-m003-fixture", "DisposableIsolation", "Beyond the Dead", "Weeping Peaks", "FalseHorizon" })
                    Check.NotContains(text, forbidden, $"ordinary starter template {Path.GetRelativePath(root, file)}");
            }

            var floor = PngImage.Decode(File.ReadAllBytes(Path.Combine(root, "assets", "floor.png")));
            Check.Equal((48, 48), (floor.Width, floor.Height), "floor pattern size");
            for (int y = 0; y < floor.Height; y++)
                for (int x = 0; x < floor.Width; x++)
                    Check.Equal((byte)255, floor.GetPixel(x, y).A, "floor opacity");
            var background = PngImage.Decode(File.ReadAllBytes(Path.Combine(root, "assets", "background.png")));
            Check.Equal((480, 270), (background.Width, background.Height), "background size");
            int bgOpaque = 0, bgClear = 0;
            for (int y = 0; y < background.Height; y++)
                for (int x = 0; x < background.Width; x++)
                    if (background.GetPixel(x, y).A == 255) bgOpaque++;
                    else if (background.GetPixel(x, y).A == 0) bgClear++;
            Check.True(bgOpaque > 1000 && bgClear > 1000, "background has transparent sky and opaque hills");
            var beacon = PngImage.Decode(File.ReadAllBytes(Path.Combine(root, "assets", "beacon.png")));
            Check.Equal((24, 48), (beacon.Width, beacon.Height), "beacon size");
            Check.True(beacon.GetPixel(0, 0).A == 0 && beacon.GetPixel(11, 17).A == 255, "beacon has transparency and opaque crystal");

            string entranceJson = File.ReadAllText(Path.Combine(root, "rooms", "entrance.json"));
            Check.True(RoomTemplateLoader.TryParse(entranceJson, out var entrance, out string entranceError), entranceError);
            Check.Equal(1, entrance!.Markers.Length, "entrance marker");
            Check.Equal("starter.notice", entrance.Markers[0].Properties!["customId"]);
            Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(root, "rooms", "courtyard.json")), out var courtyard, out string cyError), cyError);
            Check.Contains(courtyard!.Rows[14], "========", "thin platforms");
            Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(root, "rooms", "hall.json")), out var hall, out string hallError), hallError);
            Check.Equal(1, hall!.Indoors!.Length, "hall indoor box");
            Check.SequenceEqual([0, 47], hall.Mass!, "hall mass");
            Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(root, "rooms", "exit.json")), out var exit, out string exitError), exitError);
            Check.Equal((48, 30, 18, 18), (exit!.Width, exit.Height, exit.West, exit.East), "exit geometry");

            var validate = RunCli(root, "validate");
            Check.Equal(0, validate.ExitCode, validate.All);
            Check.Contains(validate.StdOut, "No issues.");
            Check.Contains(validate.StdOut, "BF_DemoBiome is valid: 4 room(s), 1 way(s), 2 run(s).");
            if (OperatingSystem.IsWindows())
            {
                var localWrapper = RunPowerShell(root, Path.Combine(root, "biome.ps1"), "validate");
                Check.Equal(0, localWrapper.ExitCode, "project-local biome.ps1: " + localWrapper.All);
                Check.Contains(localWrapper.StdOut, "BF_DemoBiome is valid: 4 room(s), 1 way(s), 2 run(s).");
            }
        });

        runner.Case("workflow: cli build writes artifacts, auto-packages deterministically and forwards inspect/test", () =>
        {
            using var temp = new TempDir();
            string root = CreateProject(temp, "BuildDemo");
            var build = RunCli(root, "build", "--no-tools");
            Check.Equal(0, build.ExitCode, build.All);
            Check.Contains(build.StdOut, "Built BF_BuildDemo into");
            Check.Contains(build.StdOut, "paks: not built");
            Check.Contains(build.StdOut, "mod DLLs: not compiled");
            Check.Contains(build.StdOut, "manifest sha256:");
            Check.Contains(build.StdOut, "Package: " + Path.Combine(root, "dist", "BF_BuildDemo-0.1.0.zip"));

            string buildDir = Path.Combine(root, "build");
            foreach (string relative in new[]
                     {
                         "manifest.json", "generation.json", "game/biome.json", "game/rooms/tmx/Common/BF_BuildDemo_Entrance.tmx",
                         "game/rooms/data.cdb_/room/BF_BuildDemo_Entrance.json", "layout/rooms.json", "layout/Entrance.txt",
                         "plan/biome-plan.json", "mods/playable/BF_BuildDemoPlayable.csproj", "mods/playable/level.json",
                         "mods/playable/way.json", "mods/playable/rooms/BF_BuildDemo_Entrance.json",
                         "mods/environment/BF_BuildDemoEnv.csproj", "mods/environment/biome-plan.json", "mods/environment/texts.json",
                     })
                Check.True(File.Exists(Path.Combine(buildDir, relative.Replace('/', Path.DirectorySeparatorChar))), "build output " + relative);
            Check.True(File.Exists(Path.Combine(buildDir, "plan", "biomes", "builddemo", "atlas.png")), "atlas emitted");
            Check.Equal(2048, PngImage.Decode(File.ReadAllBytes(Path.Combine(buildDir, "plan", "biomes", "builddemo", "atlas.png"))).Width, "atlas width");
            Check.Equal(480, PngImage.Decode(File.ReadAllBytes(Path.Combine(buildDir, "plan", "biomes", "builddemo", "sky.png"))).Width, "sky width");
            Check.True(File.Exists(Path.Combine(buildDir, "plan", "biomes", "builddemo", "wall-hall-0.png")), "indoor wall generated");

            using (var plan = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(buildDir, "plan", "biome-plan.json"))))
            {
                Check.Equal("bf-biome/1", plan.RootElement.GetProperty("schema").GetString());
                Check.Equal(4, plan.RootElement.GetProperty("rooms").EnumerateObject().Count());
                var entrance = plan.RootElement.GetProperty("rooms").GetProperty("BF_BuildDemo_Entrance");
                Check.Equal(1, entrance.GetProperty("pictures").GetArrayLength(), "beacon placed");
                Check.Equal(24, entrance.GetProperty("pictures")[0].GetProperty("width").GetInt32(), "beacon width in plan");
            }
            using (var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(buildDir, "manifest.json"))))
            {
                Check.Equal("bf-build-manifest/1", manifest.RootElement.GetProperty("schema").GetString());
                Check.Equal("BF_BuildDemo", manifest.RootElement.GetProperty("biome").GetString());
                string[] paths = manifest.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray();
                Check.SequenceEqual(paths.OrderBy(p => p, StringComparer.Ordinal), paths, "manifest sorted");
                Check.False(paths.Any(p => p.StartsWith("mods/content/", StringComparison.Ordinal)), "no fake pak without tools");
            }

            string zip = Path.Combine(root, "dist", "BF_BuildDemo-0.1.0.zip");
            Check.True(File.Exists(zip), "package zip exists");
            byte[] zipBytes = File.ReadAllBytes(zip);
            using (var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
            {
                var names = archive.Entries.Select(e => e.FullName).ToArray();
                Check.SequenceEqual(names.OrderBy(n => n, StringComparer.Ordinal), names, "zip sorted");
                Check.True(names.Contains("manifest.json") && names.Contains("plan/biomes/builddemo/atlas.png"), "zip contents");
                Check.False(names.Any(n => n.Contains("/bin/") || n.Contains("/obj/")), "zip excludes intermediates");
            }
            string manifestHash = Sha256File(Path.Combine(buildDir, "manifest.json"));
            string packageHash = DeterministicZip.Sha256(zipBytes);

            var again = RunCli(root, "build", "--no-tools");
            Check.Equal(0, again.ExitCode, again.All);
            Check.Equal(manifestHash, Sha256File(Path.Combine(buildDir, "manifest.json")), "rebuild manifest hash");
            Check.Equal(packageHash, DeterministicZip.Sha256(File.ReadAllBytes(zip)), "rebuild package hash");
            Check.Contains(again.StdOut, "sha256: " + packageHash);

            var package = RunCli(root, "package", "--no-tools");
            Check.Equal(0, package.ExitCode, package.All);
            Check.Contains(package.StdOut, "reproducible second build: yes");
            Check.Equal(packageHash, DeterministicZip.Sha256(File.ReadAllBytes(zip)), "package command zip hash");

            var viaProject = RunCli(temp.Path, "validate", "--project", root);
            Check.Equal(0, viaProject.ExitCode, viaProject.All);
            Check.Contains(viaProject.StdOut, "BF_BuildDemo is valid: 4 room(s), 1 way(s), 2 run(s).");

            var noPackage = RunCli(root, "build", "--no-tools", "--no-package");
            Check.Equal(0, noPackage.ExitCode, noPackage.All);
            Check.Contains(noPackage.StdOut, "Package: skipped (--no-package)");
            string alternateBuild = Path.Combine(temp.Path, "alternate-build");
            var alternate = RunCli(root, "build", "--no-tools", "--no-package", "--output", alternateBuild);
            Check.Equal(0, alternate.ExitCode, alternate.All);
            Check.True(File.Exists(Path.Combine(alternateBuild, "manifest.json")), "--output writes manifest to the chosen folder");
            Check.Contains(alternate.StdOut, "Built BF_BuildDemo into " + alternateBuild);

            var inspect = RunCli(root, "inspect", "--seed", "7");
            Check.Equal(0, inspect.ExitCode, inspect.All);
            Check.Contains(inspect.StdOut, "entrance mode: physical via PrisonStart adapter");
            Check.Contains(inspect.StdOut, "rooms: 4; ways: 1; variety: 2");
            Check.Contains(inspect.StdOut, "planning estimate only");
            Check.Contains(inspect.StdOut, "Zombie");
            Check.Contains(inspect.StdOut, "seed 7:");

            var selfTest = RunCli(root, "test");
            Check.Equal(0, selfTest.ExitCode, selfTest.All);
            Check.Contains(selfTest.StdOut, "All self-checks passed.");
        });

        runner.Case("workflow: clean copied example fixture builds without the research repository", () =>
        {
            using var temp = new TempDir();
            string repo = Fixtures.RepoRoot();
            foreach (string relative in new[] { "Directory.Build.props", "src/BiomeFramework.Core", "src/BiomeFramework.Game" })
                CopyTree(Path.Combine(repo, relative.Replace('/', Path.DirectorySeparatorChar)), Path.Combine(temp.Path, relative.Replace('/', Path.DirectorySeparatorChar)));
            string exampleDir = Path.Combine(temp.Path, "ExampleBiome");
            CopyTree(Fixtures.ExampleRoot, exampleDir);
            WriteText(Path.Combine(exampleDir, "ExampleBiome.csproj"), """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>ExampleBiome</AssemblyName>
    <RootNamespace>ExampleBiome</RootNamespace>
    <DefaultItemExcludes>$(DefaultItemExcludes);build/**;dist/**</DefaultItemExcludes>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../src/BiomeFramework.Core/BiomeFramework.Core.csproj" />
  </ItemGroup>
</Project>
""");
            WriteText(Path.Combine(exampleDir, "Program.cs"), """
using System.Runtime.CompilerServices;
using BiomeFramework;
using ExampleBiome;

string? root = null;
var rest = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--root" && i + 1 < args.Length) { root = args[++i]; continue; }
    rest.Add(args[i]);
}

var biome = ExampleDefinition.Create();
try
{
    BiomeRegistry.Register(biome);
}
catch (BiomeValidationException ex)
{
    Console.WriteLine(ex.Report.Format());
    return 1;
}
return BiomeCommandLine.Run(biome, rest.ToArray(), root ?? FindProjectRoot());

static string FindProjectRoot([CallerFilePath] string sourceFile = "")
{
    string dir = Path.GetDirectoryName(sourceFile)!;
    return Directory.Exists(Path.Combine(dir, "rooms")) ? dir : Directory.GetCurrentDirectory();
}
""");
            string copiedCatalog = Path.Combine(temp.Path, "data", "stock-levels.json");
            Directory.CreateDirectory(Path.GetDirectoryName(copiedCatalog)!);
            WriteText(copiedCatalog, "[\"PrisonStart\",\"T_Courtyard\"]\n");
            string csproj = Path.Combine(exampleDir, "ExampleBiome.csproj");
            var validate = RunDotnet(exampleDir, null, 180_000,
                "run", "--project", csproj, "-c", "Release", "--", "validate");
            Check.Equal(0, validate.ExitCode, validate.All);
            Check.Contains(validate.StdOut, "BF_ExampleBiome is valid: 13 room(s), 5 way(s), 40 run(s).");
            var build = RunDotnet(exampleDir, null, 180_000,
                "run", "--project", csproj, "-c", "Release", "--no-build", "--", "build", "--no-tools");
            Check.Equal(0, build.ExitCode, build.All);
            Check.True(File.Exists(Path.Combine(exampleDir, "dist", "BF_ExampleBiome-0.2.0.zip")), "clean copied package");
            Check.False(File.Exists(Path.Combine(exampleDir, "biome_rooms.pak")), "no stray root pak");
        });

        runner.Case("workflow: diagnostics name path, room, asset, door, connection and config mistakes", () =>
        {
            using var temp = new TempDir();
            string root = CreateProject(temp, "DiagnosticDemo");
            string definitionPath = Path.Combine(root, "BiomeDefinition.cs");
            string originalDefinition = File.ReadAllText(definitionPath);

            // Malformed room JSON.
            string courtyardPath = Path.Combine(root, "rooms", "courtyard.json");
            string originalCourtyard = File.ReadAllText(courtyardPath);
            WriteText(courtyardPath, "{\n  \"width\": 56,\n  \"height\": 30,\n  \"rows\": [\n");
            var malformedRoom = RunCli(root, "validate");
            ExpectError(malformedRoom, "BF2004", "room:Courtyard", "rooms/courtyard.json", "line");
            WriteText(courtyardPath, originalCourtyard);
            Check.Equal(0, RunCli(root, "validate").ExitCode, "room restored");

            // Incorrect floor dimensions.
            string floorPath = Path.Combine(root, "assets", "floor.png");
            byte[] originalFloor = File.ReadAllBytes(floorPath);
            var wrongFloor = new PngImage(25, 24);
            wrongFloor.Fill(90, 120, 110, 255);
            File.WriteAllBytes(floorPath, wrongFloor.Encode());
            var badFloor = RunCli(root, "validate");
            ExpectError(badFloor, "BF1006", "biome:FloorPattern", "assets/floor.png", "multiple of 24", "25 x 24");
            File.WriteAllBytes(floorPath, originalFloor);

            // Missing background and unsupported extension.
            string backgroundPath = Path.Combine(root, "assets", "background.png");
            byte[] originalBackground = File.ReadAllBytes(backgroundPath);
            File.Delete(backgroundPath);
            var missingBg = RunCli(root, "validate");
            ExpectError(missingBg, "BF1003", "biome:Background", "assets/background.png", "was not found", "project root");
            File.WriteAllBytes(backgroundPath, originalBackground);
            WriteText(Path.Combine(root, "assets", "background.jpg"), "not a png");
            WriteText(definitionPath, originalDefinition.Replace("assets/background.png", "assets/background.jpg"));
            var badType = RunCli(root, "validate");
            ExpectError(badType, "BF1004", "biome:Background", "assets/background.jpg", "must be a .png");
            WriteText(definitionPath, originalDefinition);

            // Unsafe relative path.
            WriteText(definitionPath, originalDefinition.Replace("assets/floor.png", "../outside.png"));
            var unsafePath = RunCli(root, "validate");
            ExpectError(unsafePath, "BF1002", "biome:FloorPattern", "../outside.png", "relative to the project root");
            WriteText(definitionPath, originalDefinition);

            // Invalid exit connection.
            WriteText(definitionPath, originalDefinition.Replace("T_Courtyard", "T_NotARealLevel"));
            var badExit = RunCli(root, "validate");
            ExpectError(badExit, "BF0021", "biome:BF_DiagnosticDemo.Exit", "T_NotARealLevel", "not a known stock level");
            WriteText(definitionPath, originalDefinition);

            // Invalid pool connection.
            WriteText(definitionPath, originalDefinition.Replace("\"Courtyard\", \"Hall\"", "\"Courtyard\", \"MissingRoom\""));
            var badPool = RunCli(root, "validate");
            ExpectError(badPool, "BF2104", "pool:combat", "MissingRoom", "not defined");
            WriteText(definitionPath, originalDefinition);

            // Blocked door opening in an otherwise valid room template.
            string exitPath = Path.Combine(root, "rooms", "exit.json");
            string originalExit = File.ReadAllText(exitPath);
            var exitNode = JsonNode.Parse(originalExit)!.AsObject();
            var rows = exitNode["rows"]!.AsArray();
            string row17 = rows[17]!.GetValue<string>();
            rows[17] = "#" + row17[1..];
            WriteText(exitPath, exitNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            var blockedDoor = RunCli(root, "validate");
            ExpectError(blockedDoor, "BF2011", "room:Exit", "door opening is blocked");
            WriteText(exitPath, originalExit);
            Check.Equal(0, RunCli(root, "validate").ExitCode, "all generated-project mistakes restored");

            // Malformed project config and missing project config.
            string configPath = Path.Combine(root, "biome.project.json");
            string originalConfig = File.ReadAllText(configPath);
            WriteText(configPath, "{ \"schema\": ");
            var malformedConfig = RunCli(root, "validate");
            ExpectError(malformedConfig, "biome.project.json", "not valid JSON");
            WriteText(configPath, "{ \"schema\": \"bf-biome-project/1\" }");
            var missingField = RunCli(root, "validate");
            ExpectError(missingField, "biome.project.json", "missing required text field 'name'");
            File.Delete(configPath);
            var noConfig = RunCli(root, "validate");
            ExpectError(noConfig, "No biome.project.json found", "biome new");
            WriteText(configPath, originalConfig);
            Check.Equal(0, RunCli(root, "validate").ExitCode, "config restored");

            // Missing compile dependency fails cleanly and leaves no partial build directory.
            string emptyMdk = Path.Combine(temp.Path, "empty-mdk");
            Directory.CreateDirectory(emptyMdk);
            string buildDir = Path.Combine(root, "build");
            if (Directory.Exists(buildDir)) Directory.Delete(buildDir, true);
            var missingMdk = RunCli(root, "build", "--no-tools", "--no-package", "--compile", "--mdk-root", emptyMdk);
            ExpectError(missingMdk, "Build failed", "Compiling mods needs DCCM_MDK_ROOT", "MDK");
            Check.False(Directory.Exists(buildDir), "failed compile did not leave build output");
            var conflicting = RunCli(root, "build", "--no-tools", "--require-tools");
            Check.Equal(2, conflicting.ExitCode, "conflicting tool options");
            Check.Contains(conflicting.All, "--no-tools and --require-tools cannot be combined");

            string missingProject = Path.Combine(temp.Path, "empty");
            Directory.CreateDirectory(missingProject);
            var emptyBuild = RunCli(missingProject, "build");
            ExpectError(emptyBuild, "No biome.project.json found", "biome new");
        });

        runner.Case("workflow: missing stock identifier catalog is explained and can be user-supplied", () =>
        {
            using var temp = new TempDir();
            string root = CreateProject(temp, "CatalogDemo");
            var missing = RunCli(root, new Dictionary<string, string?> { ["BIOME_FRAMEWORK_STOCK_LEVELS"] = Path.Combine(temp.Path, "no-such-catalog.json") }, "validate");
            ExpectError(missing, "BF9003", "catalog:stock-levels", "was not found", "BIOME_FRAMEWORK_STOCK_LEVELS");

            string localCatalog = Path.Combine(temp.Path, "local-stock-levels.json");
            WriteText(localCatalog, "[\"PrisonStart\",\"T_Courtyard\"]\n");
            var supplied = RunCli(root, new Dictionary<string, string?> { ["BIOME_FRAMEWORK_STOCK_LEVELS"] = localCatalog }, "validate");
            Check.Equal(0, supplied.ExitCode, supplied.All);
            Check.Contains(supplied.StdOut, "BF_CatalogDemo is valid: 4 room(s), 1 way(s), 2 run(s).");
        });

        runner.Case("workflow: real MDK package compiles exported mods and verifies reproducibility", () =>
        {
            if (System.Environment.GetEnvironmentVariable("BF_TEST_COMPILE_MODS") != "1")
                throw new SkipTestException("set BF_TEST_COMPILE_MODS=1 to compile generated modules against the real MDK");
            string? mdkRoot = System.Environment.GetEnvironmentVariable("DCCM_MDK_ROOT");
            if (string.IsNullOrWhiteSpace(mdkRoot) || !File.Exists(Path.Combine(mdkRoot, "tools", "DCCMTool.exe")) || !Directory.Exists(Path.Combine(mdkRoot, "build")))
                throw new SkipTestException("DCCM_MDK_ROOT with DCCMTool and MDK build props not available");

            using var temp = new TempDir();
            string root = CreateProject(temp, "RealMdkDemo");
            string stagedMods = Path.Combine(temp.Path, "staged mods");
            var package = RunCli(root, "package", "--compile", "--require-tools", "--stage-mods", stagedMods);
            Check.Equal(0, package.ExitCode, package.All);
            Check.Contains(package.StdOut, "paks: built");
            Check.Contains(package.StdOut, "mod DLLs: compiled");
            Check.Contains(package.StdOut, "reproducible second build: yes");
            Check.Contains(package.StdOut, "Staged mods into", "package staged mods");
            string buildDir = Path.Combine(root, "build");
            foreach (string relative in new[]
                     {
                         "mods/playable/BF_RealMdkDemoPlayable.dll", "mods/environment/BF_RealMdkDemoEnv.dll",
                         "mods/content/biome_rooms.pak", "mods/environment/biome_environment.pak",
                     })
                Check.True(File.Exists(Path.Combine(buildDir, relative.Replace('/', Path.DirectorySeparatorChar))), "compiled artifact " + relative);
            string zip = Path.Combine(root, "dist", "BF_RealMdkDemo-0.1.0.zip");
            Check.True(File.Exists(zip), "compiled package zip");
            using var archive = ZipFile.OpenRead(zip);
            var names = archive.Entries.Select(e => e.FullName).ToArray();
            Check.True(names.Contains("mods/playable/BF_RealMdkDemoPlayable.dll") && names.Contains("mods/content/biome_rooms.pak"), "zip carries compiled modules");
            Check.False(names.Any(n => n.Contains("/bin/") || n.Contains("/obj/")), "zip strips build intermediates");
            var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(buildDir, "manifest.json")));
            string[] manifestPaths = manifest.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray();
            Check.True(manifestPaths.Contains("mods/playable/BF_RealMdkDemoPlayable.dll") && manifestPaths.Contains("mods/content/biome_rooms.pak"), "manifest records compiled artifacts");
            manifest.Dispose();

            // Staged mod folders and generated content descriptor point at the staged pak.
            foreach (string relative in new[]
                     {
                         "BF_RealMdkDemoPlayable/modinfo.json", "BF_RealMdkDemoPlayable/BF_RealMdkDemoPlayable.dll",
                         "BF_RealMdkDemoEnv/modinfo.json", "BF_RealMdkDemoEnv/BF_RealMdkDemoEnv.dll", "BF_RealMdkDemoEnv/biome_environment.pak",
                         "BF_RealMdkDemoContent/biome_rooms.pak", "BF_RealMdkDemoContent/modinfo.json",
                     })
                Check.True(File.Exists(Path.Combine(stagedMods, relative.Replace('/', Path.DirectorySeparatorChar))), "staged artifact " + relative);
            using (var contentInfo = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(stagedMods, "BF_RealMdkDemoContent", "modinfo.json"))))
            {
                var contentRoot = contentInfo.RootElement;
                Check.Equal("BF_RealMdkDemoContent", contentRoot.GetProperty("name").GetString(), "content mod name");
                Check.Equal("res", contentRoot.GetProperty("type").GetString(), "content mod type");
                Check.Equal(Path.GetFullPath(Path.Combine(stagedMods, "BF_RealMdkDemoContent", "biome_rooms.pak")),
                    contentRoot.GetProperty("paks")[0].GetString(), "absolute installed pak path");
            }

            // `stage` can also stage an existing compiled build without rebuilding.
            string stagedAgain = Path.Combine(temp.Path, "staged again");
            var stage = RunCli(root, "stage", "--mods-root", stagedAgain);
            Check.Equal(0, stage.ExitCode, stage.All);
            Check.Contains(stage.StdOut, "content descriptor:", "stage prints descriptor path");
            using var restaged = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(stagedAgain, "BF_RealMdkDemoContent", "modinfo.json")));
            Check.Equal(Path.GetFullPath(Path.Combine(stagedAgain, "BF_RealMdkDemoContent", "biome_rooms.pak")),
                restaged.RootElement.GetProperty("paks")[0].GetString(), "restaged descriptor points at the new mods root");
        });
    }
}
