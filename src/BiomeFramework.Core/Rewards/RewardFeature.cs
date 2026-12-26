using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

internal sealed class RewardBiomeFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "rewards";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (!biome.HasRewardsConfiguration) return;
        var report = context.Report;
        var declaredRooms = new HashSet<string>(RewardRoomResolver.KnownReferences(biome), StringComparer.Ordinal);
        var poolNames = new HashSet<string>(biome.Pools.Select(p => p.Name), StringComparer.Ordinal);

        IReadOnlyList<string> Targets(string roomRef) => RewardRoomResolver.TargetVariants(biome, roomRef);

        var explicitRoles = new Dictionary<string, RewardKind>(StringComparer.Ordinal);
        var explicitKeys = new HashSet<(string Room, RewardKind Kind, int Column, int Row)>();
        var explicitCells = new HashSet<(string Room, int Column, int Row)>();
        foreach (var placement in biome.RewardPlacements)
        {
            string path = $"reward:placement/{placement.Kind}@{placement.Room}";
            if (!Enum.IsDefined(typeof(RewardKind), placement.Kind))
            {
                report.Error(Rw.InvalidRule, path, $"Unknown reward kind '{placement.Kind}'.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(placement.Room) || !declaredRooms.Contains(placement.Room))
            {
                report.Error(Rw.InvalidTarget, path, $"Reward placement refers to room '{placement.Room}', which is not defined.");
                continue;
            }
            CheckDifficulty(placement.MinDifficulty, placement.MaxDifficulty, path, "Reward placement");
            if (placement.Variant is not null && (placement.Variant.Length is < 1 or > 64 || placement.Variant.Any(char.IsControl)))
                report.Error(Rw.InvalidCountOrVariant, path, "Reward variant must be 1-64 printable characters.");
            bool special = RewardKinds.IsSpecialRoom(placement.Kind);
            if (special)
            {
                if (placement.Column is not null || placement.Row is not null)
                    report.Error(Rw.InvalidPlacement, path, "Special room role placements must not specify column/row coordinates.");
                if (placement.Count != 1)
                    report.Error(Rw.InvalidRule, path, "Special room role placements must use Count=1.");
                foreach (string target in Targets(placement.Room))
                {
                    if (explicitRoles.TryGetValue(target, out var existing))
                    {
                        if (existing == placement.Kind)
                            report.Error(Rw.DuplicatePlacement, path, $"Room '{placement.Room}' already has an explicit '{existing}' room role.");
                        else
                            report.Error(Rw.RoomRoleConflict, path, $"Room '{placement.Room}' already has explicit role '{existing}'; it cannot also be '{placement.Kind}'.");
                    }
                    else explicitRoles[target] = placement.Kind;
                }
                continue;
            }
            if (placement.Count is < 1 or > 20)
                report.Error(Rw.InvalidCountOrVariant, path, $"Reward placement Count must be between 1 and 20 (got {placement.Count}).");
            if ((placement.Column is null) != (placement.Row is null))
            {
                report.Error(Rw.InvalidPlacement, path, "Explicit reward placement must specify both column and row, or neither.");
                continue;
            }
            if (placement.Column is { } column && placement.Row is { } row)
            {
                if (placement.Count != 1)
                    report.Error(Rw.InvalidPlacement, path, "Explicit reward coordinates require Count=1.");
                var targets = Targets(placement.Room);
                bool expandedLogical = biome.IsGeneratedRoom(placement.Room) && targets.Count > 1;
                foreach (string target in targets)
                {
                    if (!explicitCells.Add((target, column, row)))
                        report.Error(Rw.DuplicatePlacement, path,
                            $"Another explicit reward placement already uses room '{target}' cell ({column},{row}).");
                    if (!explicitKeys.Add((target, placement.Kind, column, row)))
                        report.Error(Rw.DuplicatePlacement, path,
                            $"Duplicate explicit '{placement.Kind}' placement in room '{target}' cell ({column},{row}).");
                    if (!context.RoomByName.TryGetValue(target, out var room)) continue;
                    if (column < 0 || column >= room.Width || row < 0 || row >= room.Height)
                    {
                        if (expandedLogical)
                            report.Error(Rw.InvalidPlacement, path,
                                $"Explicit reward coordinates ({column},{row}) on generated logical room '{placement.Room}' are outside variant '{target}' ({room.Width} x {room.Height} cells); target a concrete variant name or omit coordinates.");
                        else
                            report.Error(Rw.InvalidPlacement, path,
                                $"Reward placement cell ({column},{row}) is outside room '{placement.Room}' ({room.Width} x {room.Height} cells).");
                    }
                    else if (room.At(column, row) != 0)
                    {
                        if (expandedLogical)
                            report.Error(Rw.InvalidPlacement, path,
                                $"Explicit reward coordinates ({column},{row}) on generated logical room '{placement.Room}' are not air in variant '{target}'; target a concrete variant name or omit coordinates.");
                        else
                            report.Error(Rw.InvalidPlacement, path, $"Reward placement cell ({column},{row}) in room '{placement.Room}' is not air.");
                    }
                }
            }
            else
            {
                var targets = Targets(placement.Room);
                foreach (string target in targets)
                {
                    if (!context.RoomByName.TryGetValue(target, out var resolvedRoom)) continue;
                    if (EnemyPlacementGeometry.GroundedCells(resolvedRoom, []).Count != 0) continue;
                    if (targets.Count > 1)
                        report.Error(Rw.ImpossibleMandatoryReward, path,
                            $"Explicit reward placement in generated logical room '{placement.Room}' has no floor cell in variant '{target}'.");
                    else
                        report.Error(Rw.ImpossibleMandatoryReward, path, $"Explicit reward placement in room '{placement.Room}' has no floor cell to stand on.");
                }
            }
        }

        for (int index = 0; index < biome.RewardRules.Count; index++)
        {
            var rule = biome.RewardRules[index];
            string path = $"reward:rule/{rule.Kind}[{index}]";
            if (!Enum.IsDefined(typeof(RewardKind), rule.Kind))
            {
                report.Error(Rw.InvalidRule, path, $"Unknown reward kind '{rule.Kind}'.");
                continue;
            }
            if (rule.MinCount is < 0 or > 64)
                report.Error(Rw.InvalidRule, path, $"Reward rule MinCount must be between 0 and 64 (got {rule.MinCount}).");
            if (rule.MaxCount is < 0 or > 64 || rule.MaxCount < rule.MinCount)
                report.Error(Rw.InvalidRule, path, $"Reward rule MaxCount must be at least MinCount and at most 64 (got {rule.MaxCount}).");
            if (!double.IsFinite(rule.Chance) || rule.Chance < 0 || rule.Chance > 1)
                report.Error(Rw.InvalidRule, path, "Reward rule Chance must be a finite number between 0 and 1.");
            if (rule.Weight is < 1 or > 1000)
                report.Error(Rw.InvalidRule, path, $"Reward rule Weight must be between 1 and 1000 (got {rule.Weight}).");
            if (rule.Priority is < -1000 or > 1000)
                report.Error(Rw.InvalidRule, path, $"Reward rule Priority must be between -1000 and 1000 (got {rule.Priority}).");
            CheckDifficulty(rule.MinDifficulty, rule.MaxDifficulty, path, "Reward rule");
            if (rule.Variant is not null && (rule.Variant.Length is < 1 or > 64 || rule.Variant.Any(char.IsControl)))
                report.Error(Rw.InvalidCountOrVariant, path, "Reward rule variant must be 1-64 printable characters.");
            CheckRuleArray(rule.Rooms, declaredRooms, path, "room");
            CheckRuleArray(rule.RoomPools, poolNames, path, "room pool");
            CheckRuleArray(rule.ExcludeRooms, declaredRooms, path, "excluded room");
            if (rule.Rooms is { Length: > 0 } && rule.ExcludeRooms is { Length: > 0 } &&
                rule.Rooms.All(r => rule.ExcludeRooms.Contains(r, StringComparer.Ordinal)))
                report.Warning(Rw.OptionalUnavailable, path, "Reward rule excludes every room in its own allow-list; it can never place anything.");

            var eligibleRooms = new List<ResolvedRoom>();
            foreach (var room in context.Rooms)
                if (RewardPlanner.RuleMatchesRoom(rule, biome, room.Name)) eligibleRooms.Add(room);
            eligibleRooms.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            bool activeAny = Enumerable.Range(0, 6).Any(d => d >= rule.MinDifficulty && (rule.MaxDifficulty is null || d <= rule.MaxDifficulty));
            if (!activeAny) continue;
            bool mandatory = rule.Chance >= 1 && rule.MinCount > 0;
            bool optionalWithEffect = rule.Chance > 0 && rule.MaxCount > 0;
            var groups = new Dictionary<string, (int Variants, int MinCells)>(StringComparer.Ordinal);
            foreach (var room in eligibleRooms)
            {
                string identity = RewardRoomResolver.LogicalName(biome, room.Name) ?? room.Name;
                int cells = EnemyPlacementGeometry.GroundedCells(room, []).Count;
                if (groups.TryGetValue(identity, out var group))
                    groups[identity] = (group.Variants + 1, Math.Min(group.MinCells, cells));
                else
                    groups[identity] = (1, cells);
            }
            if (eligibleRooms.Count == 0)
            {
                if (mandatory) report.Error(Rw.ImpossibleMandatoryReward, path, "Mandatory reward rule has no eligible room after room-pool and exclude filters.");
                else if (optionalWithEffect) report.Warning(Rw.OptionalUnavailable, path, "Optional reward rule has no eligible room after room-pool and exclude filters.");
                continue;
            }
            if (RewardKinds.IsSpecialRoom(rule.Kind))
            {
                if (mandatory && groups.Count < rule.MinCount)
                    report.Error(Rw.ImpossibleMandatoryReward, path,
                        $"Special room rule needs at least {rule.MinCount} distinct room(s) but only {groups.Count} eligible room(s) exist.");
                continue;
            }
            int capacity = groups.Values.Sum(g => g.MinCells);
            if (mandatory && capacity < rule.MinCount)
                report.Error(Rw.ImpossibleMandatoryReward, path,
                    $"Mandatory reward rule requires {rule.MinCount} placement(s) but only {capacity} valid floor cell(s) exist in eligible rooms.");
            else if (!mandatory && optionalWithEffect && capacity == 0)
                report.Warning(Rw.OptionalUnavailable, path, "Optional reward rule has no valid floor cell in eligible rooms.");
        }

        if (biome.RewardLevelFields is { } fields)
        {
            if (fields.MinGold is < 0 or > 1_000_000)
                report.Error(Rw.InvalidNativeField, "reward:native/minGold", "minGold must be between 0 and 1000000.");
            if (fields.CellBonus is < 0 or > 1000)
                report.Error(Rw.InvalidNativeField, "reward:native/cellBonus", "cellBonus must be between 0 and 1000.");
            CheckNativeCount(fields.DoubleUps, "doubleUps");
            CheckNativeCount(fields.TripleUps, "tripleUps");
            CheckNativeCount(fields.QuarterUpsBC3, "quarterUpsBC3");
            CheckNativeCount(fields.QuarterUpsBC4, "quarterUpsBC4");
            if (fields.BaseLootLevel is < 0 or > 100)
                report.Error(Rw.InvalidNativeField, "reward:native/baseLootLevel", "baseLootLevel must be between 0 and 100.");
            if (fields.LootFlags is < 0)
                report.Error(Rw.InvalidNativeField, "reward:native/lootFlags", "lootFlags must be non-negative.");
            if (fields.EliteRoomChance is { } eliteRoom && (!double.IsFinite(eliteRoom) || eliteRoom < 0 || eliteRoom > 1))
                report.Error(Rw.InvalidNativeChance, "reward:native/eliteRoomChance", "eliteRoomChance must be a finite number between 0 and 1.");
            if (fields.EliteWanderChance is { } eliteWander && (!double.IsFinite(eliteWander) || eliteWander < 0 || eliteWander > 1))
                report.Error(Rw.InvalidNativeChance, "reward:native/eliteWanderChance", "eliteWanderChance must be a finite number between 0 and 1.");
            if (fields.SpecificLoots is { } loots)
            {
                if (loots.Count > 32)
                    report.Error(Rw.InvalidSpecificLoot, "reward:native/specificLoots", "specificLoots supports at most 32 entries.");
                for (int i = 0; i < loots.Count; i++)
                {
                    var loot = loots[i];
                    string path = $"reward:native/specificLoots[{i}]";
                    if (loot is null)
                    {
                        report.Error(Rw.InvalidSpecificLoot, path, "specificLoots entry is null.");
                        continue;
                    }
                    if (loot.Kind is < 0 or > 12)
                        report.Error(Rw.InvalidSpecificLoot, path, $"specificLoots kind must be between 0 and 12 (got {loot.Kind}).");
                    if (loot.MinDistToSpawn is < 0 or > 64)
                        report.Error(Rw.InvalidSpecificLoot, path, $"specificLoots minDistToSpawn must be between 0 and 64 (got {loot.MinDistToSpawn}).");
                    if (loot.MaxDistToSpawn is { } max && (max < loot.MinDistToSpawn || max > 64))
                        report.Error(Rw.InvalidSpecificLoot, path, "specificLoots maxDistToSpawn must be at least minDistToSpawn and at most 64.");
                }
            }
            if (fields.LoreDescriptions is { } lore)
            {
                if (lore.Count > 32)
                    report.Error(Rw.InvalidLoreDescription, "reward:native/loreDescriptions", "loreDescriptions supports at most 32 entries.");
                for (int i = 0; i < lore.Count; i++)
                {
                    string? text = lore[i];
                    string path = $"reward:native/loreDescriptions[{i}]";
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 420 || text.Any(c => char.IsControl(c) && c != '\n'))
                        report.Error(Rw.InvalidLoreDescription, path, "Lore description text must be 1-420 printable characters (newlines allowed, other control characters not).");
                }
            }
        }

        void CheckDifficulty(int min, int? max, string path, string what)
        {
            if (min is < 0 or > 5)
                report.Error(Rw.InvalidRule, path, $"{what} minDifficulty must be between 0 and 5.");
            if (max is { } m && (m is < 0 or > 5 || m < min))
                report.Error(Rw.InvalidRule, path, $"{what} maxDifficulty must be between 0 and 5 and at least minDifficulty.");
        }

        void CheckRuleArray(string[]? values, HashSet<string> known, string path, string what)
        {
            if (values is null) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string value in values)
            {
                if (!known.Contains(value))
                    report.Error(Rw.UnknownReference, path, $"Reward rule refers to {what} '{value}', which is not defined.");
                else if (!seen.Add(value))
                    report.Error(Rw.UnknownReference, path, $"Reward rule lists {what} '{value}' more than once.");
            }
        }

        void CheckNativeCount(int? value, string field)
        {
            if (value is < 0 or > 64)
                report.Error(Rw.InvalidNativeField, "reward:native/" + field, $"{field} must be between 0 and 64.");
        }
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (!biome.HasRewardsConfiguration) return;
        var nativeFields = new JsonObject();
        string[] fieldNames =
        [
            "minGold", "cellBonus", "eliteRoomChance", "eliteWanderChance", "doubleUps", "tripleUps",
            "quarterUpsBC3", "quarterUpsBC4", "baseLootLevel", "lootFlags", "specificLoots", "loreDescriptions",
        ];
        foreach (string name in fieldNames) nativeFields[name] = false;
        bool anyNative = false;

        if (biome.RewardLevelFields is { } settings)
        {
            void Emit(string key, JsonNode? value)
            {
                context.AddLevelField(key, value);
                nativeFields[key] = true;
                anyNative = true;
            }
            if (settings.MinGold is { } minGold) Emit("minGold", JsonValue.Create(minGold));
            if (settings.CellBonus is { } cellBonus) Emit("cellBonus", JsonValue.Create(cellBonus));
            if (settings.EliteRoomChance is { } eliteRoom) Emit("eliteRoomChance", JsonValue.Create(eliteRoom));
            if (settings.EliteWanderChance is { } eliteWander) Emit("eliteWanderChance", JsonValue.Create(eliteWander));
            if (settings.DoubleUps is { } doubleUps) Emit("doubleUps", JsonValue.Create(doubleUps));
            if (settings.TripleUps is { } tripleUps) Emit("tripleUps", JsonValue.Create(tripleUps));
            if (settings.QuarterUpsBC3 is { } quarter3) Emit("quarterUpsBC3", JsonValue.Create(quarter3));
            if (settings.QuarterUpsBC4 is { } quarter4) Emit("quarterUpsBC4", JsonValue.Create(quarter4));
            if (settings.BaseLootLevel is { } baseLoot) Emit("baseLootLevel", JsonValue.Create(baseLoot));
            if (settings.LootFlags is { } lootFlags)
            {
                Emit("flagsProps", new JsonObject
                {
                    ["lootFlags"] = lootFlags,
                    ["visualFlags"] = 0,
                    ["metaFlags"] = 0,
                    ["gameplayFlags"] = 0,
                    ["genFlags"] = 525,
                });
                nativeFields["lootFlags"] = true;
            }
            if (settings.SpecificLoots is { } specificLoots)
            {
                var array = new JsonArray();
                foreach (var loot in specificLoots)
                {
                    var obj = new JsonObject
                    {
                        ["kind"] = loot.Kind,
                        ["minDistToSpawn"] = loot.MinDistToSpawn,
                    };
                    if (loot.MaxDistToSpawn is { } max) obj["maxDistToSpawn"] = max;
                    array.Add(obj);
                }
                Emit("specificLoots", array);
            }
            if (settings.LoreDescriptions is { } lore)
            {
                var array = new JsonArray();
                foreach (string text in lore) array.Add(new JsonObject { ["text"] = text });
                Emit("loreDescriptions", array);
            }
        }

        var plans = RewardPlanner.SamplePlans(biome, context.Resolved.Rooms);
        var sections = new JsonObject
        {
            ["rewardPlacements"] = false,
            ["roomRoles"] = false,
            ["rewardRules"] = false,
            ["nativeLevelFields"] = anyNative,
        };

        var planRoot = new JsonObject
        {
            ["schema"] = "bf-rewards-plan/1",
            ["planningModel"] = true,
            ["nativeWired"] = anyNative,
            ["nativeWiredBySection"] = sections.DeepClone(),
            ["nativeFields"] = nativeFields.DeepClone(),
            ["defaultsEnabled"] = biome.RewardDefaultsEnabled,
            ["stability"] = "deterministic: same biome/seed/difficulty produces identical reward placement",
            ["explicitPlacements"] = new JsonArray([.. biome.RewardPlacements.Select(p => (JsonNode)new JsonObject
            {
                ["kind"] = p.Kind.ToString(),
                ["room"] = p.Room,
                ["column"] = p.Column,
                ["row"] = p.Row,
                ["count"] = p.Count,
                ["minDifficulty"] = p.MinDifficulty,
                ["maxDifficulty"] = p.MaxDifficulty,
                ["variant"] = p.Variant,
                ["nativeWired"] = false,
            })]),
            ["explicitRoomRoles"] = new JsonArray([.. biome.RewardPlacements
                .Where(p => RewardKinds.IsSpecialRoom(p.Kind))
                .Select(p => (JsonNode)new JsonObject
                {
                    ["room"] = p.Room,
                    ["role"] = p.Kind.ToString(),
                    ["minDifficulty"] = p.MinDifficulty,
                    ["maxDifficulty"] = p.MaxDifficulty,
                    ["nativeWired"] = false,
                })]),
            ["effectiveRules"] = new JsonArray([.. RewardPlanner.EffectiveRules(biome).Select(rule => (JsonNode)new JsonObject
            {
                ["kind"] = rule.Kind.ToString(),
                ["minCount"] = rule.MinCount,
                ["maxCount"] = rule.MaxCount,
                ["chance"] = rule.Chance,
                ["minDifficulty"] = rule.MinDifficulty,
                ["maxDifficulty"] = rule.MaxDifficulty,
                ["weight"] = rule.Weight,
                ["priority"] = rule.Priority,
                ["default"] = RewardPlanner.DefaultRules.Any(d => ReferenceEquals(d, rule)),
                ["rooms"] = new JsonArray([.. (rule.Rooms ?? []).Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["roomPools"] = new JsonArray([.. (rule.RoomPools ?? []).Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["excludeRooms"] = new JsonArray([.. (rule.ExcludeRooms ?? []).Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["nativeWired"] = false,
            })]),
            ["samples"] = BuildSamples(plans),
        };
        context.AddPlanExtension("rewards", planRoot);

        var byKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byRoom = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var plan in plans)
        {
            foreach (var reward in plan.Rewards)
            {
                byKind[reward.Kind.ToString()] = byKind.GetValueOrDefault(reward.Kind.ToString()) + 1;
                byRoom[reward.Room] = byRoom.GetValueOrDefault(reward.Room) + 1;
            }
        }
        var byKindJson = new JsonObject();
        foreach (var (kind, count) in byKind) byKindJson[kind] = count;
        var byRoomJson = new JsonObject();
        foreach (var (room, count) in byRoom) byRoomJson[room] = count;
        var roleMap = new JsonObject();
        foreach (var placement in biome.RewardPlacements.Where(p => RewardKinds.IsSpecialRoom(p.Kind)))
            roleMap[placement.Room] = placement.Kind.ToString();

        var nativeSpawn = NativeRewardSpawnPlanner.Build(biome, context.Resolved);
        bool emittedSpawns = nativeSpawn.SpawnCount > 0;
        if (emittedSpawns)
            context.PutText("mods/playable/reward-spawns.json", NativeRewardSpawnPlanner.Serialize(nativeSpawn.Root));
        var generation = new JsonObject
        {
            ["schema"] = "bf-generation-rewards/1",
            ["planningModel"] = true,
            ["nativeWired"] = anyNative,
            ["nativeWiredBySection"] = sections.DeepClone(),
            ["nativeFields"] = nativeFields.DeepClone(),
            ["defaultsEnabled"] = biome.RewardDefaultsEnabled,
            ["plansSimulated"] = plans.Count,
            ["totalPlannedRewards"] = plans.Sum(p => p.Rewards.Count),
            ["countsByKind"] = byKindJson,
            ["countsByRoom"] = byRoomJson,
            ["explicitRoomRoles"] = roleMap,
            ["nativeSpawns"] = new JsonObject
            {
                ["schema"] = "bf-reward-spawns/1",
                ["file"] = emittedSpawns ? "mods/playable/reward-spawns.json" : null,
                ["emitted"] = emittedSpawns,
                ["spawnCount"] = nativeSpawn.SpawnCount,
                ["gameplayVerified"] = false,
                ["wiredKinds"] = new JsonArray([.. nativeSpawn.WiredKinds.Select(k => (JsonNode?)JsonValue.Create(k))]),
                ["limitedKinds"] = new JsonArray([.. nativeSpawn.LimitedKinds.Select(k => (JsonNode?)JsonValue.Create(k))]),
                ["planningOnlyKinds"] = new JsonArray([.. nativeSpawn.PlanningOnlyKinds.Select(k => (JsonNode?)JsonValue.Create(k))]),
            },
        };
        context.AddGenerationExtension("rewards", generation);
    }

    private static JsonArray BuildSamples(IReadOnlyList<RewardPlan> plans)
    {
        var samples = new JsonArray();
        foreach (var plan in plans)
        {
            var rewards = new JsonArray();
            foreach (var reward in plan.Rewards)
            {
                var obj = new JsonObject
                {
                    ["kind"] = reward.Kind.ToString(),
                    ["room"] = reward.Room,
                    ["source"] = reward.Source,
                    ["default"] = reward.Default,
                    ["nativeWired"] = false,
                };
                if (reward.Column is { } column) obj["column"] = column;
                if (reward.Row is { } row) obj["row"] = row;
                if (reward.Variant is not null) obj["variant"] = reward.Variant;
                rewards.Add(obj);
            }
            var roles = new JsonObject();
            foreach (var (room, role) in plan.RoomRoles) roles[room] = role.ToString();
            var sample = new JsonObject
            {
                ["seed"] = plan.Seed,
                ["difficulty"] = plan.Difficulty,
                ["rooms"] = new JsonArray([.. plan.Rooms.Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["rewards"] = rewards,
                ["roomRoles"] = roles,
                ["notes"] = new JsonArray([.. plan.Notes.Select(n => (JsonNode?)JsonValue.Create(n))]),
            };
            samples.Add(sample);
        }
        return samples;
    }

#pragma warning disable CA2255 // Feature self-registration is the documented SDK pipeline contract.
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new RewardBiomeFeature());
#pragma warning restore CA2255
}

public static class RewardValidationCodes
{
    public const string InvalidRewardTarget = "BF5501";
    public const string InvalidRewardPlacement = "BF5502";
    public const string DuplicateRewardPlacement = "BF5503";
    public const string InvalidRewardRule = "BF5504";
    public const string UnknownRewardReference = "BF5505";
    public const string InvalidRewardCountOrVariant = "BF5506";
    public const string InvalidNativeRewardField = "BF5507";
    public const string InvalidNativeChance = "BF5508";
    public const string InvalidSpecificLoot = "BF5509";
    public const string InvalidLoreDescription = "BF5510";
    public const string ImpossibleMandatoryReward = "BF5511";
    public const string OptionalRewardUnavailable = "BF5512";
    public const string RewardRoomRoleConflict = "BF5513";
}

internal static class Rw
{
    public const string InvalidTarget = RewardValidationCodes.InvalidRewardTarget;
    public const string InvalidPlacement = RewardValidationCodes.InvalidRewardPlacement;
    public const string DuplicatePlacement = RewardValidationCodes.DuplicateRewardPlacement;
    public const string InvalidRule = RewardValidationCodes.InvalidRewardRule;
    public const string UnknownReference = RewardValidationCodes.UnknownRewardReference;
    public const string InvalidCountOrVariant = RewardValidationCodes.InvalidRewardCountOrVariant;
    public const string InvalidNativeField = RewardValidationCodes.InvalidNativeRewardField;
    public const string InvalidNativeChance = RewardValidationCodes.InvalidNativeChance;
    public const string InvalidSpecificLoot = RewardValidationCodes.InvalidSpecificLoot;
    public const string InvalidLoreDescription = RewardValidationCodes.InvalidLoreDescription;
    public const string ImpossibleMandatoryReward = RewardValidationCodes.ImpossibleMandatoryReward;
    public const string OptionalUnavailable = RewardValidationCodes.OptionalRewardUnavailable;
    public const string RoomRoleConflict = RewardValidationCodes.RewardRoomRoleConflict;
}
