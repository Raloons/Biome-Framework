using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class HazardTests
{
    private static char[][] Air(int w, int h) => Enumerable.Range(0, h).Select(_ => new string('.', w).ToCharArray()).ToArray();

    private static void Fill(char[][] g, char ch, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) g[y][x] = ch;
    }

    private static string RoomFromGrid(char[][] g, int west, int east, object[]? markers = null, bool allowUnreachable = false)
    {
        int h = g.Length, w = g[0].Length;
        var doc = new Dictionary<string, object?>
        {
            ["width"] = w, ["height"] = h, ["west"] = west, ["east"] = east,
            ["rows"] = g.Select(row => new string(row)).ToArray(),
        };
        if (markers is not null) doc["markers"] = markers;
        if (allowUnreachable) doc["allowUnreachablePlatforms"] = true;
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static object Marker(string type, int x, int y, int w = 1, int h = 1, Dictionary<string, string>? props = null) =>
        new Dictionary<string, object?> { ["type"] = type, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["properties"] = props };

    private static char[][] FlatGrid(int width = 30, int height = 20, int floor = 12)
    {
        var g = Air(width, height);
        Fill(g, '#', 0, floor, width - 1, height - 1);
        return g;
    }

    private static string FlatRoom(int width = 30, int height = 20, int floor = 12, object[]? markers = null)
        => RoomFromGrid(FlatGrid(width, height, floor), floor, floor, markers);

    private static string BridgeRoom()
    {
        var g = FlatGrid(30, 20, 12);
        Fill(g, '.', 12, 12, 17, 12);
        return RoomFromGrid(g, 12, 12);
    }

    private static string TwoGapRoom()
    {
        var g = FlatGrid(60, 20, 12);
        Fill(g, '.', 14, 12, 17, 12);
        Fill(g, '.', 32, 12, 35, 12);
        return RoomFromGrid(g, 12, 12);
    }

    private static string LadderRoomWide()
    {
        var g = FlatGrid(40, 20, 16);
        Fill(g, '#', 18, 12, 21, 15);
        g[12][22] = '=';
        for (int y = 13; y <= 15; y++) g[y][22] = 'H';
        return RoomFromGrid(g, 16, 16);
    }

    private static string StairsRoom()
    {
        var g = Air(36, 24);
        Fill(g, '#', 0, 18, 9, 23);
        for (int i = 0; i < 6; i++)
        {
            int x = 10 + i, y = 17 - i;
            g[y][x] = '/';
            Fill(g, '#', x, y + 1, x, 23);
        }
        Fill(g, '#', 16, 12, 35, 23);
        return RoomFromGrid(g, 18, 12);
    }

    private static string LiftRoom()
    {
        var g = FlatGrid(40, 44, 36);
        Fill(g, '.', 20, 16, 39, 35);
        Fill(g, '.', 0, 0, 39, 15);
        Fill(g, '#', 20, 16, 39, 35);
        Fill(g, '.', 16, 16, 19, 35);
        Fill(g, '#', 12, 5, 25, 8);
        Fill(g, '#', 0, 36, 39, 43);
        object[] markers =
        [
            Marker("Elevator", 16, 15, 4, 21),
            Marker("MultiPressurePlate", 20, 15),
            Marker("MultiPressurePlate", 15, 35),
        ];
        return RoomFromGrid(g, 36, 16, markers, allowUnreachable: true);
    }

    private static Biome MakeBiome(TestProject p, string roomJson, Action<Biome>? configure = null, string roomFile = "rooms/a.json")
    {
        p.WriteText(roomFile, roomJson);
        var biome = p.BaseBiome();
        biome.AddRoom("A", roomFile).AddPool("p", "A").AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure?.Invoke(biome);
        return biome;
    }

    private static JsonElement HazardsExtension(CompileFilesResult compiled, bool generation = false)
    {
        string file = generation ? "generation.json" : "plan/biome-plan.json";
        using var doc = JsonDocument.Parse(compiled.Files![file]);
        var root = doc.RootElement.GetProperty("extensions").GetProperty("hazards");
        return root.Clone();
    }

    private static string HazardExtensionText(CompileFilesResult compiled, bool generation = false)
    {
        string file = generation ? "generation.json" : "plan/biome-plan.json";
        var root = JsonNode.Parse(compiled.Files![file])!.AsObject();
        return root["extensions"]!["hazards"]!.ToJsonString();
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("hazards: UnstablePF explicit placement writes marker, loose cells and extensions; invalid placements are rejected", () =>
        {
            using var p = new TestProject();
            var biome = MakeBiome(p, BridgeRoom(), b => b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6));
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var room = compiled.Resolved!.RoomByName["A"];
            Check.True(room.Markers.Any(m => m.Type == "UnstablePF" && m.X == 12 && m.Y == 11 && m.W == 6 && m.H == 1), "resolved UnstablePF marker");
            using (var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]))
            {
                var planRoom = plan.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A");
                var loose = planRoom.GetProperty("loose").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                Check.Equal(6, loose.Length, "six plank cells are loose");
                Check.True(loose.All(i => i / 30 == 12 && i % 30 >= 12 && i % 30 <= 17), "loose indices on plank row 12");
            }
            string tmx = System.Text.Encoding.UTF8.GetString(compiled.Files!["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]);
            Check.Contains(tmx, "type=\"UnstablePF\" x=\"288\" y=\"264\" width=\"144\" height=\"24\"", "TMX emits native marker rectangle");
            using (var layout = JsonDocument.Parse(compiled.Files!["layout/rooms.json"]))
            {
                var markers = layout.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A").GetProperty("markers");
                Check.True(markers.EnumerateArray().Any(m => m.GetProperty("type").GetString() == "UnstablePF" && m.GetProperty("x").GetInt32() == 12 && m.GetProperty("y").GetInt32() == 11 && m.GetProperty("w").GetInt32() == 6), "layout room row carries marker");
            }
            Check.Contains(System.Text.Encoding.UTF8.GetString(compiled.Files!["layout/A.txt"]), "~", "ASCII layout plank marker");
            Check.True(compiled.Files!.ContainsKey("mods/playable/rooms/BF_TestBiome_A.json"), "room row written");
            using (var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]))
            {
                var ext = plan.RootElement.GetProperty("extensions").GetProperty("hazards");
                Check.Equal("bf-hazards/1", ext.GetProperty("schema").GetString());
                Check.Equal(1, ext.GetProperty("total").GetInt32());
                var placement = ext.GetProperty("rooms").GetProperty("A").GetProperty("placements")[0];
                Check.Equal("UnstablePF", placement.GetProperty("type").GetString());
                Check.Equal("UnstablePF", placement.GetProperty("marker").GetString());
                Check.Equal(12, placement.GetProperty("x").GetInt32());
                Check.Equal(11, placement.GetProperty("y").GetInt32());
                Check.Equal(6, placement.GetProperty("w").GetInt32());
                Check.Equal("explicit", placement.GetProperty("source").GetString());
            }
            var generation = HazardsExtension(compiled, generation: true);
            Check.Equal(1, generation.GetProperty("total").GetInt32());
            Check.Equal(1, generation.GetProperty("byType").GetProperty("UnstablePF").GetInt32());
            Check.Equal(1, generation.GetProperty("byRoom").GetProperty("A").GetInt32());

            ValidationReport V(Action<Biome> configure, string? roomJson = null)
            {
                using var t = new TestProject();
                return MakeBiome(t, roomJson ?? BridgeRoom(), configure).Validate(t.Root);
            }
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6, height: 2)), HazardValidationCodes.PlacementIneligible, "1 cell high");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6), FlatRoom()), HazardValidationCodes.PlacementIneligible, "must be air");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, 29, 11, width: 6)), HazardValidationCodes.PlacementBounds, "outside room");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 0)), HazardValidationCodes.PlacementBounds);
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, -1, 11, width: 2)), HazardValidationCodes.PlacementBounds);
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.UnstablePF, 12, 6, width: 4), FlatRoom()), HazardValidationCodes.RouteUnsafe, "unwalkable");
            // Duplicate explicit placement.
            var duplicate = V(b =>
            {
                b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6);
                b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6);
            });
            Fixtures.HasError(duplicate, HazardValidationCodes.Duplicate, "duplicates");
            // Overlapping hazard.
            var overlap = V(b =>
            {
                b.AddHazard("A", HazardType.UnstablePF, 12, 11, width: 6);
                b.AddHazard("A", HazardType.UnstablePF, 14, 11, width: 2);
            });
            Fixtures.HasError(overlap, HazardValidationCodes.PlacementOverlap, "overlaps another hazard");
            Fixtures.HasError(V(b => b.AddHazard("A", (HazardType)99, 12, 11)), HazardValidationCodes.TypeUnsupported, "unknown hazard type");
            Fixtures.HasError(V(b => b.AddHazard("Missing", HazardType.UnstablePF, 12, 11, width: 6)), HazardValidationCodes.UnknownRoom, "not defined");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 2, 11), FlatRoom()), HazardValidationCodes.PlacementOverlap, "protected");
        });

        runner.Case("hazards: Spikes and LightningWall explicit placement and validation", () =>
        {
            using var p = new TestProject();
            var biome = MakeBiome(p, FlatRoom(), b =>
            {
                b.AddHazard("A", HazardType.Spikes, 12, 11, width: 4);
                b.AddHazard("A", HazardType.LightningWall, 17, 11);
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            string tmx = System.Text.Encoding.UTF8.GetString(compiled.Files!["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]);
            Check.Contains(tmx, "type=\"Spikes\" x=\"288\" y=\"264\" width=\"96\" height=\"24\"", "Spikes marker rectangle");
            Check.Contains(tmx, "type=\"LightningWall\" x=\"408\" y=\"264\" width=\"24\" height=\"24\"", "LightningWall marker rectangle");
            using var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]);
            var placements = plan.RootElement.GetProperty("extensions").GetProperty("hazards").GetProperty("rooms").GetProperty("A").GetProperty("placements");
            Check.Equal(2, placements.GetArrayLength());
            Check.Equal("Spikes", placements[0].GetProperty("type").GetString());
            Check.Equal("LightningWall", placements[1].GetProperty("type").GetString());
            var generation = HazardsExtension(compiled, generation: true);
            Check.Equal(2, generation.GetProperty("total").GetInt32());
            Check.Equal(1, generation.GetProperty("byType").GetProperty("Spikes").GetInt32());
            Check.Equal(1, generation.GetProperty("byType").GetProperty("LightningWall").GetInt32());

            ValidationReport V(Action<Biome> configure, string? roomJson = null)
            {
                using var t = new TestProject();
                return MakeBiome(t, roomJson ?? FlatRoom(), configure).Validate(t.Root);
            }
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 12, 11, width: 4, height: 2)), HazardValidationCodes.PlacementIneligible, "1 cell high");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 12, 5)), HazardValidationCodes.PlacementIneligible, "solid stone floor");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 12, 11, width: 0)), HazardValidationCodes.PlacementBounds);
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 12, 11, width: 2, surface: HazardSurface.Wall)), HazardValidationCodes.SurfaceUnsupported);
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.Spikes, 12, 11, width: 2, surface: HazardSurface.Floor | HazardSurface.Wall)), HazardValidationCodes.SurfaceUnsupported);
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.LightningWall, 12, 11, width: 2)), HazardValidationCodes.PlacementIneligible, "1 x 1");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.LightningWall, 12, 11, height: 2)), HazardValidationCodes.PlacementIneligible, "1 x 1");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.LightningWall, 12, 5)), HazardValidationCodes.PlacementIneligible, "solid stone floor");
            Fixtures.HasError(V(b => b.AddHazard("A", HazardType.LightningWall, 12, 11, surface: HazardSurface.Ceiling)), HazardValidationCodes.SurfaceUnsupported);
            Fixtures.HasError(V(b =>
            {
                b.AddHazard("A", HazardType.Spikes, 12, 11, width: 4);
                b.AddHazard("A", HazardType.LightningWall, 13, 11);
            }), HazardValidationCodes.PlacementOverlap, "overlaps another hazard");
            var examRoom = FlatRoom(30, 20, 12, [Marker("Examinable", 14, 11, props: new() { ["customId"] = "test.notice" })]);
            Fixtures.HasError(V(b =>
            {
                b.AddHazard("A", HazardType.Spikes, 13, 11, width: 3);
                b.AddText("test.notice", "Notice", "A test notice.");
            }, examRoom), HazardValidationCodes.PlacementOverlap, "protected");
        });

        runner.Case("hazards: procedural UnstablePF is deterministic, spans runs and reports optional/mandatory zero placements", () =>
        {
            using var p = new TestProject();
            var bridge = BridgeRoom();
            var biome = MakeBiome(p, bridge, b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.UnstablePF, Mandatory = true, MinCount = 1, MaxCount = 1,
                MinWidth = 2, MaxWidth = 6, MinSpacing = 1,
            }));
            Fixtures.Clean(biome.Validate(p.Root));
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            var markers = first.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "UnstablePF").ToList();
            Check.Equal(1, markers.Count);
            Check.Equal(12, markers[0].X);
            Check.Equal(11, markers[0].Y);
            Check.Equal(6, markers[0].W, "procedural plank spans the run");
            Check.Equal(1, markers[0].H);
            Check.Equal(HazardExtensionText(first), HazardExtensionText(second), "plan extension deterministic");
            Check.Equal(HazardExtensionText(first, true), HazardExtensionText(second, true), "generation extension deterministic");
            var ext = HazardsExtension(first);
            var placement = ext.GetProperty("rooms").GetProperty("A").GetProperty("placements")[0];
            Check.Equal("rule", placement.GetProperty("source").GetString());
            Check.Equal(0, placement.GetProperty("ruleIndex").GetInt32());
            Check.Equal("Floor", placement.GetProperty("surface").GetString());
            var ruleSummary = ext.GetProperty("rooms").GetProperty("A").GetProperty("rules")[0];
            Check.Equal(1, ruleSummary.GetProperty("placed").GetInt32());
            Check.Equal(6, ruleSummary.GetProperty("eligibleCells").GetInt32());
            Check.Equal(1, ruleSummary.GetProperty("candidates").GetInt32());

            // Two separated gaps: mandatory count 2 spans both runs.
            using var p2 = new TestProject();
            var two = MakeBiome(p2, TwoGapRoom(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.UnstablePF, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinWidth = 2, MaxWidth = 4, MinSpacing = 1,
            }));
            Fixtures.Clean(two.Validate(p2.Root));
            var compiledTwo = BiomeCompiler.CreateFiles(two, p2.Root);
            Check.True(compiledTwo.Report.IsValid, compiledTwo.Report.Format());
            var twoMarkers = compiledTwo.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "UnstablePF").OrderBy(m => m.X).ToList();
            Check.Equal(2, twoMarkers.Count);
            Check.True(twoMarkers.Any(m => m.X == 14 && m.Y == 11 && m.W == 4), "first gap spanned");
            Check.True(twoMarkers.Any(m => m.X == 32 && m.Y == 11 && m.W == 4), "second gap spanned");
            using (var plan = JsonDocument.Parse(compiledTwo.Files!["plan/biome-plan.json"]))
            {
                var loose = plan.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A").GetProperty("loose").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                Check.Equal(8, loose.Length, "both 4-cell gaps are loose");
            }

            // Flat floor has no air gaps: mandatory fails BF5208, optional warns BF5210 and still builds.
            Fixtures.HasError(MakeBiome(p, FlatRoom(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.UnstablePF, Mandatory = true, MinCount = 1, MaxCount = 1,
            })).Validate(p.Root), HazardValidationCodes.InsufficientEligible, "eligible candidate");
            var optional = MakeBiome(p, FlatRoom(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.UnstablePF, Mandatory = false, MinCount = 0, MaxCount = 1,
            }));
            var optionalReport = optional.Validate(p.Root);
            Check.True(optionalReport.IsValid, optionalReport.Format());
            Fixtures.HasWarning(optionalReport, HazardValidationCodes.NoCandidates);
            var optionalCompiled = BiomeCompiler.CreateFiles(optional, p.Root);
            Check.True(optionalCompiled.Report.IsValid, optionalCompiled.Report.Format());
            Check.Equal(0, optionalCompiled.Resolved!.RoomByName["A"].Markers.Length, "no marker added for empty optional rule");
            using (var plan = JsonDocument.Parse(optionalCompiled.Files!["plan/biome-plan.json"]))
            {
                var room = plan.RootElement.GetProperty("extensions").GetProperty("hazards").GetProperty("rooms").GetProperty("A");
                Check.Equal(0, room.GetProperty("placements").GetArrayLength());
                Check.Equal(0, room.GetProperty("rules")[0].GetProperty("placed").GetInt32());
                Check.Equal(0, plan.RootElement.GetProperty("extensions").GetProperty("hazards").GetProperty("total").GetInt32());
            }
        });

        runner.Case("hazards: procedural Spikes/LightningWall density, spacing, bounds/regions and determinism", () =>
        {
            using var p = new TestProject();
            var room = FlatRoom(60, 20, 12);
            var rule = new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, MinCount = 0, MaxCount = 8, Density = 5,
                MinSpacing = 1, MinWidth = 1, MaxWidth = 4, Surfaces = HazardSurface.Floor,
            };
            var biome = MakeBiome(p, room, b => b.AddHazardRule(rule));
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var markers = compiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, markers.Count, "density 5 per 100 over 42 eligible floor cells targets 2");
            Check.True(markers.All(m => m.Y == 11 && m.W >= 1 && m.W <= 4 && m.X >= 9 && m.X + m.W <= 51), "placements within door-safe floor run");
            for (int i = 0; i < markers.Count; i++)
                for (int j = i + 1; j < markers.Count; j++)
                {
                    var a = new HazardTestBox(markers[i].X, markers[i].Y, markers[i].W, 1);
                    var b = new HazardTestBox(markers[j].X, markers[j].Y, markers[j].W, 1);
                    Check.True(a.Spaced(b, 1), "MinSpacing=1 respected");
                }
            var ext = HazardsExtension(compiled);
            Check.Equal(42, ext.GetProperty("rooms").GetProperty("A").GetProperty("rules")[0].GetProperty("eligibleCells").GetInt32());
            Check.Equal(2, ext.GetProperty("rooms").GetProperty("A").GetProperty("rules")[0].GetProperty("placed").GetInt32());

            // Repeated builds on the same biome and a visually different biome with the same id/room/rule produce identical hazard data.
            var again = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.Equal(HazardExtensionText(compiled), HazardExtensionText(again), "repeat build deterministic");
            using var p2 = new TestProject();
            var decorated = MakeBiome(p2, room, b =>
            {
                b.LookBiome = "PrisonStart";
                b.SkyTop = "#000000";
                b.AddPicture("deco", "assets/floor.png");
                b.PlacePictureOnFloor("A", "deco", column: 10, floorRow: 12);
                b.AddHazardRule(rule);
            });
            var decoratedCompiled = BiomeCompiler.CreateFiles(decorated, p2.Root);
            Check.True(decoratedCompiled.Report.IsValid, decoratedCompiled.Report.Format());
            Check.Equal(HazardExtensionText(compiled), HazardExtensionText(decoratedCompiled), "hazard placement independent of visual settings");
            Check.Equal(HazardExtensionText(compiled, true), HazardExtensionText(decoratedCompiled, true), "generation extension independent of visual settings");

            // Spacing can make a mandatory rule impossible.
            Fixtures.HasError(MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinSpacing = 30, MinWidth = 1, MaxWidth = 1,
            })).Validate(p.Root), HazardValidationCodes.SpacingImpossible, "MinSpacing=30");

            // Spacing is enforced for a satisfiable rule.
            var spacedBiome = MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinSpacing = 5, MinWidth = 1, MaxWidth = 1,
            }));
            Fixtures.Clean(spacedBiome.Validate(p.Root));
            var spaced = BiomeCompiler.CreateFiles(spacedBiome, p.Root).Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, spaced.Count);
            Check.True(Math.Abs(spaced[0].X - spaced[1].X) >= 6, "spacing between single-cell markers is at least 5 empty cells");

            // Bounds and regions restrict procedural candidates.
            var boundedBiome = MakeBiome(p, FlatRoom(40, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                Bounds = new HazardRegion(20, 0, 10, 12),
                Regions = [new HazardRegion(20, 0, 5, 12)],
                MinWidth = 1, MaxWidth = 1,
            }));
            Fixtures.Clean(boundedBiome.Validate(p.Root));
            var bounded = BiomeCompiler.CreateFiles(boundedBiome, p.Root).Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, bounded.Count);
            Check.True(bounded.All(m => m.X is >= 20 and <= 24 && m.Y == 11), "region keeps placements in x 20..24");

            // LightningWall procedural placement is 1x1 on floor cells and deterministic.
            var wallBiome = MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.LightningWall, Mandatory = true, MinCount = 2, MaxCount = 2, MinSpacing = 2,
            }));
            Fixtures.Clean(wallBiome.Validate(p.Root));
            var wallCompiled = BiomeCompiler.CreateFiles(wallBiome, p.Root);
            var walls = wallCompiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "LightningWall").ToList();
            Check.Equal(2, walls.Count);
            Check.True(walls.All(m => m.W == 1 && m.H == 1 && m.Y == 11 && m.X >= 9 && m.X <= 20), "LightningWall 1x1 floor markers");
            Check.Equal(HazardExtensionText(wallCompiled), HazardExtensionText(BiomeCompiler.CreateFiles(wallBiome, p.Root)), "LightningWall deterministic");

            // Region with no floor: mandatory error vs optional warning.
            Fixtures.HasError(MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 1, MaxCount = 1,
                Bounds = new HazardRegion(10, 0, 5, 3),
            })).Validate(p.Root), HazardValidationCodes.InsufficientEligible, "eligible candidate");
            var optionalEmpty = MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = false, MinCount = 0, MaxCount = 1,
                Bounds = new HazardRegion(10, 0, 5, 3),
            })).Validate(p.Root);
            Check.True(optionalEmpty.IsValid, optionalEmpty.Format());
            Fixtures.HasWarning(optionalEmpty, HazardValidationCodes.NoCandidates);

            // A positive MinCount is still a required minimum even when Mandatory is false.
            Fixtures.HasError(MakeBiome(p, FlatRoom(30, 20, 12), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = false, MinCount = 1, MaxCount = 1,
                Bounds = new HazardRegion(10, 0, 5, 3),
            })).Validate(p.Root), HazardValidationCodes.InsufficientEligible, "requires at least 1");
        });

        runner.Case("hazards: procedural placement avoids doors, examinables, ladders, stairs and lifts", () =>
        {
            using var p = new TestProject();

            // Examinable interaction point and door bands.
            string examRoom = FlatRoom(40, 20, 12, [Marker("Examinable", 14, 11, props: new() { ["customId"] = "test.notice" })]);
            var examBiome = MakeBiome(p, examRoom, b =>
            {
                b.AddText("test.notice", "Notice", "A test notice.");
                b.AddHazardRule(new HazardRule
                {
                    Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 3, MaxCount = 3,
                    MinWidth = 1, MaxWidth = 1,
                });
            });
            Fixtures.Clean(examBiome.Validate(p.Root));
            var examCompiled = BiomeCompiler.CreateFiles(examBiome, p.Root);
            var examSpikes = examCompiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(3, examSpikes.Count);
            Check.True(examSpikes.All(m => m.Y == 11 && m.X >= 9 && m.X <= 30), "door bands avoided");
            Check.True(examSpikes.All(m => m.X is < 13 or > 15), "examinable protection zone avoided");

            // Ladder column and landing (the final room has the expected experimental ladder warning).
            var ladderBiome = MakeBiome(p, LadderRoomWide(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinWidth = 1, MaxWidth = 2,
            }));
            var ladderReport = ladderBiome.Validate(p.Root);
            Check.True(ladderReport.IsValid, ladderReport.Format());
            Fixtures.HasWarning(ladderReport, ValidationCodes.RoomLadderExperimental);
            var ladderCompiled = BiomeCompiler.CreateFiles(ladderBiome, p.Root);
            var ladderSpikes = ladderCompiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, ladderSpikes.Count);
            Check.True(ladderSpikes.All(m => m.Y == 15 && m.X >= 9 && m.X + m.W <= 31), "door bands avoided in ladder room");
            Check.True(ladderSpikes.All(m => m.X > 23 || m.X + m.W <= 18), "ladder/landing/tower protection zone avoided");

            // Stair flight and head/foot landings.
            var stairsBiome = MakeBiome(p, StairsRoom(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinWidth = 1, MaxWidth = 2,
            }));
            Fixtures.Clean(stairsBiome.Validate(p.Root));
            var stairsCompiled = BiomeCompiler.CreateFiles(stairsBiome, p.Root);
            var stairsSpikes = stairsCompiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, stairsSpikes.Count);
            Check.True(stairsSpikes.All(m => m.Y == 11 && m.X >= 18 && m.X + m.W <= 27), "stairs and landings avoided");

            // Lift shaft, plates and landing cells.
            var liftBiome = MakeBiome(p, LiftRoom(), b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes, Mandatory = true, MinCount = 2, MaxCount = 2,
                MinWidth = 1, MaxWidth = 2,
            }));
            Fixtures.Clean(liftBiome.Validate(p.Root));
            var liftCompiled = BiomeCompiler.CreateFiles(liftBiome, p.Root);
            var liftSpikes = liftCompiled.Resolved!.RoomByName["A"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(2, liftSpikes.Count);
            Check.True(liftSpikes.All(m => (m.Y == 15 && m.X >= 22 && m.X + m.W <= 31) || (m.Y == 35 && m.X >= 9 && m.X + m.W <= 14)),
                "lift shaft and plates avoided");
        });

        runner.Case("hazards: validation codes, limits, duplicates and no-op when unconfigured", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> configure, string? roomJson = null)
            {
                using var t = new TestProject();
                return MakeBiome(t, roomJson ?? FlatRoom(), configure).Validate(t.Root);
            }
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = (HazardType)99 })), HazardValidationCodes.TypeUnsupported);
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Surfaces = HazardSurface.Wall })), HazardValidationCodes.SurfaceUnsupported);
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Surfaces = HazardSurface.None })), HazardValidationCodes.SurfaceUnsupported);
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "", Type = HazardType.Spikes })), HazardValidationCodes.RuleInvalid, "room name");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "Missing", Type = HazardType.Spikes })), HazardValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MinCount = 3, MaxCount = 2 })), HazardValidationCodes.RuleInvalid, "MinCount");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MaxCount = 0 })), HazardValidationCodes.RuleInvalid, "MaxCount");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MaxCount = 33 })), HazardValidationCodes.RuleInvalid, "MaxCount");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Density = 0 })), HazardValidationCodes.RuleInvalid, "Density");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Density = double.NaN })), HazardValidationCodes.RuleInvalid, "Density");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MinSpacing = -1 })), HazardValidationCodes.RuleInvalid, "MinSpacing");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MinWidth = 4, MaxWidth = 2 })), HazardValidationCodes.RuleInvalid, "width limits");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.LightningWall, MaxWidth = 2 })), HazardValidationCodes.RuleInvalid, "LightningWall");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Bounds = new HazardRegion(28, 0, 5, 4) })), HazardValidationCodes.RuleInvalid, "Bounds");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, Regions = [] })), HazardValidationCodes.RuleInvalid, "Regions");
            Fixtures.HasError(V(b => b.AddHazardRule(new HazardRule
            {
                Room = "A", Type = HazardType.Spikes,
                Bounds = new HazardRegion(10, 0, 5, 10),
                Regions = [new HazardRegion(14, 0, 5, 10)],
            })), HazardValidationCodes.RuleInvalid, "contained in Bounds");
            Fixtures.HasError(V(b =>
            {
                var r = new HazardRule { Room = "A", Type = HazardType.Spikes, MinCount = 0, MaxCount = 1 };
                b.AddHazardRule(r).AddHazardRule(r);
            }), HazardValidationCodes.Duplicate, "duplicates an earlier hazard rule");

            // Per-room marker cap: 33 explicit placements.
            var manyExplicit = V(b =>
            {
                for (int i = 0; i < 33; i++)
                    b.AddHazard("A", HazardType.Spikes, 9 + i, 11);
            }, FlatRoom(60, 20, 12));
            Fixtures.HasError(manyExplicit, HazardValidationCodes.LimitExceeded, "per-room limit");

            // Configured explicit + rule maxima over cap.
            Fixtures.HasError(V(b =>
            {
                b.AddHazard("A", HazardType.Spikes, 12, 11);
                b.AddHazardRule(new HazardRule { Room = "A", Type = HazardType.Spikes, MaxCount = 32 });
            }), HazardValidationCodes.LimitExceeded, "per-room limit");

            // 65 rules exceed the biome rule cap.
            Fixtures.HasError(V(b =>
            {
                for (int i = 0; i < 65; i++)
                    b.AddHazardRule(new HazardRule
                    {
                        Room = "A", Type = HazardType.Spikes, Bounds = new HazardRegion(9 + (i % 8), 0, 1, 12),
                        MinSpacing = i,
                    });
            }), HazardValidationCodes.LimitExceeded, "hazard rules");

            // No hazards configured: no extension, no markers, identical behavior to before the feature.
            using var clean = new TestProject();
            var minimal = clean.MinimalBiome();
            Fixtures.Clean(minimal.Validate(clean.Root));
            var compiled = BiomeCompiler.CreateFiles(minimal, clean.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            Check.Equal(0, compiled.Resolved!.RoomByName["A"].Markers.Length, "no markers added");
            using var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]);
            Check.False(plan.RootElement.TryGetProperty("extensions", out _), "no plan extensions added");
            using var generation = JsonDocument.Parse(compiled.Files["generation.json"]);
            Check.False(generation.RootElement.TryGetProperty("extensions", out _), "no generation extensions added");
            Check.False(System.Text.Encoding.UTF8.GetString(compiled.Files["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]).Contains("Spikes", StringComparison.Ordinal), "no hazard markers in TMX");
        });
    }
}

// Small local copy of the spacing rule used only to assert test expectations.
internal readonly record struct HazardTestBox(int X, int Y, int W, int H)
{
    public bool Spaced(HazardTestBox other, int spacing)
    {
        bool overlaps = X < other.X + other.W && other.X < X + W && Y < other.Y + other.H && other.Y < Y + H;
        if (overlaps) return false;
        if (spacing <= 0) return true;
        int gapX = Math.Max(0, Math.Max(other.X - (X + W), X - (other.X + other.W)));
        int gapY = Math.Max(0, Math.Max(other.Y - (Y + H), Y - (other.Y + other.H)));
        return gapX >= spacing || gapY >= spacing;
    }
}
