using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using BiomeFramework.Rooms;
using ExampleBiome;

namespace BiomeFramework.Tests;

/// <summary>
/// CLI / developer-experience tests: SDK catalog listings, offline preview reports, inspect --room,
/// Tiled TMX export/import round-trips and TMX diagnostics. The framework CLI is exercised through
/// its built assembly; project commands are exercised in-process through BiomeCommandLine.Run.
/// </summary>
public static class CliDxTests
{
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

    private static RunResult RunCli(string workingDirectory, params string[] args)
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

    private static RunResult RunProject(Biome biome, string projectRoot, params string[] args)
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int code = BiomeCommandLine.Run(biome, args, projectRoot);
            return new RunResult(code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    private static string WriteRoomWithMarker(TestProject p, string relative, string roomName, string id = "test.notice")
    {
        p.WriteText(relative, Fixtures.RoomJson(width: 24, height: 18, west: 12, east: 12, rows: FlatRows(24, 18, 12),
            markers: [new Dictionary<string, object?>
            {
                ["type"] = "Examinable",
                ["x"] = 5,
                ["y"] = 11,
                ["properties"] = new Dictionary<string, string> { ["customId"] = id },
            }]));
        return relative;
    }

    private static string[] FlatRows(int width, int height, int floorRow) =>
        [.. Enumerable.Range(0, height).Select(y => new string(y < floorRow ? '.' : '#', width))];

    /// <summary>Three-room biome with a notice, a placed picture and a particle drop for preview/inspect.</summary>
    private static Biome DemoBiome(TestProject p, string id = "TestBiome")
    {
        WriteRoomWithMarker(p, "rooms/a.json", "A");
        p.WritePng("assets/beacon.png", 24, 48, (240, 190, 90, 255));
        p.WritePng("assets/mote.png", 24, 24, (120, 220, 240, 255));
        var biome = new Biome(id)
        {
            DisplayName = "Test Biome",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
        };
        biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddRoom("C", "rooms/c.json");
        biome.AddPool("p", "A", "B", "C");
        biome.AddWay("p", "p");
        biome.UsePhysicalEntrance();
        biome.ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        biome.AddText("test.notice", "Test Notice", "An offline preview notice.");
        biome.AddPicture("beacon", "assets/beacon.png");
        biome.PlacePictureOnFloor("A", "beacon", column: 5, floorRow: 12);
        biome.AddDrop("mote", "assets/mote.png");
        biome.PlaceDrop("B", "mote", centerX: 10 * 24, y: 3 * 24, wide: 6 * 24, fall: 4 * 24, count: 5, seconds: 2);
        return biome;
    }

    private static Biome RepresentativeRoomBiome(TestProject p)
    {
        var rows = new string[30];
        for (int y = 0; y < rows.Length; y++) rows[y] = new string(y < 8 || y >= 18 ? '#' : '.', 48);
        p.WriteText("rooms/rep.json", JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["width"] = 48,
            ["height"] = 30,
            ["west"] = 18,
            ["east"] = 18,
            ["rows"] = rows,
            ["markers"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "Examinable", ["x"] = 24, ["y"] = 17, ["w"] = 1, ["h"] = 1,
                    ["properties"] = new Dictionary<string, string> { ["customId"] = "rep.notice", ["xr"] = "0.5", ["yr"] = "0" },
                },
            },
            ["indoors"] = new[] { new[] { 2, 8, 45, 17 } },
            ["mass"] = new[] { 0, 47 },
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        var biome = new Biome("RepBiome")
        {
            DisplayName = "Representative Biome",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
        };
        biome.AddRoom("Rep", "rooms/rep.json").AddPool("p", "Rep").AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        biome.AddText("rep.notice", "Representative Notice", "Round-trip marker text.");
        return biome;
    }

    private static string RawCellsBase64(uint[] gids)
    {
        byte[] raw = new byte[gids.Length * 4];
        for (int i = 0; i < gids.Length; i++) BitConverter.GetBytes(gids[i]).CopyTo(raw, i * 4);
        return Convert.ToBase64String(raw);
    }

    private static string ZlibBase64(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        return Convert.ToBase64String(output.ToArray());
    }

    private static string PlainTmx(int width, int height, int west, int east, Func<int, int, uint> colGid, bool lnkDoorZones = true, string? markerXml = null)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append($"<map version=\"1.4\" orientation=\"orthogonal\" width=\"{width}\" height=\"{height}\" tilewidth=\"24\" tileheight=\"24\">\n");
        sb.Append("  <properties>\n");
        sb.Append($"    <property name=\"west\" type=\"int\" value=\"{west}\" />\n");
        sb.Append($"    <property name=\"east\" type=\"int\" value=\"{east}\" />\n");
        sb.Append("  </properties>\n");
        sb.Append($"  <layer id=\"1\" name=\"col\" width=\"{width}\" height=\"{height}\"><data>\n");
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                sb.Append($"    <tile gid=\"{colGid(x, y)}\" />\n");
        sb.Append("  </data></layer>\n");
        sb.Append($"  <layer id=\"2\" name=\"lnk\" width=\"{width}\" height=\"{height}\"><data>\n");
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool door = lnkDoorZones && ((x < 5 && y >= west - 5 && y < west) || (x >= width - 5 && y >= east - 5 && y < east));
                sb.Append($"    <tile gid=\"{(door ? 7 : 0)}\" />\n");
            }
        sb.Append("  </data></layer>\n");
        if (markerXml is not null) sb.Append(markerXml);
        sb.Append("</map>\n");
        return sb.ToString();
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("cli dx: sdk listings work from any cwd and expose catalogs, capabilities and help", () =>
        {
            using var temp = new TempDir();
            var entrances = RunCli(temp.Path, "entrances");
            Check.Equal(0, entrances.ExitCode, entrances.All);
            foreach (string source in EntranceAdapters.SupportedSources)
                Check.Contains(entrances.StdOut, source, "entrance listing");
            Check.Contains(entrances.StdOut, "Supported physical entrance sources (16)");
            Check.Contains(entrances.StdOut, "PrisonStart");
            Check.Contains(entrances.StdOut, "Prisoners' Quarters");
            Check.Contains(entrances.StdOut, "native-verified");
            Check.Contains(entrances.StdOut, "1 native-verified");
            Check.Contains(entrances.StdOut, "offline/structural (not native-verified)");
            Check.Contains(entrances.StdOut, "15 supported sources are offline/structural only");
            Check.Contains(entrances.StdOut, "ClockTower");
            Check.Contains(entrances.StdOut, "BF0029");
            Check.Contains(entrances.StdOut, "Throne");
            Check.Contains(entrances.StdOut, "final boss arena");
            Check.Contains(entrances.StdOut, "T_Courtyard");
            Check.Contains(entrances.StdOut, "transition passage");
            Check.Contains(entrances.StdOut, "NoSuchLevel");
            Check.Contains(entrances.StdOut, "BF0023");
            Check.Contains(entrances.StdOut, "UsePhysicalEntrance");
            Check.Contains(entrances.StdOut, "logical-only");

            var listEntrances = RunCli(temp.Path, "list", "entrances");
            Check.Equal(0, listEntrances.ExitCode, listEntrances.All);
            Check.Contains(listEntrances.StdOut, "Supported physical entrance sources (16)");

            var rejected = RunCli(temp.Path, "entrances", "--rejected");
            Check.Equal(0, rejected.ExitCode, rejected.All);
            Check.Contains(rejected.StdOut, "Known stock ids without a physical adapter");
            Check.Contains(rejected.StdOut, "BeholderPit");
            foreach (var (id, reason) in SdkDiscovery.KnownRejectedSources().Take(5))
            {
                Check.Contains(rejected.StdOut, id);
                Check.Contains(rejected.StdOut, reason);
            }

            foreach (string command in new[] { "markers", "list markers" })
            {
                string[] args = command.Split(' ');
                var markers = RunCli(temp.Path, args);
                Check.Equal(0, markers.ExitCode, markers.All);
                Check.Contains(markers.StdOut, "Supported room markers (5)");
                foreach (string type in new[] { "Examinable", "Elevator", "MultiPressurePlate", "UnstablePF", "InvisibleSlopes" })
                    Check.Contains(markers.StdOut, type);
                Check.Contains(markers.StdOut, "purpose:");
                Check.Contains(markers.StdOut, "restrictions:");
                Check.Contains(markers.StdOut, "BF2014");
            }

            foreach (string command in new[] { "features", "list features" })
            {
                string[] args = command.Split(' ');
                var features = RunCli(temp.Path, args);
                Check.Equal(0, features.ExitCode, features.All);
                Check.Contains(features.StdOut, "Registered SDK features (BiomeFeatures.All)");
                Check.Contains(features.StdOut, "Built-in SDK capabilities");
                Check.Contains(features.StdOut, "cli-preview");
                Check.Contains(features.StdOut, "tmx-room-export-import");
                Check.Contains(features.StdOut, "deterministic-selection");
            }

            foreach (string command in new[] { "inventory", "list" })
            {
                string[] args = command.Split(' ');
                var inventory = RunCli(temp.Path, args);
                Check.Equal(0, inventory.ExitCode, inventory.All);
                Check.Contains(inventory.StdOut, "Registered SDK features");
                Check.Contains(inventory.StdOut, "Built-in SDK capabilities");
                Check.Contains(inventory.StdOut, "Room template tiles");
                Check.Contains(inventory.StdOut, "Supported room markers");
                Check.Contains(inventory.StdOut, "Supported physical entrance sources (16)");
                Check.Contains(inventory.StdOut, "ladder");
                Check.Contains(inventory.StdOut, "stair rising right");
            }

            var capabilities = RunCli(temp.Path, "list", "capabilities");
            Check.Equal(0, capabilities.ExitCode, capabilities.All);
            Check.Contains(capabilities.StdOut, "Built-in SDK capabilities");
            Check.NotContains(capabilities.StdOut, "Supported room markers");

            var help = RunCli(temp.Path, "--help");
            Check.Equal(0, help.ExitCode, help.All);
            foreach (string word in new[] { "entrances", "markers", "features", "inventory", "preview", "export-room", "import-room", "--room", "--format", "--name" })
                Check.Contains(help.StdOut, word, "help text");

            var entityHelp = RunCli(temp.Path, "entrances", "--help");
            Check.Equal(0, entityHelp.ExitCode, entityHelp.All);
            Check.Contains(entityHelp.StdOut, "biome entrances");

            var unknown = RunCli(temp.Path, "does-not-exist");
            Check.Equal(2, unknown.ExitCode, "unknown command preserved");
            Check.Contains(unknown.StdErr, "Unknown command 'does-not-exist'");
            var badSection = RunCli(temp.Path, "list", "bogus");
            Check.Equal(2, badSection.ExitCode, "unknown list section");
            Check.Contains(badSection.StdErr, "Unknown list section 'bogus'");
            var badOption = RunCli(temp.Path, "markers", "--bogus");
            Check.Equal(2, badOption.ExitCode, "unknown option");
            Check.Contains(badOption.StdErr, "Unknown option '--bogus'");
            var badExtra = RunCli(temp.Path, "entrances", "extra");
            Check.Equal(2, badExtra.ExitCode, "extra positional");
        });

        runner.Case("cli dx: sdk discovery stays in sync with EntranceAdapters, RoomRules and BiomeFeatures", () =>
        {
            Check.SequenceEqual(EntranceAdapters.SupportedSources, SdkDiscovery.EntranceSources.Select(s => s.Id), "entrance sources");
            Check.Equal(16, SdkDiscovery.EntranceSources.Count, "16 supported physical sources");
            Check.Equal(1, SdkDiscovery.EntranceSources.Count(s => s.NativeVerified), "only one native-verified source");
            Check.True(SdkDiscovery.EntranceSources.Single(s => s.NativeVerified).Id == "PrisonStart", "PrisonStart native-verified");
            foreach (var source in SdkDiscovery.EntranceSources)
            {
                var expected = EntranceAdapters.Sources.Single(s => s.Id == source.Id);
                Check.Equal(expected.NativeClass, source.NativeClass, source.Id + " native class");
                Check.Equal(expected.LevelName, source.LevelName, source.Id + " level name");
                Check.Equal(source.NativeVerified ? SdkDiscovery.NativeVerifiedLabel : SdkDiscovery.OfflineStructuralLabel, source.Verification, source.Id + " verification");
                if (source.Id != "PrisonStart") Check.Contains(source.Verification, "offline/structural");
            }

            var rulesType = typeof(Biome).Assembly.GetType("BiomeFramework.RoomRules", throwOnError: true)!;
            var field = rulesType.GetField("SupportedMarkers", BindingFlags.NonPublic | BindingFlags.Static);
            Check.True(field is not null, "RoomRules.SupportedMarkers found");
            var rulesMarkers = (string[])field!.GetValue(null)!;
            Check.SequenceEqual(rulesMarkers, SdkDiscovery.RoomMarkers.Select(m => m.Type), "SdkDiscovery markers match RoomRules");
            Check.SequenceEqual([".", "#", "=", "H", "/", "\\"], SdkDiscovery.RoomTiles.Select(t => t.Symbol), "room tiles");

            var explanation = SdkDiscovery.ExplainEntranceSource("PrisonStart");
            Check.Equal("supported", explanation.Status);
            Check.True(explanation.Source?.NativeVerified == true, "PrisonStart supported metadata");
            var rejected = SdkDiscovery.ExplainEntranceSource("ClockTower");
            Check.Equal("rejected", rejected.Status);
            Check.Contains(rejected.Explanation, "BF0029");
            Check.Contains(rejected.Explanation, "ClockTower map builder");
            var passage = SdkDiscovery.ExplainEntranceSource("T_Courtyard");
            Check.Equal("rejected", passage.Status);
            Check.Contains(passage.Explanation, "transition passage");
            var unknown = SdkDiscovery.ExplainEntranceSource("NoSuchLevel");
            Check.Equal("unknown", unknown.Status);
            Check.Contains(unknown.Explanation, "BF0023");
            Check.Equal("unknown", SdkDiscovery.ExplainEntranceSource("").Status);
            foreach (string stockId in StockCatalog.LevelIds)
            {
                var result = SdkDiscovery.ExplainEntranceSource(stockId);
                if (EntranceAdapters.IsSupportedSource(stockId)) Check.Equal("supported", result.Status, stockId);
                else
                {
                    Check.Equal("rejected", result.Status, stockId);
                    Check.True(!string.IsNullOrWhiteSpace(EntranceAdapters.UnsupportedReason(stockId)), "reason for " + stockId);
                }
            }
            var knownRejected = SdkDiscovery.KnownRejectedSources();
            Check.Equal(StockCatalog.LevelIds.Count(id => !EntranceAdapters.IsSupportedSource(id)), knownRejected.Count, "known rejected count");
            Check.True(knownRejected.All(r => !EntranceAdapters.IsSupportedSource(r.Id) && r.Reason.Length > 0), "rejected entries have reasons");

            Check.SequenceEqual(BiomeFeatures.All.Select(f => f.Name), SdkDiscovery.RegisteredFeatures.Select(f => f.Name), "registered feature names");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "cli-preview"), "preview capability implemented");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "tmx-room-export-import"), "tmx capability implemented");
            var expectedFeatureAreas = new (string Capability, string Feature)[]
            {
                ("custom-tiles-materials", "tiles"),
                ("hazards-traps", "hazards"),
                ("decorations-objects", "decorations"),
                ("advanced-routes-weighted-selection", "routes"),
                ("rewards-planning", "rewards"),
                ("enemy-expansion", "enemies"),
                ("atmosphere-weather", "atmosphere"),
                ("gameplay-properties", "gameplay"),
                ("encounter-extension-point", "encounters"),
            };
            foreach (var (capability, feature) in expectedFeatureAreas)
            {
                Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == capability), "implemented capability listed: " + capability);
                Check.True(BiomeFeatures.All.Any(f => f.Name == feature), "backing feature registered: " + feature);
            }
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "procedural-hybrid-geometry"), "procedural/hybrid geometry capability listed");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "sdk-cli-inventory"), "CLI inventory capability listed");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "native-boss-arena-barriers"), "native boss arena capability listed");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "native-enemy-spawns"), "native enemy spawn capability listed");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "native-reward-spawns"), "native reward spawn capability listed");
            Check.True(SdkDiscovery.BuiltInCapabilities.Any(c => c.Name == "generated-room-targeting"), "generated room targeting capability listed");
            if (BiomeFeatures.All.Any(f => f.Name == "arenas"))
                Check.True(SdkDiscovery.RegisteredFeatures.Any(f => f.Name == "arenas" && f.Validates && f.EmitsArtifacts), "arenas feature has validation and artifact hooks");
            foreach (var capability in SdkDiscovery.BuiltInCapabilities)
            {
                Check.True(capability.Description.Length > 0, "capability description");
            }
            var expectedFeatureNames = new List<string>
            {
                "atmosphere", "decorations", "encounters", "enemies", "gameplay",
                "hazards", "rewards", "routes", "tiles",
            };
            // BF-M021 adds the arenas feature on its own branch; keep this sync check valid before
            // and after the merge while still rejecting unknown or missing registered features.
            if (BiomeFeatures.All.Any(f => f.Name == "arenas")) expectedFeatureNames.Add("arenas");
            expectedFeatureNames.Sort(StringComparer.Ordinal);
            Check.SequenceEqual(
                expectedFeatureNames,
                BiomeFeatures.All.Select(f => f.Name).Where(n => n is not ("test.probe" or "review.probe")), "registered feature set");
            Check.True(SdkDiscovery.Traps.Select(t => t.Type).SequenceEqual(["UnstablePF", "Spikes", "LightningWall"]), "native trap catalog");
            Check.True(SdkDiscovery.Traps.All(t => t.Marker.Length > 0 && t.Restrictions.Length > 0), "trap entries documented");
        });

        runner.Case("cli dx: preview writes offline HTML/SVG/ASCII report, extensions, and fails cleanly on invalid projects", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = DemoBiome(p);

            // Invalid project: validation first, no preview files written.
            var broken = p.BaseBiome();
            broken.AddRoom("A", "rooms/a.json").AddPool("end", "MissingRoom").AddWay("end");
            broken.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            broken.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            string invalidDir = Path.Combine(temp.Path, "invalid-preview");
            var invalid = RunProject(broken, p.Root, "preview", "--output", invalidDir);
            Check.Equal(1, invalid.ExitCode, "invalid preview must fail");
            Check.Contains(invalid.StdOut, "BF2104");
            Check.Contains(invalid.StdErr, "Preview needs a valid project.");
            Check.False(File.Exists(Path.Combine(invalidDir, "index.html")), "invalid project must not write preview files");

            string previewDir = Path.Combine(temp.Path, "preview-out");
            var result = RunProject(biome, p.Root, "preview", "--seeds", "2", "--output", previewDir);
            Check.Equal(0, result.ExitCode, result.All);
            Check.Contains(result.StdOut, "Preview for TestBiome — Test Biome");
            Check.Contains(result.StdOut, "rooms: 3; ways: 1");
            Check.Contains(result.StdOut, "index.html");
            Check.Contains(result.StdOut, "rooms/A.svg");
            foreach (string relative in new[]
                     {
                         "index.html", "graph.svg", "summary.json",
                         "rooms/A.svg", "rooms/A.txt", "rooms/B.svg", "rooms/B.txt", "rooms/C.svg", "rooms/C.txt",
                     })
                Check.True(File.Exists(Path.Combine(previewDir, relative.Replace('/', Path.DirectorySeparatorChar))), "preview output " + relative);

            string html = File.ReadAllText(Path.Combine(previewDir, "index.html"));
            Check.Contains(html, "Offline static preview report");
            Check.Contains(html, "not a game");
            Check.Contains(html, "BF_TestBiome_A");
            Check.Contains(html, "BF_TestBiome_B");
            Check.Contains(html, "seed 0");
            Check.Contains(html, "seed 1");
            Check.NotContains(html, "seed 2");
            Check.Contains(html, "Examinable");
            Check.Contains(html, "test.notice");
            Check.Contains(html, "beacon");
            Check.Contains(html, "mote");
            Check.Contains(html, "Plan extensions");
            Check.Contains(html, "Generation extensions");
            Check.Contains(html, "None present in this build.");
            Check.Contains(html, "rooms/A.svg");
            for (int seed = 0; seed < 2; seed++)
            {
                var selection = biome.Select(seed);
                Check.Contains(html, string.Join(" -&gt; ", selection.Rooms), "preview connection chain for seed " + seed);
            }
            string graphSvg = File.ReadAllText(Path.Combine(previewDir, "graph.svg"));
            Check.Contains(graphSvg, "seed 0");
            Check.Contains(graphSvg, "seed 1");
            Check.Contains(graphSvg, "<svg");
            Check.Contains(graphSvg, "BF_TestBiome_A");
            string roomSvg = File.ReadAllText(Path.Combine(previewDir, "rooms", "A.svg"));
            Check.Contains(roomSvg, "<svg");
            Check.Contains(roomSvg, "Examinable");
            Check.Contains(roomSvg, "picture beacon");
            Check.Contains(roomSvg, "BF_TestBiome_A");
            string ascii = File.ReadAllText(Path.Combine(previewDir, "rooms", "A.txt"));
            Check.Contains(ascii, "Legend:");
            Check.Contains(ascii, "Examinable at (5,11)");
            Check.Contains(ascii, "properties: customId=test.notice");
            Check.Contains(ascii, "beacon at (120,240)");
            Check.Contains(ascii, "?");
            using (var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(previewDir, "summary.json"))))
            {
                Check.Equal("bf-preview/1", summary.RootElement.GetProperty("schema").GetString());
                Check.Equal("TestBiome", summary.RootElement.GetProperty("biome").GetString());
                Check.Equal(2, summary.RootElement.GetProperty("seeds").GetArrayLength());
                Check.Equal(3, summary.RootElement.GetProperty("rooms").GetArrayLength());
            }

            // --seed selects a single seed; default output folder is <root>/preview.
            string singleDir = Path.Combine(temp.Path, "single-seed");
            var single = RunProject(biome, p.Root, "preview", "--seed", "7", "--seeds", "3", "--output", singleDir);
            Check.Equal(0, single.ExitCode, single.All);
            Check.Contains(single.StdOut, "seeds: 7");
            string singleGraph = File.ReadAllText(Path.Combine(singleDir, "graph.svg"));
            Check.Contains(singleGraph, "seed 7");
            Check.NotContains(singleGraph, "seed 0");
            using (var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(singleDir, "summary.json"))))
                Check.Equal(7, summary.RootElement.GetProperty("seeds")[0].GetInt32());

            // A registered feature's plan/generation extensions are rendered from the actual build artifacts.
            var probeBiome = DemoBiome(p, "BF_PipelineProbe");
            var probe = RunProject(probeBiome, p.Root, "preview", "--seed", "0");
            Check.Equal(0, probe.ExitCode, probe.All);
            string defaultIndex = Path.Combine(p.Root, "preview", "index.html");
            Check.True(File.Exists(defaultIndex), "default preview folder <root>/preview");
            string probeHtml = File.ReadAllText(defaultIndex);
            Check.Contains(probeHtml, "&quot;answer&quot;: 42");
            Check.Contains(probeHtml, "&quot;ok&quot;: true");
            Check.Contains(probeHtml, "test.probe");
        });

        runner.Case("cli dx: inspect --room adds room details while keeping existing inspect output", () =>
        {
            using var p = new TestProject();
            var biome = DemoBiome(p);
            var plain = RunProject(biome, p.Root, "inspect", "--seed", "7");
            Check.Equal(0, plain.ExitCode, plain.All);
            Check.Contains(plain.StdOut, "entrance mode: physical via PrisonStart adapter");
            Check.Contains(plain.StdOut, "rooms: 3; ways: 1; variety: 6");
            Check.Contains(plain.StdOut, "seed 7:");
            Check.Contains(plain.StdOut, "planning estimate only");
            Check.NotContains(plain.StdOut, "\nRoom A (");

            var detailed = RunProject(biome, p.Root, "inspect", "--seed", "7", "--room", "A");
            Check.Equal(0, detailed.ExitCode, detailed.All);
            Check.Contains(detailed.StdOut, "entrance mode: physical via PrisonStart adapter");
            Check.Contains(detailed.StdOut, "rooms: 3; ways: 1; variety: 6");
            Check.Contains(detailed.StdOut, "seed 7:");
            Check.Contains(detailed.StdOut, "Room A (BF_TestBiome_A) — 24x18, doors W12/E12, template rooms/a.json");
            Check.Contains(detailed.StdOut, "markers 1;");
            Check.Contains(detailed.StdOut, "Examinable at (5,11) size 1x1");
            Check.Contains(detailed.StdOut, "properties: customId=test.notice");
            Check.Contains(detailed.StdOut, "beacon at (120,240)");
            Check.Contains(detailed.StdOut, "pictures:");

            // A representative example room with stairs/ladders and multiple markers.
            var example = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "inspect", "--room", "Climb", "--seed", "7");
            Check.Equal(0, example.ExitCode, example.All);
            Check.Contains(example.StdOut, "entrance mode: physical via PrisonStart adapter");
            Check.Contains(example.StdOut, "Room Climb (BF_ExampleBiome_Climb) — 64x44, doors W36/E18, template rooms/climb.json");
            Check.Contains(example.StdOut, "Examinable at (8,31)");
            Check.Contains(example.StdOut, "customId=example.upper");
            Check.Contains(example.StdOut, "InvisibleSlopes");
            Check.Contains(example.StdOut, "map:");

            var unknown = RunProject(biome, p.Root, "inspect", "--room", "Nope");
            Check.Equal(1, unknown.ExitCode, "unknown room fails");
            Check.Contains(unknown.StdErr, "Unknown room 'Nope'");
            Check.Contains(unknown.StdErr, "Available rooms: A, B, C");
        });

        runner.Case("cli dx: export-room and import-room round-trip rooms losslessly", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = RepresentativeRoomBiome(p);
            Fixtures.Clean(biome.Validate(p.Root));

            string tmxPath = Path.Combine(temp.Path, "rep.tmx");
            string exportJson = Path.Combine(temp.Path, "rep.export.json");
            string importJson = Path.Combine(temp.Path, "rep.import.json");
            var exportTmx = RunProject(biome, p.Root, "export-room", "Rep", "--format", "tmx", "--output", tmxPath);
            Check.Equal(0, exportTmx.ExitCode, exportTmx.All);
            Check.Contains(exportTmx.StdOut, "Exported room Rep (tmx)");
            string tmx = File.ReadAllText(tmxPath);
            Check.Contains(tmx, "<map version=\"1.4\"");
            Check.Contains(tmx, "name=\"col\"");
            Check.Contains(tmx, "name=\"lnk\"");
            Check.Contains(tmx, "encoding=\"base64\" compression=\"zlib\"");
            Check.Contains(tmx, "name=\"markers\"");
            Check.Contains(tmx, "property name=\"west\" type=\"int\" value=\"18\"");
            Check.Contains(tmx, "property name=\"east\" type=\"int\" value=\"18\"");
            Check.Contains(tmx, "property name=\"indoors\" value=\"[[2,8,45,17]]\"");
            Check.Contains(tmx, "property name=\"mass\" value=\"[0,47]\"");
            Check.Contains(tmx, "property name=\"allowUnreachablePlatforms\" type=\"bool\" value=\"false\"");
            Check.Contains(tmx, "source=\"../../col.tsx\"");
            Check.Contains(tmx, "source=\"../../lnk.tsx\"");

            var exportJsonResult = RunProject(biome, p.Root, "export-room", "Rep", "--format", "json", "--output", exportJson);
            Check.Equal(0, exportJsonResult.ExitCode, exportJsonResult.All);
            var importResult = RunProject(biome, p.Root, "import-room", tmxPath, "--name", "Rep", "--output", importJson);
            Check.Equal(0, importResult.ExitCode, importResult.All);
            Check.Contains(importResult.StdOut, "Imported room Rep");
            Check.Contains(importResult.StdOut, "48x30, doors W18/E18, 1 marker(s)");

            string exported = File.ReadAllText(exportJson);
            string imported = File.ReadAllText(importJson);
            Check.Equal(exported, imported, "canonical export json and imported json match exactly");
            Check.True(RoomTemplateLoader.TryParse(imported, out var template, out string parseError), parseError);
            Check.Equal((48, 30, 18, 18), (template!.Width, template.Height, template.West, template.East), "room geometry");
            Check.Equal(1, template.Markers.Length, "marker count");
            Check.Equal("Examinable", template.Markers[0].Type, "marker type");
            Check.Equal((24, 17, 1, 1), (template.Markers[0].X, template.Markers[0].Y, template.Markers[0].W, template.Markers[0].H), "marker cell");
            Check.Equal("rep.notice", template.Markers[0].Properties!["customId"], "marker property customId");
            Check.Equal("0.5", template.Markers[0].Properties!["xr"], "marker property xr");
            Check.Equal("0", template.Markers[0].Properties!["yr"], "marker property yr");
            Check.SequenceEqual([2, 8, 45, 17], template.Indoors![0], "indoors box");
            Check.SequenceEqual([0, 47], template.Mass!, "mass columns");

            // The imported JSON validates cleanly when used in the project.
            p.WriteText("rooms/rep.json", imported);
            Fixtures.Clean(biome.Validate(p.Root));

            // stdout export without --output is pure content.
            var stdoutExport = RunProject(biome, p.Root, "export-room", "Rep", "--format", "json");
            Check.Equal(0, stdoutExport.ExitCode, stdoutExport.All);
            Check.Equal(exported, stdoutExport.StdOut, "stdout export matches canonical json");

            // Default import output is rooms/<RoomName>.json and refuses to overwrite without --output.
            var defaultImport = RunProject(biome, p.Root, "import-room", tmxPath, "--name", "Imported");
            Check.Equal(0, defaultImport.ExitCode, defaultImport.All);
            Check.True(File.Exists(Path.Combine(p.Root, "rooms", "Imported.json")), "default import output rooms/<Name>.json");
            var duplicateImport = RunProject(biome, p.Root, "import-room", tmxPath, "--name", "Imported");
            Check.Equal(1, duplicateImport.ExitCode, "default import refuses existing file");
            Check.Contains(duplicateImport.StdErr, "already exists");
            var overwriteImport = RunProject(biome, p.Root, "import-room", tmxPath, "--name", "Imported", "--output", Path.Combine(p.Root, "rooms", "Imported.json"));
            Check.Equal(0, overwriteImport.ExitCode, overwriteImport.All);

            // All example rooms (stairs, ladders, lifts/plates, planks, markers, indoors/mass) round-trip.
            var example = ExampleDefinition.Create();
            foreach (var room in example.Rooms)
            {
                string tmxFile = Path.Combine(temp.Path, room.Name + ".tmx");
                string canonicalFile = Path.Combine(temp.Path, room.Name + ".export.json");
                string importedFile = Path.Combine(temp.Path, room.Name + ".import.json");
                Check.Equal(0, RunProject(example, Fixtures.ExampleRoot, "export-room", room.Name, "--output", tmxFile).ExitCode, room.Name + " tmx export");
                Check.Equal(0, RunProject(example, Fixtures.ExampleRoot, "export-room", room.Name, "--format", "json", "--output", canonicalFile).ExitCode, room.Name + " json export");
                var roundtrip = RunProject(example, Fixtures.ExampleRoot, "import-room", tmxFile, "--name", room.Name, "--output", importedFile);
                Check.Equal(0, roundtrip.ExitCode, $"round-trip {room.Name}: {roundtrip.All}");
                Check.Equal(File.ReadAllText(canonicalFile), File.ReadAllText(importedFile), "round-trip json for " + room.Name);
                Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(importedFile), out var parsed, out string error), $"{room.Name}: {error}");
                Check.True(parsed!.Width > 0 && parsed.Height > 0 && parsed.Rows.Length == parsed.Height, room.Name + " parsed template");
            }
            Check.True(RoomTemplateLoader.TryParse(File.ReadAllText(Path.Combine(temp.Path, "Lift.import.json")), out var lift, out _), "Lift template");
            Check.Equal(3, lift!.Markers.Length, "Lift markers preserved");

            // Argument and lookup failures.
            Check.Equal(2, RunProject(biome, p.Root, "export-room").ExitCode, "export-room missing room name");
            Check.Equal(2, RunProject(biome, p.Root, "export-room", "Rep", "--format", "xml").ExitCode, "bad export format");
            var missingRoom = RunProject(biome, p.Root, "export-room", "Nope");
            Check.Equal(1, missingRoom.ExitCode, "unknown room export");
            Check.Contains(missingRoom.StdErr, "Unknown room 'Nope'");
            Check.Equal(2, RunProject(biome, p.Root, "import-room", tmxPath).ExitCode, "import-room missing --name");
            Check.Equal(2, RunProject(biome, p.Root, "import-room", tmxPath, "--name", "bad name").ExitCode, "import-room invalid name");
            var missingTmx = RunProject(biome, p.Root, "import-room", Path.Combine(temp.Path, "missing.tmx"), "--name", "X");
            Check.Equal(1, missingTmx.ExitCode, "missing tmx file");
            Check.Contains(missingTmx.StdErr, "was not found");
        });

        runner.Case("cli dx: export-room requires a valid project and room name is checked", () =>
        {
            using var p = new TestProject();
            var broken = p.BaseBiome();
            broken.AddRoom("A", "rooms/a.json").AddPool("end", "MissingRoom").AddWay("end");
            broken.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            broken.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            using var temp = new TempDir();
            string outFile = Path.Combine(temp.Path, "bad.tmx");
            var result = RunProject(broken, p.Root, "export-room", "A", "--output", outFile);
            Check.Equal(1, result.ExitCode, "invalid project export fails");
            Check.Contains(result.StdErr, "BF2104");
            Check.Contains(result.StdErr, "Export needs a valid project.");
            Check.False(File.Exists(outFile), "failed export writes nothing");
        });

        runner.Case("cli dx: import-room parses plain XML tile layers and rejects unsupported TMX input clearly", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();

            // Valid plain-XML map: 16x16 flat room (rows 0..7 air, 8..15 stone), point-style Examinable object without width/height.
            var plain = PlainTmx(16, 16, 8, 8,
                (x, y) => y < 8 ? 0u : 1u,
                markerXml: "  <objectgroup id=\"3\" name=\"markers\">\n    <object id=\"1\" name=\"Examinable\" type=\"Examinable\" x=\"120\" y=\"168\">\n      <properties><property name=\"customId\" value=\"notice.id\" /></properties>\n    </object>\n  </objectgroup>\n");
            string plainPath = Path.Combine(temp.Path, "plain.tmx");
            File.WriteAllText(plainPath, plain);
            string plainOut = Path.Combine(temp.Path, "plain.json");
            var plainResult = RunProject(new Biome("DummyBiome"), temp.Path, "import-room", plainPath, "--name", "Plain", "--output", plainOut);
            Check.Equal(0, plainResult.ExitCode, plainResult.All);
            string plainJson = File.ReadAllText(plainOut);
            Check.True(RoomTemplateLoader.TryParse(plainJson, out var plainTemplate, out string plainError), plainError);
            Check.Equal((16, 16, 8, 8), (plainTemplate!.Width, plainTemplate.Height, plainTemplate.West, plainTemplate.East), "plain geometry");
            Check.Equal(new string('.', 16), plainTemplate.Rows[7], "air row");
            Check.Equal(new string('#', 16), plainTemplate.Rows[8], "stone row");
            Check.Equal(1, plainTemplate.Markers.Length, "plain marker count");
            Check.Equal("Examinable", plainTemplate.Markers[0].Type, "plain marker type");
            Check.Equal((5, 7, 1, 1), (plainTemplate.Markers[0].X, plainTemplate.Markers[0].Y, plainTemplate.Markers[0].W, plainTemplate.Markers[0].H), "point object defaults to 1x1");
            Check.Equal("notice.id", plainTemplate.Markers[0].Properties!["customId"], "plain marker property");

            // Base64 without compression is parsed, but with an all-zero lnk layer and no west/east
            // properties the door rows cannot be determined.
            var gids = new uint[16 * 16];
            for (int y = 8; y < 16; y++) for (int x = 0; x < 16; x++) gids[y * 16 + x] = 1;
            string base64Map = $"""
<?xml version="1.0" encoding="utf-8"?>
<map version="1.4" orientation="orthogonal" width="16" height="16" tilewidth="24" tileheight="24">
  <layer id="1" name="col" width="16" height="16"><data encoding="base64">{RawCellsBase64(gids)}</data></layer>
  <layer id="2" name="lnk" width="16" height="16"><data encoding="base64">{RawCellsBase64(new uint[16 * 16])}</data></layer>
</map>
""";
            string base64Path = Path.Combine(temp.Path, "base64.tmx");
            File.WriteAllText(base64Path, base64Map);
            var noDoors = RunProject(new Biome("DummyBiome"), temp.Path, "import-room", base64Path, "--name", "NoDoors", "--output", Path.Combine(temp.Path, "nodoor.json"));
            Check.Equal(1, noDoors.ExitCode, "cannot derive door rows");
            Check.Contains(noDoors.StdErr, "Cannot determine the west door floor row");
            Check.Contains(noDoors.StdErr, "map property 'west'");

            // Unsupported tile gid in the col layer and invalid XML are rejected clearly.
            string badGidPath = Path.Combine(temp.Path, "bad-gid.tmx");
            File.WriteAllText(badGidPath, PlainTmx(16, 16, 8, 8, (x, y) => x == 2 && y == 3 ? 4u : y < 8 ? 0u : 1u));
            var badGid = RunProject(new Biome("DummyBiome"), temp.Path, "import-room", badGidPath, "--name", "BadGid", "--output", Path.Combine(temp.Path, "badgid.json"));
            Check.Equal(1, badGid.ExitCode, "unsupported gid fails");
            Check.Contains(badGid.StdErr, "unsupported tile gid 4 at (2,3)");
            string notXmlPath = Path.Combine(temp.Path, "not-xml.tmx");
            File.WriteAllText(notXmlPath, "<map><layer></map>");
            var notXml = RunProject(new Biome("DummyBiome"), temp.Path, "import-room", notXmlPath, "--name", "NotXml", "--output", Path.Combine(temp.Path, "notxml.json"));
            Check.Equal(1, notXml.ExitCode, "malformed XML fails");
            Check.Contains(notXml.StdErr, "not valid XML");

            // Use an exported room as the base for malformed-input mutations.
            var biome = RepresentativeRoomBiome(p);
            string tmxPath = Path.Combine(temp.Path, "rep.tmx");
            Check.Equal(0, RunProject(biome, p.Root, "export-room", "Rep", "--output", tmxPath).ExitCode, "base export");
            string validTmx = File.ReadAllText(tmxPath);

            string MutateTmx(string suffix, Action<XDocument> mutate)
            {
                var doc = XDocument.Parse(validTmx);
                mutate(doc);
                string path = Path.Combine(temp.Path, "bad-" + suffix + ".tmx");
                doc.Save(path);
                return path;
            }
            string defaultOutput = Path.Combine(temp.Path, "bad-should-not-exist.json");
            void ExpectFailure(string tmxFile, string expected, string label)
            {
                File.Delete(defaultOutput);
                var result = RunProject(biome, p.Root, "import-room", tmxFile, "--name", "Rep", "--output", defaultOutput);
                Check.Equal(1, result.ExitCode, label + " should fail: " + result.All);
                Check.Contains(result.StdErr, "Import failed:");
                Check.Contains(result.StdErr, expected, label);
                Check.False(File.Exists(defaultOutput), label + " must not write output");
            }

            ExpectFailure(MutateTmx("no-col", d => d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Remove()), "missing the required 'col' tile layer", "missing col layer");
            ExpectFailure(MutateTmx("no-lnk", d => d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "lnk").Remove()), "missing the required 'lnk' tile layer", "missing lnk layer");
            ExpectFailure(MutateTmx("csv", d =>
            {
                var data = d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Element("data")!;
                data.SetAttributeValue("encoding", "csv");
                data.RemoveNodes();
                data.Value = "0,0";
            }), "unsupported TMX encoding 'csv'", "csv encoding");
            ExpectFailure(MutateTmx("zstd", d =>
            {
                var data = d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Element("data")!;
                data.SetAttributeValue("compression", "zstd");
            }), "unsupported TMX compression 'zstd'", "zstd compression");
            ExpectFailure(MutateTmx("bad-b64", d =>
            {
                var data = d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Element("data")!;
                data.Value = "!!!not-base64!!!";
            }), "invalid base64", "bad base64");
            ExpectFailure(MutateTmx("bad-zlib", d =>
            {
                var data = d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Element("data")!;
                data.Value = Convert.ToBase64String(Encoding.UTF8.GetBytes("not zlib"));
            }), "invalid zlib-compressed data", "bad zlib");
            ExpectFailure(MutateTmx("west-mismatch", d => d.Root!.Element("properties")!.Elements("property").First(pr => (string?)pr.Attribute("name") == "west").SetAttributeValue("value", "19")), "lnk layer does not match the door zones", "lnk mismatch");
            ExpectFailure(MutateTmx("bad-mass", d => d.Root!.Element("properties")!.Elements("property").First(pr => (string?)pr.Attribute("name") == "mass").SetAttributeValue("value", "[oops")), "Map property 'mass'", "bad mass json");
            ExpectFailure(MutateTmx("bad-indoors", d => d.Root!.Element("properties")!.Elements("property").First(pr => (string?)pr.Attribute("name") == "indoors").SetAttributeValue("value", "[[1,2,3]]")), "exactly four integers", "bad indoors json");
            ExpectFailure(MutateTmx("unaligned", d => d.Root!.Descendants("object").First().SetAttributeValue("x", "25")), "not aligned to the 24 px cell grid", "unaligned marker");
            ExpectFailure(MutateTmx("bad-marker", d =>
            {
                var obj = d.Root!.Descendants("object").First();
                obj.SetAttributeValue("type", "Mystery");
                obj.SetAttributeValue("name", "Mystery");
            }), "Unsupported marker object type 'Mystery'", "unsupported marker type");
            ExpectFailure(MutateTmx("rotated", d => d.Root!.Descendants("object").First().SetAttributeValue("rotation", "90")), "rotated markers are not supported", "rotated marker");
            ExpectFailure(MutateTmx("bad-tile-size", d => d.Root!.SetAttributeValue("tilewidth", "16")), "Unsupported TMX tilewidth", "unexpected cell size");
            ExpectFailure(MutateTmx("truncated", d =>
            {
                var data = d.Root!.Elements("layer").First(l => (string?)l.Attribute("name") == "col").Element("data")!;
                data.Value = ZlibBase64([1, 2, 3, 4]);
            }), "decoded to 4 bytes", "truncated layer data");
        });

        runner.Case("cli dx: project list/inventory shows catalogs and project content and fails cleanly when invalid", () =>
        {
            using var p = new TestProject();
            var biome = DemoBiome(p);
            foreach (string command in new[] { "list", "inventory" })
            {
                var result = RunProject(biome, p.Root, command);
                Check.Equal(0, result.ExitCode, result.All);
                Check.Contains(result.StdOut, "No issues.");
                Check.Contains(result.StdOut, "TestBiome — Test Biome");
                Check.Contains(result.StdOut, "Tiles (room template cells):");
                Check.Contains(result.StdOut, "stair rising right");
                Check.Contains(result.StdOut, "Room markers:");
                Check.Contains(result.StdOut, "Examinable");
                Check.Contains(result.StdOut, "MultiPressurePlate");
                Check.Contains(result.StdOut, "Decoration objects");
                Check.Contains(result.StdOut, "picture");
                Check.Contains(result.StdOut, "moving");
                Check.Contains(result.StdOut, "drop");
                Check.Contains(result.StdOut, "Traps/hazards (explicit AddHazard");
                Check.Contains(result.StdOut, "UnstablePF");
                Check.Contains(result.StdOut, "Spikes");
                Check.Contains(result.StdOut, "LightningWall");
                Check.Contains(result.StdOut, "Physical entrance sources:");
                Check.Contains(result.StdOut, "PrisonStart");
                Check.Contains(result.StdOut, "native-verified");
                Check.Contains(result.StdOut, "Registered SDK features (BiomeFeatures.All):");
                foreach (string name in SdkDiscovery.RegisteredFeatures.Select(f => f.Name))
                    Check.Contains(result.StdOut, name);
                Check.Contains(result.StdOut, "Project content:");
                Check.Contains(result.StdOut, "rooms (3): A [24x18], B [20x16], C [20x16]");
                Check.Contains(result.StdOut, "pools (1): p: A, B, C");
                Check.Contains(result.StdOut, "ways (1): p -> p");
                Check.Contains(result.StdOut, "enemy rules (1): Zombie x1");
                Check.Contains(result.StdOut, "Stock catalog:");
                Check.Contains(result.StdOut, StockCatalog.IsAvailable ? "ids available" : "unavailable");
            }

            var broken = p.BaseBiome();
            broken.AddRoom("A", "rooms/a.json").AddPool("end", "MissingRoom").AddWay("end");
            broken.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            broken.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            var invalid = RunProject(broken, p.Root, "list");
            Check.Equal(1, invalid.ExitCode, "invalid list fails");
            Check.Contains(invalid.StdOut, "BF2104");
            Check.Contains(invalid.StdErr, "List needs a valid project.");
        });

        runner.Case("cli dx: framework CLI forwards preview, list and export-room through --project", () =>
        {
            using var temp = new TempDir();
            var created = RunCli(temp.Path, "new", "DxForward", "--output", temp.Path, "--framework-root", Fixtures.RepoRoot());
            Check.Equal(0, created.ExitCode, created.All);
            string root = Path.Combine(temp.Path, "DxForward");

            string previewDir = Path.Combine(temp.Path, "forward-preview");
            var preview = RunCli(temp.Path, "preview", "--project", root, "--seed", "3", "--seeds", "1", "--output", previewDir);
            Check.Equal(0, preview.ExitCode, preview.All);
            Check.Contains(preview.StdOut, "Preview for BF_DxForward");
            Check.True(File.Exists(Path.Combine(previewDir, "index.html")), "forwarded preview index.html");
            Check.True(File.Exists(Path.Combine(previewDir, "rooms", "Entrance.svg")), "forwarded preview room svg");
            string html = File.ReadAllText(Path.Combine(previewDir, "index.html"));
            Check.Contains(html, "BF_DxForward_Entrance");
            Check.Contains(html, "seed 3");
            Check.Contains(html, "starter.notice");
            Check.Contains(html, "beacon");

            var list = RunCli(temp.Path, "list", "--project", root);
            Check.Equal(0, list.ExitCode, list.All);
            Check.Contains(list.StdOut, "Project content:");
            Check.Contains(list.StdOut, "BF_DxForward");
            Check.Contains(list.StdOut, "rooms (4):");

            string tmx = Path.Combine(temp.Path, "Entrance.tmx");
            var export = RunCli(temp.Path, "export-room", "Entrance", "--project", root, "--output", tmx);
            Check.Equal(0, export.ExitCode, export.All);
            Check.True(File.Exists(tmx), "forwarded export-room output");
            Check.Contains(File.ReadAllText(tmx), "name=\"markers\"");
        });
    }
}
