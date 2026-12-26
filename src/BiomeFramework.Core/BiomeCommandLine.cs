using System.Security.Cryptography;
using BiomeFramework.Building;
using BiomeFramework.Game;

namespace BiomeFramework;

public static partial class BiomeCommandLine
{
    public static int Run(Biome biome, string[] args, string? defaultProjectRoot = null)
    {
        string? command = null, rootOption = null, outputOption = null, mdkRootOption = null;
        string? roomOption = null, formatOption = null, nameOption = null;
        string? stageModsOption = null, modsRootOption = null;
        int? seedOption = null;
        int seedCount = 3;
        bool compile = false, noTools = false, noVerify = false, noPackage = false, requireTools = false;
        var positionals = new List<string>();

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Option {arg} needs a value.");
                switch (arg)
                {
                    case "validate":
                    case "build":
                    case "inspect":
                    case "test":
                    case "package":
                    case "stage":
                    case "preview":
                    case "export-room":
                    case "import-room":
                    case "list":
                    case "inventory":
                        command = arg;
                        break;
                    case "--root": rootOption = Next(); break;
                    case "--output": outputOption = Next(); break;
                    case "--mdk-root": mdkRootOption = Next(); break;
                    case "--stage-mods": stageModsOption = Next(); break;
                    case "--mods-root": modsRootOption = Next(); break;
                    case "--seed": seedOption = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--seeds": seedCount = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--room": roomOption = Next(); break;
                    case "--format": formatOption = Next(); break;
                    case "--name": nameOption = Next(); break;
                    case "--compile": compile = true; break;
                    case "--no-tools": noTools = true; break;
                    case "--no-verify": noVerify = true; break;
                    case "--no-package": noPackage = true; break;
                    case "--require-tools": requireTools = true; break;
                    case "--help":
                    case "-h":
                        command = "help";
                        break;
                    default:
                        if (arg.StartsWith('-') && arg != "-")
                        {
                            Console.Error.WriteLine($"Unknown argument '{arg}'.");
                            PrintUsage();
                            return 2;
                        }
                        positionals.Add(arg);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        command ??= "help";
        if (command == "help")
        {
            PrintUsage();
            return 0;
        }
        bool takesPositional = command is "export-room" or "import-room";
        if (!takesPositional && positionals.Count > 0)
        {
            Console.Error.WriteLine($"Unknown argument '{positionals[0]}'.");
            PrintUsage();
            return 2;
        }
        if (noTools && requireTools)
        {
            Console.Error.WriteLine("--no-tools and --require-tools cannot be combined.");
            return 2;
        }
        string projectRoot = Path.GetFullPath(rootOption ?? defaultProjectRoot ?? Directory.GetCurrentDirectory());
        string outputDir = Path.GetFullPath(outputOption ?? Path.Combine(projectRoot, "build"));
        BiomeBuildOptions Options() => new() { MdkRoot = mdkRootOption, UseGameTools = !noTools, RequireGameTools = requireTools, CompileMods = compile };

        return command switch
        {
            "validate" => Validate(biome, projectRoot),
            "build" => Build(biome, projectRoot, outputDir, Options(), noPackage, stageModsOption),
            "inspect" => Inspect(biome, projectRoot, outputDir, seedOption, seedCount, roomOption),
            "preview" => Preview(biome, projectRoot,
                outputOption is null ? Path.Combine(projectRoot, "preview") : Path.GetFullPath(outputOption), seedOption, seedCount),
            "export-room" => ExportRoom(biome, projectRoot, positionals, formatOption, outputOption),
            "import-room" => ImportRoom(projectRoot, positionals, nameOption, outputOption),
            "test" => SelfTest(biome, projectRoot),
            "package" => Package(biome, projectRoot, outputDir, Options(), noVerify, stageModsOption),
            "stage" => Stage(outputDir, modsRootOption),
            "list" or "inventory" => ListInventory(biome, projectRoot),
            _ => 2,
        };
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
Usage: <biome project> <command> [options]
       (from the SDK root: biome new <Name> | biome <command> --project <dir>)

Commands:
  validate            Validate names, rooms, assets, links, enemies and the room graph
  build               Validate and build layout/, plan/, game data, exported mods and a package zip
  inspect             Print the validated biome, pools, ways, sample runs and build status
  preview             Write an offline HTML/SVG/ASCII preview report under preview/
  export-room         Export an authored room to Tiled 1.4 TMX or canonical room JSON
  import-room         Import a Tiled TMX room into a room template JSON file
  list, inventory     List supported tiles, markers, decorations, entrances, features and project content
  test                Run offline self-checks (validation, determinism, reproducible offline build)
  package             Build, write a reproducible dist/<BiomeId>-<Version>.zip and verify a second build
  stage               Copy built mod folders into a DCCM mods directory and generate the content-only
                      modinfo.json with the installed pak's absolute path

Options:
  --root <dir>        Project folder containing rooms/ and assets/ (default: current directory)
  --output <path>     Build output folder for build/package/stage; preview folder for preview;
                      output file for export-room/import-room (defaults: build/, preview/, stdout or rooms/<Name>.json)
  --mdk-root <dir>    Dead Cells Core Modding MDK root (default: DCCM_MDK_ROOT)
  --compile           Also compile the exported mod DLLs with dotnet (needs the local game + MDK)
  --no-tools          Do not run DCCMTool (skip room and picture .pak files)
  --require-tools     Fail if DCCMTool is unavailable instead of skipping .pak files
  --no-package        For build: do not write dist/<BiomeId>-<Version>.zip
  --no-verify         For package: skip the second build that proves reproducibility
  --stage-mods <dir>  For build/package: after building, also stage mod folders into this DCCM mods directory
                      and write the content modinfo.json with the installed pak's absolute path
  --mods-root <dir>   For stage: DCCM mods directory that receives the staged mod folders and descriptor
  --seed <n>          For inspect/preview: use this seed (inspect prints it; preview renders only this seed)
  --seeds <n>         For inspect/preview: use seeds 0..n-1 (default 3)
  --room <name>       For inspect: also print detailed geometry, markers and placements for this room
  --format <fmt>      For export-room: tmx (default) or json
  --name <RoomName>   For import-room: room name used for the default output rooms/<RoomName>.json
""");
    }

    private static int Validate(Biome biome, string projectRoot)
    {
        var resolution = BiomeResolver.Resolve(biome, projectRoot);
        var report = resolution.Report;
        PrintReport(report);
        if (report.IsValid && resolution.Resolved is { } resolved)
        {
            var table = biome.BuildWayTable();
            Console.WriteLine($"{biome.Id} is valid: {resolved.Rooms.Count} room(s), {table.Ways.Length} way(s), {resolved.Variety:N0} run(s).");
        }
        return report.IsValid ? 0 : 1;
    }

    private static void PrintReport(ValidationReport report)
    {
        if (report.Issues.Count == 0)
        {
            Console.WriteLine("No issues.");
            return;
        }
        foreach (var issue in report.Issues) Console.WriteLine(issue.ToString());
        Console.WriteLine($"{report.ErrorCount} error(s), {report.WarningCount} warning(s).");
    }

    private static int Build(Biome biome, string projectRoot, string outputDir, BiomeBuildOptions options, bool noPackage, string? stageMods = null)
    {
        BiomeBuildResult result;
        try
        {
            result = BiomeCompiler.Build(biome, projectRoot, outputDir, options);
        }
        catch (BiomeBuildException ex)
        {
            Console.Error.WriteLine("Build failed: " + ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Build failed: could not write build output: {ex.Message}");
            return 1;
        }
        PrintReport(result.Report);
        if (!result.Success)
        {
            Console.Error.WriteLine("Build failed: fix the validation errors above. No build files were written.");
            return 1;
        }
        int written = Directory.Exists(result.OutputDirectory!) ? Directory.GetFiles(result.OutputDirectory!, "*", SearchOption.AllDirectories).Length : 0;
        Console.WriteLine($"Built {biome.Id} into {result.OutputDirectory}");
        Console.WriteLine($"  files: {written}; paks: {(result.PaksBuilt ? "built" : "not built")}; mod DLLs: {(result.ModsCompiled ? "compiled" : "not compiled")}");
        Console.WriteLine($"  manifest sha256: {result.ManifestSha256}");
        foreach (var note in result.Notes) Console.WriteLine("  note: " + note);
        if (stageMods is not null && !TryStage(stageMods, result.OutputDirectory!)) return 1;
        if (noPackage)
        {
            Console.WriteLine("Package: skipped (--no-package)");
            return 0;
        }
        try
        {
            byte[] zip = BiomePackager.ZipBuildDirectory(result.OutputDirectory!);
            string zipPath = Path.Combine(projectRoot, "dist", $"{biome.Id}-{biome.ModVersion}.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            File.WriteAllBytes(zipPath, zip);
            Console.WriteLine($"Package: {zipPath}");
            Console.WriteLine($"  size: {zip.Length} bytes; sha256: {DeterministicZip.Sha256(zip)}");
            Console.WriteLine("  reproducibility: run `package` to verify a second build is byte-identical");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Package failed: build succeeded, but the package zip could not be written: {ex.Message}");
            return 1;
        }
        return 0;
    }

    private static int Inspect(Biome biome, string projectRoot, string outputDir, int? seed, int seedCount, string? roomName = null)
    {
        var compiled = BiomeCompiler.CreateFiles(biome, projectRoot);
        PrintReport(compiled.Report);
        if (!compiled.Report.IsValid || compiled.Resolved is null || compiled.Files is null)
        {
            Console.Error.WriteLine("Inspect needs a valid project.");
            return 1;
        }
        var r = compiled.Resolved;
        var preview = BuildPreviewModel(biome, r, compiled.Files);
        if (roomName is not null && !r.RoomByName.ContainsKey(roomName))
        {
            Console.Error.WriteLine($"Unknown room '{roomName}'. Available rooms: {string.Join(", ", r.Rooms.Select(x => x.Name))}.");
            return 1;
        }
        Console.WriteLine();
        Console.WriteLine($"{biome.Id} — {biome.DisplayName}");
        Console.WriteLine($"  passage: {biome.PassageId} ({biome.EffectivePassageName})");
        Console.WriteLine($"  entrance: {biome.EffectiveEntranceSource}  ->  exit: {biome.Exit}");
        Console.WriteLine(biome.Entrance is null
            ? "  entrance mode: logical (CDB edge only; no physical door adapter)"
            : $"  entrance mode: physical via {biome.Entrance.SourceLevel} adapter -> {biome.Entrance.Destination ?? biome.PassageId} (uid {biome.EntranceUid}, colour #{biome.EntranceColor:X6}, condition {biome.Entrance.Condition})");
        if (biome.PhysicalEntrances.Count > 1)
            Console.WriteLine("  entrances: " + string.Join(", ", biome.PhysicalEntrances.Select(e =>
                $"{e.SourceLevel} -> {e.Destination ?? biome.PassageId} (uid {biome.EntranceUidFor(e)}, colour #{e.ExitColor:X6}, condition {e.Condition})")));
        if (biome.HasCustomPassageServices)
            Console.WriteLine("  passage services: " + (biome.ResolvePassageServices().Count == 0
                ? "(direct entrance -> exit)"
                : string.Join(" -> ", biome.ResolvePassageServices().Select(s => $"{s.Template} [{s.Id}]"))));
        else
            Console.WriteLine($"  passage services (default): {string.Join(" -> ", PassageServiceCatalog.Defaults.Select(s => s.Template))}");
        var wayTable = biome.BuildWayTable();
        Console.WriteLine($"  room prefix: {biome.RoomPrefix}   pictures folder: {biome.PicturesFolder}");
        Console.WriteLine($"  rooms: {r.Rooms.Count}; ways: {wayTable.Ways.Length}; variety: {r.Variety:N0}");
        Console.WriteLine();
        Console.WriteLine("Rooms:");
        foreach (var room in r.Rooms)
        {
            int stairs = room.Collision.Count(v => v is 6 or 7), ladders = room.Collision.Count(v => v == 3);
            int lifts = room.Markers.Count(m => m.Type == "Elevator"), planks = room.Markers.Count(m => m.Type == "UnstablePF");
            string features = (stairs > 0 ? $" stairs {stairs}" : "") + (ladders > 0 ? $" ladders {ladders}" : "") +
                              (lifts > 0 ? $" lifts {lifts}" : "") + (planks > 0 ? $" planks {planks}" : "");
            int pictureCount = preview.ByName.TryGetValue(room.Name, out var previewRoom)
                ? previewRoom.Pictures.Count
                : room.Pictures.Count + room.Indoors.Length;
            Console.WriteLine($"  {room.Name,-12} {room.Id,-28} {room.Width}x{room.Height}  doors W{room.West}/E{room.East}  markers {room.Markers.Length}  pictures {pictureCount}  moving {room.Moving.Count}  drops {room.Drops.Count}{features}  [{room.TemplatePath}]");
        }
        Console.WriteLine("Pools:");
        foreach (var pool in wayTable.Pools) Console.WriteLine($"  {pool.Key}: {string.Join(", ", pool.Value)}");
        Console.WriteLine("Ways:");
        foreach (var way in wayTable.Ways) Console.WriteLine("  " + string.Join(" -> ", way));
        Console.WriteLine();
        Console.WriteLine("Selected runs:");
        if (seed is { } single)
        {
            PrintSelection(biome, single);
        }
        else
        {
            for (int i = 0; i < Math.Max(1, seedCount); i++) PrintSelection(biome, i);
        }
        Console.WriteLine();
        Console.WriteLine($"Enemies (planning estimate only, not native spawn distribution): density {biome.MobDensity:0.##}; catalog {biome.EnemyCatalog ?? "(none)"}");
        if (r.EnemyEstimate is { } est)
            Console.WriteLine($"  {est.LevelsSimulated} simulated levels (6 difficulties x 8 orders/way): total {est.MinTotal}–{est.MaxTotal}, mean {est.MeanTotal:0.0}, max in one room {est.MaxInRoom}");
        foreach (var enemy in biome.Enemies)
        {
            string extra = "";
            if (r.EnemyEstimate is { } e && e.MeanByKind.TryGetValue(enemy.Mob, out double mean))
                extra = $"  -> mean {mean:0.0}/level, absent {e.AbsenceRateByKind.GetValueOrDefault(enemy.Mob) * 100:0}% of eligible runs";
            Console.WriteLine($"  {enemy.Mob} x{enemy.QuantityFactor:0.##}  minCombatRoomsBefore {enemy.MinCombatRoomsBefore}  difficulty {enemy.MinDifficulty}..{(enemy.MaxDifficulty?.ToString() ?? "5")}" +
                              (enemy.MaxCombatRoomsBefore is { } max ? $"  maxCombatRoomsBefore {max}" : "") +
                              (enemy.PackSize is { } pack ? $"  pack {pack[0]}..{pack[1]}" : "") + extra);
        }
        Console.WriteLine();
        Console.WriteLine($"Artwork: floor pattern {r.FloorPattern.Width}x{r.FloorPattern.Height}; sky {r.SkyImage.Width}x{r.SkyImage.Height}; background layers {r.Layers.Count}; pictures {r.Pictures.Count}; moving {r.Moving.Count}; drops {r.Drops.Count}; atlas 2048x2048 in plan");
        Console.WriteLine($"Texts: {biome.Texts.Count}");
        string manifestPath = Path.Combine(outputDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifestPath))).ToLowerInvariant();
            Console.WriteLine($"Build output: {outputDir} (manifest sha256 {hash})");
        }
        else
        {
            Console.WriteLine("Build output: not built yet (run build)");
        }
        if (roomName is not null)
        {
            Console.WriteLine();
            PrintRoomDetails(preview.ByName[roomName]);
        }
        return 0;
    }

    private static void PrintRoomDetails(PreviewRoom preview)
    {
        var room = preview.Room;
        Console.WriteLine($"Room {room.Name} ({room.Id}) — {room.Width}x{room.Height}, doors W{room.West}/E{room.East}, template {room.TemplatePath}");
        int stone = room.Collision.Count(v => v == 1), thin = room.Collision.Count(v => v == 2), ladders = room.Collision.Count(v => v == 3);
        int stairs = room.Collision.Count(v => v is 6 or 7);
        Console.WriteLine($"  cells: stone {stone}, thin floor {thin}, ladder {ladders}, stairs {stairs}; markers {preview.Markers.Count}; pictures {preview.Pictures.Count}; moving {room.Moving.Count}; drops {room.Drops.Count}");
        Console.WriteLine(room.Indoors.Length == 0
            ? "  indoors: none"
            : "  indoors: " + string.Join(" ", room.Indoors.Select(b => $"[{b.X0},{b.Y0},{b.X1},{b.Y1}]")));
        Console.WriteLine(room.Mass is null ? "  mass: none" : $"  mass: [{room.Mass[0]}, {room.Mass[1]}]");
        Console.WriteLine("  markers:");
        if (preview.Markers.Count == 0) Console.WriteLine("    (none)");
        foreach (var marker in preview.Markers)
            Console.WriteLine($"    {DescribeMarker(marker)}");
        Console.WriteLine("  pictures:");
        if (preview.Pictures.Count == 0) Console.WriteLine("    (none)");
        foreach (var p in preview.Pictures)
            Console.WriteLine($"    {DescribePicture(p)}");
        Console.WriteLine("  moving:");
        if (room.Moving.Count == 0) Console.WriteLine("    (none)");
        foreach (var m in room.Moving)
            Console.WriteLine($"    {m.Moving?.Name ?? "?"} at ({m.X},{m.Y}) frame {m.Moving?.FrameWidth ?? 0}x{m.Moving?.FrameHeight ?? 0}px depth {m.Depth}");
        Console.WriteLine("  drops:");
        if (room.Drops.Count == 0) Console.WriteLine("    (none)");
        foreach (var d in room.Drops)
            Console.WriteLine($"    {d.Drop?.Name ?? "?"} centre x {d.X}, y {d.Y}, wide {d.Wide}px, fall {d.Fall}px, count {d.Count}, over {d.Seconds:0.##}s");
        string featureText = RenderRoomFeatureText(preview, "    ", "  ");
        if (featureText.Length > 0) Console.Write(featureText);
        Console.WriteLine("  map:");
        Console.WriteLine(RoomAscii(room));
    }

    private static string DescribeMarker(ResolvedMarker marker)
    {
        string props = marker.Properties.Count == 0 ? "" : "  properties: " + string.Join(", ", marker.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        return $"{marker.Type} at ({marker.X},{marker.Y}) size {marker.W}x{marker.H}{props}";
    }

    private static int ListInventory(Biome biome, string projectRoot)
    {
        var compiled = BiomeCompiler.CreateFiles(biome, projectRoot);
        PrintReport(compiled.Report);
        if (!compiled.Report.IsValid || compiled.Resolved is null)
        {
            Console.Error.WriteLine("List needs a valid project.");
            return 1;
        }
        var r = compiled.Resolved;
        Console.WriteLine();
        Console.WriteLine($"{biome.Id} — {biome.DisplayName}");
        Console.WriteLine("Tiles (room template cells):");
        foreach (var tile in SdkDiscovery.RoomTiles)
            Console.WriteLine($"  {tile.Symbol,-3} {tile.Name,-18} {tile.Description}");
        Console.WriteLine("Room markers:");
        foreach (var marker in SdkDiscovery.RoomMarkers)
            Console.WriteLine($"  {marker.Type,-20} {marker.Purpose}");
        Console.WriteLine("Decoration objects (placed with PlacePicture/PlaceMoving/PlaceDrop):");
        Console.WriteLine("  picture             still sprite placed at pixel coordinates or floor-anchored");
        Console.WriteLine("  moving              animated sprite strip/sheet placed at pixel coordinates");
        Console.WriteLine("  drop                falling particle emitter (centre x, y, wide, fall, count, seconds)");
        Console.WriteLine("Traps/hazards (explicit AddHazard or procedural AddHazardRule):");
        foreach (var trap in SdkDiscovery.Traps)
            Console.WriteLine($"  {trap.Marker,-18} {trap.Purpose} ({trap.Restrictions})");
        Console.WriteLine("Physical entrance sources:");
        foreach (var source in SdkDiscovery.EntranceSources)
            Console.WriteLine($"  {source.Id,-18} {source.LevelName,-28} {source.Verification}");
        Console.WriteLine("Registered SDK features (BiomeFeatures.All):");
        var features = SdkDiscovery.RegisteredFeatures;
        if (features.Count == 0) Console.WriteLine("  (none registered)");
        foreach (var f in features)
            Console.WriteLine($"  {f.Name,-24} {f.TypeName} ({(f.Validates ? "validates" : "no validation")}, {(f.EmitsArtifacts ? "emits artifacts" : "no artifacts")})");
        var wayTable = biome.BuildWayTable();
        Console.WriteLine("Project content:");
        Console.WriteLine($"  rooms ({r.Rooms.Count}): {string.Join(", ", r.Rooms.Select(x => $"{x.Name} [{x.Width}x{x.Height}]"))}");
        Console.WriteLine($"  pools ({wayTable.Pools.Count}): {string.Join("; ", wayTable.Pools.Select(p => $"{p.Key}: {string.Join(", ", p.Value)}"))}");
        Console.WriteLine($"  ways ({wayTable.Ways.Length}): {string.Join("; ", wayTable.Ways.Select(w => string.Join(" -> ", w)))}");
        Console.WriteLine($"  enemy rules ({biome.Enemies.Count}): {string.Join(", ", biome.Enemies.Select(e => $"{e.Mob} x{e.QuantityFactor:0.##}"))}");
        Console.WriteLine($"  texts: {biome.Texts.Count}; assets: pictures {biome.Pictures.Count}, moving {biome.Moving.Count}, drops {biome.Drops.Count}; placements: {biome.Placements.Count}; extra layers: {biome.ExtraLayers.Count}");
        Console.WriteLine("Stock catalog: " + (StockCatalog.IsAvailable
            ? $"{StockCatalog.LevelIds.Count} level/passage ids available"
            : "unavailable: " + StockCatalog.AvailabilityError));
        return 0;
    }

    private static void PrintSelection(Biome biome, int seed)
    {
        var selection = biome.Select(seed);
        Console.WriteLine($"  seed {seed}: way [{string.Join(", ", selection.Way)}] -> {string.Join(" -> ", selection.Rooms)}");
    }

    private static int SelfTest(Biome biome, string projectRoot)
    {
        var failures = new List<string>();
        void Check(bool ok, string name)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (!ok) failures.Add(name);
        }

        var first = BiomeCompiler.CreateFiles(biome, projectRoot);
        Check(first.Report.IsValid, "project validates");
        if (!first.Report.IsValid || first.Files is null)
        {
            PrintReport(first.Report);
            Console.WriteLine($"{failures.Count} self-check(s) failed.");
            return 1;
        }
        var second = BiomeCompiler.CreateFiles(biome, projectRoot);
        Check(second.Files is not null && SameFiles(first.Files, second.Files), "two in-memory builds are byte-identical");

        var table = biome.BuildWayTable();
        bool deterministic = true, poolsMatch = true, noRepeats = true;
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        for (int seed = 0; seed < 200; seed++)
        {
            var a = biome.Select(seed);
            var b = biome.Select(seed);
            if (!a.Rooms.SequenceEqual(b.Rooms) || !a.Way.SequenceEqual(b.Way)) deterministic = false;
            if (a.Rooms.Distinct(StringComparer.Ordinal).Count() != a.Rooms.Length) noRepeats = false;
            for (int i = 0; i < a.Rooms.Length; i++)
            {
                string poolName = a.Way[i];
                string roomName = a.Rooms[i].StartsWith(biome.RoomPrefix, StringComparison.Ordinal) ? a.Rooms[i][biome.RoomPrefix.Length..] : a.Rooms[i];
                if (!table.Pools.TryGetValue(poolName, out var pool) || !pool.Contains(roomName)) poolsMatch = false;
            }
            distinct.Add(string.Join(" ", a.Rooms));
        }
        Check(deterministic, "same seed selects the same run for 200 seeds");
        Check(poolsMatch && noRepeats, "selected rooms respect pools and never repeat in a run");
        Check(biome.Variety() == 1 ? distinct.Count == 1 : distinct.Count > 1, "seeds produce more than one run when variety > 1");

        string temp = Path.Combine(Path.GetTempPath(), "bf-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = new BiomeBuildOptions { UseGameTools = false, CompileMods = false };
            var a = BiomeCompiler.Build(biome, projectRoot, Path.Combine(temp, "a"), options);
            var b = BiomeCompiler.Build(biome, projectRoot, Path.Combine(temp, "b"), options);
            Check(a.Success && b.Success, "offline build to disk succeeds");
            Check(a.Success && b.Success && a.ManifestSha256 == b.ManifestSha256, "two offline builds produce the same manifest");
            if (a.Success && b.Success)
            {
                var ha = TreeHashes(Path.Combine(temp, "a"));
                var hb = TreeHashes(Path.Combine(temp, "b"));
                Check(ha.Count == hb.Count && ha.All(kv => hb.TryGetValue(kv.Key, out var other) && other == kv.Value), "two offline build directories are byte-identical");
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
        if (first.Report.HasWarnings) Console.WriteLine($"Note: {first.Report.WarningCount} validation warning(s); see validate.");
        Console.WriteLine(failures.Count == 0 ? "All self-checks passed." : $"{failures.Count} self-check(s) failed.");
        return failures.Count == 0 ? 0 : 1;
    }

    private static int Package(Biome biome, string projectRoot, string outputDir, BiomeBuildOptions options, bool noVerify, string? stageMods = null)
    {
        string zipPath = Path.Combine(projectRoot, "dist", $"{biome.Id}-{biome.ModVersion}.zip");
        string temp = Path.Combine(Path.GetTempPath(), "bf-package-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = BiomeCompiler.Build(biome, projectRoot, outputDir, options);
            if (!first.Success)
            {
                PrintReport(first.Report);
                Console.Error.WriteLine("Package failed: validation or build errors above.");
                return 1;
            }
            byte[] firstZip = BiomePackager.ZipBuildDirectory(first.OutputDirectory!);
            bool reproducible = true;
            if (!noVerify)
            {
                var second = BiomeCompiler.Build(biome, projectRoot, temp, options);
                if (!second.Success)
                {
                    PrintReport(second.Report);
                    Console.Error.WriteLine("Package verification build failed.");
                    return 1;
                }
                byte[] secondZip = BiomePackager.ZipBuildDirectory(second.OutputDirectory!);
                reproducible = firstZip.AsSpan().SequenceEqual(secondZip);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            File.WriteAllBytes(zipPath, firstZip);
            PrintReport(first.Report);
            Console.WriteLine($"Built {biome.Id} into {first.OutputDirectory}");
            Console.WriteLine($"  paks: {(first.PaksBuilt ? "built" : "not built")}; mod DLLs: {(first.ModsCompiled ? "compiled" : "not compiled")}");
            foreach (var note in first.Notes) Console.WriteLine("  note: " + note);
            Console.WriteLine($"Package: {zipPath}");
            Console.WriteLine($"  size: {firstZip.Length} bytes; sha256: {DeterministicZip.Sha256(firstZip)}");
            Console.WriteLine($"  reproducible second build: {(noVerify ? "not checked (--no-verify)" : reproducible ? "yes" : "NO")}");
            if (stageMods is not null && !TryStage(stageMods, first.OutputDirectory!)) return 1;
            return reproducible ? 0 : 1;
        }
        catch (BiomeBuildException ex)
        {
            Console.Error.WriteLine("Package failed: " + ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Package failed: could not write package: {ex.Message}");
            return 1;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static int Stage(string buildDirectory, string? modsRoot)
    {
        if (string.IsNullOrWhiteSpace(modsRoot))
        {
            Console.Error.WriteLine("stage needs --mods-root <DCCM mods directory>.");
            return 2;
        }
        return TryStage(modsRoot, buildDirectory) ? 0 : 1;
    }

    private static bool TryStage(string modsRoot, string buildDirectory)
    {
        try
        {
            var staged = BiomeStager.Stage(buildDirectory, modsRoot);
            Console.WriteLine($"Staged mods into {staged.ModsDirectory}");
            Console.WriteLine($"  playable: {staged.PlayableDirectory}");
            Console.WriteLine($"  environment: {staged.EnvironmentDirectory}");
            Console.WriteLine($"  content: {staged.ContentDirectory}");
            Console.WriteLine($"  content descriptor: {staged.ContentModInfoPath}");
            Console.WriteLine($"  content paks: {staged.ContentPakPath}");
            return true;
        }
        catch (BiomeBuildException ex)
        {
            Console.Error.WriteLine("Stage failed: " + ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Stage failed: could not write staged mods: {ex.Message}");
            return false;
        }
    }

    private static bool SameFiles(IReadOnlyDictionary<string, byte[]> a, IReadOnlyDictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var bytes) && bytes.AsSpan().SequenceEqual(kv.Value));

    private static SortedDictionary<string, string> TreeHashes(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            result[relative] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        }
        return result;
    }
}
