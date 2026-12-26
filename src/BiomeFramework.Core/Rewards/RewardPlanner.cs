using BiomeFramework.Selection;

namespace BiomeFramework;

public sealed record PlannedReward(
    RewardKind Kind,
    string Room,
    int? Column,
    int? Row,
    int Count,
    string Source,
    string? Rule = null,
    string? Variant = null,
    bool Default = false,
    bool CoordinateFixed = false,
    bool ExpandGeneratedVariants = false);

public sealed class RewardPlan
{
    public int Seed { get; init; }
    public int Difficulty { get; init; }
    public IReadOnlyList<string> Rooms { get; init; } = [];
    public IReadOnlyList<PlannedReward> Rewards { get; init; } = [];
    public IReadOnlyDictionary<string, RewardKind> RoomRoles { get; init; } = new Dictionary<string, RewardKind>();
    public IReadOnlyList<string> Notes { get; init; } = [];
}

public static class RewardPlanner
{
    public static IReadOnlyList<RewardRule> DefaultRules { get; } =
    [
        new RewardRule(RewardKind.PowerScroll, MinCount: 1, MaxCount: 2),
        new RewardRule(RewardKind.DualStatScroll, MinCount: 0, MaxCount: 1, Chance: 0.5),
        new RewardRule(RewardKind.Chest, MinCount: 1, MaxCount: 2),
        new RewardRule(RewardKind.Food, MinCount: 1, MaxCount: 2),
        new RewardRule(RewardKind.Gold, MinCount: 1, MaxCount: 2),
        new RewardRule(RewardKind.Cells, MinCount: 0, MaxCount: 1, Chance: 0.5),
    ];

    public static int SelectWeightedIndex(IReadOnlyList<double> weights, double roll)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count == 0) throw new ArgumentException("At least one weight is required.", nameof(weights));
        if (!double.IsFinite(roll) || roll < 0 || roll >= 1)
            throw new ArgumentOutOfRangeException(nameof(roll), "roll must be finite and in [0,1).");
        double total = 0;
        for (int i = 0; i < weights.Count; i++)
        {
            double w = weights[i];
            if (!double.IsFinite(w) || w <= 0)
                throw new ArgumentOutOfRangeException(nameof(weights), "weights must be finite and greater than zero.");
            total += w;
        }
        double target = roll * total;
        double accumulated = 0;
        for (int i = 0; i < weights.Count; i++)
        {
            accumulated += weights[i];
            if (target < accumulated) return i;
        }
        return weights.Count - 1;
    }

    public static IReadOnlyList<RewardRule> EffectiveRules(Biome biome)
    {
        ArgumentNullException.ThrowIfNull(biome);
        var result = new List<RewardRule>(biome.RewardRules);
        if (!biome.RewardDefaultsEnabled) return result;
        foreach (var definition in DefaultRules)
        {
            if (biome.RewardRules.Any(r => r.Kind == definition.Kind)) continue;
            if (biome.RewardPlacements.Any(p => p.Kind == definition.Kind)) continue;
            result.Add(definition);
        }
        return result;
    }

    public static RewardPlan Plan(Biome biome, IReadOnlyList<ResolvedRoom> rooms, int seed, int difficulty)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(rooms);
        if (difficulty is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(difficulty), "difficulty must be 0..5.");
        var roomByName = rooms.ToDictionary(r => r.Name, StringComparer.Ordinal);
        bool variantAware = HasExplicitGeneratedRewardReferences(biome, roomByName);
        var selected = SelectedRooms(biome, roomByName, seed, variantAware);
        var ctx = new PlanContext(biome, roomByName, selected, seed, difficulty, variantAware, expandAllVariants: false);
        ctx.Run();
        return new RewardPlan
        {
            Seed = seed,
            Difficulty = difficulty,
            Rooms = selected,
            Rewards = ctx.Rewards,
            RoomRoles = ctx.Roles.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            Notes = ctx.Notes,
        };
    }

    internal static RewardPlan PlanExpanded(Biome biome, IReadOnlyList<ResolvedRoom> rooms, int seed, int difficulty)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(rooms);
        if (difficulty is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(difficulty), "difficulty must be 0..5.");
        var roomByName = rooms.ToDictionary(r => r.Name, StringComparer.Ordinal);
        var selected = rooms.Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList();
        var ctx = new PlanContext(biome, roomByName, selected, seed, difficulty, variantAware: true, expandAllVariants: true);
        ctx.Run();
        return new RewardPlan
        {
            Seed = seed,
            Difficulty = difficulty,
            Rooms = selected,
            Rewards = ctx.Rewards,
            RoomRoles = ctx.Roles.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            Notes = ctx.Notes,
        };
    }

    public static IReadOnlyList<RewardPlan> SamplePlans(Biome biome, IReadOnlyList<ResolvedRoom> rooms,
        IReadOnlyList<int>? seeds = null, IReadOnlyList<int>? difficulties = null)
    {
        seeds ??= [0, 1, 2, 3, 4];
        difficulties ??= [0, 1, 2, 3, 4, 5];
        var plans = new List<RewardPlan>();
        foreach (int seed in seeds)
            foreach (int difficulty in difficulties)
                plans.Add(Plan(biome, rooms, seed, difficulty));
        return plans;
    }

    private static List<string> SelectedRooms(Biome biome, Dictionary<string, ResolvedRoom> roomByName, int seed, bool variantAware)
    {
        var result = new List<string>();
        // Authored-only planning and untargeted default rules keep the historical logical selection
        // byte-for-byte. Once reward configuration explicitly references a generated room (logical
        // name or concrete variant) selection resolves to the concrete variant row for the seed.
        var selection = variantAware ? biome.SelectWithVariants(seed) : biome.Select(seed);
        foreach (string id in selection.Rooms)
        {
            string name = id.StartsWith(biome.RoomPrefix, StringComparison.Ordinal) ? id[biome.RoomPrefix.Length..] : id;
            if (roomByName.ContainsKey(name) && !result.Contains(name, StringComparer.Ordinal)) result.Add(name);
        }
        return result;
    }

    private static bool HasExplicitGeneratedRewardReferences(Biome biome, Dictionary<string, ResolvedRoom> roomByName)
    {
        if (biome.ProceduralRooms.Count == 0 && biome.HybridRooms.Count == 0) return false;
        bool IsGeneratedReference(string name) =>
            biome.IsGeneratedRoom(name) ||
            roomByName.Values.Any(r => r.GeneratedKind != GeneratedRoomKind.None && string.Equals(r.Name, name, StringComparison.Ordinal));
        foreach (var placement in biome.RewardPlacements)
            if (IsGeneratedReference(placement.Room)) return true;
        foreach (var rule in biome.RewardRules)
        {
            if (rule.Rooms is { Length: > 0 } && rule.Rooms.Any(IsGeneratedReference)) return true;
            if (rule.ExcludeRooms is { Length: > 0 } && rule.ExcludeRooms.Any(IsGeneratedReference)) return true;
            if (rule.RoomPools is { Length: > 0 })
                foreach (string poolName in rule.RoomPools)
                    foreach (var pool in biome.Pools)
                        if (string.Equals(pool.Name, poolName, StringComparison.Ordinal) && pool.Rooms.Any(IsGeneratedReference))
                            return true;
        }
        return false;
    }

    internal static bool RuleMatchesRoom(RewardRule rule, Biome biome, string roomName)
    {
        string? logical = RewardRoomResolver.LogicalName(biome, roomName);
        bool MatchesReference(string reference) =>
            string.Equals(reference, roomName, StringComparison.Ordinal) ||
            (logical is not null && string.Equals(reference, logical, StringComparison.Ordinal));
        bool hasRooms = rule.Rooms is { Length: > 0 };
        bool hasPools = rule.RoomPools is { Length: > 0 };
        if (rule.ExcludeRooms is { Length: > 0 } && rule.ExcludeRooms.Any(MatchesReference)) return false;
        if (!hasRooms && !hasPools) return true;
        if (hasRooms && rule.Rooms!.Any(MatchesReference)) return true;
        if (hasPools)
        {
            foreach (string poolName in rule.RoomPools!)
                foreach (var pool in biome.Pools)
                    if (string.Equals(pool.Name, poolName, StringComparison.Ordinal) &&
                        pool.Rooms.Any(MatchesReference)) return true;
        }
        return false;
    }

    private static bool DifficultyMatches(int difficulty, int minDifficulty, int? maxDifficulty) =>
        difficulty >= minDifficulty && (maxDifficulty is null || difficulty <= maxDifficulty);

    private sealed class PlanContext
    {
        private readonly Biome biome;
        private readonly Dictionary<string, ResolvedRoom> rooms;
        private readonly List<string> selected;
        private readonly DeterministicRandom rng;
        private readonly HashSet<(string Room, int Column, int Row)> usedCells = [];
        private readonly Dictionary<string, List<GridCell>> floorCells = new(StringComparer.Ordinal);
        public List<PlannedReward> Rewards { get; } = [];
        public Dictionary<string, RewardKind> Roles { get; } = new(StringComparer.Ordinal);
        public List<string> Notes { get; } = [];
        private readonly int difficulty;
        private readonly bool variantAware;
        private readonly bool expandAllVariants;

        public PlanContext(Biome biome, Dictionary<string, ResolvedRoom> rooms, List<string> selected, int seed, int difficulty,
            bool variantAware, bool expandAllVariants)
        {
            this.biome = biome;
            this.rooms = rooms;
            this.selected = selected;
            this.difficulty = difficulty;
            this.variantAware = variantAware;
            this.expandAllVariants = expandAllVariants;
            rng = new DeterministicRandom(unchecked(seed * 83492791 ^ difficulty * 297121507 ^ 0x5EED));
        }

        private List<GridCell> FloorCells(string roomName)
        {
            if (floorCells.TryGetValue(roomName, out var cells)) return cells;
            cells = EnemyPlacementGeometry.GroundedCells(rooms[roomName], []);
            floorCells[roomName] = cells;
            return cells;
        }

        private GridCell? PickFloorCell(string roomName)
        {
            if (!rooms.ContainsKey(roomName)) return null;
            var cells = FloorCells(roomName);
            if (cells.Count == 0) return null;
            var available = new List<GridCell>(cells.Count);
            foreach (var cell in cells)
                if (!usedCells.Contains((roomName, cell.Column, cell.Row))) available.Add(cell);
            if (available.Count == 0) available = cells;
            var chosen = available[rng.Next(available.Count)];
            usedCells.Add((roomName, chosen.Column, chosen.Row));
            return chosen;
        }

        private List<string> EligibleRooms(RewardRule rule)
        {
            var list = new List<string>();
            foreach (string room in selected)
            {
                if (!RuleMatchesRoom(rule, biome, room)) continue;
                if (RewardKinds.IsSpecialRoom(rule.Kind) && Roles.ContainsKey(room)) continue;
                if (!rooms.TryGetValue(room, out var resolved)) continue;
                if (!RewardKinds.IsSpecialRoom(rule.Kind) && FloorCells(room).Count == 0) continue;
                list.Add(room);
            }
            return list;
        }

        public void Run()
        {
            RunExplicitPlacements();
            RunRules();
        }

        private void RunExplicitPlacements()
        {
            foreach (var placement in biome.RewardPlacements)
            {
                if (!DifficultyMatches(difficulty, placement.MinDifficulty, placement.MaxDifficulty)) continue;
                var targets = new List<string>();
                if (expandAllVariants)
                {
                    foreach (string room in selected)
                        if (RewardRoomResolver.ReferenceMatchesRoom(biome, placement.Room, room)) targets.Add(room);
                }
                else if (variantAware)
                {
                    foreach (string room in selected)
                        if (RewardRoomResolver.ReferenceMatchesRoom(biome, placement.Room, room)) { targets.Add(room); break; }
                }
                else if (selected.Contains(placement.Room, StringComparer.Ordinal)) targets.Add(placement.Room);
                if (targets.Count == 0) continue;
                bool special = RewardKinds.IsSpecialRoom(placement.Kind);
                foreach (string targetRoom in targets)
                {
                    if (special)
                    {
                        if (Roles.TryGetValue(targetRoom, out var existing) && existing != placement.Kind)
                        {
                            Notes.Add($"explicit room role '{placement.Kind}' for '{placement.Room}' skipped: room already has role '{existing}'");
                            continue;
                        }
                        Roles[targetRoom] = placement.Kind;
                        Rewards.Add(new PlannedReward(placement.Kind, targetRoom, null, null, 1, "explicit", null, placement.Variant));
                        continue;
                    }
                    if (!rooms.ContainsKey(targetRoom))
                    {
                        Notes.Add($"explicit reward '{placement.Kind}' in room '{placement.Room}' skipped: room unresolved");
                        continue;
                    }
                    int count = Math.Clamp(placement.Count, 1, 64);
                    if (placement.Column is { } column && placement.Row is { } row)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            usedCells.Add((targetRoom, column, row));
                            Rewards.Add(new PlannedReward(placement.Kind, targetRoom, column, row, 1, "explicit", null, placement.Variant,
                                CoordinateFixed: true));
                        }
                    }
                    else
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var cell = PickFloorCell(targetRoom);
                            if (cell is null)
                            {
                                Notes.Add($"explicit reward '{placement.Kind}' in room '{placement.Room}' skipped: no floor cell");
                                break;
                            }
                            Rewards.Add(new PlannedReward(placement.Kind, targetRoom, cell.Value.Column, cell.Value.Row, 1, "explicit", null, placement.Variant));
                        }
                    }
                }
            }
        }

        private void RunRules()
        {
            var effective = RewardPlanner.EffectiveRules(biome);
            foreach (RewardKind kind in Enum.GetValues<RewardKind>())
            {
                var eligibleRules = new List<(RewardRule Rule, List<string> Rooms)>();
                foreach (var rule in effective)
                {
                    if (rule.Kind != kind) continue;
                    if (!DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                    if (!double.IsFinite(rule.Chance) || rule.Chance <= 0) continue;
                    if (!double.IsFinite(rule.Weight) || rule.Weight <= 0) continue;
                    var eligibleRooms = EligibleRooms(rule);
                    if (eligibleRooms.Count == 0) continue;
                    eligibleRules.Add((rule, eligibleRooms));
                }
                if (eligibleRules.Count == 0) continue;
                int highestPriority = eligibleRules.Max(e => e.Rule.Priority);
                eligibleRules = eligibleRules.Where(e => e.Rule.Priority == highestPriority).ToList();
                var weights = new List<double>(eligibleRules.Count);
                foreach (var item in eligibleRules) weights.Add(item.Rule.Weight);
                int index = RewardPlanner.SelectWeightedIndex(weights, rng.NextDouble());
                var (chosenRule, chosenRooms) = eligibleRules[index];
                bool isDefault = RewardPlanner.DefaultRules.Any(d => ReferenceEquals(d, chosenRule));
                if (!double.IsFinite(chosenRule.Chance) || chosenRule.Chance <= 0) continue;
                if (chosenRule.Chance < 1 && rng.NextDouble() >= chosenRule.Chance) continue;
                int min = Math.Clamp(chosenRule.MinCount, 0, 64);
                int max = Math.Clamp(chosenRule.MaxCount, min, 64);
                int count = rng.Range(min, max);
                if (count <= 0) continue;
                if (RewardKinds.IsSpecialRoom(kind))
                {
                    int placed = 0;
                    var availableRooms = new List<string>(chosenRooms);
                    for (int i = 0; i < count && availableRooms.Count > 0; i++)
                    {
                        string room = availableRooms[rng.Next(availableRooms.Count)];
                        availableRooms.Remove(room);
                        if (Roles.ContainsKey(room)) continue;
                        Roles[room] = kind;
                        Rewards.Add(new PlannedReward(kind, room, null, null, 1, "rule", null, chosenRule.Variant, isDefault));
                        placed++;
                    }
                    if (placed < count)
                        Notes.Add($"reward rule '{kind}' placed {placed} of {count} room role(s): not enough distinct eligible rooms");
                    continue;
                }
                for (int i = 0; i < count; i++)
                {
                    string room = chosenRooms[rng.Next(chosenRooms.Count)];
                    var cell = PickFloorCell(room);
                    if (cell is null)
                    {
                        Notes.Add($"reward rule '{kind}' skipped placement in '{room}': no floor cell");
                        continue;
                    }
                    bool expandGenerated = variantAware && !RewardRoomResolver.ConcreteOnlyMatch(biome, chosenRule, room);
                    Rewards.Add(new PlannedReward(kind, room, cell.Value.Column, cell.Value.Row, 1, "rule", null, chosenRule.Variant, isDefault,
                        ExpandGeneratedVariants: expandGenerated));
                }
            }
        }
    }
}
