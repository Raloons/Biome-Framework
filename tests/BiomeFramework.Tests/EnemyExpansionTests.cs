using System.Text.Json.Nodes;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

internal sealed class TestEnemyProvider(string name, params EnemyTypeDescriptor[] types) : IEnemyTypeProvider
{
    public string Name { get; } = name;
    public IReadOnlyList<EnemyTypeDescriptor> Types { get; } = types;
}

public static class EnemyExpansionTests
{
    private static Biome BaseOneRoom(TestProject p, bool addNativeZombie = true)
    {
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json");
        biome.AddPool("p", "A");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        if (addNativeZombie) biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static JsonNode EnemiesExtension(CompileFilesResult compiled) =>
        JsonNode.Parse(compiled.Files!["plan/biome-plan.json"]!)!["extensions"]!["enemies"]!;

    private static JsonNode EnemiesGeneration(CompileFilesResult compiled) =>
        JsonNode.Parse(compiled.Files!["generation.json"]!)!["extensions"]!["enemies"]!;

    private static JsonNode Sample(JsonNode ext, int seed, int difficulty) =>
        ext["samples"]!.AsArray().Single(s =>
            s!["seed"]!.GetValue<int>() == seed && s["difficulty"]!.GetValue<int>() == difficulty)!;

    public static void Register(TestRunner runner)
    {
        runner.Case("enemy expansion: biome pool maps weighted entries to native mobs and deterministic plan samples", () =>
        {
            using var p = new TestProject();
            var plain = BaseOneRoom(p);
            var baseline = BiomeCompiler.CreateFiles(plain, p.Root).Files!;
            var baselinePlan = JsonNode.Parse(baseline["plan/biome-plan.json"]!)!;
            Check.True(baselinePlan["extensions"] is null, "unused enemies feature adds no plan extension");
            var baselineGen = JsonNode.Parse(baseline["generation.json"]!)!;
            Check.True(baselineGen["extensions"] is null, "unused enemies feature adds no generation extension");

            var biome = BaseOneRoom(p, addNativeZombie: false);
            biome.AddEnemyPool(new EnemyPoolRule("main",
            [
                new EnemyPoolEntry("Zombie", Weight: 2, Surface: EnemySurface.Grounded),
                new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Flying, PackSize: [1, 1],
                    Companions: [new EnemyCompanion("Shield", 1, 1)]),
            ], MinPopulation: 1, MaxPopulation: 2));
            Fixtures.Clean(biome.Validate(p.Root));
            Check.Equal(2, biome.Enemies.Count, "native pool entries are mirrored into the core enemy rows");
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(first.Files!["plan/biome-plan.json"], second.Files!["plan/biome-plan.json"], "enemy plan deterministic");
            Check.SequenceEqual(first.Files!["generation.json"], second.Files!["generation.json"], "enemy generation deterministic");

            var ext = EnemiesExtension(first);
            Check.Equal("bf-enemies-plan/1", ext["schema"]!.GetValue<string>());
            Check.True(ext["nativeWired"]!.GetValue<bool>(), "native mobs emitted");
            Check.True(ext["nativeWiredBySection"]!["mobs"]!.GetValue<bool>(), "mobs native section");
            Check.False(ext["nativeWiredBySection"]!["explicitPlacements"]!.GetValue<bool>(), "explicit placements planning only");
            Check.False(ext["nativeWiredBySection"]!["perRoomPools"]!.GetValue<bool>(), "room pools planning only");
            Check.False(ext["nativeWiredBySection"]!["eliteEncounters"]!.GetValue<bool>(), "elite encounters planning only");
            Check.False(ext["nativeWiredBySection"]!["compositions"]!.GetValue<bool>(), "compositions planning only");
            Check.SequenceEqual(["mobs"], ext["nativeFields"]!.AsArray().Select(n => n!.GetValue<string>()), "native fields list");

            var level = JsonNode.Parse(first.Files!["mods/playable/level.json"]!)!;
            var mobs = level["mobs"]!.AsArray();
            Check.Equal(2, mobs.Count);
            Check.Equal("Zombie", mobs[0]!["mob"]!.GetValue<string>());
            Check.Equal(2.0, mobs[0]!["quantityFactor"]!.GetValue<double>());
            Check.Equal(0, mobs[0]!["spawnWith"]!.AsArray().Count);
            Check.Equal("Archer", mobs[1]!["mob"]!.GetValue<string>());
            Check.Equal(1.0, mobs[1]!["quantityFactor"]!.GetValue<double>());
            Check.SequenceEqual([1, 1], mobs[1]!["packSize"]!.AsArray().Select(n => n!.GetValue<int>()), "native packSize");
            var spawnWith = mobs[1]!["spawnWith"]!.AsArray();
            Check.Equal(1, spawnWith.Count);
            Check.Equal("Shield", spawnWith[0]!["type"]!.GetValue<string>());
            Check.SequenceEqual([1, 1], spawnWith[0]!["number"]!.AsArray().Select(n => n!.GetValue<int>()), "native spawnWith number");

            var samples = ext["samples"]!.AsArray();
            Check.Equal(30, samples.Count, "5 seeds x 6 difficulties");
            foreach (var sample in samples)
            {
                var spawns = sample!["spawns"]!.AsArray();
                Check.True(spawns.Count >= 1, "pool places at least min population");
                var primaries = spawns.Where(s => !s!.AsObject().ContainsKey("companionOf")).ToArray();
                Check.True(primaries.Length is >= 1 and <= 2, "primary spawn count respects population bounds");
                foreach (var spawn in spawns)
                {
                    Check.Equal("A", spawn!["room"]!.GetValue<string>());
                    Check.Equal("pool", spawn["source"]!.GetValue<string>());
                    Check.Equal("main", spawn["rule"]!.GetValue<string>());
                    string mob = spawn["mob"]!.GetValue<string>();
                    if (mob == "Zombie")
                    {
                        Check.Equal("Grounded", spawn["surface"]!.GetValue<string>());
                        Check.Equal(7, spawn["row"]!.GetValue<int>(), "grounded surface hint uses the floor row");
                    }
                    else if (mob == "Archer")
                    {
                        Check.Equal("Flying", spawn["surface"]!.GetValue<string>());
                        Check.True(spawn["row"]!.GetValue<int>() <= 6, "flying surface hint stays in open air");
                    }
                    else if (mob == "Shield")
                    {
                        Check.Equal("Archer", spawn["companionOf"]!.GetValue<string>());
                    }
                }
            }
            var sample0 = Sample(ext, 0, 0);
            var archerSpawns = sample0["spawns"]!.AsArray().Where(s => s!["mob"]!.GetValue<string>() == "Archer").ToArray();
            var shieldSpawns = sample0["spawns"]!.AsArray().Where(s => s!["mob"]!.GetValue<string>() == "Shield").ToArray();
            Check.Equal(archerSpawns.Length, shieldSpawns.Length, "one Shield companion per spawned Archer encounter");

            var gen = EnemiesGeneration(first);
            Check.Equal("bf-generation-enemies/1", gen["schema"]!.GetValue<string>());
            Check.Equal(30, gen["plansSimulated"]!.GetValue<int>());
            Check.True(gen["minTotal"]!.GetValue<int>() >= 1, "min total");
            Check.True(gen["meanTotal"]!.GetValue<double>() >= 1, "mean total");
            Check.True(gen["countsByMob"]!.AsObject().ContainsKey("Zombie"), "mob counts");
            Check.True(gen["countsByMob"]!.AsObject().ContainsKey("Archer"), "mob counts");
            Check.True(gen["nativeWired"]!.GetValue<bool>(), "generation native flag");
        });

        runner.Case("enemy expansion: weighted helper, difficulty gates and min/max population", () =>
        {
            Check.Equal(0, EnemyPoolPlanner.SelectWeightedIndex([3, 1], 0.0));
            Check.Equal(0, EnemyPoolPlanner.SelectWeightedIndex([3, 1], 0.74));
            Check.Equal(1, EnemyPoolPlanner.SelectWeightedIndex([3, 1], 0.75));
            Check.Throws<ArgumentException>(() => EnemyPoolPlanner.SelectWeightedIndex([], 0.5), "At least one weight");
            Check.Throws<ArgumentOutOfRangeException>(() => EnemyPoolPlanner.SelectWeightedIndex([1], 1.0), "roll");
            Check.Throws<ArgumentOutOfRangeException>(() => EnemyPoolPlanner.SelectWeightedIndex([0], 0.2), "weight");

            using var p = new TestProject();
            var gated = BaseOneRoom(p, addNativeZombie: false);
            gated.AddEnemyPool(new EnemyPoolRule("gated",
            [
                new EnemyPoolEntry("Zombie", Weight: 1, MinDifficulty: 0, MaxDifficulty: 1),
                new EnemyPoolEntry("Archer", Weight: 1, MinDifficulty: 2, MaxDifficulty: 5),
            ], MinPopulation: 1, MaxPopulation: 1));
            Fixtures.Clean(gated.Validate(p.Root));
            var gatedCompiled = BiomeCompiler.CreateFiles(gated, p.Root);
            var gatedExt = EnemiesExtension(gatedCompiled);
            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                var spawns = Sample(gatedExt, 1, difficulty)["spawns"]!.AsArray();
                Check.Equal(1, spawns.Count);
                Check.Equal(difficulty <= 1 ? "Zombie" : "Archer", spawns[0]!["mob"]!.GetValue<string>(), "difficulty gate");
            }
            var level = JsonNode.Parse(gatedCompiled.Files!["mods/playable/level.json"]!)!;
            var mobs = level["mobs"]!.AsArray();
            Check.Equal(2, mobs.Count);
            Check.Equal(1, mobs[0]!["maxDifficulty"]!.GetValue<int>());
            Check.Equal(2, mobs[1]!["minDifficulty"]!.GetValue<int>());

            var population = BaseOneRoom(p);
            population.AddEnemyPool(new EnemyPoolRule("pop",
            [
                new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Flying),
            ], MinPopulation: 2, MaxPopulation: 3, NativeMobs: false));
            Fixtures.Clean(population.Validate(p.Root));
            var popCompiled = BiomeCompiler.CreateFiles(population, p.Root);
            var popExt = EnemiesExtension(popCompiled);
            var counts = popExt["samples"]!.AsArray()
                .Select(s => s!["spawns"]!.AsArray().Count(sp => sp!["source"]!.GetValue<string>() == "pool"))
                .ToArray();
            Check.True(counts.All(c => c is >= 2 and <= 3), "population stays within [2,3]");
            Check.True(counts.Contains(2) && counts.Contains(3), "population range is actually exercised");
            Check.False(popExt["nativeWired"]!.GetValue<bool>(), "planning-only pool is not native-wired");
            Check.False(popExt["nativeWiredBySection"]!["mobs"]!.GetValue<bool>(), "mobs section false");
            Check.Equal(0, popExt["nativeFields"]!.AsArray().Count, "no native fields emitted for planning-only pool");

            var pack = BaseOneRoom(p);
            pack.AddEnemyPool(new EnemyPoolRule("pack",
            [
                new EnemyPoolEntry("Archer", Weight: 1, PackSize: [2, 2], Surface: EnemySurface.Flying),
            ], MinPopulation: 1, MaxPopulation: 1, NativeMobs: false));
            Fixtures.Clean(pack.Validate(p.Root));
            var packExt = EnemiesExtension(BiomeCompiler.CreateFiles(pack, p.Root));
            var packCounts = packExt["samples"]!.AsArray()
                .Select(s => s!["spawns"]!.AsArray().Count(sp => sp!["source"]!.GetValue<string>() == "pool"))
                .ToArray();
            Check.True(packCounts.All(c => c == 2), "packSize expands one encounter into two placements");

            var direct = EnemyPoolPlanner.Plan(population, popCompiled.Resolved!.Rooms, popCompiled.Resolved.EnemyCatalog, 0, 0);
            var sample0 = Sample(popExt, 0, 0);
            Check.SequenceEqual(
                sample0["spawns"]!.AsArray().Select(s => $"{s!["mob"]}@{s["room"]}:{s["column"]},{s["row"]}"),
                direct.Spawns.Select(s => $"{s.Mob}@{s.Room}:{s.Column},{s.Row}"),
                "public planner matches plan extension sample");
        });

        runner.Case("enemy expansion: rooms, placements, surface hints, exclusions, elite and guaranteed rules", () =>
        {
            using var p = new TestProject();
            var biome = BaseOneRoom(p);
            biome.ExcludeEnemySpawnRegion("A", 2, 7, 10, 1, "left half of the floor is reserved");
            biome.AddRoomEnemyPool(new RoomEnemyPoolRule("roomA",
                [new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Flying)],
                Rooms: ["A"], MinPopulation: 1, MaxPopulation: 1));
            biome.AddEnemySpawnRule(new EnemySpawnRule("grounded-archer", "Archer", MinCount: 1, MaxCount: 1,
                Surface: EnemySurface.Grounded, Rooms: ["A"]));
            biome.AddGuaranteedEncounter(new GuaranteedEncounter("guaranteed-shield", "Shield", MinCount: 2, MaxCount: 2,
                Surface: EnemySurface.Grounded, Rooms: ["A"]));
            biome.AddEliteEncounter(new EliteEncounterRule("elite-shield", "Shield", MinCount: 1, MaxCount: 1,
                Chance: 1.0, Surface: EnemySurface.Flying, Rooms: ["A"]));
            biome.PlaceEnemy("Zombie", "A", 15, 7, EnemySurface.Grounded, elite: true, minDifficulty: 1, maxDifficulty: 3);
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var ext = EnemiesExtension(compiled);
            Check.True(ext["nativeWired"]!.GetValue<bool>(), "runtime-wired rules claim native wiring");
            Check.True(ext["nativeWiredBySection"]!["mobs"]!.GetValue<bool>() == false, "section flag mobs");
            foreach (string section in new[]
                     {
                         "perRoomPools", "explicitPlacements", "eliteEncounters",
                         "guaranteedEncounters", "spawnRules", "excludedRegions",
                     })
                Check.True(ext["nativeWiredBySection"]![section]!.GetValue<bool>(), "section flag " + section);
            Check.False(ext["nativeWiredBySection"]!["compositions"]!.GetValue<bool>(), "composition stays planning-only");
            Check.True(ext["runtimeWired"]!.GetValue<bool>(), "runtime artifact wired");
            Check.Equal(6, ext["runtime"]!["instructions"]!.GetValue<int>(), "runtime instruction count");
            Check.True(compiled.Files!.ContainsKey("mods/playable/enemy-spawns.json"), "runtime resource emitted");
            Check.Equal(0, ext["nativeFields"]!.AsArray().Count);
            var level = JsonNode.Parse(compiled.Files!["mods/playable/level.json"]!)!;
            Check.Equal(1, level["mobs"]!.AsArray().Count, "only the legacy AddEnemy row is native");
            Check.Equal("Zombie", level["mobs"]![0]!["mob"]!.GetValue<string>());

            foreach (var sample in ext["samples"]!.AsArray())
            {
                int difficulty = sample!["difficulty"]!.GetValue<int>();
                var spawns = sample["spawns"]!.AsArray();
                var roomPool = spawns.Where(s => s!["source"]!.GetValue<string>() == "roomPool").ToArray();
                Check.Equal(1, roomPool.Length, "one room-pool archer");
                Check.Equal("Archer", roomPool[0]!["mob"]!.GetValue<string>());
                Check.Equal("Flying", roomPool[0]!["surface"]!.GetValue<string>());
                Check.True(roomPool[0]!["row"]!.GetValue<int>() <= 6, "flying room-pool placement");
                var spawnRule = spawns.Where(s => s!["source"]!.GetValue<string>() == "spawnRule").ToArray();
                Check.Equal(1, spawnRule.Length, "one spawn-rule archer");
                Check.Equal("Grounded", spawnRule[0]!["surface"]!.GetValue<string>());
                Check.Equal(7, spawnRule[0]!["row"]!.GetValue<int>());
                Check.True(spawnRule[0]!["column"]!.GetValue<int>() >= 12, "grounded rule avoids excluded cells");
                var guaranteed = spawns.Where(s => s!["source"]!.GetValue<string>() == "guaranteed").ToArray();
                Check.Equal(2, guaranteed.Length, "guaranteed count");
                Check.True(guaranteed.Select(g => (g!["column"]!.GetValue<int>(), g["row"]!.GetValue<int>())).Distinct().Count() == 2, "guaranteed placements distinct");
                Check.True(guaranteed.All(g => g!["mob"]!.GetValue<string>() == "Shield" && g["row"]!.GetValue<int>() == 7 && g["column"]!.GetValue<int>() >= 12), "guaranteed grounded placements avoid exclusions");
                var elite = spawns.Where(s => s!["source"]!.GetValue<string>() == "elite").ToArray();
                Check.Equal(1, elite.Length, "elite encounter");
                Check.True(elite[0]!["elite"]!.GetValue<bool>(), "elite flag");
                Check.True(elite[0]!["surface"]!.GetValue<string>() == "Flying" && elite[0]!["row"]!.GetValue<int>() <= 6, "elite flying placement");
                var explicitSpawns = spawns.Where(s => s!["source"]!.GetValue<string>() == "explicit").ToArray();
                Check.Equal(difficulty is >= 1 and <= 3 ? 1 : 0, explicitSpawns.Length, "explicit placement difficulty gate");
                if (explicitSpawns.Length == 1)
                {
                    Check.Equal("Zombie", explicitSpawns[0]!["mob"]!.GetValue<string>());
                    Check.Equal(15, explicitSpawns[0]!["column"]!.GetValue<int>());
                    Check.Equal(7, explicitSpawns[0]!["row"]!.GetValue<int>());
                    Check.True(explicitSpawns[0]!["elite"]!.GetValue<bool>(), "explicit elite flag");
                }
                foreach (var spawn in spawns)
                {
                    int row = spawn!["row"]!.GetValue<int>();
                    int column = spawn["column"]!.GetValue<int>();
                    Check.False(row == 7 && column is >= 2 and <= 11, "no planned spawn inside the excluded region");
                }
            }
            var gen = EnemiesGeneration(compiled);
            Check.Equal(30, gen["plansSimulated"]!.GetValue<int>());
            Check.Equal(1, gen["ruleCounts"]!["roomPools"]!.GetValue<int>());
            Check.Equal(1, gen["ruleCounts"]!["excludedRegions"]!.GetValue<int>());
            Check.True(gen["nativeWired"]!.GetValue<bool>(), "runtime-wired rules also mark generation nativeWired true");
            Check.True(gen["nativeWiredBySection"]!["explicitPlacements"]!.GetValue<bool>(), "generation runtime flags");
        });

        runner.Case("enemy expansion: composition shares and companions are enforced deterministically", () =>
        {
            using var p = new TestProject();
            var biome = BaseOneRoom(p);
            biome.AddEnemyPool(new EnemyPoolRule("mixed",
            [
                new EnemyPoolEntry("Zombie", Weight: 5, Surface: EnemySurface.Grounded),
                new EnemyPoolEntry("Archer", Weight: 1, Surface: EnemySurface.Flying,
                    Companions: [new EnemyCompanion("Shield", 1, 1)]),
            ], MinPopulation: 4, MaxPopulation: 4, NativeMobs: false));
            biome.AddEnemyComposition(new EnemyCompositionRule("mix",
            [
                new EnemyCompositionMember("Zombie", MinShare: 0.25, MaxShare: 0.5),
                new EnemyCompositionMember("Archer", MinShare: 0.5, MaxShare: 0.75),
            ], Pool: "mixed"));
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var ext = EnemiesExtension(compiled);
            Check.False(ext["nativeWiredBySection"]!["compositions"]!.GetValue<bool>(), "composition planning only");
            foreach (var sample in ext["samples"]!.AsArray())
            {
                var spawns = sample!["spawns"]!.AsArray();
                var primaries = spawns.Where(s => !s!.AsObject().ContainsKey("companionOf")).ToArray();
                var companions = spawns.Where(s => s!.AsObject().ContainsKey("companionOf")).ToArray();
                Check.Equal(4, primaries.Length, "pool population");
                int zombies = primaries.Count(s => s!["mob"]!.GetValue<string>() == "Zombie");
                int archers = primaries.Count(s => s!["mob"]!.GetValue<string>() == "Archer");
                Check.Equal(4, zombies + archers);
                Check.True(zombies is >= 1 and <= 2, $"zombie share 25%-50% (got {zombies})");
                Check.True(archers is >= 2 and <= 3, $"archer share 50%-75% (got {archers})");
                Check.Equal(archers, companions.Length, "one Shield companion per Archer");
                Check.True(companions.All(c => c!["mob"]!.GetValue<string>() == "Shield" && c["companionOf"]!.GetValue<string>() == "Archer"), "companion metadata");
                Check.True(primaries.Where(s => s!["mob"]!.GetValue<string>() == "Zombie").All(s => s!["surface"]!.GetValue<string>() == "Grounded" && s["row"]!.GetValue<int>() == 7), "grounded zombie placements");
                Check.True(primaries.Where(s => s!["mob"]!.GetValue<string>() == "Archer").All(s => s!["surface"]!.GetValue<string>() == "Flying" && s["row"]!.GetValue<int>() <= 6), "flying archer placements");
                Check.True(companions.All(c => c!["surface"]!.GetValue<string>() == "Flying" && c["row"]!.GetValue<int>() <= 6), "companions reuse leader surface hint");
            }
            var gen = EnemiesGeneration(compiled);
            Check.Equal(1, gen["ruleCounts"]!["compositions"]!.GetValue<int>());
            Check.True(gen["countsByMob"]!["Shield"]!.GetValue<int>() > 0, "companion counts recorded");
        });

        runner.Case("enemy expansion: validation reports clear configuration, geometry and composition errors", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> configure, bool nativeZombie = true)
            {
                var b = BaseOneRoom(p, nativeZombie);
                configure(b);
                return b.Validate(p.Root);
            }

            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("", [new EnemyPoolEntry("Archer")]))), EnemyValidationCodes.InvalidRule);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("empty", [])), nativeZombie: false), EnemyValidationCodes.InvalidRule);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("dup", [new EnemyPoolEntry("Archer")], NativeMobs: false))
                .AddEnemyPool(new EnemyPoolRule("dup", [new EnemyPoolEntry("Shield")], NativeMobs: false))), EnemyValidationCodes.DuplicateRule);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("dup", [new EnemyPoolEntry("Archer")], NativeMobs: false))
                .AddRoomEnemyPool(new RoomEnemyPoolRule("dup", [new EnemyPoolEntry("Shield")], Rooms: ["A"]))), EnemyValidationCodes.DuplicateRule);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("w", [new EnemyPoolEntry("Archer", Weight: 0)], NativeMobs: false))), EnemyValidationCodes.InvalidWeight);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("w", [new EnemyPoolEntry("Archer", Weight: 101)], NativeMobs: false))), EnemyValidationCodes.InvalidWeight);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("w", [new EnemyPoolEntry("Archer", Weight: double.NaN)], NativeMobs: false))), EnemyValidationCodes.InvalidWeight);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("d", [new EnemyPoolEntry("Archer", MinDifficulty: 6)], NativeMobs: false))), EnemyValidationCodes.InvalidDifficulty);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("d", [new EnemyPoolEntry("Archer", MinDifficulty: 3, MaxDifficulty: 2)], NativeMobs: false))), EnemyValidationCodes.InvalidDifficulty);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("d", [new EnemyPoolEntry("Archer", MinDifficulty: 0, MaxDifficulty: 2)], MinDifficulty: 4, NativeMobs: false))), EnemyValidationCodes.InvalidDifficulty);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("d", [new EnemyPoolEntry("Archer", MinDifficulty: 2, MaxDifficulty: 2)], MinPopulation: 1, NativeMobs: false))), EnemyValidationCodes.InvalidDifficulty);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer")], MinPopulation: 3, MaxPopulation: 2, NativeMobs: false))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer")], MaxPopulation: 65, NativeMobs: false))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", MinCombatRoomsBefore: -1)], NativeMobs: false))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", MinCombatRoomsBefore: 2, MaxCombatRoomsBefore: 1)], NativeMobs: false))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", MinCount: 2, MaxCount: 1))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddEliteEncounter(new EliteEncounterRule("e", "Archer", Chance: 1.5))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddGuaranteedEncounter(new GuaranteedEncounter("g", "Archer", MinCount: 0, MaxCount: 1))), EnemyValidationCodes.InvalidBounds);
            Fixtures.HasError(V(b => b.AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("Archer")], Rooms: ["Nope"]))), EnemyValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "Nope", 3, 7)), EnemyValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", Rooms: ["Nope"]))), EnemyValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.AddGuaranteedEncounter(new GuaranteedEncounter("g", "Archer", Rooms: ["Nope"]))), EnemyValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("Nope", 0, 0, 1, 1)), EnemyValidationCodes.UnknownRoom);
            Fixtures.HasError(V(b => b.AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("Archer")], RoomPools: ["nope"]))), EnemyValidationCodes.UnknownRoomPool);
            Fixtures.HasError(V(b => b.AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", RoomPools: ["nope"]))), EnemyValidationCodes.UnknownRoomPool);
            Fixtures.HasError(V(b => b.AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("Archer")], Rooms: ["A", "A"]))), EnemyValidationCodes.DuplicateEntry);
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "A", 5, 7).PlaceEnemy("Shield", "A", 5, 7)), EnemyValidationCodes.DuplicateEntry);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", PackSize: [2, 1])], NativeMobs: false))), EnemyValidationCodes.InvalidPackOrCompanion);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", Companions: [new EnemyCompanion("Shield", 2, 1)])], NativeMobs: false))), EnemyValidationCodes.InvalidPackOrCompanion);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", Companions: [new EnemyCompanion("NoSuchCompanion", 0, 1)])], NativeMobs: false))), EnemyValidationCodes.UnknownEnemy);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("NoSuchMob")], NativeMobs: false))), EnemyValidationCodes.UnknownEnemy);
            Fixtures.HasError(V(b => b.AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("NoSuchMob")], Rooms: ["A"]))), EnemyValidationCodes.UnknownEnemy);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("InactiveMob")], NativeMobs: false))), EnemyValidationCodes.InactiveOrDlc);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("DlcMob")], NativeMobs: false))), EnemyValidationCodes.InactiveOrDlc);
            {
                var b = BaseOneRoom(p, addNativeZombie: false);
                b.EnemyCatalog = null;
                b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer")], NativeMobs: false));
                Fixtures.HasError(b.Validate(p.Root), EnemyValidationCodes.UnknownEnemy, "EnemyCatalog");
            }
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "A", 20, 7)), EnemyValidationCodes.InvalidPlacement);
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "A", 5, 8)), EnemyValidationCodes.InvalidPlacement);
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "A", 5, 6, EnemySurface.Grounded)), EnemyValidationCodes.InvalidPlacement);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 10, 1).PlaceEnemy("Archer", "A", 5, 7)), EnemyValidationCodes.InvalidPlacement);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 0, 0, 0, 1)), EnemyValidationCodes.InvalidExcludedRegion);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 15, 0, 10, 1)), EnemyValidationCodes.InvalidExcludedRegion);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", -1, 0, 1, 1)), EnemyValidationCodes.InvalidExcludedRegion);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 0, 0, 1, 1, new string('r', 161))), EnemyValidationCodes.InvalidExcludedRegion);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddGuaranteedEncounter(new GuaranteedEncounter("g", "Archer", MinCount: 1, Surface: EnemySurface.Grounded, Rooms: ["A"]))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", Surface: EnemySurface.Grounded)], MinPopulation: 2, MaxPopulation: 2, NativeMobs: false))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("Archer", Surface: EnemySurface.Grounded)], Rooms: ["A"], MinPopulation: 1))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", MinCount: 1, MaxCount: 1, Surface: EnemySurface.Grounded, Rooms: ["A"]))), EnemyValidationCodes.ImpossibleMandatorySpawn, "no valid");
            Fixtures.HasError(V(b => b.AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", MinCount: 1, MaxCount: 1, MinCombatRoomsBefore: 1))), EnemyValidationCodes.ImpossibleMandatorySpawn, "way length");
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("p", [new EnemyPoolEntry("Archer", MinCombatRoomsBefore: 1)], MinPopulation: 1, MaxPopulation: 1, NativeMobs: false))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            Fixtures.HasError(V(b => b.AddRoomEnemyPool(new RoomEnemyPoolRule("r", [new EnemyPoolEntry("Archer", MinCombatRoomsBefore: 1)], Rooms: ["A"], MinPopulation: 1))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            Fixtures.HasError(V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddEliteEncounter(new EliteEncounterRule("e", "Archer", MinCount: 1, MaxCount: 1, Chance: 1, Surface: EnemySurface.Grounded, Rooms: ["A"]))), EnemyValidationCodes.ImpossibleMandatorySpawn);
            var optionalSpawn = V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", MinCount: 0, MaxCount: 1, Surface: EnemySurface.Grounded, Rooms: ["A"])));
            Check.True(optionalSpawn.IsValid, optionalSpawn.Format());
            Fixtures.HasWarning(optionalSpawn, EnemyValidationCodes.OptionalSpawnUnavailable);
            var optionalElite = V(b => b.ExcludeEnemySpawnRegion("A", 2, 7, 16, 1).AddEliteEncounter(new EliteEncounterRule("e", "Archer", MinCount: 0, MaxCount: 1, Chance: 0.5, Surface: EnemySurface.Grounded, Rooms: ["A"])));
            Check.True(optionalElite.IsValid, optionalElite.Format());
            Fixtures.HasWarning(optionalElite, EnemyValidationCodes.OptionalSpawnUnavailable);

            // Composition errors.
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer"), new EnemyPoolEntry("Shield")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0.5, 1)], Pool: "missing"))), EnemyValidationCodes.InvalidComposition);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer"), new EnemyPoolEntry("Shield")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0.8, 0.8), new EnemyCompositionMember("Shield", 0.4, 0.4)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition, "exceeds 1");
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer"), new EnemyPoolEntry("Shield")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0, 0.4), new EnemyCompositionMember("Shield", 0, 0.4)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition, "below 1");
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer"), new EnemyPoolEntry("Shield")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0, 1), new EnemyCompositionMember("Zombie", 0, 1)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition);
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer"), new EnemyPoolEntry("Shield")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0, 1)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition, "not covered");
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c1", [new EnemyCompositionMember("Archer", 0, 1)], Pool: "mix"))
                .AddEnemyComposition(new EnemyCompositionRule("c2", [new EnemyCompositionMember("Archer", 0, 1)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition, "already has");
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("mix", [new EnemyPoolEntry("Archer")], NativeMobs: false))
                .AddEnemyComposition(new EnemyCompositionRule("c", [new EnemyCompositionMember("Archer", 0.5, 0.5)], Pool: "mix"))), EnemyValidationCodes.InvalidComposition, "MaxShare");

            // Duplicate native mob rows: overlap rejected, disjoint allowed and emitted twice.
            Fixtures.HasError(V(b => b.AddEnemyPool(new EnemyPoolRule("dupe",
                [
                    new EnemyPoolEntry("Zombie", MinDifficulty: 0, MaxDifficulty: 2),
                    new EnemyPoolEntry("Zombie", MinDifficulty: 2, MaxDifficulty: 5),
                ])), nativeZombie: false), EnemyValidationCodes.DuplicateNativeMobRow);
            var disjoint = BaseOneRoom(p, addNativeZombie: false);
            disjoint.AddEnemyPool(new EnemyPoolRule("dupe",
            [
                new EnemyPoolEntry("Zombie", MinDifficulty: 0, MaxDifficulty: 3),
                new EnemyPoolEntry("Zombie", MinDifficulty: 4, MaxDifficulty: 5),
            ]));
            Fixtures.Clean(disjoint.Validate(p.Root));
            var disjointLevel = JsonNode.Parse(BiomeCompiler.CreateFiles(disjoint, p.Root).Files!["mods/playable/level.json"]!)!;
            var disjointMobs = disjointLevel["mobs"]!.AsArray();
            Check.Equal(2, disjointMobs.Count, "disjoint-difficulty rows for one mob are both emitted");
            Check.Equal(3, disjointMobs[0]!["maxDifficulty"]!.GetValue<int>());
            Check.Equal(4, disjointMobs[1]!["minDifficulty"]!.GetValue<int>());
            Fixtures.HasError(V(b => b.PlaceEnemy("Archer", "A", 5, 7, (EnemySurface)99)), EnemyValidationCodes.InvalidSurface);
            Fixtures.HasError(V(b => b.AddEnemySpawnRule(new EnemySpawnRule("r", "Archer", Surface: (EnemySurface)99))), EnemyValidationCodes.InvalidSurface);
        });

        runner.Case("enemy expansion: external provider registry supplies enemy types and honest native flags", () =>
        {
            using var p = new TestProject();
            var provider = new TestEnemyProvider("test.provider",
                new EnemyTypeDescriptor("CustomWisp", Surface: EnemySurface.Flying, NativeWired: false, EliteCapable: false),
                new EnemyTypeDescriptor("NativeMob", NativeWired: true));
            EnemyExtensionRegistry.Register(provider);
            try
            {
                EnemyExtensionRegistry.Register(provider);
                EnemyExtensionRegistry.Register(new TestEnemyProvider("test.provider",
                    new EnemyTypeDescriptor("CustomWisp", Surface: EnemySurface.Flying, NativeWired: false, EliteCapable: false)));
                Check.Throws<InvalidOperationException>(() => EnemyExtensionRegistry.Register(new TestEnemyProvider("other",
                    new EnemyTypeDescriptor("CustomWisp"))), "already provided");
                Check.Throws<ArgumentException>(() => EnemyExtensionRegistry.Register(new TestEnemyProvider("bad name")), "identifier");
                Check.True(EnemyExtensionRegistry.TryResolve("CustomWisp", out var resolved) && resolved.Provider == "test.provider", "resolve");

                var planning = BaseOneRoom(p);
                planning.AddEnemySpawnRule(new EnemySpawnRule("wisps", "CustomWisp", MinCount: 1, MaxCount: 2,
                    Surface: EnemySurface.Any, Rooms: ["A"]));
                Fixtures.Clean(planning.Validate(p.Root));
                var compiled = BiomeCompiler.CreateFiles(planning, p.Root);
                var ext = EnemiesExtension(compiled);
                Check.False(ext["nativeWired"]!.GetValue<bool>(), "external planning-only type is not native-wired");
                var wispSpawns = ext["samples"]!.AsArray()
                    .SelectMany(s => s!["spawns"]!.AsArray())
                    .Where(sp => sp!["mob"]!.GetValue<string>() == "CustomWisp").ToArray();
                Check.True(wispSpawns.Length > 0, "external mob planned");
                Check.True(wispSpawns.All(sp => sp!["surface"]!.GetValue<string>() == "Flying" && sp["row"]!.GetValue<int>() <= 6), "provider surface hint used");
                Check.True(wispSpawns.All(sp => sp!["external"]!.GetValue<bool>()), "external flag");
                var gen = EnemiesGeneration(compiled);
                Check.SequenceEqual(["test.provider"], gen["externalProviders"]!.AsArray().Select(n => n!.GetValue<string>()), "provider recorded");

                var nativeConflict = BaseOneRoom(p);
                nativeConflict.AddEnemyPool(new EnemyPoolRule("native", [new EnemyPoolEntry("CustomWisp")], NativeMobs: true));
                Fixtures.HasError(nativeConflict.Validate(p.Root), EnemyValidationCodes.ExternalEnemyConflict);

                var eliteConflict = BaseOneRoom(p);
                eliteConflict.AddEliteEncounter(new EliteEncounterRule("e", "CustomWisp", MinCount: 1, MaxCount: 1, Chance: 1));
                Fixtures.HasError(eliteConflict.Validate(p.Root), EnemyValidationCodes.ExternalEnemyConflict);

                var nativeAllowed = BaseOneRoom(p);
                nativeAllowed.AddEnemyPool(new EnemyPoolRule("native-ok", [new EnemyPoolEntry("NativeMob", Weight: 1, Surface: EnemySurface.Grounded)],
                    MinPopulation: 1, MaxPopulation: 1, NativeMobs: true));
                Fixtures.Clean(nativeAllowed.Validate(p.Root));
                var nativeCompiled = BiomeCompiler.CreateFiles(nativeAllowed, p.Root);
                var nativeMobs = JsonNode.Parse(nativeCompiled.Files!["mods/playable/level.json"]!)!["mobs"]!.AsArray();
                Check.True(nativeMobs.Any(m => m!["mob"]!.GetValue<string>() == "NativeMob"), "native-wired provider mob emitted into mobs");
                Check.True(EnemiesExtension(nativeCompiled)["nativeWired"]!.GetValue<bool>(), "native flag true with native provider mob");
            }
            finally
            {
                EnemyExtensionRegistry.Unregister("test.provider");
            }
            Check.False(EnemyExtensionRegistry.TryResolve("CustomWisp", out _), "provider unregistered");
            Check.Equal(0, EnemyExtensionRegistry.Providers.Count, "registry clean after test");
        });
    }
}
