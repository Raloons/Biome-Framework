using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Playable;
using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework.Tests;

public static class ProceduralRoomTests
{
    private static Biome ProceduralBiome(TestProject p, RoomGeneration generation, string name = "Combat", Action<Biome>? configure = null)
    {
        var biome = p.BaseBiome();
        biome.AddProceduralRoom(name, generation);
        biome.AddPool("p", name);
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure?.Invoke(biome);
        return biome;
    }

    private static Biome HybridBiome(TestProject p, HybridRoomGeneration generation, string basePath = "rooms/hall.json", string name = "Hall", Action<Biome>? configure = null)
    {
        var biome = p.BaseBiome();
        biome.AddHybridRoom(name, basePath, generation);
        biome.AddPool("p", name);
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        biome.AddText("hybrid.notice", "Hybrid Notice", "Authored landmark text.");
        configure?.Invoke(biome);
        return biome;
    }

    private static string HybridBaseJson(bool marker = true, bool disconnected = false)
    {
        const int w = 44, h = 22;
        var g = Enumerable.Range(0, h).Select(_ => new string('.', w).ToCharArray()).ToArray();
        for (int y = 14; y < h; y++) for (int x = 0; x < w; x++) g[y][x] = '#';
        if (disconnected)
        {
            for (int y = 0; y <= 13; y++) { g[y][21] = '#'; g[y][22] = '#'; }
        }
        else
        {
            for (int x = 12; x < 17; x++) g[11][x] = '='; // authored platform 3 rows above the floor
        }
        var markers = marker
            ? new object[]
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "Examinable", ["x"] = 24, ["y"] = 13, ["w"] = 1, ["h"] = 1,
                    ["properties"] = new Dictionary<string, string> { ["customId"] = "hybrid.notice" },
                },
            }
            : [];
        var doc = new Dictionary<string, object?>
        {
            ["width"] = w, ["height"] = h, ["west"] = 14, ["east"] = 14,
            ["rows"] = g.Select(r => new string(r)).ToArray(),
            ["markers"] = markers,
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static string StairBaseJson()
    {
        const int w = 44, h = 24, leftFloor = 18, rightFloor = 12, n = 6, start = 14;
        var g = Enumerable.Range(0, h).Select(_ => new string('.', w).ToCharArray()).ToArray();
        for (int i = 0; i < n; i++)
        {
            int x = start + i, y = leftFloor - 1 - i;
            g[y][x] = '/';
            for (int yy = y + 1; yy < h; yy++) g[yy][x] = '#';
        }
        for (int x = 0; x < start; x++) for (int y = leftFloor; y < h; y++) g[y][x] = '#';
        for (int x = start + n; x < w; x++) for (int y = rightFloor; y < h; y++) g[y][x] = '#';
        var markers = new object[]
        {
            new Dictionary<string, object?>
            {
                ["type"] = "Examinable", ["x"] = 30, ["y"] = 11, ["w"] = 1, ["h"] = 1,
                ["properties"] = new Dictionary<string, string> { ["customId"] = "stairs.notice" },
            },
        };
        var doc = new Dictionary<string, object?>
        {
            ["width"] = w, ["height"] = h, ["west"] = leftFloor, ["east"] = rightFloor,
            ["rows"] = g.Select(r => new string(r)).ToArray(),
            ["markers"] = markers,
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n";
    }

    private static HybridRoomGeneration HybridGeneration(double variation = 0.9, int variants = 4, int maxAttempts = 32) => new()
    {
        Variation = variation,
        Variants = variants,
        MinFeatures = variation > 0 ? 1 : 0,
        MaxFeatures = 4,
        MinPlatformLength = 3,
        MaxPlatformLength = 6,
        MaxAttempts = maxAttempts,
        Procedural = [new RoomRegion(10, 3, 26, 9)],
        FixedGeometry = [new RoomRegion(0, 14, 44, 8)],
        ReservedEmpty = [new RoomRegion(37, 5, 3, 3)],
        ProtectedLandmarks = [new RoomRegion(23, 12, 3, 2)],
        MandatoryAccessPoints = [new RoomRegion(20, 14, 2, 1)],
        CandidateObjectPlacement = [new RoomRegion(30, 12, 4, 2)],
        Excluded = [new RoomRegion(10, 2, 6, 2)],
    };

    private static char[][] Grid(RoomTemplate t) => t.Rows.Select(r => r.ToCharArray()).ToArray();

    private static string GridHash(RoomTemplate t) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", t.Rows)))).ToLowerInvariant();

    private static void AssertRoomShape(RoomTemplate t, string label)
    {
        int w = t.Width, h = t.Height;
        Check.True(w is >= 16 and <= 200 && h is >= 16 and <= 200, $"{label}: size {w} x {h}");
        Check.Equal(h, t.Rows.Length, label + " row count");
        foreach (string row in t.Rows) Check.Equal(w, row.Length, label + " row width");
        var g = Grid(t);
        Check.True(t.West >= 5 && t.West < h, label + " west floor row");
        Check.True(t.East >= 5 && t.East < h, label + " east floor row");

        void Door(int floor, bool west)
        {
            int floorStart = west ? 0 : w - 8, openStart = west ? 0 : w - 5, edge = west ? 0 : w - 1;
            for (int x = floorStart; x < floorStart + 8; x++) Check.Equal('#', g[floor][x], $"{label}: door floor x={x}");
            for (int y = floor - 5; y < floor; y++)
                for (int x = openStart; x < openStart + 5; x++)
                    Check.Equal('.', g[y][x], $"{label}: door opening ({x},{y})");
            for (int y = floor; y < h; y++) Check.Equal('#', g[y][edge], $"{label}: boundary below door y={y}");
        }
        Door(t.West, true);
        Door(t.East, false);
        for (int x = 0; x < w; x++) Check.Equal('#', g[h - 1][x], $"{label}: bottom row x={x}");
        for (int y = 1; y < h; y++)
            for (int x = 0; x < w; x++)
                Check.False(g[y][x] == '#' && g[y - 1][x] == '=', $"{label}: thin floor directly above stone at ({x},{y - 1})");

        var report = ProceduralRoomGenerator.ValidateTemplate(t, label);
        Check.True(report.IsValid, $"{label}: offline validator rejected generated room:\n{report.Format()}");
    }

    private static string BaseCdb()
    {
        JsonArray Donors() =>
        [
            new JsonObject { ["level"] = "PrisonStart", ["mobDensity"] = 0.4, ["enemyHealth"] = 2 },
            new JsonObject { ["level"] = "OtherLevel", ["mobDensity"] = 1.0 },
        ];
        var difficulties = new JsonArray();
        foreach (string parent in Projection.Parents)
            difficulties.Add(new JsonObject { ["id"] = parent, ["levelSettings"] = Donors() });
        var levels = new JsonArray(
            new JsonObject
            {
                ["id"] = "PrisonStart", ["name"] = "Prison Start", ["biome"] = "PrisonStart",
                ["nextLevels"] = new JsonArray(new JsonObject { ["gates"] = 0, ["level"] = "T_Courtyard" }),
            },
            new JsonObject { ["id"] = "T_Courtyard", ["name"] = "Courtyard", ["biome"] = "PrisonStart", ["nextLevels"] = new JsonArray() });
        return new JsonObject
        {
            ["sheets"] = new JsonArray(
                new JsonObject { ["name"] = "level", ["separators"] = new JsonArray(0, 2), ["lines"] = levels },
                new JsonObject
                {
                    ["name"] = "room", ["separators"] = new JsonArray(0, 1),
                    ["lines"] = new JsonArray(new JsonObject { ["id"] = "StockRoom", ["type"] = "Combat", ["active"] = false, ["flags"] = 4 }),
                },
                new JsonObject { ["name"] = "difficulty", ["separators"] = new JsonArray(0, 6), ["lines"] = difficulties }),
        }.ToJsonString();
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("procedural: default rules validate clean, compile deterministic variant rows and metadata", () =>
        {
            using var p = new TestProject();
            var biome = ProceduralBiome(p, new RoomGeneration());
            var report = biome.Validate(p.Root);
            Fixtures.Clean(report);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null && compiled.Resolved is not null, compiled.Report.Format());
            var files = compiled.Files!;
            var resolved = compiled.Resolved!;
            string prefix = biome.RoomPrefix + "Combat";
            Check.SequenceEqual([prefix, prefix + "__v1", prefix + "__v2"], resolved.RoomVariants[prefix], "three variant row ids");
            Check.SequenceEqual(resolved.RoomVariants[prefix], biome.VariantRoomIds("Combat"), "public variant id list");
            Check.SequenceEqual([biome.RoomPrefix + "A"], new Biome("TestBiome").AddRoom("A", "rooms/a.json").VariantRoomIds("A"), "authored room variant list");

            var seeds = new HashSet<int>();
            for (int i = 0; i < 3; i++)
            {
                string variantName = Biome.VariantRoomName("Combat", i);
                string variantId = biome.RoomPrefix + variantName;
                var room = resolved.RoomByName[variantName];
                Check.Equal(variantId, room.Id, "variant id");
                Check.Equal(i, room.VariantIndex, "variant index metadata");
                Check.Equal(GeneratedRoomKind.Procedural, room.GeneratedKind, "generated kind");
                Check.Equal("Combat", room.LogicalRoomName, "logical name metadata");
                Check.True(seeds.Add(room.GenerationSeed), "variant seeds are distinct");
                Check.True(files.ContainsKey($"mods/playable/rooms/{variantId}.json"), "room row " + variantId);
                Check.True(files.ContainsKey($"game/rooms/tmx/Common/{variantId}.tmx"), "tmx " + variantId);
                Check.True(files.ContainsKey($"game/rooms/data.cdb_/room/{variantId}.json"), "cdb room row " + variantId);
                Check.True(files.ContainsKey($"layout/{variantName}.txt"), "layout " + variantName);
                using var plan = JsonDocument.Parse(files["plan/biome-plan.json"]);
                var planRoom = plan.RootElement.GetProperty("rooms").GetProperty(variantId);
                Check.Equal(room.Width, planRoom.GetProperty("width").GetInt32(), "plan width");
                var preview = biome.PreviewProceduralRoom("Combat", i);
                AssertRoomShape(preview, variantName);
                for (int y = 0; y < room.Height; y++)
                    for (int x = 0; x < room.Width; x++)
                    {
                        char expected = room.Collision[y * room.Width + x] switch { 0 => '.', 1 => '#', 2 => '=', 3 => 'H', 6 => '/', 7 => '\\', _ => '?' };
                        Check.Equal(preview.Rows[y][x], expected, $"preview matches resolved variant {variantName} at ({x},{y})");
                    }
            }

            Check.True(files.ContainsKey("mods/playable/room-variants.json"), "variant map emitted");
            var variants = RoomVariants.Parse(Encoding.UTF8.GetString(files["mods/playable/room-variants.json"]));
            Check.SequenceEqual(resolved.RoomVariants[prefix], variants.Rooms[prefix], "variant map content");
            Check.Contains(Encoding.UTF8.GetString(files["mods/playable/" + biome.PlayableModName + ".csproj"]), "room-variants.json", "playable project embeds variant map");
            using var generation = JsonDocument.Parse(files["generation.json"]);
            var geometry = generation.RootElement.GetProperty("geometry");
            Check.Equal(1, geometry.GetArrayLength(), "geometry summary group");
            Check.Equal("procedural", geometry[0].GetProperty("kind").GetString(), "geometry kind");
            Check.Equal(3, geometry[0].GetProperty("variants").GetArrayLength(), "geometry variants");
            using var layout = JsonDocument.Parse(files["layout/rooms.json"]);
            Check.Equal(3, layout.RootElement.GetProperty("rooms").EnumerateObject().Count(), "layout includes variants");
            Fixtures.Clean(biome.Validate(p.Root));
        });

        runner.Case("procedural: seeds are stable input-derived, same seed/rules identical, visual settings ignored", () =>
        {
            var g = new RoomGeneration { Variants = 4, Salt = "campaign" };
            int seed0 = ProceduralRoomGenerator.VariantSeed("TestBiome", "Combat", 0, g.Salt);
            Check.Equal(seed0, ProceduralRoomGenerator.VariantSeed("TestBiome", "Combat", 0, g.Salt), "same inputs same seed");
            Check.True(seed0 != ProceduralRoomGenerator.VariantSeed("TestBiome", "Combat", 1, g.Salt), "variant index changes seed");
            Check.True(seed0 != ProceduralRoomGenerator.VariantSeed("OtherBiome", "Combat", 0, g.Salt), "biome id changes seed");
            Check.True(seed0 != ProceduralRoomGenerator.VariantSeed("TestBiome", "Other", 0, g.Salt), "room name changes seed");
            Check.True(seed0 != ProceduralRoomGenerator.VariantSeed("TestBiome", "Combat", 0, "other-salt"), "salt changes seed");

            using var p = new TestProject();
            var first = ProceduralBiome(p, g);
            var second = ProceduralBiome(p, g);
            second.DisplayName = "A Different Display Name";
            second.MobDensity = 2.5;
            second.SkyTop = "#101010";
            second.PlacePicture("Combat", "lamp", 10, 10); // decoration-only settings must not affect geometry
            var third = ProceduralBiome(p, new RoomGeneration { Variants = 4, Salt = "campaign", SolidDensity = 0.9, GeometryDensity = 1, CeilingMode = CeilingMode.Enclosed });

            for (int i = 0; i < 4; i++)
            {
                var a = first.PreviewProceduralRoom("Combat", i);
                var b = second.PreviewProceduralRoom("Combat", i);
                var c = third.PreviewProceduralRoom("Combat", i);
                Check.SequenceEqual(a.Rows, b.Rows, "visual settings do not change layout");
                Check.False(a.Rows.SequenceEqual(c.Rows), "rule changes change layout");
                var direct = ProceduralRoomGenerator.Generate("TestBiome", "Combat", g, i);
                Check.True(direct.Success && direct.Result is not null, direct.Report.Format());
                Check.SequenceEqual(direct.Result!.Template.Rows, a.Rows, "generator and biome preview agree");
                Check.Equal(i, direct.Result.VariantIndex, "result variant index");
                Check.Equal(ProceduralRoomGenerator.VariantSeed("TestBiome", "Combat", i, g.Salt), direct.Seed, "seed derivation");
            }

            var filesA = BiomeCompiler.CreateFiles(first, p.Root);
            var filesB = BiomeCompiler.CreateFiles(first, p.Root);
            Check.True(filesA.Files is not null && filesB.Files is not null, "compiled");
            Check.SequenceEqual(filesA.Files!.Keys.Order(StringComparer.Ordinal), filesB.Files!.Keys.Order(StringComparer.Ordinal), "same file set");
            foreach (var (path, bytes) in filesA.Files)
                Check.True(bytes.AsSpan().SequenceEqual(filesB.Files[path]), "byte-identical " + path);
        });

        runner.Case("procedural: variants and seeds produce meaningfully different valid layouts", () =>
        {
            using var p = new TestProject();
            var generation = new RoomGeneration { Variants = 6, MinPlatforms = 1, MaxPlatforms = 3, MinGaps = 0, MaxGaps = 2 };
            var biome = ProceduralBiome(p, generation);
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            var hashes = new HashSet<string>();
            for (int i = 0; i < generation.Variants; i++)
            {
                var template = biome.PreviewProceduralRoom("Combat", i);
                AssertRoomShape(template, "Combat#" + i);
                hashes.Add(GridHash(template));
            }
            Check.Equal(6, hashes.Count, "all six default variants differ");

            // Another salt / room name with the same rules yields a different library.
            var otherSalt = ProceduralBiome(p, generation with { Salt = "different" }, "Other");
            var library = Enumerable.Range(0, generation.Variants).Select(i => GridHash(otherSalt.PreviewProceduralRoom("Other", i))).ToArray();
            Check.True(library.Any(h => !hashes.Contains(h)), "salt changes the variant library");
            Check.Equal(generation.Variants, library.Distinct().Count(), "salted variants differ from each other");
        });

        runner.Case("procedural: structural invariants hold across rules (stairs, ceilings, ladders, gaps, tiny rooms)", () =>
        {
            var configs = new (string Name, RoomGeneration Rules, bool ExpectLadder, bool ExpectStairs, bool ExpectCeiling)[]
            {
                ("flat", new RoomGeneration { Variants = 2, MaxDoorElevationDelta = 0, MinPlatforms = 1, MaxPlatforms = 2 }, false, false, false),
                ("stairs", new RoomGeneration { Variants = 4, MaxDoorElevationDelta = 6, AllowStairs = true, MinPlatforms = 0, MaxPlatforms = 0, MinGaps = 0, MaxGaps = 0, SolidDensity = 0 }, false, true, false),
                ("enclosed", new RoomGeneration { Variants = 2, CeilingMode = CeilingMode.Enclosed, SolidDensity = 0.8, MinPlatforms = 1, MaxPlatforms = 2 }, false, false, true),
                ("mixed", new RoomGeneration { Variants = 4, CeilingMode = CeilingMode.Mixed, MinPlatforms = 0, MaxPlatforms = 2 }, false, false, false),
                ("ladders", new RoomGeneration { Variants = 2, AllowLadders = true, GeometryDensity = 1, MinPlatforms = 0, MaxPlatforms = 1 }, true, false, false),
                ("dense", new RoomGeneration { Variants = 2, SolidDensity = 1, GeometryDensity = 1, MinGaps = 1, MaxGaps = 2, MinPlatforms = 1, MaxPlatforms = 2 }, false, false, false),
                ("tiny", new RoomGeneration { Variants = 2, MinWidth = 16, MaxWidth = 16, MinHeight = 16, MaxHeight = 16, MinDoorFloorRow = 8, MaxDoorFloorRow = 12, MinPlatforms = 0, MaxPlatforms = 0, MinGaps = 0, MaxGaps = 0, SolidDensity = 0, GeometryDensity = 0 }, false, false, false),
                ("biased", new RoomGeneration { Variants = 2, HorizontalBias = 0.9, VerticalBias = -0.9, MinPlatforms = 2, MaxPlatforms = 2, MaxGaps = 0 }, false, false, false),
                ("no-vertical", new RoomGeneration { Variants = 2, AllowStairs = false, AllowLadders = false, AllowVerticalRoutes = false, MinPlatforms = 0, MaxPlatforms = 0, MinGaps = 0, MaxGaps = 0, SolidDensity = 0 }, false, false, false),
                ("no-walk-gate", new RoomGeneration { Variants = 2, RequireReachableExit = false }, false, false, false),
            };
            foreach (var (name, rules, expectLadder, expectStairs, expectCeiling) in configs)
            {
                using var p = new TestProject();
                var biome = ProceduralBiome(p, rules);
                var report = biome.Validate(p.Root);
                Check.True(report.IsValid, $"{name} must validate:\n{report.Format()}");
                if (rules.AllowLadders)
                    Fixtures.HasWarning(report, ValidationCodes.RoomLadderExperimental);
                else
                    Check.Equal(0, report.WarningCount, $"{name} unexpected warnings:\n{report.Format()}");
                bool anyLadder = false, anyStairs = false, anyCeiling = false;
                for (int i = 0; i < rules.Variants; i++)
                {
                    var t = biome.PreviewProceduralRoom("Combat", i);
                    AssertRoomShape(t, $"{name}#{i}");
                    foreach (string row in t.Rows)
                    {
                        anyLadder |= row.Contains('H');
                        anyStairs |= row.Contains('/') || row.Contains('\\');
                    }
                    anyCeiling |= t.Rows[0].Contains('#');
                }
                if (expectLadder) Check.True(anyLadder, name + " emits a ladder variant");
                if (expectStairs) Check.True(anyStairs, name + " emits a stair variant");
                if (expectCeiling) Check.True(anyCeiling, name + " emits a ceiling");
                foreach (var room in BiomeCompiler.CreateFiles(biome, p.Root).Resolved!.Rooms)
                    Check.True(room.Width is >= 16 and <= 200 && room.Height is >= 16 and <= 200, name + " resolved bounds");
            }
        });

        runner.Case("procedural: offline preview/walk checker and invalid rule diagnostics", () =>
        {
            using var p = new TestProject();
            var good = ProceduralBiome(p, new RoomGeneration { Variants = 2 });
            var preview = good.PreviewProceduralRoom("Combat", 0);
            Check.True(ProceduralRoomGenerator.ValidateTemplate(preview, "Preview").IsValid, "valid preview passes offline validation");
            Check.True(RoomTemplateLoader.TryParse(good.PreviewRoomJson("Combat", 0), out var reparsed, out string parseError) && reparsed is not null, "preview JSON parses: " + parseError);
            Check.SequenceEqual(preview.Rows, reparsed!.Rows, "JSON roundtrip rows");
            Check.Equal(preview.Width, reparsed.Width, "JSON roundtrip width");
            Check.Equal(preview.West, reparsed.West, "JSON roundtrip west");
            Check.True(good.TryPreviewRoom("Nope").Report.Issues.Any(i => i.Code == ProceduralCodes.PreviewTargetInvalid), "unknown preview target");

            // Hand-built disconnected room: a full-height wall separates the doors -> walk error BF2032.
            var rows = Enumerable.Range(0, 20).Select(y => new string(y < 10 ? '.' : '#', 30).ToCharArray()).ToArray();
            for (int y = 0; y < 10; y++) { rows[y][14] = '#'; rows[y][15] = '#'; }
            var blocked = new RoomTemplate { Width = 30, Height = 20, West = 10, East = 10, Rows = rows.Select(r => new string(r)).ToArray() };
            var blockedReport = ProceduralRoomGenerator.ValidateTemplate(blocked, "Blocked");
            Fixtures.HasError(blockedReport, ValidationCodes.RoomWalkDisconnected);

            // Invalid rules -> BF5001 from validation and direct generation.
            foreach (var bad in new[]
                     {
                         new RoomGeneration { MinWidth = 50, MaxWidth = 40 },
                         new RoomGeneration { Variants = 0 },
                         new RoomGeneration { MinPlatforms = 4, MaxPlatforms = 2 },
                         new RoomGeneration { MinPlatformElevation = 1, MaxPlatformElevation = 1 },
                         new RoomGeneration { MinPlatformElevation = 5, MaxPlatformElevation = 6 },
                         new RoomGeneration { MaxAttempts = 0 },
                         new RoomGeneration { GeometryDensity = 1.5 },
                     })
            {
                var direct = ProceduralRoomGenerator.Generate("TestBiome", "Combat", bad, 0);
                Check.False(direct.Success, "invalid rule rejected");
                Fixtures.HasError(direct.Report, ProceduralCodes.InvalidRule);
                using var badProject = new TestProject();
                var biome = ProceduralBiome(badProject, bad);
                Fixtures.HasError(biome.Validate(badProject.Root), ProceduralCodes.InvalidRule);
            }

            // Bounded generation failure: width 16 has no feature columns, so four required platforms cannot be placed.
            var impossible = new RoomGeneration
            {
                MinWidth = 16, MaxWidth = 16, MinHeight = 16, MaxHeight = 16, MinDoorFloorRow = 8, MaxDoorFloorRow = 12,
                MinPlatforms = 4, MaxPlatforms = 4, MinPlatformLength = 3, MaxPlatformLength = 3,
                MinGaps = 0, MaxGaps = 0, SolidDensity = 0, GeometryDensity = 0, AllowLadders = false, MaxAttempts = 3,
            };
            var failed = ProceduralRoomGenerator.Generate("TestBiome", "Tiny", impossible, 0);
            Check.False(failed.Success, "impossible rule fails");
            Check.Equal(3, failed.Attempts, "bounded attempts reported");
            Fixtures.HasError(failed.Report, ProceduralCodes.GenerationFailed, "after 3 attempt");
            using (var tinyProject = new TestProject())
            {
                var tiny = ProceduralBiome(tinyProject, impossible, "Tiny");
                Fixtures.HasError(tiny.Validate(tinyProject.Root), ProceduralCodes.GenerationFailed);
            }

            // Variant row id collision with an authored room name -> BF5002.
            using (var collisionProject = new TestProject())
            {
                collisionProject.WriteText("rooms/combat_v1.json", Fixtures.RoomJson());
                var biome = collisionProject.BaseBiome();
                biome.AddRoom("Combat__v1", "rooms/combat_v1.json");
                biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = 3 });
                biome.AddPool("p", "Combat").AddWay("p").ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
                biome.AddEnemy("Zombie");
                Fixtures.HasError(biome.Validate(collisionProject.Root), ProceduralCodes.VariantLibraryInvalid, "collides");
            }

            // Placements cannot target a generated logical room -> BF5008.
            using (var placementProject = new TestProject())
            {
                placementProject.WritePng("assets/p.png", 24, 24, (255, 255, 255, 255));
                var biome = ProceduralBiome(placementProject, new RoomGeneration());
                biome.AddPicture("pic", "assets/p.png").PlacePicture("Combat", "pic", 0, 0);
                Fixtures.HasError(biome.Validate(placementProject.Root), ProceduralCodes.PlacementTargetGeneratedRoom);
            }

            Check.Throws<ArgumentException>(() => new Biome("TestBiome").AddProceduralRoom("bad name"), "Invalid room name");
            var duplicate = new Biome("TestBiome").AddProceduralRoom("Dup");
            Check.Throws<ArgumentException>(() => duplicate.AddProceduralRoom("Dup"), "already defined");
            Check.Throws<ArgumentException>(() => duplicate.AddHybridRoom("Dup", "rooms/a.json"), "already defined");
        });

        runner.Case("procedural: variants stay coherent through shared plan selection and projection registration", () =>
        {
            using var p = new TestProject();
            var generation = new RoomGeneration { Variants = 4 };
            var biome = ProceduralBiome(p, generation);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            var files = compiled.Files!;
            var variants = RoomVariants.Parse(Encoding.UTF8.GetString(files["mods/playable/room-variants.json"]));
            var table = biome.BuildWayTable();
            string logicalId = biome.RoomPrefix + "Combat";
            var list = variants.Rooms[logicalId];
            Check.Equal(4, list.Length, "variant count");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int seed = 0; seed < 200; seed++)
            {
                var logical = biome.Select(seed);
                Check.SequenceEqual([logicalId], logical.Rooms, "logical selection unchanged");
                var logicalShared = GraphPlanBuilder.Build(table, seed, biome.RoomPrefix);
                Check.SequenceEqual(logical.Rooms, logicalShared.Rooms, "core select matches shared builder");
                var withVariants = biome.SelectWithVariants(seed);
                Check.SequenceEqual(logical.Way, withVariants.Way, "way unchanged");
                var shared = GraphPlanBuilder.BuildWithVariants(table, seed, biome.RoomPrefix, variants);
                Check.SequenceEqual(withVariants.Rooms, shared.Rooms, "variant selection shares plan code");
                Check.SequenceEqual(shared.Rooms, GraphPlanBuilder.BuildRooms(table, seed, biome.RoomPrefix, variants), "BuildRooms overload");
                Check.SequenceEqual(shared.Rooms, GraphPlan.Build(seed, table, variants, biome.RoomPrefix).MainChain, "Playable GraphPlan helper");
                Check.SequenceEqual(withVariants.Rooms, biome.SelectWithVariants(seed).Rooms, "seed deterministic");
                Check.True(list.Contains(withVariants.Rooms[0]), "selected a registered variant row id");
                Check.Equal(list[GraphPlanBuilder.VariantIndex(seed, logicalId, list.Length)], withVariants.Rooms[0], "deterministic index formula");
                seen.Add(withVariants.Rooms[0]);
            }
            Check.True(seen.Count >= 2, "different run seeds pick different variants");
            Check.True(seen.All(list.Contains), "all selected ids are registered variants");

            // Registration: GraphPlan.Rooms would compute AllRooms(table, prefix, variants) in the exported module.
            var allRooms = GraphPlanBuilder.AllRooms(table, biome.RoomPrefix, variants);
            Check.SequenceEqual(list, allRooms, "all variant rows registered");
            Check.SequenceEqual(allRooms, compiled.Resolved!.Rooms.Select(r => r.Id), "registered variants match resolved rooms");
            var profile = SystemTests.ProfileFor(biome);
            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }
            string projected = Projection.Apply(BaseCdb(), profile, Resource, allRooms);
            var cdb = JsonNode.Parse(projected)!.AsObject();
            var roomLines = cdb["sheets"]![1]!["lines"]!.AsArray();
            foreach (string id in allRooms)
                Check.True(roomLines.Any(r => r!["id"]!.GetValue<string>() == id), "projected room row " + id);
            Check.Equal(1 + allRooms.Length, roomLines.Count, "stock room + all variants registered");

            // Authored-only builds never emit the variant map or change the Playable project.
            var plain = p.MinimalBiome();
            var plainFiles = BiomeCompiler.CreateFiles(plain, p.Root).Files!;
            Check.False(plainFiles.ContainsKey("mods/playable/room-variants.json"), "no variant map for authored-only biome");
            Check.NotContains(Encoding.UTF8.GetString(plainFiles["mods/playable/" + plain.PlayableModName + ".csproj"]), "room-variants.json", "no variant resource for authored-only biome");
            Check.False(plainFiles.ContainsKey("layout/rooms.json") && Encoding.UTF8.GetString(plainFiles["generation.json"]).Contains("\"geometry\""), "no geometry summary for authored-only biome");
        });

        runner.Case("hybrid: authored geometry is immutable, procedural regions vary and JSON stays compatible", () =>
        {
            using var p = new TestProject();
            string baseJson = HybridBaseJson().Replace("\r\n", "\n");
            p.WriteText("rooms/hall.json", baseJson);
            var config = HybridGeneration();
            var biome = HybridBiome(p, config);
            var report = biome.Validate(p.Root);
            Fixtures.Clean(report);
            Check.True(RoomTemplateLoader.TryParse(baseJson, out var baseTemplate, out _), "base parses");
            var baseGrid = Grid(baseTemplate!);

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null && compiled.Resolved is not null, compiled.Report.Format());
            var files = compiled.Files!;
            var resolved = compiled.Resolved!;
            string logicalId = biome.RoomPrefix + "Hall";
            Check.Equal(4, resolved.RoomVariants[logicalId].Length, "four hybrid variants");
            Check.Equal(baseJson, File.ReadAllText(Path.Combine(p.Root, "rooms", "hall.json")), "base template file untouched");
            Check.True(files.ContainsKey("mods/playable/room-variants.json"), "hybrid variant map emitted");
            using var generationJson = JsonDocument.Parse(files["generation.json"]);
            Check.Equal("hybrid", generationJson.RootElement.GetProperty("geometry")[0].GetProperty("kind").GetString(), "geometry kind hybrid");
            Check.Equal(1, generationJson.RootElement.GetProperty("geometry")[0].GetProperty("variants")[0].GetProperty("objectPlacementRegions").GetArrayLength(), "candidate placement regions exported");

            var hashes = new HashSet<string>();
            var regions = new[]
            {
                config.FixedGeometry, config.ReservedEmpty, config.ProtectedLandmarks,
                config.MandatoryAccessPoints, config.CandidateObjectPlacement, config.Excluded,
            };
            for (int i = 0; i < config.Variants; i++)
            {
                var template = biome.PreviewHybridRoom("Hall", i, p.Root);
                string label = "Hall#" + i;
                AssertRoomShape(template, label);
                Check.Equal(baseTemplate!.Width, template.Width, label + " width preserved");
                Check.Equal(baseTemplate.Height, template.Height, label + " height preserved");
                Check.Equal(baseTemplate.West, template.West, label + " west preserved");
                Check.Equal(baseTemplate.East, template.East, label + " east preserved");
                Check.Equal(baseTemplate.Markers.Length, template.Markers.Length, label + " markers preserved");
                Check.Equal("hybrid.notice", template.Markers.Single().Properties!["customId"], label + " marker customId preserved");
                Check.Equal(baseTemplate.Markers[0].X, template.Markers[0].X, label + " marker x preserved");
                Check.Equal(baseTemplate.Markers[0].Y, template.Markers[0].Y, label + " marker y preserved");
                Check.Equal(baseTemplate.AllowUnreachablePlatforms, template.AllowUnreachablePlatforms, label + " allowUnreachablePlatforms preserved");

                // JSON compatibility: serialized variant parses through the standard strict loader.
                Check.True(RoomTemplateLoader.TryParse(biome.PreviewRoomJson("Hall", i, p.Root), out var roundtrip, out string jsonError) && roundtrip is not null, label + " JSON parses: " + jsonError);
                Check.SequenceEqual(template.Rows, roundtrip!.Rows, label + " JSON rows roundtrip");
                Check.Equal(baseTemplate.Markers.Length, roundtrip.Markers.Length, label + " JSON markers roundtrip");

                var grid = Grid(template);
                for (int y = 0; y < template.Height; y++)
                    for (int x = 0; x < template.Width; x++)
                    {
                        char b = baseGrid[y][x], v = grid[y][x];
                        if (b != '.') Check.Equal(b, v, $"{label}: authored non-air cell ({x},{y}) changed");
                        foreach (var list in regions)
                            foreach (var r in list)
                                if (r.Contains(x, y)) Check.Equal(b, v, $"{label}: protected region cell ({x},{y}) changed");
                        if (v != b)
                        {
                            Check.Equal('.', b, $"{label}: only base air cells may change at ({x},{y})");
                            Check.True(config.Procedural.Any(r => r.Contains(x, y)), $"{label}: change outside procedural region at ({x},{y})");
                        }
                    }
                hashes.Add(GridHash(template));

                var room = resolved.RoomByName[Biome.VariantRoomName("Hall", i)];
                Check.Equal(GeneratedRoomKind.Hybrid, room.GeneratedKind, label + " resolved kind");
                Check.Equal("Hall", room.LogicalRoomName, label + " logical name");
                Check.Equal(i, room.VariantIndex, label + " variant index");
                Check.SequenceEqual(config.CandidateObjectPlacement, room.CandidatePlacementRegions, label + " candidate placement regions metadata");
                Check.True(room.Markers.Any(m => m.Type == "Examinable" && m.Properties["customId"] == "hybrid.notice"), label + " resolved marker preserved");
            }
            Check.True(hashes.Count >= 2, "hybrid procedural regions vary across variants");
            Fixtures.Clean(biome.Validate(p.Root));
        });

        runner.Case("hybrid: zero variation keeps the base; masks and invalid configurations report stable codes", () =>
        {
            using var p = new TestProject();
            string baseJson = HybridBaseJson().Replace("\r\n", "\n");
            p.WriteText("rooms/hall.json", baseJson);
            Check.True(RoomTemplateLoader.TryParse(baseJson, out var baseTemplate, out _), "base parses");

            // Variation 0: every variant equals the base template exactly.
            using (var zeroProject = new TestProject())
            {
                zeroProject.WriteText("rooms/hall.json", baseJson);
                var zero = HybridBiome(zeroProject, HybridGeneration(variation: 0, variants: 3));
                Fixtures.Clean(zero.Validate(zeroProject.Root));
                for (int i = 0; i < 3; i++)
                    Check.SequenceEqual(baseTemplate!.Rows, zero.PreviewHybridRoom("Hall", i, zeroProject.Root).Rows, "variation 0 keeps base rows");
            }

            ValidationReport Invalid(HybridRoomGeneration config, string? baseText = null)
            {
                using var project = new TestProject();
                project.WriteText("rooms/hall.json", baseText ?? baseJson);
                var biome = HybridBiome(project, config);
                return biome.Validate(project.Root);
            }

            Fixtures.HasError(Invalid(new HybridRoomGeneration { Procedural = [new RoomRegion(40, 10, 10, 5)] }), ProceduralCodes.HybridRegionInvalid, "outside");
            Fixtures.HasError(Invalid(new HybridRoomGeneration { ReservedEmpty = [new RoomRegion(20, 14, 2, 1)] }), ProceduralCodes.HybridRegionInvalid, "non-air");
            Fixtures.HasError(Invalid(new HybridRoomGeneration { Procedural = [new RoomRegion(10, 14, 10, 4)] }), ProceduralCodes.HybridRegionInvalid, "eligible");
            Fixtures.HasError(Invalid(new HybridRoomGeneration { Variation = 1, MinFeatures = 4, MaxFeatures = 4, MaxAttempts = 2, Procedural = [new RoomRegion(20, 11, 1, 1)] }), ProceduralCodes.GenerationFailed, "after 2 attempt");
            Fixtures.HasError(Invalid(new HybridRoomGeneration
            {
                Variation = 1, MinFeatures = 0, MaxFeatures = 1, MaxAttempts = 2,
                Procedural = [new RoomRegion(10, 3, 26, 9)], MandatoryAccessPoints = [new RoomRegion(20, 3, 1, 1)],
            }), ProceduralCodes.HybridAccessUnreachable, "mandatory access point");
            Fixtures.HasError(Invalid(new HybridRoomGeneration { Variants = 0 }), ProceduralCodes.InvalidRule);
            Fixtures.HasError(Invalid(new HybridRoomGeneration { MinFeatures = 3, MaxFeatures = 2 }), ProceduralCodes.InvalidRule);
            Fixtures.HasError(Invalid(new HybridRoomGeneration { AllowPlatforms = false, AllowFloorBumps = false }), ProceduralCodes.InvalidRule);
            Fixtures.HasError(Invalid(new HybridRoomGeneration(), HybridBaseJson(disconnected: true)), ProceduralCodes.HybridBaseInvalid);
            Fixtures.HasError(Invalid(new HybridRoomGeneration(), "{ not json"), ValidationCodes.RoomFileInvalid);

            // Missing and unsafe base paths keep the authored room path diagnostics.
            using (var missingProject = new TestProject())
            {
                File.Delete(Path.Combine(missingProject.Root, "rooms", "hall.json"));
                var missing = HybridBiome(missingProject, new HybridRoomGeneration());
                Fixtures.HasError(missing.Validate(missingProject.Root), ValidationCodes.RoomFileMissing);
                var unsafeBiome = HybridBiome(missingProject, new HybridRoomGeneration(), "../outside.json", "Escape");
                Fixtures.HasError(unsafeBiome.Validate(missingProject.Root), ValidationCodes.RoomUnsafePath);
            }

            // Direct generator outcomes expose bounded attempts and failure reports too.
            var direct = HybridRoomGenerator.Generate("TestBiome", "Hall", baseTemplate!, new HybridRoomGeneration { Variation = 1, MinFeatures = 4, MaxFeatures = 4, MaxAttempts = 2, Procedural = [new RoomRegion(20, 11, 1, 1)] }, 0);
            Check.False(direct.Success, "direct hybrid failure");
            Check.Equal(2, direct.Attempts, "direct hybrid attempts bounded");
            Fixtures.HasError(direct.Report, ProceduralCodes.GenerationFailed);
            Check.Throws<ArgumentException>(() => new Biome("TestBiome").AddHybridRoom("Hall", ""), "Room template path is required");
        });

        runner.Case("hybrid: protected cells stay identical across salts/seeds while procedural regions vary", () =>
        {
            string baseJson = HybridBaseJson().Replace("\r\n", "\n");
            var configA = HybridGeneration(variation: 0.8, variants: 4) with { Salt = "alpha" };
            var configB = HybridGeneration(variation: 0.8, variants: 4) with { Salt = "beta" };
            using var pa = new TestProject();
            pa.WriteText("rooms/hall.json", baseJson);
            var biomeA = HybridBiome(pa, configA);
            Fixtures.Clean(biomeA.Validate(pa.Root));
            using var pb = new TestProject();
            pb.WriteText("rooms/hall.json", baseJson);
            var biomeB = HybridBiome(pb, configB);
            Fixtures.Clean(biomeB.Validate(pb.Root));
            Check.True(RoomTemplateLoader.TryParse(baseJson, out var baseTemplate, out _), "base parses");
            var baseGrid = Grid(baseTemplate!);
            var hashes = new HashSet<string>();
            bool differsAcrossSeeds = false;
            for (int i = 0; i < 4; i++)
            {
                var ta = biomeA.PreviewHybridRoom("Hall", i, pa.Root);
                var tb = biomeB.PreviewHybridRoom("Hall", i, pb.Root);
                AssertRoomShape(ta, "alpha#" + i);
                AssertRoomShape(tb, "beta#" + i);
                hashes.Add(GridHash(ta));
                hashes.Add(GridHash(tb));
                for (int y = 0; y < baseTemplate!.Height; y++)
                    for (int x = 0; x < baseTemplate.Width; x++)
                    {
                        char b = baseGrid[y][x], a = ta.Rows[y][x], c = tb.Rows[y][x];
                        if (b != '.')
                        {
                            Check.Equal(b, a, $"alpha#{i} authored cell ({x},{y}) changed");
                            Check.Equal(b, c, $"beta#{i} authored cell ({x},{y}) changed");
                        }
                        foreach (var list in new[]
                                 {
                                     configA.FixedGeometry, configA.ReservedEmpty, configA.ProtectedLandmarks,
                                     configA.MandatoryAccessPoints, configA.CandidateObjectPlacement, configA.Excluded,
                                 })
                            foreach (var r in list)
                                if (r.Contains(x, y))
                                {
                                    Check.Equal(b, a, $"alpha#{i} protected cell ({x},{y}) changed");
                                    Check.Equal(b, c, $"beta#{i} protected cell ({x},{y}) changed");
                                }
                        if (a != c) differsAcrossSeeds = true;
                    }
            }
            Check.True(differsAcrossSeeds, "different stable salts vary the procedural regions");
            Check.True(hashes.Count >= 2, "hybrid variants differ from each other");
        });

        runner.Case("hybrid: authored stairs and notices are protected landmarks while open regions vary", () =>
        {
            using var p = new TestProject();
            string baseJson = StairBaseJson();
            p.WriteText("rooms/stair-hall.json", baseJson);
            Check.True(RoomTemplateLoader.TryParse(baseJson, out var baseTemplate, out _), "stair base parses");
            var config = new HybridRoomGeneration
            {
                Variation = 0.9,
                Variants = 3,
                MinFeatures = 1,
                MaxFeatures = 2,
                MinPlatformLength = 3,
                MaxPlatformLength = 5,
                Procedural = [new RoomRegion(24, 4, 12, 6)],
                ProtectedLandmarks = [new RoomRegion(29, 10, 3, 2)],
                CandidateObjectPlacement = [new RoomRegion(24, 4, 4, 2)],
                Excluded = [new RoomRegion(24, 4, 3, 2)],
            };
            var biome = p.BaseBiome();
            biome.AddHybridRoom("StairHall", "rooms/stair-hall.json", config);
            biome.AddPool("p", "StairHall").AddWay("p").ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddText("stairs.notice", "Stair Notice", "An authored notice above the flight.");
            Fixtures.Clean(biome.Validate(p.Root));

            var baseDoc = baseTemplate!;
            var baseGrid = Grid(baseDoc);
            var baseStairs = new List<(int X, int Y)>();
            for (int y = 0; y < baseDoc.Height; y++)
                for (int x = 0; x < baseDoc.Width; x++)
                    if (baseGrid[y][x] == '/') baseStairs.Add((x, y));
            Check.Equal(6, baseStairs.Count, "authored stair flight has six cells");
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Resolved is not null, compiled.Report.Format());
            var hashes = new HashSet<string>();
            for (int i = 0; i < config.Variants; i++)
            {
                var t = biome.PreviewHybridRoom("StairHall", i, p.Root);
                AssertRoomShape(t, "StairHall#" + i);
                hashes.Add(GridHash(t));
                Check.Equal(baseDoc.Width, t.Width, "width preserved");
                Check.Equal(baseDoc.Height, t.Height, "height preserved");
                Check.Equal("stairs.notice", t.Markers.Single().Properties!["customId"], "notice preserved");
                foreach (var (x, y) in baseStairs) Check.Equal('/', t.Rows[y][x], $"authored stair cell ({x},{y}) preserved");
                for (int y = 0; y < t.Height; y++)
                    for (int x = 0; x < t.Width; x++)
                    {
                        if (baseGrid[y][x] != '.') Check.Equal(baseGrid[y][x], t.Rows[y][x], $"authored cell ({x},{y}) preserved");
                        if (config.Excluded.Any(r => r.Contains(x, y)) || config.ProtectedLandmarks.Any(r => r.Contains(x, y)) || config.CandidateObjectPlacement.Any(r => r.Contains(x, y)))
                            Check.Equal(baseGrid[y][x], t.Rows[y][x], $"masked cell ({x},{y}) preserved");
                        if (t.Rows[y][x] != baseGrid[y][x])
                            Check.True(config.Procedural.Any(r => r.Contains(x, y)), $"change outside procedural region at ({x},{y})");
                    }
                var room = compiled.Resolved!.RoomByName[Biome.VariantRoomName("StairHall", i)];
                Check.True(room.Markers.Any(m => m.Type == "Examinable"), "resolved notice kept");
                Check.True(room.Markers.Any(m => m.Type == "InvisibleSlopes"), "resolved stair slope marker present");
            }
            Check.True(hashes.Count >= 2, "stair-hall procedural region varies");
        });
    }
}
