using System.Text.Json.Nodes;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class RewardTests
{
    private static Biome SingleRoom(TestProject p, string room = "A")
    {
        var biome = p.BaseBiome();
        biome.AddRoom(room, "rooms/a.json");
        biome.AddPool("p", room);
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static Biome TwoRoomWay(TestProject p)
    {
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json");
        biome.AddPool("p", "A", "B");
        biome.AddWay("p", "p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static JsonNode RewardsExtension(CompileFilesResult compiled) =>
        JsonNode.Parse(compiled.Files!["plan/biome-plan.json"]!)!["extensions"]!["rewards"]!;

    private static JsonNode RewardsGeneration(CompileFilesResult compiled) =>
        JsonNode.Parse(compiled.Files!["generation.json"]!)!["extensions"]!["rewards"]!;

    public static void Register(TestRunner runner)
    {
        runner.Case("rewards: defaults are opt-in, deterministic and planning-only until native fields are set", () =>
        {
            using var p = new TestProject();
            var plain = SingleRoom(p);
            var baseline = BiomeCompiler.CreateFiles(plain, p.Root);
            Fixtures.Clean(baseline.Report);
            var baselinePlan = JsonNode.Parse(baseline.Files!["plan/biome-plan.json"]!)!;
            Check.True(baselinePlan["extensions"] is null, "unused rewards feature adds no plan extension");
            var baselineGen = JsonNode.Parse(baseline.Files!["generation.json"]!)!;
            Check.True(baselineGen["extensions"] is null, "unused rewards feature adds no generation extension");

            var biome = SingleRoom(p);
            biome.EnableDefaultRewards();
            Fixtures.Clean(biome.Validate(p.Root));
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(first.Files!["plan/biome-plan.json"], second.Files!["plan/biome-plan.json"], "reward plan deterministic");
            Check.SequenceEqual(first.Files!["generation.json"], second.Files!["generation.json"], "reward generation deterministic");

            var ext = RewardsExtension(first);
            Check.Equal("bf-rewards-plan/1", ext["schema"]!.GetValue<string>());
            Check.False(ext["nativeWired"]!.GetValue<bool>(), "defaults are planning only");
            Check.True(ext["defaultsEnabled"]!.GetValue<bool>(), "defaults enabled");
            Check.True(ext["planningModel"]!.GetValue<bool>(), "planning model marker");
            Check.False(ext["nativeWiredBySection"]!["nativeLevelFields"]!.GetValue<bool>(), "no native fields");
            Check.False(ext["nativeWiredBySection"]!["rewardRules"]!.GetValue<bool>(), "rules planning only");
            Check.False(ext["nativeWiredBySection"]!["roomRoles"]!.GetValue<bool>(), "roles planning only");
            var samples = ext["samples"]!.AsArray();
            Check.Equal(30, samples.Count, "5 seeds x 6 difficulties");
            var allRewards = samples.SelectMany(s => s!["rewards"]!.AsArray()).ToArray();
            Check.True(allRewards.Length > 0, "default rewards generated");
            foreach (var reward in allRewards)
            {
                Check.Equal("A", reward!["room"]!.GetValue<string>(), "single room target");
                Check.Equal("rule", reward["source"]!.GetValue<string>(), "rule-generated");
                Check.False(reward["nativeWired"]!.GetValue<bool>(), "plan reward is planning only");
                Check.True(reward["default"]!.GetValue<bool>(), "default rule marker");
            }
            var kinds = allRewards.Select(r => r!["kind"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (string expected in new[] { "PowerScroll", "Chest", "Food", "Gold" })
                Check.True(kinds.Contains(expected), "default distribution includes " + expected);
            Check.True(samples.All(s => s!["rooms"]!.AsArray().Count == 1), "samples select one room");
            foreach (var reward in allRewards)
            {
                int column = reward!["column"]!.GetValue<int>();
                int row = reward["row"]!.GetValue<int>();
                Check.True(column is >= 2 and <= 17, "reward column on floor margin");
                Check.Equal(7, row, "reward stands on the room floor row");
            }

            var gen = RewardsGeneration(first);
            Check.Equal("bf-generation-rewards/1", gen["schema"]!.GetValue<string>());
            Check.Equal(30, gen["plansSimulated"]!.GetValue<int>());
            Check.True(gen["totalPlannedRewards"]!.GetValue<int>() > 0, "planned reward count");
            Check.False(gen["nativeWired"]!.GetValue<bool>(), "generation summary planning only");

            var baselineLevel = JsonNode.Parse(baseline.Files!["mods/playable/level.json"]!)!;
            var rewardLevel = JsonNode.Parse(first.Files!["mods/playable/level.json"]!)!;
            Check.Equal(baselineLevel.ToJsonString(), rewardLevel.ToJsonString(), "default rewards do not mutate level.json");

            var configured = SingleRoom(p).ConfigureRewards();
            Fixtures.Clean(configured.Validate(p.Root));
            var configuredExt = RewardsExtension(BiomeCompiler.CreateFiles(configured, p.Root));
            Check.True(configuredExt["defaultsEnabled"]!.GetValue<bool>(), "empty ConfigureRewards applies defaults");
            Check.True(configuredExt["samples"]!.AsArray().SelectMany(s => s!["rewards"]!.AsArray()).Any(), "defaults produce rewards");

            var custom = SingleRoom(p).ConfigureRewards(o =>
            {
                o.UseDefaults = false;
                o.AddRule(RewardKind.Chest, minCount: 1, maxCount: 1);
            });
            Fixtures.Clean(custom.Validate(p.Root));
            var customExt = RewardsExtension(BiomeCompiler.CreateFiles(custom, p.Root));
            Check.False(customExt["defaultsEnabled"]!.GetValue<bool>(), "UseDefaults=false disables defaults");
            var customKinds = customExt["samples"]!.AsArray()
                .SelectMany(s => s!["rewards"]!.AsArray())
                .Select(r => r!["kind"]!.GetValue<string>()).Distinct().ToArray();
            Check.SequenceEqual(["Chest"], customKinds, "only explicit rule kind is planned");

            var direct = SingleRoom(p).AddRewardRule(RewardKind.Food, minCount: 1, maxCount: 1);
            Fixtures.Clean(direct.Validate(p.Root));
            var directExt = RewardsExtension(BiomeCompiler.CreateFiles(direct, p.Root));
            Check.False(directExt["defaultsEnabled"]!.GetValue<bool>(), "direct AddRewardRule does not enable defaults");
            var directKinds = directExt["samples"]!.AsArray()
                .SelectMany(s => s!["rewards"]!.AsArray())
                .Select(r => r!["kind"]!.GetValue<string>()).Distinct().ToArray();
            Check.SequenceEqual(["Food"], directKinds, "direct rule only");
        });

        runner.Case("rewards: explicit placements, coordinates, difficulty and special room roles", () =>
        {
            using var p = new TestProject();
            var biome = TwoRoomWay(p);
            biome.AddReward(RewardKind.Chest, "A", column: 5, row: 7, variant: "blueprint.goldChest");
            biome.AddReward(RewardKind.Food, "B", count: 2);
            biome.AddReward(RewardKind.Equipment, "A", column: 6, row: 7, minDifficulty: 4, maxDifficulty: 5);
            biome.AssignRewardRoom("B", RewardKind.Shop);
            biome.AddRewardRule(RewardKind.TreasureRoom, minCount: 1, maxCount: 1, rooms: ["A", "B"]);
            biome.AddRewardRule(RewardKind.PowerScroll, minCount: 1, maxCount: 1);
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var ext = RewardsExtension(compiled);
            var explicitRoles = ext["explicitRoomRoles"]!.AsArray();
            Check.Equal(1, explicitRoles.Count);
            Check.Equal("B", explicitRoles[0]!["room"]!.GetValue<string>());
            Check.Equal("Shop", explicitRoles[0]!["role"]!.GetValue<string>());
            Check.False(explicitRoles[0]!["nativeWired"]!.GetValue<bool>(), "room role planning only");

            var samples = ext["samples"]!.AsArray();
            foreach (var sample in samples)
            {
                int difficulty = sample!["difficulty"]!.GetValue<int>();
                var rewards = sample["rewards"]!.AsArray();
                var chest = rewards.Single(r => r!["kind"]!.GetValue<string>() == "Chest")!;
                Check.Equal("A", chest["room"]!.GetValue<string>());
                Check.Equal(5, chest["column"]!.GetValue<int>());
                Check.Equal(7, chest["row"]!.GetValue<int>());
                Check.Equal("explicit", chest["source"]!.GetValue<string>());
                Check.Equal("blueprint.goldChest", chest["variant"]!.GetValue<string>());
                var food = rewards.Where(r => r!["kind"]!.GetValue<string>() == "Food").ToArray();
                Check.Equal(2, food.Length, "room-tagged Count=2 generates two placements");
                Check.True(food.All(f => f!["room"]!.GetValue<string>() == "B"), "food placed in B");
                var equipment = rewards.Where(r => r!["kind"]!.GetValue<string>() == "Equipment").ToArray();
                Check.Equal(difficulty >= 4 ? 1 : 0, equipment.Length, "difficulty-gated explicit placement");
                Check.Equal("Shop", sample["roomRoles"]!["B"]!.GetValue<string>());
                Check.Equal("TreasureRoom", sample["roomRoles"]!["A"]!.GetValue<string>(), "rule skips the already assigned Shop room");
                var treasure = rewards.Single(r => r!["kind"]!.GetValue<string>() == "TreasureRoom")!;
                Check.Equal("A", treasure["room"]!.GetValue<string>());
                Check.Equal("rule", treasure["source"]!.GetValue<string>());
                Check.False(treasure["nativeWired"]!.GetValue<bool>(), "role rule planning only");
            }

            ValidationReport V(Action<Biome> configure)
            {
                var b = TwoRoomWay(p);
                configure(b);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "Nope")), RewardValidationCodes.InvalidRewardTarget);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 3)), RewardValidationCodes.InvalidRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 20, row: 7)), RewardValidationCodes.InvalidRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 5, row: 8)), RewardValidationCodes.InvalidRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.TreasureRoom, "A", column: 5, row: 7)), RewardValidationCodes.InvalidRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 5, row: 7, count: 2)), RewardValidationCodes.InvalidRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", count: 0)), RewardValidationCodes.InvalidRewardCountOrVariant);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", count: 21)), RewardValidationCodes.InvalidRewardCountOrVariant);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", variant: new string('x', 65))), RewardValidationCodes.InvalidRewardCountOrVariant);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", variant: "bad\nname")), RewardValidationCodes.InvalidRewardCountOrVariant);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 5, row: 7).AddReward(RewardKind.Food, "A", column: 5, row: 7)), RewardValidationCodes.DuplicateRewardPlacement);
            Fixtures.HasError(V(b => b.AddReward(RewardKind.Chest, "A", column: 5, row: 7).AddReward(RewardKind.Chest, "A", column: 5, row: 7)), RewardValidationCodes.DuplicateRewardPlacement);
            Fixtures.HasError(V(b => b.AssignRewardRoom("A", RewardKind.Shop).AssignRewardRoom("A", RewardKind.LoreRoom)), RewardValidationCodes.RewardRoomRoleConflict);
            Fixtures.HasError(V(b => b.AssignRewardRoom("A", RewardKind.Shop).AssignRewardRoom("A", RewardKind.Shop)), RewardValidationCodes.DuplicateRewardPlacement);
            Check.Throws<ArgumentException>(() => new Biome("TestBiome").AssignRewardRoom("A", RewardKind.Food), "not a special room role");
            Check.Throws<ArgumentException>(() => new RewardOptions().AssignRoom("A", RewardKind.Chest), "not a special room role");
        });

        runner.Case("rewards: weighted rules, difficulty-aware distribution and special room capacity", () =>
        {
            Check.Equal(0, RewardPlanner.SelectWeightedIndex([3, 1], 0.0), "roll 0 picks first");
            Check.Equal(0, RewardPlanner.SelectWeightedIndex([3, 1], 0.74), "roll below 0.75 picks first");
            Check.Equal(1, RewardPlanner.SelectWeightedIndex([3, 1], 0.75), "roll at 0.75 picks second");
            Check.Throws<ArgumentException>(() => RewardPlanner.SelectWeightedIndex([], 0.5), "At least one weight");
            Check.Throws<ArgumentOutOfRangeException>(() => RewardPlanner.SelectWeightedIndex([1], 1.0), "roll must be finite");
            Check.Throws<ArgumentOutOfRangeException>(() => RewardPlanner.SelectWeightedIndex([0], 0.5), "greater than zero");

            using var p = new TestProject();
            var weighted = TwoRoomWay(p);
            weighted.AddRewardRule(RewardKind.Chest, minCount: 1, maxCount: 1, weight: 3, rooms: ["A"]);
            weighted.AddRewardRule(RewardKind.Chest, minCount: 1, maxCount: 1, weight: 1, rooms: ["B"]);
            Fixtures.Clean(weighted.Validate(p.Root));
            var resolved = BiomeCompiler.CreateFiles(weighted, p.Root).Resolved!;
            int inA = 0, inB = 0;
            for (int seed = 0; seed < 100; seed++)
            {
                var plan = RewardPlanner.Plan(weighted, resolved.Rooms, seed, 0);
                var chest = plan.Rewards.Single(r => r.Kind == RewardKind.Chest);
                if (chest.Room == "A") inA++; else inB++;
            }
            Check.Equal(100, inA + inB, "one chest rule chosen per run");
            Check.True(inA > inB, $"weight 3 room should win more often (A={inA}, B={inB})");
            Check.True(inB > 0, $"weight 1 room should still be chosen sometimes (A={inA}, B={inB})");

            var difficulty = TwoRoomWay(p);
            difficulty.AddRewardRule(RewardKind.CursedChest, minCount: 1, maxCount: 1, minDifficulty: 0, maxDifficulty: 1, rooms: ["A"]);
            difficulty.AddRewardRule(RewardKind.CursedChest, minCount: 1, maxCount: 1, minDifficulty: 2, maxDifficulty: 5, rooms: ["B"]);
            Fixtures.Clean(difficulty.Validate(p.Root));
            var diffResolved = BiomeCompiler.CreateFiles(difficulty, p.Root).Resolved!;
            Check.Equal("A", RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 1).Rewards.Single(r => r.Kind == RewardKind.CursedChest).Room, "low tier rule");
            Check.Equal("B", RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 2).Rewards.Single(r => r.Kind == RewardKind.CursedChest).Room, "high tier rule");
            var diffPlan = RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 4);
            Check.Equal(diffPlan.Rewards.Count, RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 4).Rewards.Count, "deterministic");
            Check.True(diffPlan.Rewards.Select(r => r.Room).SequenceEqual(RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 4).Rewards.Select(r => r.Room)), "deterministic placements");
            Check.Equal("B", RewardPlanner.Plan(difficulty, diffResolved.Rooms, 3, 4).Rewards.Single(r => r.Kind == RewardKind.CursedChest).Room, "high difficulty rule");

            var priority = TwoRoomWay(p);
            priority.AddRewardRule(RewardKind.Chest, minCount: 1, maxCount: 1, weight: 1, rooms: ["A"], priority: 5);
            priority.AddRewardRule(RewardKind.Chest, minCount: 1, maxCount: 1, weight: 9, rooms: ["B"], priority: 1);
            Fixtures.Clean(priority.Validate(p.Root));
            var priorityResolved = BiomeCompiler.CreateFiles(priority, p.Root).Resolved!;
            for (int seed = 0; seed < 20; seed++)
                Check.Equal("A", RewardPlanner.Plan(priority, priorityResolved.Rooms, seed, 0).Rewards.Single(r => r.Kind == RewardKind.Chest).Room, "priority selects highest rule before weights");

            var roles = TwoRoomWay(p);
            roles.AssignRewardRoom("A", RewardKind.Shop);
            roles.AddRewardRule(RewardKind.TreasureRoom, minCount: 1, maxCount: 1, rooms: ["A", "B"]);
            Fixtures.Clean(roles.Validate(p.Root));
            var rolesResolved = BiomeCompiler.CreateFiles(roles, p.Root).Resolved!;
            var rolePlan = RewardPlanner.Plan(roles, rolesResolved.Rooms, 0, 0);
            Check.Equal(RewardKind.Shop, rolePlan.RoomRoles["A"], "explicit shop kept");
            Check.Equal(RewardKind.TreasureRoom, rolePlan.RoomRoles["B"], "rule uses remaining room");

            ValidationReport V(Action<Biome> configure)
            {
                var b = TwoRoomWay(p);
                configure(b);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, minCount: -1)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, minCount: 2, maxCount: 1)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, maxCount: 65)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, chance: 1.5)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, chance: double.NaN)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, weight: 0)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, weight: 1001)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, priority: 1001)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, minDifficulty: 6)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, minDifficulty: 3, maxDifficulty: 2)), RewardValidationCodes.InvalidRewardRule);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, variant: new string('v', 65))), RewardValidationCodes.InvalidRewardCountOrVariant);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, rooms: ["Nope"])), RewardValidationCodes.UnknownRewardReference);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, roomPools: ["nope"])), RewardValidationCodes.UnknownRewardReference);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, excludeRooms: ["Nope"])), RewardValidationCodes.UnknownRewardReference);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, rooms: ["A", "A"])), RewardValidationCodes.UnknownRewardReference);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.TreasureRoom, minCount: 2, maxCount: 2, rooms: ["A"])), RewardValidationCodes.ImpossibleMandatoryReward);
            Fixtures.HasError(V(b => b.AddRewardRule(RewardKind.Chest, minCount: 1, maxCount: 1, rooms: ["A"], excludeRooms: ["A"])), RewardValidationCodes.ImpossibleMandatoryReward);
            var optional = V(b => b.AddRewardRule(RewardKind.Chest, minCount: 0, maxCount: 1, rooms: ["A"], excludeRooms: ["A"]));
            Check.True(optional.IsValid, optional.Format());
            Fixtures.HasWarning(optional, RewardValidationCodes.OptionalRewardUnavailable);
        });

        runner.Case("rewards: native level fields emit only verified fields and validate their ranges", () =>
        {
            using var p = new TestProject();
            var baseline = SingleRoom(p);
            var baselineFiles = BiomeCompiler.CreateFiles(baseline, p.Root).Files!;
            var baselineLevel = JsonNode.Parse(baselineFiles["mods/playable/level.json"]!)!;

            var biome = SingleRoom(p);
            biome.AssignRewardRoom("A", RewardKind.Shop);
            biome.SetRewardLevelFields(new RewardLevelSettings
            {
                MinGold = 2500,
                CellBonus = 2,
                EliteRoomChance = 0.05,
                EliteWanderChance = 0.1,
                DoubleUps = 1,
                TripleUps = 2,
                QuarterUpsBC3 = 1,
                QuarterUpsBC4 = 2,
                BaseLootLevel = 3,
                LootFlags = 1,
                SpecificLoots = [new NativeSpecificLoot(2, 3), new NativeSpecificLoot(0, 1, 4)],
                LoreDescriptions = ["First lore line", "Second line\nwith break"],
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var files = BiomeCompiler.CreateFiles(biome, p.Root).Files!;
            var level = JsonNode.Parse(files["mods/playable/level.json"]!)!;
            Check.Equal(2500, level["minGold"]!.GetValue<int>());
            Check.Equal(2, level["cellBonus"]!.GetValue<int>());
            Check.Equal(0.05, level["eliteRoomChance"]!.GetValue<double>());
            Check.Equal(0.1, level["eliteWanderChance"]!.GetValue<double>());
            Check.Equal(1, level["doubleUps"]!.GetValue<int>());
            Check.Equal(2, level["tripleUps"]!.GetValue<int>());
            Check.Equal(1, level["quarterUpsBC3"]!.GetValue<int>());
            Check.Equal(2, level["quarterUpsBC4"]!.GetValue<int>());
            Check.Equal(3, level["baseLootLevel"]!.GetValue<int>());
            Check.Equal(1, level["flagsProps"]!["lootFlags"]!.GetValue<int>());
            Check.Equal(0, level["flagsProps"]!["visualFlags"]!.GetValue<int>());
            Check.Equal(0, level["flagsProps"]!["metaFlags"]!.GetValue<int>());
            Check.Equal(0, level["flagsProps"]!["gameplayFlags"]!.GetValue<int>());
            Check.Equal(525, level["flagsProps"]!["genFlags"]!.GetValue<int>());
            var loots = level["specificLoots"]!.AsArray();
            Check.Equal(2, loots.Count);
            Check.Equal(2, loots[0]!["kind"]!.GetValue<int>());
            Check.Equal(3, loots[0]!["minDistToSpawn"]!.GetValue<int>());
            Check.False(loots[0]!.AsObject().ContainsKey("maxDistToSpawn"), "unset maxDistToSpawn omitted");
            Check.Equal(0, loots[1]!["kind"]!.GetValue<int>());
            Check.Equal(1, loots[1]!["minDistToSpawn"]!.GetValue<int>());
            Check.Equal(4, loots[1]!["maxDistToSpawn"]!.GetValue<int>());
            var lore = level["loreDescriptions"]!.AsArray();
            Check.Equal(2, lore.Count);
            Check.Equal("First lore line", lore[0]!["text"]!.GetValue<string>());
            Check.Equal("Second line\nwith break", lore[1]!["text"]!.GetValue<string>());

            var plan = JsonNode.Parse(files["plan/biome-plan.json"]!)!;
            var ext = plan["extensions"]!["rewards"]!;
            Check.True(ext["nativeWired"]!.GetValue<bool>(), "native fields emitted");
            Check.True(ext["nativeWiredBySection"]!["nativeLevelFields"]!.GetValue<bool>(), "native level fields section true");
            Check.False(ext["nativeWiredBySection"]!["rewardPlacements"]!.GetValue<bool>(), "placement section false");
            Check.False(ext["nativeWiredBySection"]!["roomRoles"]!.GetValue<bool>(), "room role section false");
            foreach (string field in new[]
                     {
                         "minGold", "cellBonus", "eliteRoomChance", "eliteWanderChance", "doubleUps", "tripleUps",
                         "quarterUpsBC3", "quarterUpsBC4", "baseLootLevel", "lootFlags", "specificLoots", "loreDescriptions",
                     })
                Check.True(ext["nativeFields"]![field]!.GetValue<bool>(), "native field flag " + field);
            var gen = JsonNode.Parse(files["generation.json"]!)!["extensions"]!["rewards"]!;
            Check.True(gen["nativeWired"]!.GetValue<bool>(), "generation native flag");

            var partial = SingleRoom(p);
            partial.SetRewardLevelFields(new RewardLevelSettings { MinGold = 123 });
            Fixtures.Clean(partial.Validate(p.Root));
            var partialFiles = BiomeCompiler.CreateFiles(partial, p.Root).Files!;
            var partialLevel = JsonNode.Parse(partialFiles["mods/playable/level.json"]!)!;
            Check.Equal(123, partialLevel["minGold"]!.GetValue<int>());
            Check.Equal(0, partialLevel["cellBonus"]!.GetValue<int>(), "unset cellBonus stays default");
            Check.Equal(1, partialLevel["baseLootLevel"]!.GetValue<int>(), "unset baseLootLevel stays default");
            Check.Equal(0, partialLevel["specificLoots"]!.AsArray().Count, "unset specificLoots stays empty");
            Check.Equal(baselineLevel["flagsProps"]!.ToJsonString(), partialLevel["flagsProps"]!.ToJsonString(), "unset lootFlags leaves flags untouched");
            var partialExt = JsonNode.Parse(partialFiles["plan/biome-plan.json"]!)!["extensions"]!["rewards"]!;
            Check.True(partialExt["nativeFields"]!["minGold"]!.GetValue<bool>(), "minGold emitted");
            Check.False(partialExt["nativeFields"]!["cellBonus"]!.GetValue<bool>(), "cellBonus not emitted");
            Check.False(partialExt["nativeFields"]!["lootFlags"]!.GetValue<bool>(), "lootFlags not emitted");
            var partialGen = JsonNode.Parse(partialFiles["generation.json"]!)!["extensions"]!["rewards"]!;
            Check.True(partialGen["nativeWired"]!.GetValue<bool>(), "partial native fields flag");

            ValidationReport V(RewardLevelSettings settings)
            {
                var b = SingleRoom(p);
                b.SetRewardLevelFields(settings);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V(new RewardLevelSettings { MinGold = -1 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { CellBonus = -1 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { DoubleUps = -1 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { TripleUps = 65 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { QuarterUpsBC3 = -1 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { QuarterUpsBC4 = 65 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { BaseLootLevel = 101 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { LootFlags = -1 }), RewardValidationCodes.InvalidNativeRewardField);
            Fixtures.HasError(V(new RewardLevelSettings { EliteRoomChance = 1.5 }), RewardValidationCodes.InvalidNativeChance);
            Fixtures.HasError(V(new RewardLevelSettings { EliteRoomChance = double.NaN }), RewardValidationCodes.InvalidNativeChance);
            Fixtures.HasError(V(new RewardLevelSettings { EliteWanderChance = -0.1 }), RewardValidationCodes.InvalidNativeChance);
            Fixtures.HasError(V(new RewardLevelSettings { SpecificLoots = [new NativeSpecificLoot(-1)] }), RewardValidationCodes.InvalidSpecificLoot);
            Fixtures.HasError(V(new RewardLevelSettings { SpecificLoots = [new NativeSpecificLoot(13)] }), RewardValidationCodes.InvalidSpecificLoot);
            Fixtures.HasError(V(new RewardLevelSettings { SpecificLoots = [new NativeSpecificLoot(0, -1)] }), RewardValidationCodes.InvalidSpecificLoot);
            Fixtures.HasError(V(new RewardLevelSettings { SpecificLoots = [new NativeSpecificLoot(0, 3, 2)] }), RewardValidationCodes.InvalidSpecificLoot);
            Fixtures.HasError(V(new RewardLevelSettings { SpecificLoots = [new NativeSpecificLoot(0, 1, 65)] }), RewardValidationCodes.InvalidSpecificLoot);
            Fixtures.HasError(V(new RewardLevelSettings { LoreDescriptions = [""] }), RewardValidationCodes.InvalidLoreDescription);
            Fixtures.HasError(V(new RewardLevelSettings { LoreDescriptions = [new string('x', 421)] }), RewardValidationCodes.InvalidLoreDescription);
            Fixtures.HasError(V(new RewardLevelSettings { LoreDescriptions = ["bad\ttab"] }), RewardValidationCodes.InvalidLoreDescription);
        });
    }
}
