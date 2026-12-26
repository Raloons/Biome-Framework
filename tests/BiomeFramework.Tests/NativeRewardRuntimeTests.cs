using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework.Tests;

public static class NativeRewardRuntimeTests
{
    private static readonly string[] WiredKinds = ["PowerScroll", "DualStatScroll"];
    private static readonly string[] LimitedKinds = ["Chest", "CursedChest", "Equipment", "Food", "Healing", "Gold", "Cells"];
    private static readonly string[] PlanningKinds = ["TreasureRoom", "Shop", "LoreRoom", "ChallengeRoom", "OptionalBranch"];

    private static Biome SingleRoom(TestProject p)
    {
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json");
        biome.AddPool("p", "A");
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

    private static Biome GeneratedBiome(TestProject p, Action<Biome>? configure = null)
    {
        var biome = p.BaseBiome();
        biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = 2 });
        biome.AddPool("p", "Combat");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure?.Invoke(biome);
        return biome;
    }

    private static NativeRewardPlan Spawns(CompileFilesResult compiled)
    {
        Check.True(compiled.Files!.TryGetValue("mods/playable/reward-spawns.json", out var bytes),
            "reward-spawns.json must be emitted for a native-wired reward configuration");
        return NativeRewardPlan.Parse(Encoding.UTF8.GetString(bytes!));
    }

    private static bool IsGroundedCell(ResolvedRoom room, int column, int row) =>
        column >= 2 && column < room.Width - 2 && row >= 0 && row < room.Height - 1 &&
        room.At(column, row) == 0 && room.At(column, row + 1) is 1 or 2;

    private static void AssertCellsValid(NativeRewardPlan plan, ResolvedBiome resolved)
    {
        var roomById = resolved.Rooms.ToDictionary(r => r.Id, r => r, StringComparer.Ordinal);
        foreach (var spawn in plan.Spawns)
        {
            Check.True(roomById.TryGetValue(spawn.RoomId, out var room), "spawn room row id is resolved: " + spawn.RoomId);
            Check.Equal(room!.Name, spawn.Room, "spawn concrete room name matches row id");
            Check.True(IsGroundedCell(room, spawn.Column, spawn.Row),
                $"spawn cell ({spawn.Column},{spawn.Row}) is a valid grounded cell in {room.Name}");
        }
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("native rewards: artifact is emitted only for native-wired configuration and is deterministic", () =>
        {
            using var p = new TestProject();

            var plain = SingleRoom(p);
            var plainFiles = BiomeCompiler.CreateFiles(plain, p.Root);
            Check.True(plainFiles.Report.IsValid, plainFiles.Report.Format());
            Check.False(plainFiles.Files!.ContainsKey("mods/playable/reward-spawns.json"),
                "plain biome has no native reward artifact");
            Check.NotContains(Encoding.UTF8.GetString(plainFiles.Files["mods/playable/" + plain.PlayableModName + ".csproj"]), "reward-spawns.json",
                "no reward-spawns resource include without artifact");

            var rolesOnly = SingleRoom(p);
            rolesOnly.AssignRewardRoom("A", RewardKind.Shop);
            Fixtures.Clean(rolesOnly.Validate(p.Root));
            var rolesFiles = BiomeCompiler.CreateFiles(rolesOnly, p.Root);
            Check.True(rolesFiles.Report.IsValid, rolesFiles.Report.Format());
            Check.False(rolesFiles.Files!.ContainsKey("mods/playable/reward-spawns.json"),
                "room-role-only configuration has no native spawn artifact");
            var rolesGen = JsonNode.Parse(Encoding.UTF8.GetString(rolesFiles.Files["generation.json"]!))!["extensions"]!["rewards"]!["nativeSpawns"]!;
            Check.False(rolesGen["emitted"]!.GetValue<bool>(), "role-only generation summary reports not emitted");
            Check.Equal(0, rolesGen["spawnCount"]!.GetValue<int>(), "role-only spawn count zero");
            Check.SequenceEqual(PlanningKinds, rolesGen["planningOnlyKinds"]!.AsArray().Select(v => v!.GetValue<string>()), "planning-only kinds reported");

            var defaults = SingleRoom(p);
            defaults.EnableDefaultRewards();
            Fixtures.Clean(defaults.Validate(p.Root));
            var first = BiomeCompiler.CreateFiles(defaults, p.Root);
            var second = BiomeCompiler.CreateFiles(defaults, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            Check.SequenceEqual(first.Files!["mods/playable/reward-spawns.json"], second.Files!["mods/playable/reward-spawns.json"],
                "reward spawn artifact deterministic");
            Check.SequenceEqual(first.Files["generation.json"], second.Files["generation.json"],
                "reward generation metadata deterministic");
            var plan = Spawns(first);
            AssertCellsValid(plan, first.Resolved!);
            string csproj = Encoding.UTF8.GetString(first.Files!["mods/playable/" + defaults.PlayableModName + ".csproj"]);
            Check.Contains(csproj, "reward-spawns.json", "playable project embeds reward-spawns.json");
            Check.Contains(csproj, "<EmbeddedResource Include=\"reward-spawns.json\" LogicalName=\"reward-spawns.json\" />", "reward resource logical name");
            Check.Equal("bf-reward-spawns/1", plan.Schema);
            Check.True(plan.NativeWired, "artifact nativeWired");
            Check.Equal(NativeRewardPlan.RuntimeType, plan.Runtime);
            Check.False(plan.GameplayVerified, "runtime wiring is not claimed gameplay-verified");
            Check.Equal(0, plan.Seed);
            Check.Equal("level.game.user.br_getDifficulty()", plan.DifficultyMode);
            Check.Equal(0, plan.DifficultyMin);
            Check.Equal(5, plan.DifficultyMax);
            Check.True(plan.SpawnCount > 0 && plan.SpawnCount == plan.Spawns.Length, "spawn count matches spawns");
            for (int difficulty = 0; difficulty <= 5; difficulty++)
                Check.True(plan.ForDifficulty(difficulty).Length > 0, "default rewards spawn on difficulty " + difficulty);
            Check.SequenceEqual(WiredKinds, plan.WiredKinds, "wired kinds");
            Check.SequenceEqual(LimitedKinds, plan.LimitedKinds, "limited kinds");
            Check.SequenceEqual(PlanningKinds, plan.PlanningOnlyKinds, "planning-only kinds");
            foreach (var kind in WiredKinds.Concat(LimitedKinds).Concat(PlanningKinds))
                Check.True(plan.Kinds.ContainsKey(kind), "kind metadata present: " + kind);
            foreach (var spawn in plan.Spawns)
                Check.False(plan.Kinds[spawn.Kind].PlanningOnly, "no planning-only spawn emitted");
        });

        runner.Case("native rewards: explicit placements wire every supported kind and skip room roles", () =>
        {
            using var p = new TestProject();
            var biome = SingleRoom(p);
            RewardKind[] wired =
            [
                RewardKind.PowerScroll, RewardKind.DualStatScroll, RewardKind.Chest, RewardKind.CursedChest,
                RewardKind.Equipment, RewardKind.Food, RewardKind.Healing, RewardKind.Gold, RewardKind.Cells,
            ];
            for (int i = 0; i < wired.Length; i++)
                biome.AddReward(wired[i], "A", column: 4 + i, row: 7, variant: "v" + i);
            biome.AssignRewardRoom("A", RewardKind.TreasureRoom);
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Spawns(compiled);
            AssertCellsValid(plan, compiled.Resolved!);
            string rowId = compiled.Resolved!.RoomByName["A"].Id;

            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                var spawns = plan.ForDifficulty(difficulty);
                Check.Equal(wired.Length, spawns.Length, "one spawn per explicit wired kind at difficulty " + difficulty);
                foreach (var spawn in spawns)
                {
                    Check.Equal(rowId, spawn.RoomId);
                    Check.Equal("A", spawn.Room);
                    Check.Equal("explicit", spawn.Source);
                    Check.Equal("v" + Array.IndexOf(wired, Enum.Parse<RewardKind>(spawn.Kind)), spawn.Variant);
                    Check.Equal(4 + Array.IndexOf(wired, Enum.Parse<RewardKind>(spawn.Kind)), spawn.Column);
                    Check.Equal(7, spawn.Row);
                }
            }

            var byKind = plan.ForDifficulty(0).ToDictionary(s => s.Kind, StringComparer.Ordinal);
            Check.Equal("dc.en.inter.UpgradeShrine", byKind["PowerScroll"].NativeEntity, "scroll uses native UpgradeShrine");
            Check.Equal("AnyUp", byKind["PowerScroll"].NativeItem, "PowerScroll maps to AnyUp");
            Check.Equal("dc.en.inter.UpgradeShrine", byKind["DualStatScroll"].NativeEntity, "dual scroll uses native UpgradeShrine");
            Check.True(byKind["DualStatScroll"].NativeItem is "BTUp" or "BSUp" or "TSUp", "dual scroll maps to BTUp/BSUp/TSUp");
            Check.False(byKind["PowerScroll"].Limited, "full scroll is not limited");
            Check.False(byKind["DualStatScroll"].Limited, "dual scroll is not limited");
            Check.Equal("dc.en.inter.TreasureChest", byKind["Chest"].NativeEntity, "chest native class");
            Check.SequenceEqual(["Cell"], byKind["Chest"].Contents, "chest fixed contents flagged limited");
            Check.True(byKind["Chest"].Limited, "chest content is limited");
            Check.Equal("dc.en.inter.CursedChest", byKind["CursedChest"].NativeEntity, "cursed chest native class");
            Check.SequenceEqual(["AnyUp", "SmallGem"], byKind["CursedChest"].Contents, "cursed chest fixed contents");
            Check.True(byKind["CursedChest"].Limited, "cursed chest content is limited");
            Check.Equal("dc.en.inter.ItemDrop", byKind["Equipment"].NativeEntity, "equipment native class");
            Check.Equal("StartSword", byKind["Equipment"].NativeItem, "equipment fixed item");
            Check.Equal("dc.en.inter.ItemDrop", byKind["Food"].NativeEntity, "food native class");
            Check.Equal("SmallMeat", byKind["Food"].NativeItem, "food fixed item");
            Check.Equal("dc.en.loot.HealDrop", byKind["Healing"].NativeEntity, "healing native class");
            Check.Equal(0.1, byKind["Healing"].HealPct, "healing fixed pct");
            Check.Equal("dc.en.loot.GoldOre", byKind["Gold"].NativeEntity, "gold native class");
            Check.Equal(100, byKind["Gold"].GoldValue, "gold fixed value");
            Check.Equal("dc.en.loot.GenericCell", byKind["Cells"].NativeEntity, "cells native class");
            foreach (string kind in LimitedKinds)
            {
                Check.True(byKind[kind].Limited, kind + " spawn marked limited");
                Check.True(plan.Kinds[kind].Limited, kind + " metadata marked limited");
            }
            Check.False(plan.Spawns.Any(s => s.Kind is "TreasureRoom" or "Shop" or "LoreRoom" or "ChallengeRoom" or "OptionalBranch"),
                "special room roles are never native spawns");
            Check.True(plan.Kinds["TreasureRoom"].PlanningOnly, "role metadata planning-only");

            var gen = JsonNode.Parse(Encoding.UTF8.GetString(compiled.Files!["generation.json"]!))!["extensions"]!["rewards"]!["nativeSpawns"]!;
            Check.True(gen["emitted"]!.GetValue<bool>(), "generation summary reports emitted");
            Check.Equal(plan.SpawnCount, gen["spawnCount"]!.GetValue<int>(), "generation summary spawn count");
            Check.Equal("mods/playable/reward-spawns.json", gen["file"]!.GetValue<string>(), "generation summary file");
        });

        runner.Case("native rewards: rules resolve valid floor cells per difficulty and respect difficulty gates", () =>
        {
            using var p = new TestProject();
            var biome = TwoRoomWay(p);
            biome.AddRewardRule(RewardKind.PowerScroll, minCount: 2, maxCount: 2, rooms: ["A"]);
            biome.AddRewardRule(RewardKind.CursedChest, minCount: 1, maxCount: 1, minDifficulty: 3, maxDifficulty: 5, rooms: ["B"]);
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Spawns(compiled);
            AssertCellsValid(plan, compiled.Resolved!);
            string idA = compiled.Resolved!.RoomByName["A"].Id;
            string idB = compiled.Resolved.RoomByName["B"].Id;
            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                var spawns = plan.ForDifficulty(difficulty);
                var scrolls = spawns.Where(s => s.Kind == "PowerScroll").ToArray();
                var curses = spawns.Where(s => s.Kind == "CursedChest").ToArray();
                Check.Equal(2, scrolls.Length, "two scrolls at difficulty " + difficulty);
                Check.True(scrolls.All(s => s.RoomId == idA && s.Source == "rule"), "scrolls target A");
                Check.Equal(2, scrolls.Select(s => (s.Column, s.Row)).Distinct().Count(), "rule placements use distinct cells");
                if (difficulty < 3)
                    Check.Equal(0, curses.Length, "cursed chest gated below difficulty 3");
                else
                {
                    Check.Equal(1, curses.Length, "cursed chest appears at difficulty " + difficulty);
                    Check.Equal(idB, curses[0].RoomId, "cursed chest targets B");
                }
            }
        });

        runner.Case("native rewards: generated logical rooms expand across variants and reject ambiguous coordinates", () =>
        {
            using var p = new TestProject();
            var probe = GeneratedBiome(p);
            var probeCompiled = BiomeCompiler.CreateFiles(probe, p.Root);
            Check.True(probeCompiled.Report.IsValid, probeCompiled.Report.Format());
            var variant1 = probeCompiled.Resolved!.RoomByName["Combat__v1"];
            int groundedColumn = -1, groundedRow = -1;
            for (int row = 0; row < variant1.Height && groundedColumn < 0; row++)
                for (int column = 0; column < variant1.Width; column++)
                    if (IsGroundedCell(variant1, column, row))
                    {
                        groundedColumn = column;
                        groundedRow = row;
                        break;
                    }
            Check.True(groundedColumn >= 0, "variant 1 has a grounded floor cell");

            var biome = GeneratedBiome(p, b =>
            {
                b.AddReward(RewardKind.Chest, "Combat");
                b.AddReward(RewardKind.Cells, "Combat__v1", column: groundedColumn, row: groundedRow);
                b.AddRewardRule(RewardKind.PowerScroll, minCount: 1, maxCount: 1, rooms: ["Combat"]);
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Spawns(compiled);
            AssertCellsValid(plan, compiled.Resolved!);
            var resolved = compiled.Resolved!;
            string id0 = resolved.RoomByName["Combat"].Id;
            string id1 = resolved.RoomByName["Combat__v1"].Id;
            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                var spawns = plan.ForDifficulty(difficulty);
                var chests = spawns.Where(s => s.Kind == "Chest").ToArray();
                Check.Equal(2, chests.Length, "logical explicit placement expanded to both variants at difficulty " + difficulty);
                Check.SequenceEqual([id0, id1], chests.Select(s => s.RoomId).OrderBy(v => v, StringComparer.Ordinal), "chest rows");
                var cells = spawns.Where(s => s.Kind == "Cells").ToArray();
                Check.Equal(1, cells.Length, "concrete variant placement targets one variant");
                Check.Equal(id1, cells[0].RoomId, "concrete variant target");
                Check.Equal(groundedColumn, cells[0].Column);
                Check.Equal(groundedRow, cells[0].Row);
                var scrolls = spawns.Where(s => s.Kind == "PowerScroll").ToArray();
                Check.Equal(2, scrolls.Length, "logical rule expanded to both variants at difficulty " + difficulty);
                Check.SequenceEqual([id0, id1], scrolls.Select(s => s.RoomId).OrderBy(v => v, StringComparer.Ordinal), "rule rows");
            }

            var planSamples = RewardPlanner.SamplePlans(biome, resolved.Rooms, seeds: [0, 1], difficulties: [0]);
            foreach (var sample in planSamples)
            {
                Check.True(sample.Rooms.All(r => r.StartsWith("Combat", StringComparison.Ordinal)), "variant-aware selected rooms");
                Check.True(sample.Rooms.Contains("Combat") || sample.Rooms.Contains("Combat__v1"), "selected concrete generated variant");
                Check.False(sample.Rooms.Contains("Combat__v1") && sample.Rooms.Contains("Combat"), "one generated variant per run");
            }

            var bad = GeneratedBiome(p);
            bad.AddReward(RewardKind.Chest, "Combat", column: -1, row: 0);
            var report = bad.Validate(p.Root);
            Fixtures.HasError(report, RewardValidationCodes.InvalidRewardPlacement, "generated logical room");
            Fixtures.HasError(report, RewardValidationCodes.InvalidRewardPlacement, "target a concrete variant name");
        });

        runner.Case("native rewards: generated logical role rules select concrete variants and validate per logical room", () =>
        {
            using var p = new TestProject();
            var biome = GeneratedBiome(p, b =>
            {
                b.AddRewardRule(RewardKind.TreasureRoom, minCount: 1, maxCount: 1, rooms: ["Combat"]);
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var resolved = BiomeCompiler.CreateFiles(biome, p.Root).Resolved!;
            var plan = RewardPlanner.Plan(biome, resolved.Rooms, seed: 0, difficulty: 0);
            Check.Equal(1, plan.RoomRoles.Count, "one generated role assigned");
            string roleRoom = plan.RoomRoles.Keys.Single();
            Check.True(roleRoom == "Combat" || roleRoom == "Combat__v1", "role assigned to concrete generated variant");
            Check.True(plan.Rooms.Contains(roleRoom), "role room is a selected concrete variant");

            var impossible = GeneratedBiome(p, b =>
            {
                b.AddRewardRule(RewardKind.TreasureRoom, minCount: 2, maxCount: 2, rooms: ["Combat"]);
            });
            var report = impossible.Validate(p.Root);
            Fixtures.HasError(report, RewardValidationCodes.ImpossibleMandatoryReward, "distinct room");
        });

        runner.Case("native rewards: parser rejects malformed schemas and metadata boundaries", () =>
        {
            using var p = new TestProject();
            var biome = SingleRoom(p);
            biome.AddReward(RewardKind.PowerScroll, "A");
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            string json = Encoding.UTF8.GetString(compiled.Files!["mods/playable/reward-spawns.json"]!);
            var plan = NativeRewardPlan.Parse(json);
            Check.True(plan.Spawns.Length > 0, "parsed spawns");
            Check.Throws<InvalidDataException>(() => NativeRewardPlan.Parse(json.Replace("bf-reward-spawns/1", "bf-reward-spawns/0")),
                "schema must be");
            Check.Throws<InvalidDataException>(() => NativeRewardPlan.Parse(json.Replace("\"spawnCount\": " + plan.SpawnCount, "\"spawnCount\": 999")),
                "spawnCount does not match");
            var node = JsonNode.Parse(json)!.AsObject();
            node["spawns"]!.AsArray()[0]!.AsObject()["column"] = -1;
            Check.Throws<InvalidDataException>(() => NativeRewardPlan.Parse(node.ToJsonString()), "negative coordinates");
            Check.Throws<InvalidDataException>(() => NativeRewardPlan.Parse("{"), "not valid JSON");
            Check.Throws<InvalidDataException>(() => NativeRewardPlan.Parse("null"), "empty");
        });
    }
}
