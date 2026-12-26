using System.Text;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Rooms;

namespace BiomeFramework.Tests;

public static class NativeEnemyRuntimeTests
{
    private const string SamplePlanJson = """
    {
      "schema": "bf-enemy-spawns/1",
      "level": "BF_X",
      "sections": { "explicitPlacements": true, "perRoomPools": false },
      "notes": [ "runtime note" ],
      "groups": {
        "guaranteed/g": { "min": 1, "max": 1 },
        "spawnRule/r": { "min": 1, "max": 3 }
      },
      "rooms": {
        "BF_X_A": {
          "name": "A",
          "spawns": [
            { "id": "BF_X_A#0", "mob": "Zombie", "column": 5, "row": 7, "elite": false,
              "minDifficulty": 0, "maxDifficulty": 5, "source": "explicit", "surface": "Grounded" },
            { "id": "BF_X_A#1", "mob": "Shield", "column": 6, "row": 7, "elite": true,
              "minDifficulty": 1, "maxDifficulty": 3, "source": "guaranteed", "rule": "g",
              "group": "guaranteed/g", "surface": "Grounded", "minCombatRoomsBefore": 1, "maxCombatRoomsBefore": 4 }
          ]
        },
        "BF_X_B": {
          "spawns": [
            { "id": "BF_X_B#0", "mob": "Archer", "column": 2, "row": 6, "elite": false,
              "minDifficulty": 0, "maxDifficulty": 2, "source": "spawnRule", "rule": "r",
              "group": "spawnRule/r", "surface": "Flying" }
          ]
        }
      }
    }
    """;

    private static NativeEnemyPlan ParseArtifact(CompileFilesResult compiled)
    {
        Check.True(compiled.Files!.TryGetValue("mods/playable/enemy-spawns.json", out byte[]? bytes), "mods/playable/enemy-spawns.json is emitted");
        var plan = NativeEnemyPlan.TryParse(Encoding.UTF8.GetString(bytes!));
        Check.True(plan is not null, "runtime enemy plan parses");
        return plan!;
    }

    private static Biome AuthoredBiome(TestProject p)
    {
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json");
        biome.AddPool("p", "A");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("native enemy runtime: pure plan parser validates schema and resolves room-relative cells and groups", () =>
        {
            var plan = NativeEnemyPlan.Parse(SamplePlanJson);
            Check.Equal("bf-enemy-spawns/1", NativeEnemyPlan.SchemaName);
            Check.Equal("BF_X", plan.Level);
            Check.Equal(2, plan.RoomCount);
            Check.Equal(3, plan.SpawnCount);
            Check.True(plan.HasRoom("BF_X_A") && plan.HasRoom("BF_X_B") && !plan.HasRoom("BF_X_C") && !plan.HasRoom(null), "room lookup");
            Check.True(plan.IsSectionWired("explicitPlacements") && !plan.IsSectionWired("perRoomPools") && !plan.IsSectionWired("missing"), "section lookup");
            Check.SequenceEqual(["runtime note"], plan.Notes);
            Check.Equal(1, plan.Groups["guaranteed/g"].Min);
            Check.Equal(4, plan.Rooms.Single(r => r.RoomId == "BF_X_A").Spawns.Single(s => s.Id == "BF_X_A#1").MaxCombatRoomsBefore!.Value);

            var origins = new Dictionary<string, (int X, int Y)>
            {
                ["BF_X_A"] = (10, 20),
                ["BF_X_B"] = (40, 50),
                ["BF_X_Unknown"] = (100, 100),
            };
            var both = plan.ResolvePlacements(origins);
            Check.SequenceEqual(["BF_X_A#0", "BF_X_A#1", "BF_X_B#0"], both.Select(s => s.Id), "stable placement order");
            Check.Equal((15, 27), (both[0].GlobalColumn, both[0].GlobalRow), "room-relative cell becomes global");
            Check.Equal((16, 27), (both[1].GlobalColumn, both[1].GlobalRow), "second cell global");
            Check.Equal((42, 56), (both[2].GlobalColumn, both[2].GlobalRow), "second room origin");
            Check.True(both[1].Elite && both[1].Source == "guaranteed" && both[1].Rule == "g" && both[1].Group == "guaranteed/g", "spawn metadata preserved");
            Check.Equal((1, 3), (both[1].MinDifficulty, both[1].MaxDifficulty));

            // Difficulty gating: minDifficulty..maxDifficulty is enforced, including group candidates.
            Check.SequenceEqual(["BF_X_A#0", "BF_X_B#0"], plan.ResolvePlacements(origins, 0).Select(s => s.Id), "difficulty 0 excludes minDifficulty 1+");
            Check.SequenceEqual(["BF_X_A#0", "BF_X_A#1", "BF_X_B#0"], plan.ResolvePlacements(origins, 1).Select(s => s.Id), "difficulty 1 includes all");
            Check.SequenceEqual(["BF_X_A#0", "BF_X_A#1", "BF_X_B#0"], plan.ResolvePlacements(origins, 2).Select(s => s.Id), "difficulty 2 includes maxDifficulty 2 boundary");
            Check.SequenceEqual(["BF_X_A#0", "BF_X_A#1"], plan.ResolvePlacements(origins, 3).Select(s => s.Id), "difficulty 3 includes maxDifficulty 3 boundary and excludes B at max 2");
            Check.SequenceEqual(["BF_X_A#0"], plan.ResolvePlacements(origins, 4).Select(s => s.Id), "difficulty 4 excludes maxDifficulty 2/3");
            Check.SequenceEqual(["BF_X_A#0"], plan.ResolvePlacements(origins, 5).Select(s => s.Id), "difficulty 5 includes only 0..5");
            Check.Throws<ArgumentOutOfRangeException>(() => plan.ResolvePlacements(origins, -1));
            Check.Throws<ArgumentOutOfRangeException>(() => plan.ResolvePlacements(origins, 6));

            var onlyB = plan.ResolvePlacements(new Dictionary<string, (int X, int Y)> { ["BF_X_B"] = (1, 2) });
            Check.SequenceEqual(["BF_X_B#0"], onlyB.Select(s => s.Id), "absent rooms do not spawn");
            Check.Equal((3, 8), (onlyB[0].GlobalColumn, onlyB[0].GlobalRow));
            Check.Equal(0, plan.ResolvePlacements(null).Count);
            Check.Equal(0, plan.ResolvePlacements(new Dictionary<string, (int X, int Y)>()).Count);
            Check.Equal(0, plan.ResolvePlacements(new Dictionary<string, (int X, int Y)> { ["Nope"] = (0, 0) }).Count);

            // Group quota caps candidates across all present rooms: add a second grouped candidate in A.
            string twoGuaranteed = SamplePlanJson.Replace(
                "\"group\": \"guaranteed/g\", \"surface\": \"Grounded\"",
                "\"group\": \"guaranteed/g\", \"surface\": \"Grounded\" }, { \"id\": \"BF_X_A#2\", \"mob\": \"Shield\", \"column\": 7, \"row\": 7, \"elite\": true, \"minDifficulty\": 1, \"maxDifficulty\": 3, \"source\": \"guaranteed\", \"rule\": \"g\", \"group\": \"guaranteed/g\"");
            var capped = NativeEnemyPlan.Parse(twoGuaranteed);
            Check.Equal(4, capped.SpawnCount);
            var cappedPlacements = capped.ResolvePlacements(new Dictionary<string, (int X, int Y)>
            {
                ["BF_X_A"] = (10, 20),
                ["BF_X_B"] = (40, 50),
            });
            Check.SequenceEqual(["BF_X_A#0", "BF_X_A#1", "BF_X_B#0"], cappedPlacements.Select(s => s.Id), "group max 1 keeps only the first candidate");

            Check.True(NativeEnemyPlan.TryParse((string?)null) is null && NativeEnemyPlan.TryParse("") is null, "empty input null-safe");
            Check.True(NativeEnemyPlan.TryParse("{}") is null, "missing schema rejected");
            Check.True(NativeEnemyPlan.TryParse(SamplePlanJson.Replace("bf-enemy-spawns/1", "wrong/1")) is null, "wrong schema rejected");
            Check.True(NativeEnemyPlan.TryParse(SamplePlanJson.Replace("\"mob\": \"Zombie\"", "\"mob\": \"\"")) is null, "empty mob rejected");
            Check.True(NativeEnemyPlan.TryParse(SamplePlanJson.Replace("\"min\": 1, \"max\": 1", "\"min\": 2, \"max\": 1")) is null, "invalid group bounds rejected");
            Check.True(NativeEnemyPlan.TryParse(SamplePlanJson.Replace("\"group\": \"guaranteed/g\"", "\"group\": \"missing\"")) is null, "unknown group rejected");
            Check.True(NativeEnemyPlan.TryParse(SamplePlanJson.Replace("\"id\": \"BF_X_B#0\"", "\"id\": \"BF_X_A#0\"")) is null, "duplicate spawn id rejected");
            Check.Throws<InvalidDataException>(() => NativeEnemyPlan.Parse("{"), "invalid");
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(SamplePlanJson));
            var fromStream = NativeEnemyPlan.Parse(stream);
            Check.Equal(3, fromStream.SpawnCount, "stream overload");
        });

        runner.Case("native enemy runtime: authored rooms emit deterministic per-room spawns, groups and honest metadata", () =>
        {
            using var p = new TestProject();
            var biome = AuthoredBiome(p);
            // Native biome-level mobs pool: stays in level.json mobs, never duplicated in enemy-spawns.json.
            biome.AddEnemyPool(new EnemyPoolRule("native-pool", [new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Grounded)],
                MinPopulation: 1, MaxPopulation: 1, NativeMobs: true));
            // Planning-only biome-level pool: stays planning metadata only.
            biome.AddEnemyPool(new EnemyPoolRule("planning-pool", [new EnemyPoolEntry("Zombie", Weight: 1)],
                MinPopulation: 1, MaxPopulation: 1, NativeMobs: false));
            biome.ExcludeEnemySpawnRegion("A", 2, 7, 4, 1, "door buffer");
            biome.PlaceEnemy("Zombie", "A", 15, 7, EnemySurface.Grounded, elite: true, minDifficulty: 1, maxDifficulty: 3);
            biome.AddRoomEnemyPool(new RoomEnemyPoolRule("archers",
            [
                new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Flying, PackSize: [2, 2],
                    Companions: [new EnemyCompanion("Shield", 1, 1)]),
            ], Rooms: ["A"], MinPopulation: 1, MaxPopulation: 1));
            biome.AddGuaranteedEncounter(new GuaranteedEncounter("guaranteed-shields", "Shield", MinCount: 2, MaxCount: 2,
                Surface: EnemySurface.Grounded, Rooms: ["A"], Elite: false));
            biome.AddEnemySpawnRule(new EnemySpawnRule("grounded-archer", "Archer", MinCount: 1, MaxCount: 1,
                Surface: EnemySurface.Grounded, Rooms: ["A"], MinCombatRoomsBefore: 0));
            biome.AddEnemySpawnRule(new EnemySpawnRule("optional-archer", "Archer", MinCount: 0, MaxCount: 1,
                Surface: EnemySurface.Grounded, Rooms: ["A"]));
            biome.AddEliteEncounter(new EliteEncounterRule("elite-shield", "Shield", MinCount: 1, MaxCount: 1,
                Chance: 1.0, Surface: EnemySurface.Flying, Rooms: ["A"]));
            biome.AddEliteEncounter(new EliteEncounterRule("maybe-elite", "Shield", MinCount: 1, MaxCount: 1,
                Chance: 0.5, Surface: EnemySurface.Flying, Rooms: ["A"]));
            Fixtures.Clean(biome.Validate(p.Root));

            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(first.Files!["mods/playable/enemy-spawns.json"], second.Files!["mods/playable/enemy-spawns.json"], "runtime enemy artifact deterministic");

            var plan = ParseArtifact(first);
            Check.Equal("TestBiome", plan.Level);
            string csproj = Encoding.UTF8.GetString(first.Files!["mods/playable/" + biome.PlayableModName + ".csproj"]);
            Check.Contains(csproj, "enemy-spawns.json", "playable project embeds enemy-spawns.json");
            Check.NotContains(csproj, "reward-spawns.json", "no reward artifact include without rewards");
            Check.Equal("bf-enemy-spawns/1", JsonNode.Parse(first.Files["mods/playable/enemy-spawns.json"]!)!["schema"]!.GetValue<string>(), "artifact schema");
            Check.Contains(JsonNode.Parse(first.Files["mods/playable/enemy-spawns.json"]!)!["difficultyModel"]!.GetValue<string>(), "br_getDifficulty", "difficulty model note");
            Check.Equal(1, plan.RoomCount);
            Check.Equal(8, plan.SpawnCount, "1 explicit + 2 guaranteed + (2 pack + 1 companion) room pool + 1 spawn rule + 1 guaranteed elite");
            Check.SequenceEqual(["BF_TestBiome_A"], plan.Rooms.Select(r => r.RoomId));
            var spawns = plan.Rooms.Single().Spawns;
            var explicitSpawn = spawns.Single(s => s.Source == "explicit");
            Check.Equal(("Zombie", 15, 7, true, 1, 3), (explicitSpawn.Mob, explicitSpawn.Column, explicitSpawn.Row, explicitSpawn.Elite, explicitSpawn.MinDifficulty, explicitSpawn.MaxDifficulty));
            Check.True(spawns.All(s => !(s.Row == 7 && s.Column is >= 2 and <= 5)), "excluded region avoided");
            Check.Equal(3, spawns.Count(s => s.Mob == "Archer"), "native biome-level pool row is not duplicated at runtime (only 2 pack archers + 1 spawn-rule archer)");
            var roomPool = spawns.Where(s => s.Source == "roomPool").ToArray();
            Check.Equal(3, roomPool.Length, "pack + companion expanded deterministically");
            Check.Equal(2, roomPool.Count(s => s.Mob == "Archer" && s.Surface == "Flying" && s.Row <= 6 && s.CompanionOf is null), "pack of two flying archers");
            Check.Equal(1, roomPool.Count(s => s.Mob == "Shield" && s.CompanionOf == "Archer" && s.Row <= 6), "shield companion attached");
            Check.Equal(roomPool.Length, roomPool.Select(s => (s.Column, s.Row)).Distinct().Count(), "pack/companion cells distinct");
            var guaranteed = spawns.Where(s => s.Source == "guaranteed").ToArray();
            Check.Equal(2, guaranteed.Length);
            Check.True(guaranteed.All(s => s.Mob == "Shield" && s.Group == "guaranteed/guaranteed-shields" && s.Surface == "Grounded" && s.Row == 7), "guaranteed spawns");
            Check.Equal(2, guaranteed.Select(s => (s.Column, s.Row)).Distinct().Count(), "guaranteed cells distinct");
            var spawnRule = spawns.Where(s => s.Source == "spawnRule").ToArray();
            Check.Equal(1, spawnRule.Length, "only MinCount>=1 spawn rule is runtime-wired");
            Check.Equal("grounded-archer", spawnRule[0].Rule);
            Check.Equal("spawnRule/grounded-archer", spawnRule[0].Group);
            var elite = spawns.Where(s => s.Source == "elite").ToArray();
            Check.Equal(1, elite.Length, "only guaranteed elite encounter is runtime-wired");
            Check.True(elite[0].Elite && elite[0].Mob == "Shield" && elite[0].Rule == "elite-shield" && elite[0].Row <= 6, "elite flying spawn");
            Check.True(spawns.All(s => s.Rule != "maybe-elite" && s.Rule != "optional-archer"), "probabilistic/optional rules stay planning-only");
            Check.True(plan.Notes.Any(n => n.Contains("Chance 0.5", StringComparison.Ordinal)), "probabilistic elite note recorded");
            Check.True(plan.Notes.Any(n => n.Contains("MinCount 0", StringComparison.Ordinal)), "optional spawn rule note recorded");
            Check.True(plan.IsSectionWired("explicitPlacements") && plan.IsSectionWired("perRoomPools") && plan.IsSectionWired("guaranteedEncounters") &&
                       plan.IsSectionWired("spawnRules") && plan.IsSectionWired("eliteEncounters") && plan.IsSectionWired("excludedRegions"), "runtime sections honest");
            Check.Equal(2, plan.Groups["guaranteed/guaranteed-shields"].Min, "guaranteed group min");
            Check.Equal(2, plan.Groups["guaranteed/guaranteed-shields"].Max, "guaranteed group max");
            Check.Equal(1, plan.Groups["spawnRule/grounded-archer"].Min, "spawnRule group min");
            Check.Equal(1, plan.Groups["elite/elite-shield"].Min, "elite group min");

            // Resolve against a native level map with a non-zero room origin.
            var placements = plan.ResolvePlacements(new Dictionary<string, (int X, int Y)> { ["BF_TestBiome_A"] = (11, 3) });
            Check.Equal(8, placements.Count);
            var placedExplicit = placements.Single(s => s.Source == "explicit");
            Check.Equal((26, 10), (placedExplicit.GlobalColumn, placedExplicit.GlobalRow), "explicit maps room origin + cell");
            var placedGuaranteed = placements.Count(s => s.Source == "guaranteed");
            Check.Equal(2, placedGuaranteed, "group min/max 2 spawns both guaranteed candidates");
            placements = plan.ResolvePlacements(new Dictionary<string, (int X, int Y)> { ["BF_TestBiome_A"] = (11, 3) });
            Check.Equal(8, placements.Count, "resolution repeatable");

            // Plan/generation metadata must reflect actual runtime wiring and keep native level fields limited to mobs.
            var planRoot = JsonNode.Parse(first.Files!["plan/biome-plan.json"]!)!["extensions"]!["enemies"]!;
            Check.True(planRoot["nativeWired"]!.GetValue<bool>(), "nativeWired true");
            Check.True(planRoot["runtimeWired"]!.GetValue<bool>(), "runtimeWired true");
            Check.Equal(8, planRoot["runtime"]!["instructions"]!.GetValue<int>());
            Check.Equal("mods/playable/enemy-spawns.json", planRoot["runtime"]!["artifact"]!.GetValue<string>());
            Check.True(planRoot["nativeWiredBySection"]!["mobs"]!.GetValue<bool>(), "native mobs rows wired");
            foreach (string section in new[] { "perRoomPools", "explicitPlacements", "eliteEncounters", "guaranteedEncounters", "spawnRules", "excludedRegions" })
                Check.True(planRoot["nativeWiredBySection"]![section]!.GetValue<bool>(), "native section " + section);
            Check.False(planRoot["nativeWiredBySection"]!["compositions"]!.GetValue<bool>(), "compositions planning-only");
            Check.True(planRoot["explicitPlacements"]![0]!["nativeWired"]!.GetValue<bool>(), "explicit entry wired");
            Check.True(planRoot["roomPools"]![0]!["nativeWired"]!.GetValue<bool>(), "room pool entry wired");
            Check.True(planRoot["guaranteedEncounters"]![0]!["nativeWired"]!.GetValue<bool>(), "guaranteed entry wired");
            Check.True(planRoot["eliteEncounters"]![0]!["nativeWired"]!.GetValue<bool>(), "guaranteed elite entry wired");
            Check.False(planRoot["eliteEncounters"]![1]!["nativeWired"]!.GetValue<bool>(), "probabilistic elite entry planning-only");
            Check.True(planRoot["spawnRules"]![0]!["nativeWired"]!.GetValue<bool>(), "spawn rule entry wired");
            Check.False(planRoot["spawnRules"]![1]!["nativeWired"]!.GetValue<bool>(), "optional spawn rule entry planning-only");
            Check.True(planRoot["excludedRegions"]![0]!["nativeWired"]!.GetValue<bool>(), "excluded region honored at runtime");
            Check.SequenceEqual(["mobs"], planRoot["nativeFields"]!.AsArray().Select(n => n!.GetValue<string>()), "level fields still mobs only");
            var gen = JsonNode.Parse(first.Files!["generation.json"]!)!["extensions"]!["enemies"]!;
            Check.True(gen["nativeWired"]!.GetValue<bool>() && gen["runtime"]!["wired"]!.GetValue<bool>(), "generation runtime metadata true");
            Check.Equal(8, gen["runtime"]!["instructions"]!.GetValue<int>());
            var level = JsonNode.Parse(first.Files!["mods/playable/level.json"]!)!;
            Check.SequenceEqual(["Zombie", "Archer"], level["mobs"]!.AsArray().Select(m => m!["mob"]!.GetValue<string>()), "native mobs rows preserved without runtime-only duplicates");
        });

        runner.Case("native enemy runtime: generated logical room targets expand across resolved variants and reject impossible cells", () =>
        {
            using var p = new TestProject();
            var biome = p.BaseBiome();
            biome.AddProceduralRoom("Generated", new RoomGeneration { Variants = 3, Salt = "runtime-enemy" });
            biome.AddPool("gen", "Generated");
            biome.AddWay("gen");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);

            var previews = Enumerable.Range(0, 3).Select(i => biome.PreviewProceduralRoom("Generated", i)).ToArray();
            int maxHeight = previews.Min(t => t.Height);
            (int X, int Y)? allAir = null;
            (int X, int Y)? someAir = null;
            int someMask = 0;
            for (int y = 2; y < maxHeight - 2 && (allAir is null || someAir is null); y++)
            {
                for (int x = 6; x < previews.Min(t => t.Width) - 3; x++)
                {
                    bool air0 = previews[0].Rows[y][x] == '.';
                    bool air1 = previews[1].Rows[y][x] == '.';
                    bool air2 = previews[2].Rows[y][x] == '.';
                    int mask = (air0 ? 1 : 0) | (air1 ? 2 : 0) | (air2 ? 4 : 0);
                    if (mask == 7 && allAir is null) allAir = (x, y);
                    if (mask is >= 1 and <= 6 && mask != 7 && someAir is null) { someAir = (x, y); someMask = mask; }
                }
            }
            Check.True(allAir is not null, "procedural variants share an air cell for the all-variant placement");
            Check.True(someAir is not null, "procedural variants differ on at least one air cell for partial expansion");
            int validVariantCount = someMask switch { 1 or 2 or 4 => 1, 3 or 5 or 6 => 2, _ => 0 };

            biome.ExcludeEnemySpawnRegion("Generated", 0, 0, 6, 20, "left spawn buffer");
            biome.PlaceEnemy("Archer", "Generated", allAir!.Value.X, allAir.Value.Y, EnemySurface.Any);
            biome.PlaceEnemy("Shield", "Generated", someAir!.Value.X, someAir.Value.Y, EnemySurface.Any);
            // An explicit variant target must only affect that variant.
            var variant1Cell = FindAir(previews[1], excludeColumnBelow: 6, allAir.Value, someAir.Value);
            Check.True(variant1Cell is not null, "variant 1 has an air cell for explicit variant target");
            biome.PlaceEnemy("Zombie", "Generated__v1", variant1Cell!.Value.X, variant1Cell.Value.Y, EnemySurface.Any);
            biome.AddRoomEnemyPool(new RoomEnemyPoolRule("far-pool",
                [new EnemyPoolEntry("Zombie", Weight: 1, Surface: EnemySurface.Grounded)],
                Rooms: ["Generated"], MinPopulation: 1, MaxPopulation: 1));
            Fixtures.Clean(biome.Validate(p.Root));

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = ParseArtifact(compiled);
            string[] variantIds = ["BF_TestBiome_Generated", "BF_TestBiome_Generated__v1", "BF_TestBiome_Generated__v2"];
            Check.SequenceEqual(variantIds, plan.Rooms.Select(r => r.RoomId), "runtime rooms are ordered resolved variant row ids");
            Check.Equal(3, plan.RoomCount);
            foreach (string variantId in variantIds)
            {
                var room = plan.Rooms.Single(r => r.RoomId == variantId);
                Check.Equal(1, room.Spawns.Count(s => s.Source == "explicit" && s.Mob == "Archer"), "logical placement expands to every variant");
                Check.Equal(1, room.Spawns.Count(s => s.Source == "roomPool" && s.Mob == "Zombie" && s.Column >= 6), "room pool expands to every variant and honors logical exclusion");
                bool expectedShield = variantId switch
                {
                    "BF_TestBiome_Generated" => (someMask & 1) != 0,
                    "BF_TestBiome_Generated__v1" => (someMask & 2) != 0,
                    _ => (someMask & 4) != 0,
                };
                Check.Equal(expectedShield, room.Spawns.Any(s => s.Source == "explicit" && s.Mob == "Shield"), "partial explicit expansion only targets valid variants");
            }
            Check.Equal(1, plan.Rooms.Single(r => r.RoomId == "BF_TestBiome_Generated__v1").Spawns.Count(s => s.Mob == "Zombie" && s.Source == "explicit"), "explicit variant target only on that variant");
            Check.Equal(0, plan.Rooms.Where(r => r.RoomId != "BF_TestBiome_Generated__v1").Sum(r => r.Spawns.Count(s => s.Mob == "Zombie" && s.Source == "explicit")), "explicit variant target does not leak");
            Check.Equal(variantIds.Length * 2 + 1 + validVariantCount, plan.SpawnCount, "logical placement count = 3 archers + 3 pool + 1 variant zombie + valid partial variants");

            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(compiled.Files!["mods/playable/enemy-spawns.json"], second.Files!["mods/playable/enemy-spawns.json"], "generated-variant runtime plan deterministic");
            var ext = JsonNode.Parse(compiled.Files!["plan/biome-plan.json"]!)!["extensions"]!["enemies"]!;
            Check.True(ext["nativeWiredBySection"]!["explicitPlacements"]!.GetValue<bool>() && ext["nativeWiredBySection"]!["perRoomPools"]!.GetValue<bool>(), "generated target sections wired");
            Check.True(ext["nativeWiredBySection"]!["excludedRegions"]!.GetValue<bool>(), "logical exclusion wired");

            // Explicit placement that is invalid in every variant gets a clear diagnostic.
            using var q = new TestProject();
            var bad = q.BaseBiome();
            bad.AddProceduralRoom("Generated", new RoomGeneration { Variants = 2, Salt = "runtime-enemy-bad" });
            bad.AddPool("gen", "Generated");
            bad.AddWay("gen");
            bad.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            bad.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            bad.PlaceEnemy("Archer", "Generated", 200, 200, EnemySurface.Any);
            Fixtures.HasError(bad.Validate(q.Root), EnemyValidationCodes.InvalidPlacement, "every variant of generated room");

            // Duplicate placement cells across logical and explicit variant targets are rejected.
            using var r = new TestProject();
            var dup = r.BaseBiome();
            dup.AddProceduralRoom("Generated", new RoomGeneration { Variants = 2, Salt = "runtime-enemy-dup" });
            dup.AddPool("gen", "Generated");
            dup.AddWay("gen");
            dup.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            dup.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            var preview0 = dup.PreviewProceduralRoom("Generated", 0);
            var shared = FindAir(preview0, excludeColumnBelow: 6);
            Check.True(shared is not null, "variant 0 air cell for duplicate test");
            dup.PlaceEnemy("Archer", "Generated", shared!.Value.X, shared.Value.Y, EnemySurface.Any);
            dup.PlaceEnemy("Shield", "Generated__v1", shared.Value.X, shared.Value.Y, EnemySurface.Any);
            var dupReport = dup.Validate(r.Root);
            Fixtures.HasError(dupReport, EnemyValidationCodes.DuplicateEntry, "already targets resolved room");
        });

        runner.Case("native enemy runtime: absent config or planning-only providers emit no runtime artifact", () =>
        {
            using var p = new TestProject();
            var legacy = AuthoredBiome(p);
            var plain = BiomeCompiler.CreateFiles(legacy, p.Root);
            Check.True(plain.Report.IsValid, plain.Report.Format());
            Check.False(plain.Files!.ContainsKey("mods/playable/enemy-spawns.json"), "no expanded config -> no runtime artifact");
            Check.NotContains(Encoding.UTF8.GetString(plain.Files["mods/playable/" + legacy.PlayableModName + ".csproj"]), "enemy-spawns.json",
                "no enemy-spawns resource include without artifact");

            using var q = new TestProject();
            var nativePoolOnly = AuthoredBiome(q);
            nativePoolOnly.AddEnemyPool(new EnemyPoolRule("native", [new EnemyPoolEntry("Archer", Weight: 1)], MinPopulation: 1, MaxPopulation: 1, NativeMobs: true));
            Fixtures.Clean(nativePoolOnly.Validate(q.Root));
            var nativeCompiled = BiomeCompiler.CreateFiles(nativePoolOnly, q.Root);
            Check.False(nativeCompiled.Files!.ContainsKey("mods/playable/enemy-spawns.json"), "native mobs pool alone -> no runtime artifact");

            var provider = new TestEnemyProvider("runtime.test.provider",
                new EnemyTypeDescriptor("CustomWisp", Surface: EnemySurface.Flying, NativeWired: false, EliteCapable: true));
            EnemyExtensionRegistry.Register(provider);
            try
            {
                using var t = new TestProject();
                var planning = AuthoredBiome(t);
                planning.AddEnemySpawnRule(new EnemySpawnRule("wisps", "CustomWisp", MinCount: 1, MaxCount: 2, Rooms: ["A"]));
                Fixtures.Clean(planning.Validate(t.Root));
                var compiled = BiomeCompiler.CreateFiles(planning, t.Root);
                Check.False(compiled.Files!.ContainsKey("mods/playable/enemy-spawns.json"), "external NativeWired=false spawn rule emits no runtime artifact");
                var ext = JsonNode.Parse(compiled.Files["plan/biome-plan.json"]!)!["extensions"]!["enemies"]!;
                Check.False(ext["nativeWired"]!.GetValue<bool>(), "planning-only external provider is not native-wired");
                Check.False(ext["runtimeWired"]!.GetValue<bool>(), "runtimeWired false");
                Check.False(ext["runtime"]!["wired"]!.GetValue<bool>(), "runtime metadata unwired");
                Check.Equal(0, ext["runtime"]!["instructions"]!.GetValue<int>());
                Check.True(ext["samples"]!.AsArray().SelectMany(s => s!["spawns"]!.AsArray()).Any(sp => sp!["mob"]!.GetValue<string>() == "CustomWisp"), "planning samples still include external mob");
                Check.False(ext["nativeWiredBySection"]!["spawnRules"]!.GetValue<bool>(), "external planning-only spawnRule section false");
            }
            finally
            {
                EnemyExtensionRegistry.Unregister("runtime.test.provider");
            }

            var nativeProvider = new TestEnemyProvider("runtime.native.provider",
                new EnemyTypeDescriptor("CustomWisp", Surface: EnemySurface.Flying, NativeWired: true, EliteCapable: true));
            EnemyExtensionRegistry.Register(nativeProvider);
            try
            {
                using var t = new TestProject();
                var runtime = AuthoredBiome(t);
                runtime.AddEnemySpawnRule(new EnemySpawnRule("wisps-native", "CustomWisp", MinCount: 1, MaxCount: 1, Rooms: ["A"]));
                Fixtures.Clean(runtime.Validate(t.Root));
                var compiled = BiomeCompiler.CreateFiles(runtime, t.Root);
                var plan = ParseArtifact(compiled);
                Check.Equal(1, plan.SpawnCount);
                Check.Equal("CustomWisp", plan.Rooms.Single().Spawns.Single().Mob);
                Check.Equal("Flying", plan.Rooms.Single().Spawns.Single().Surface);
            }
            finally
            {
                EnemyExtensionRegistry.Unregister("runtime.native.provider");
            }
        });
    }

    private static (int X, int Y)? FindAir(RoomTemplate template, int excludeColumnBelow, params (int X, int Y)[] avoid)
    {
        for (int y = 2; y < template.Height - 2 && y < 20; y++)
            for (int x = excludeColumnBelow; x < template.Width - 3; x++)
                if (template.Rows[y][x] == '.' && !avoid.Contains((x, y))) return (x, y);
        return null;
    }
}
