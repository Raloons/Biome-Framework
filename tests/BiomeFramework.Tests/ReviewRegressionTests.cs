using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Game;
using BiomeFramework.Imaging;
using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework.Tests;

/// <summary>
/// Test-only artifact probe used by the integration review to exercise reserved-path conflicts
/// and the compiler's defensive 64-picture cap. It acts only on two dedicated biome ids.
/// </summary>
internal sealed class ReviewArtifactProbe : IBiomeArtifactFeature
{
    public string Name => "review.probe";

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        if (context.Resolved.Biome.Id == "BF_ReviewReserved")
        {
            context.PutText("mods/playable/level.json", "{}\n");
        }
        else if (context.Resolved.Biome.Id == "BF_ReviewOvercap")
        {
            var image = new PngImage(1, 1);
            image.Fill(200, 100, 50, 255);
            context.PutPlanAsset("probe-1px.png", image.Encode());
            for (int i = 0; i < 65; i++)
                context.AddPlanPicture("A", "probe-1px.png", 0, 0, 1, 1);
        }
        else if (context.Resolved.Biome.Id == "BF_ReviewMissingAsset")
        {
            context.AddPlanPicture("A", "missing.png", 0, 0, 1, 1);
        }
    }

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new ReviewArtifactProbe());
#pragma warning restore CA2255
}

/// <summary>Independent cross-subsystem integration and regression checks for the review pass.</summary>
public static class ReviewRegressionTests
{
    private static Biome ProfileBiome(TestProject p)
    {
        var biome = p.BaseBiome();
        // Match the test assembly's embedded BiomeProfile so BiomePlan.Parse accepts generated plans.
        biome.RoomPrefix = BiomeProfile.Current.RoomPrefix;
        biome.PicturesFolder = BiomeProfile.Current.Pictures;
        return biome;
    }

    private static Biome SingleRoomBiome(TestProject p, string id = "TestBiome")
    {
        var biome = new Biome(id)
        {
            DisplayName = "Review Biome",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
            RoomPrefix = BiomeProfile.Current.RoomPrefix,
            PicturesFolder = BiomeProfile.Current.Pictures,
        };
        biome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static Biome ProceduralBiome(TestProject p, Action<Biome> configure)
    {
        var biome = ProfileBiome(p);
        biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = 3 });
        biome.AddPool("p", "Combat");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure(biome);
        return biome;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProject(Biome biome, string projectRoot, params string[] args)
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
            return (code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    private static JsonObject ParseObject(byte[] bytes) => JsonNode.Parse(bytes)!.AsObject();

    public static void Register(TestRunner runner)
    {
        runner.Case("review: 64-picture cap counts combined atmosphere, decoration and tile contributions", () =>
        {
            using var p = new TestProject();
            p.WritePng("assets/art.png", 8, 8, (200, 120, 40, 255));
            p.WritePng("assets/glow.png", 8, 8, (255, 230, 160, 255));

            Biome WithBasePictures(int existing, Action<Biome> configure)
            {
                var biome = SingleRoomBiome(p);
                biome.AddPicture("dot", "assets/floor.png");
                for (int i = 0; i < existing; i++) biome.PlacePicture("A", "dot", 0, 0);
                configure(biome);
                return biome;
            }

            void AddAtmosphere(Biome biome) =>
                biome.AddAtmosphere(new RainAtmosphere
                {
                    Name = "rain",
                    Rooms = ["A"],
                    Lights = [new AtmosphereLight { Room = "A", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
                });

            // 62 base pictures + 1 atmosphere light (63) + a lit decoration (2 slots) = 65 > 64.
            var decorated = WithBasePictures(62, biome =>
            {
                AddAtmosphere(biome);
                biome.AddDecoration("lit", new DecorationDefinition
                {
                    Variants = [new("assets/art.png")],
                    Light = new DecorationLight("assets/glow.png", Radius: 32),
                });
                biome.PlaceDecoration("A", "lit", 20, 40);
            });
            var decoratedReport = decorated.Validate(p.Root);
            Check.False(decoratedReport.IsValid, "combined atmosphere + decoration over cap must be invalid");
            Fixtures.HasError(decoratedReport, DecorationCodes.CapacityExceeded, "64");

            // 62 base pictures + 1 atmosphere light + 1 tile overlay = exactly 64: valid and parseable.
            var exact = WithBasePictures(62, biome =>
            {
                AddAtmosphere(biome);
                biome.AddTile("fg", new TileDefinition
                {
                    Texture = "assets/floor.png", Collision = TileCollision.None, Role = TileRole.Foreground,
                });
                biome.PaintTile("A", "fg", 2, 2, 2, 2);
            });
            var exactCompiled = BiomeCompiler.CreateFiles(exact, p.Root);
            Check.True(exactCompiled.Report.IsValid, exactCompiled.Report.Format());
            using (var stream = new MemoryStream(exactCompiled.Files!["plan/biome-plan.json"]))
            {
                var plan = BiomePlan.Parse(stream);
                Check.Equal(64, plan.Rooms["BF_ExampleBiome_A"].Pictures.Length, "exactly 64 plan pictures accepted");
            }

            // 62 base pictures + 1 atmosphere light + 2 tile layer overlays = 65 > 64.
            var tiled = WithBasePictures(62, biome =>
            {
                AddAtmosphere(biome);
                biome.AddTile("fg", new TileDefinition
                {
                    Texture = "assets/floor.png", Collision = TileCollision.None, Role = TileRole.Foreground,
                });
                biome.AddTile("back", new TileDefinition
                {
                    Texture = "assets/floor.png", Collision = TileCollision.None, Role = TileRole.Background,
                });
                biome.PaintTile("A", "fg", 2, 2, 2, 2);
                biome.PaintTile("A", "back", 2, 2, 2, 2);
            });
            var tiledReport = tiled.Validate(p.Root);
            Check.False(tiledReport.IsValid, "combined atmosphere + tiles over cap must be invalid");
            Fixtures.HasError(tiledReport, TileValidationCodes.TooManyPictures, "64");
        });

        runner.Case("review: decorations on generated variants are selected and recorded for every variant", () =>
        {
            using var p = new TestProject();
            p.WritePng("assets/art.png", 8, 8, (210, 140, 60, 255));

            var biome = ProceduralBiome(p, b =>
            {
                b.AddDecoration("art", new DecorationDefinition { Variants = [new("assets/art.png")] });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "all", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 1, Required = true,
                });
            });
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var planExt = ParseObject(compiled.Files!["plan/biome-plan.json"])["extensions"]!["decorations"]!.AsObject();
            var planRooms = planExt["rooms"]!.AsObject();
            foreach (string name in new[] { "Combat", "Combat__v1", "Combat__v2" })
            {
                Check.True(planRooms.ContainsKey(name), "plan decorations metadata includes " + name);
                Check.Equal(1, planRooms[name]!["pictures"]!.AsArray().Count, "one decoration for " + name);
            }
            var generationExt = ParseObject(compiled.Files!["generation.json"])["extensions"]!["decorations"]!.AsObject();
            Check.Equal(3, generationExt["totalDecorations"]!.GetValue<int>(), "generation total includes variants");
            Check.True(generationExt["rooms"]!.AsObject().ContainsKey("Combat__v2"), "generation metadata includes generated variant");
            var plan = ParseObject(compiled.Files!["plan/biome-plan.json"]);
            foreach (string suffix in new[] { "", "__v1", "__v2" })
            {
                var room = plan["rooms"]!["BF_ExampleBiome_Combat" + suffix]!.AsObject();
                Check.Equal(1, room["pictures"]!.AsArray().Count, "plan picture added to generated variant " + suffix);
            }
            using (var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]))
                BiomePlan.Parse(stream);

            using var p2 = new TestProject();
            p2.WritePng("assets/art.png", 8, 8, (210, 140, 60, 255));
            var selective = ProceduralBiome(p2, b =>
            {
                b.AddDecoration("art", new DecorationDefinition { Variants = [new("assets/art.png")] });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "selected", Decoration = "art", Rooms = ["Combat"], ExcludeRooms = ["Combat__v2"],
                    Anchors = DecorationAnchors.Floor, MaxPerRoom = 1,
                });
            });
            var selectiveCompiled = BiomeCompiler.CreateFiles(selective, p2.Root);
            Check.True(selectiveCompiled.Report.IsValid, selectiveCompiled.Report.Format());
            var selectiveRooms = ParseObject(selectiveCompiled.Files!["plan/biome-plan.json"])["extensions"]!["decorations"]!["rooms"]!.AsObject();
            Check.SequenceEqual(new[] { "Combat", "Combat__v1" }, selectiveRooms.Select(kv => kv.Key), "logical room selects all variants and exclude works");

            using var p3 = new TestProject();
            p3.WritePng("assets/art.png", 8, 8, (210, 140, 60, 255));
            var explicitOnGenerated = ProceduralBiome(p3, b =>
            {
                b.AddDecoration("art", new DecorationDefinition { Variants = [new("assets/art.png")] });
                b.PlaceDecoration("Combat", "art", 10, 10);
            });
            Fixtures.HasError(explicitOnGenerated.Validate(p3.Root), DecorationCodes.PlacementInvalid, "generated room");
        });

        runner.Case("review: atmosphere rooms expand for a generated logical room and logical lights are rejected as ambiguous", () =>
        {
            using var p = new TestProject();
            var biome = ProceduralBiome(p, b =>
            {
                b.AddAtmosphere(new RainAtmosphere
                {
                    Name = "genrain",
                    Rooms = ["Combat"],
                });
            });
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = ParseObject(compiled.Files!["plan/biome-plan.json"]);
            var def = plan["extensions"]!["atmosphere"]!["definitions"]![0]!.AsObject();
            var rooms = def["rooms"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            Check.SequenceEqual(
                new[] { "BF_ExampleBiome_Combat", "BF_ExampleBiome_Combat__v1", "BF_ExampleBiome_Combat__v2" },
                rooms, "atmosphere target rooms include every variant");
            Check.Equal(0, def["lights"]!.AsArray().Count, "no lights on generated variants");
            var generation = ParseObject(compiled.Files!["generation.json"]);
            Check.Equal(0, generation["extensions"]!["atmosphere"]!["lights"]!.GetValue<int>(), "no generated lights counted");
            using (var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]))
                BiomePlan.Parse(stream);

            using var bad = new TestProject();
            var logicalLight = ProceduralBiome(bad, b => b.AddAtmosphere(new RainAtmosphere
            {
                Name = "genlight",
                Rooms = ["Combat"],
                Lights = [new AtmosphereLight { Room = "Combat", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
            }));
            Fixtures.HasError(logicalLight.Validate(bad.Root), AtmosphereCodes.InvalidLight, "generated logical room");

            using var variant = new TestProject();
            var variantLight = ProceduralBiome(variant, b => b.AddAtmosphere(new RainAtmosphere
            {
                Name = "variantlight",
                Rooms = ["Combat"],
                Lights = [new AtmosphereLight { Room = "Combat__v1", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
            }));
            var variantCompiled = BiomeCompiler.CreateFiles(variantLight, variant.Root);
            Check.True(variantCompiled.Report.IsValid, variantCompiled.Report.Format());
            var variantPlan = ParseObject(variantCompiled.Files!["plan/biome-plan.json"]);
            var variantDef = variantPlan["extensions"]!["atmosphere"]!["definitions"]![0]!.AsObject();
            Check.Equal(1, variantDef["lights"]!.AsArray().Count, "one light metadata entry for the explicit variant");
            Check.Equal("BF_ExampleBiome_Combat__v1", variantDef["lights"]![0]!["room"]!.GetValue<string>(), "explicit variant light room");
            var variantRoom = variantPlan["rooms"]!["BF_ExampleBiome_Combat__v1"]!.AsObject();
            Check.True(variantRoom["pictures"]!.AsArray().Any(pic =>
                pic!["file"]!.GetValue<string>().EndsWith("atmo-glow-ffe0a0.png", StringComparison.Ordinal)),
                "glow picture added to the explicit variant");
        });

        runner.Case("review: tiles targeting a generated logical room apply to every variant", () =>
        {
            using var p = new TestProject();
            p.WritePng("assets/tile.png", 24, 24, (120, 160, 90, 255));
            var biome = ProceduralBiome(p, b =>
            {
                b.AddTile("glow", new TileDefinition
                {
                    Texture = "assets/tile.png", Collision = TileCollision.None, Role = TileRole.Foreground,
                });
                b.PaintTile("Combat", "glow", 2, 2, 3, 2);
                b.AddMaterial("marble", new TerrainMaterial
                {
                    Textures = ["assets/tile.png"], Collision = TileCollision.Solid, Role = TileRole.Solid,
                });
                b.FillRoomMaterial("Combat", "marble");
            });
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = ParseObject(compiled.Files!["plan/biome-plan.json"]);
            var tileExt = plan["extensions"]!["tiles"]!["rooms"]!.AsObject();
            foreach (string suffix in new[] { "", "__v1", "__v2" })
            {
                string variant = "Combat" + suffix;
                var roomPlan = plan["rooms"]!["BF_ExampleBiome_" + variant]!.AsObject();
                var pictures = roomPlan["pictures"]!.AsArray();
                Check.True(pictures.Count >= 2, "overlays added to generated variant " + variant);
                foreach (var picture in pictures)
                    Check.True(compiled.Files!.ContainsKey("plan/" + picture!["file"]!.GetValue<string>()), "overlay asset exists for " + variant);
                Check.True(tileExt.ContainsKey(variant), "tile metadata covers " + variant);
                var roomTiles = tileExt[variant]!.AsObject();
                Check.Equal(6, roomTiles["paintedCells"]!["glow"]!.GetValue<int>(), "paint coverage for " + variant);
                Check.True(roomTiles["paintedCells"]!["marble"]!.GetValue<int>() > 0, "fill coverage for " + variant);
                Check.Equal(2, roomTiles["assignments"]!.AsArray().Count, "both directives recorded for " + variant);
            }
            using (var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]))
                BiomePlan.Parse(stream);

            using var p2 = new TestProject();
            p2.WritePng("assets/tile.png", 24, 24, (120, 160, 90, 255));
            var bad = ProceduralBiome(p2, b =>
            {
                b.AddTile("glow", new TileDefinition
                {
                    Texture = "assets/tile.png", Collision = TileCollision.None, Role = TileRole.Foreground,
                });
                b.PaintTile("Combat", "glow", 100, 2, 1, 1);
            });
            Fixtures.HasError(bad.Validate(p2.Root), TileValidationCodes.InvalidAssignment, "outside room");
        });

        runner.Case("review: route-aware variety, generation, enemy estimate and CLI inspect use the compiled table", () =>
        {
            using var p = new TestProject();
            var biome = ProfileBiome(p);
            foreach (string room in new[] { "Entrance", "C1", "C2", "C3", "C4", "Landmark", "Treasure", "Exit" })
                biome.AddRoom(room, "rooms/a.json");
            biome.AddPool("start", "Entrance");
            biome.AddPool("combat", "C1", "C2", "C3", "C4");
            biome.AddPool("landmark", "Landmark");
            biome.AddPool("treasure", "Treasure");
            biome.AddPool("end", "Exit");
            biome.AddWay("start", "combat", "landmark", "treasure", "end");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddRoute("main", 100, route => route
                .Entrance("Entrance")
                .Pool("combat", 2, 3)
                .OptionalBranch("treasure", 0.25, branch => branch.Room("Treasure", RouteNodeRole.Treasure))
                .Landmark("Landmark")
                .Exit("Exit"));

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var table = biome.BuildWayTable();
            Check.True(table.Ways.Length > biome.Ways.Count, "route configuration adds compiled ways");
            var allRows = GraphPlanBuilder.AllRooms(table, biome.RoomPrefix);
            Check.Equal(allRows.Length, allRows.Distinct(StringComparer.Ordinal).Count(), "compiled route pools register each room once");
            long expectedVariety = GraphPlanBuilder.Variety(table);
            Check.Equal(expectedVariety, biome.Variety(), "Biome.Variety uses compiled table");
            var generation = ParseObject(compiled.Files!["generation.json"]);
            Check.Equal(expectedVariety, generation["variety"]!.GetValue<long>(), "generation variety uses compiled table");
            Check.Equal(table.Ways.Length, generation["ways"]!.AsArray().Count, "generation ways match compiled table");
            Check.True(generation["ways"]!.AsArray().Any(w => w!.AsArray().Any(pool => pool!.GetValue<string>().StartsWith("route:", StringComparison.Ordinal))),
                "generation ways include route synthetic pools");
            int expectedLevels = table.Ways.Length * 8 * 6;
            Check.Equal(expectedLevels, compiled.Resolved!.EnemyEstimate!.LevelsSimulated, "enemy estimate simulates compiled route ways");
            Check.Equal(expectedLevels, generation["enemyEstimate"]!["levelsSimulated"]!.GetValue<int>(), "generation records route-aware enemy estimate");

            var validate = RunProject(biome, p.Root, "validate");
            Check.Equal(0, validate.ExitCode, validate.StdOut + validate.StdErr);
            Check.Contains(validate.StdOut, $"{table.Ways.Length} way(s)", "validate reports compiled way count");
            var inspect = RunProject(biome, p.Root, "inspect", "--seed", "0");
            Check.Equal(0, inspect.ExitCode, inspect.StdOut + inspect.StdErr);
            Check.Contains(inspect.StdOut, $"ways: {table.Ways.Length};", "inspect reports compiled way count");
            Check.Contains(inspect.StdOut, "route:main:", "inspect lists compiled route ways");

            using var temp = new TempDir();
            string previewDir = Path.Combine(temp.Path, "route-preview");
            var preview = RunProject(biome, p.Root, "preview", "--seed", "0", "--output", previewDir);
            Check.Equal(0, preview.ExitCode, preview.StdOut + preview.StdErr);
            using (var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(previewDir, "summary.json"))))
                Check.Equal(expectedVariety, summary.RootElement.GetProperty("variety").GetInt64(), "preview summary variety uses compiled table");
            Check.Contains(File.ReadAllText(Path.Combine(previewDir, "index.html")), "route:main:", "preview lists compiled route ways");
        });

        runner.Case("review: all feature extensions coexist in one valid deterministic build and parse", () =>
        {
            using var p = new TestProject();
            p.WritePng("assets/art.png", 8, 8, (200, 120, 40, 255));
            p.WritePng("assets/glow.png", 8, 8, (255, 230, 160, 255));
            p.WriteText("rooms/a.json", Fixtures.RoomJson(width: 40, height: 20, west: 12, east: 12,
                rows: Enumerable.Range(0, 20).Select(y => new string(y < 12 ? '.' : '#', 40)).ToArray()));

            Biome Make()
            {
                var biome = SingleRoomBiome(p);
                biome.AddHazard("A", HazardType.Spikes, 15, 11, width: 3);
                biome.AddHazard("A", HazardType.LightningWall, 22, 11);
                biome.AddDecoration("art", new DecorationDefinition { Variants = [new("assets/art.png")] });
                biome.AddDecorationRule(new DecorationRule
                {
                    Name = "allDecor", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 1, Required = false,
                });
                biome.AddTile("fg", new TileDefinition
                {
                    Texture = "assets/floor.png", Collision = TileCollision.None, Role = TileRole.Foreground,
                });
                biome.PaintTile("A", "fg", 2, 2, 2, 2);
                biome.AddAtmosphere(new RainAtmosphere
                {
                    Name = "rain", Rooms = ["A"],
                    Lights = [new AtmosphereLight { Room = "A", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
                });
                biome.AddGameplay(new GameplayProperties
                {
                    GravityScale = 1.1,
                    Regions = [new GameplayRegion { Name = "calm", Room = "A", X = 2, Y = 2, Width = 2, Height = 2 }],
                });
                biome.AddEncounter(new EncounterDefinition
                {
                    Name = "trial",
                    RoomRoles = [new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" }],
                });
                biome.ConfigureRewards(options =>
                {
                    options.UseDefaults = false;
                    options.AddReward(RewardKind.Chest, "A", column: 5, row: 7);
                    options.SetLevelFields(new RewardLevelSettings { MinGold = 100 });
                });
                biome.AddEnemyPool("main", new EnemyPoolEntry("Archer", Weight: 1, MinCombatRoomsBefore: 0));
                return biome;
            }

            var first = BiomeCompiler.CreateFiles(Make(), p.Root);
            var second = BiomeCompiler.CreateFiles(Make(), p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            Check.True(first.Files is not null && second.Files is not null, "files built");
            Check.SequenceEqual(first.Files!.Keys.Order(StringComparer.Ordinal), second.Files!.Keys.Order(StringComparer.Ordinal), "same files");
            foreach (var (file, bytes) in first.Files)
                Check.SequenceEqual(bytes, second.Files[file], "deterministic " + file);
            var plan = ParseObject(first.Files["plan/biome-plan.json"]);
            var extensionKeys = plan["extensions"]!.AsObject().Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Check.SequenceEqual(
                new[] { "atmosphere", "decorations", "encounters", "enemies", "gameplay", "hazards", "rewards", "tiles" },
                extensionKeys, "all feature plan extensions coexist with unique keys");
            var generation = ParseObject(first.Files["generation.json"]);
            var generationKeys = generation["extensions"]!.AsObject().Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Check.SequenceEqual(
                new[] { "atmosphere", "decorations", "encounters", "enemies", "gameplay", "hazards", "rewards", "tiles" },
                generationKeys, "all feature generation extensions coexist");
            var level = ParseObject(first.Files["mods/playable/level.json"]);
            Check.Equal(100, level["minGold"]!.GetValue<int>(), "reward native level field emitted");
            Check.True(level["mobs"]!.AsArray().Any(m => m!["mob"]!.GetValue<string>() == "Archer"), "enemy native mob row emitted");
            using (var stream = new MemoryStream(first.Files["plan/biome-plan.json"]))
                BiomePlan.Parse(stream);
        });

        runner.Case("review: SDK discovery advertises capabilities for every merged subsystem", () =>
        {
            var capabilities = SdkDiscovery.BuiltInCapabilities.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string expected in new[]
                     {
                         "procedural-hybrid-geometry", "decorations-objects", "advanced-routes-weighted-selection",
                         "rewards-planning", "enemy-expansion", "atmosphere-weather", "gameplay-properties",
                         "encounter-extension-point", "custom-tiles-materials", "hazards-traps", "sdk-cli-inventory",
                     })
                Check.True(capabilities.Contains(expected), "capability advertised: " + expected);
            foreach (string feature in new[] { "atmosphere", "decorations", "encounters", "enemies", "gameplay", "hazards", "rewards", "routes", "tiles" })
                Check.True(BiomeFeatures.All.Any(f => f.Name == feature), "feature registered: " + feature);
            Check.True(SdkDiscovery.BuiltInCapabilities.All(c => !string.IsNullOrWhiteSpace(c.Description)), "capability descriptions present");
        });

        runner.Case("review: artifact features cannot overwrite reserved compiler outputs or exceed picture cap", () =>
        {
            using var p = new TestProject();
            var reserved = SingleRoomBiome(p, "BF_ReviewReserved");
            Check.Throws<BiomeBuildException>(() => BiomeCompiler.CreateFiles(reserved, p.Root), "reserved");

            var overcap = SingleRoomBiome(p, "BF_ReviewOvercap");
            Check.Throws<BiomeBuildException>(() => BiomeCompiler.CreateFiles(overcap, p.Root), "64-picture");

            var missingAsset = SingleRoomBiome(p, "BF_ReviewMissingAsset");
            Check.Throws<BiomeBuildException>(() => BiomeCompiler.CreateFiles(missingAsset, p.Root), "PutPlanAsset");
        });

        runner.Case("review: route selection, generated variants and runtime GraphPlan rooms agree", () =>
        {
            using var p = new TestProject();
            var biome = ProfileBiome(p);
            biome.AddRoom("Entrance", "rooms/a.json");
            biome.AddRoom("Exit", "rooms/a.json");
            biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = 2 });
            biome.AddPool("start", "Entrance");
            biome.AddPool("combat", "Combat");
            biome.AddPool("end", "Exit");
            biome.AddWay("start", "combat", "end");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddRoute("main", 100, route => route.Entrance("Entrance").Pool("combat", 1, 1).Exit("Exit"));

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var files = compiled.Files!;
            var table = biome.BuildWayTable();
            using var variantsStream = new MemoryStream(files["mods/playable/room-variants.json"]);
            var variants = RoomVariants.Parse(variantsStream);
            string logicalId = biome.RoomPrefix + "Combat";
            Check.Equal(2, variants.Rooms[logicalId].Length, "variant map has both variants");
            var allRows = GraphPlanBuilder.AllRooms(table, biome.RoomPrefix, variants);
            Check.Equal(4, allRows.Length, "route + variants register every room once");
            Check.Equal(allRows.Length, allRows.Distinct(StringComparer.Ordinal).Count(), "no duplicate runtime rows");
            foreach (string expected in new[]
                     {
                         biome.RoomPrefix + "Entrance", biome.RoomPrefix + "Exit",
                         biome.RoomPrefix + "Combat", biome.RoomPrefix + "Combat__v1",
                     })
                Check.True(allRows.Contains(expected), "registered row " + expected);
            for (int seed = 0; seed < 24; seed++)
            {
                var selected = biome.SelectWithVariants(seed);
                var shared = GraphPlanBuilder.BuildWithVariants(table, seed, biome.RoomPrefix, variants);
                Check.SequenceEqual(shared.Rooms, selected.Rooms, "route variant selection seed " + seed);
                Check.SequenceEqual(shared.Rooms, BiomeFramework.Playable.GraphPlan.Build(seed, table, variants, biome.RoomPrefix).MainChain, "runtime GraphPlan helper seed " + seed);
                Check.True(selected.Rooms.All(allRows.Contains), "every selected variant row is registered seed " + seed);
                Check.True(selected.Rooms.Any(id => id == logicalId || id == logicalId + "__v1"), "generated room selected seed " + seed);
            }
            Check.True(files.ContainsKey("mods/playable/rooms/BF_ExampleBiome_Combat.json"), "variant 0 row emitted");
            Check.True(files.ContainsKey("mods/playable/rooms/BF_ExampleBiome_Combat__v1.json"), "variant 1 row emitted");
            var plan = ParseObject(files["plan/biome-plan.json"]);
            Check.True(plan["rooms"]!.AsObject().ContainsKey("BF_ExampleBiome_Combat__v1"), "variant 1 in plan rooms");
        });

        runner.Case("review: preview summary reflects multi-entrance and custom passage service profiles", () =>
        {
            using var p = new TestProject();
            var biome = SingleRoomBiome(p);
            biome.UsePhysicalEntrance("PrisonStart");
            biome.AddPhysicalEntrance("SewerShort");
            biome.UsePassageServices();
            using var temp = new TempDir();
            string previewDir = Path.Combine(temp.Path, "profile-preview");
            var preview = RunProject(biome, p.Root, "preview", "--seed", "0", "--output", previewDir);
            Check.Equal(0, preview.ExitCode, preview.StdOut + preview.StdErr);
            using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(previewDir, "summary.json")));
            var entrances = summary.RootElement.GetProperty("entrances");
            Check.Equal(2, entrances.GetArrayLength(), "both physical entrances summarized");
            Check.True(entrances.EnumerateArray().Any(e => e.GetProperty("source").GetString() == "SewerShort"), "additional entrance present");
            Check.Equal(0, summary.RootElement.GetProperty("passageServices").GetArrayLength(), "direct passage service list");
            string html = File.ReadAllText(Path.Combine(previewDir, "index.html"));
            Check.Contains(html, "SewerShort", "preview html shows additional entrance");
            Check.Contains(html, "direct entrance", "preview html shows direct passage");
        });

        runner.Case("review: hazard markers survive DCCMTool collapse/expand when the tool is available", () =>
        {
            string? mdkRoot = System.Environment.GetEnvironmentVariable("DCCM_MDK_ROOT");
            string? tool = string.IsNullOrWhiteSpace(mdkRoot) ? null : Path.Combine(mdkRoot, "tools", "DCCMTool.exe");
            if (tool is null || !File.Exists(tool)) throw new SkipTestException("DCCMTool not available (set DCCM_MDK_ROOT)");

            using var p = new TestProject();
            int width = 30, height = 20, floor = 12;
            char[][] g = Enumerable.Range(0, height).Select(_ => new string('.', width).ToCharArray()).ToArray();
            for (int y = floor; y < height; y++) for (int x = 0; x < width; x++) g[y][x] = '#';
            for (int x = 12; x <= 17; x++) g[floor][x] = '.';
            string room = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["width"] = width, ["height"] = height, ["west"] = floor, ["east"] = floor,
                ["rows"] = g.Select(r => new string(r)).ToArray(),
            }, new JsonSerializerOptions { WriteIndented = true }) + "\n";
            p.WriteText("rooms/bridge.json", room);
            var biome = ProfileBiome(p);
            biome.AddRoom("Bridge", "rooms/bridge.json").AddPool("p", "Bridge").AddWay("p");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddHazard("Bridge", HazardType.UnstablePF, 12, 11, width: 6);
            biome.AddHazard("Bridge", HazardType.Spikes, 9, 11, width: 2);
            biome.AddHazard("Bridge", HazardType.LightningWall, 19, 11);

            using var temp = new TempDir();
            var result = BiomeCompiler.Build(biome, p.Root, Path.Combine(temp.Path, "out"),
                new BiomeBuildOptions { UseGameTools = true, MdkRoot = mdkRoot });
            Check.True(result.Success && result.PaksBuilt, "hazard build with DCCMTool succeeded:\n" + result.Report.Format());
        });
    }
}
