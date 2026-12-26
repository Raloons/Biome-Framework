using BiomeFramework.Selection;

namespace BiomeFramework;

public sealed record PlannedEnemySpawn(
    string Mob,
    string Room,
    int Column,
    int Row,
    EnemySurface Surface,
    bool Elite,
    string Source,
    string? Rule = null,
    string? CompanionOf = null,
    bool External = false);

public sealed class EnemyPlan
{
    public int Seed { get; init; }
    public int Difficulty { get; init; }
    public IReadOnlyList<string> Rooms { get; init; } = [];
    public IReadOnlyList<PlannedEnemySpawn> Spawns { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyDictionary<string, int> CountsByMob { get; init; } = new Dictionary<string, int>();
}

public static class EnemyPoolPlanner
{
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

    public static EnemyPlan Plan(Biome biome, IReadOnlyList<ResolvedRoom> rooms, EnemyCatalogFile? catalog, int seed, int difficulty)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(rooms);
        if (difficulty is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(difficulty), "difficulty must be 0..5.");
        var roomByName = rooms.ToDictionary(r => r.Name, StringComparer.Ordinal);
        var selected = SelectedRooms(biome, roomByName, seed);
        var exclusions = new Dictionary<string, IReadOnlyList<ExcludedEnemySpawnRegion>>(StringComparer.Ordinal);
        foreach (var group in biome.ExcludedEnemyRegions.GroupBy(e => e.Room, StringComparer.Ordinal))
            exclusions[group.Key] = group.ToArray();
        var ctx = new PlanContext(biome, roomByName, catalog, selected, exclusions, seed, difficulty);
        ctx.Run();
        return new EnemyPlan
        {
            Seed = seed,
            Difficulty = difficulty,
            Rooms = selected,
            Spawns = ctx.Spawns,
            Notes = ctx.Notes,
            CountsByMob = ctx.Spawns.GroupBy(s => s.Mob, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
        };
    }

    public static IReadOnlyList<EnemyPlan> SamplePlans(Biome biome, IReadOnlyList<ResolvedRoom> rooms, EnemyCatalogFile? catalog,
        IReadOnlyList<int>? seeds = null, IReadOnlyList<int>? difficulties = null)
    {
        seeds ??= [0, 1, 2, 3, 4];
        difficulties ??= [0, 1, 2, 3, 4, 5];
        var plans = new List<EnemyPlan>();
        foreach (int seed in seeds)
            foreach (int difficulty in difficulties)
                plans.Add(Plan(biome, rooms, catalog, seed, difficulty));
        return plans;
    }

    internal static bool MatchesTargets(string roomName, Biome biome, string[]? rooms, string[]? roomPools)
    {
        bool hasRooms = rooms is { Length: > 0 };
        bool hasPools = roomPools is { Length: > 0 };
        if (!hasRooms && !hasPools) return true;
        if (hasRooms && rooms!.Contains(roomName, StringComparer.Ordinal)) return true;
        if (hasPools)
        {
            foreach (string poolName in roomPools!)
            {
                foreach (var pool in biome.Pools)
                {
                    if (string.Equals(pool.Name, poolName, StringComparison.Ordinal) &&
                        pool.Rooms.Contains(roomName, StringComparer.Ordinal)) return true;
                }
            }
        }
        return false;
    }

    internal static bool DifficultyMatches(int difficulty, int minDifficulty, int? maxDifficulty) =>
        difficulty >= minDifficulty && (maxDifficulty is null || difficulty <= maxDifficulty);

    private static List<string> SelectedRooms(Biome biome, Dictionary<string, ResolvedRoom> roomByName, int seed)
    {
        var result = new List<string>();
        var selection = biome.Select(seed);
        foreach (string id in selection.Rooms)
        {
            string name = id.StartsWith(biome.RoomPrefix, StringComparison.Ordinal) ? id[biome.RoomPrefix.Length..] : id;
            if (roomByName.ContainsKey(name) && !result.Contains(name, StringComparer.Ordinal)) result.Add(name);
        }
        return result;
    }

    private sealed class PlanContext
    {
        public Biome Biome { get; }
        private readonly Dictionary<string, ResolvedRoom> rooms;
        private readonly EnemyCatalogFile? catalog;
        private readonly List<string> selected;
        private readonly Dictionary<string, IReadOnlyList<ExcludedEnemySpawnRegion>> exclusions;
        private readonly DeterministicRandom rng;
        private readonly Dictionary<string, HashSet<GridCell>> occupied = new(StringComparer.Ordinal);
        public List<PlannedEnemySpawn> Spawns { get; } = [];
        public List<string> Notes { get; } = [];
        private readonly int difficulty;

        public PlanContext(Biome biome, Dictionary<string, ResolvedRoom> rooms, EnemyCatalogFile? catalog,
            List<string> selected, Dictionary<string, IReadOnlyList<ExcludedEnemySpawnRegion>> exclusions, int seed, int difficulty)
        {
            Biome = biome;
            this.rooms = rooms;
            this.catalog = catalog;
            this.selected = selected;
            this.exclusions = exclusions;
            this.difficulty = difficulty;
            rng = new DeterministicRandom(unchecked(seed * 73856093 ^ difficulty * 19349663 ^ 83492791));
        }

        private IReadOnlyList<ExcludedEnemySpawnRegion> ExcludedFor(string room) =>
            exclusions.TryGetValue(room, out var list) ? list : [];

        private HashSet<GridCell> OccupiedFor(string room)
        {
            if (!occupied.TryGetValue(room, out var set)) occupied[room] = set = [];
            return set;
        }

        private static EnemySurface EffectiveSurface(EnemySurface hint, ResolvedEnemyType? info) =>
            hint != EnemySurface.Any ? hint : info?.Surface ?? EnemySurface.Any;

        private ResolvedEnemyType? Known(string mob, string context)
        {
            var info = EnemyTypeResolver.Resolve(mob, catalog);
            if (info is null)
            {
                Notes.Add($"{context}: mob '{mob}' is not in the enemy catalog or a registered provider; skipped");
                return null;
            }
            if (!info.Active || info.Dlc)
            {
                Notes.Add($"{context}: mob '{mob}' is inactive or DLC; skipped");
                return null;
            }
            return info;
        }

        private GridCell? PickInRoom(string roomName, EnemySurface surface)
        {
            if (!rooms.TryGetValue(roomName, out var room)) return null;
            var cells = EnemyPlacementGeometry.Cells(room, surface, ExcludedFor(roomName));
            var occ = OccupiedFor(roomName);
            var available = new List<GridCell>(cells.Count);
            foreach (var cell in cells) if (!occ.Contains(cell)) available.Add(cell);
            if (available.Count == 0) return null;
            var chosen = available[rng.Next(available.Count)];
            occ.Add(chosen);
            return chosen;
        }

        private (string Room, GridCell Cell)? PickAcross(IReadOnlyList<string> targetRooms, EnemySurface surface)
        {
            var candidates = new List<(string Room, GridCell Cell)>();
            foreach (string roomName in targetRooms)
            {
                if (!rooms.TryGetValue(roomName, out var room)) continue;
                var occ = OccupiedFor(roomName);
                foreach (var cell in EnemyPlacementGeometry.Cells(room, surface, ExcludedFor(roomName)))
                    if (!occ.Contains(cell)) candidates.Add((roomName, cell));
            }
            if (candidates.Count == 0) return null;
            var chosen = candidates[rng.Next(candidates.Count)];
            OccupiedFor(chosen.Room).Add(chosen.Cell);
            return chosen;
        }

        private bool PositionAllowed(EnemyPoolEntry entry, string roomName)
        {
            int pos = selected.IndexOf(roomName);
            if (pos < entry.MinCombatRoomsBefore) return false;
            if (entry.MaxCombatRoomsBefore is { } max && pos > max) return false;
            return true;
        }

        public void Run()
        {
            RunExplicitPlacements();
            RunGuaranteedEncounters();
            RunBiomePools();
            RunRoomPools();
            RunSpawnRules();
            RunEliteEncounters();
        }

        private void RunExplicitPlacements()
        {
            foreach (var placement in Biome.EnemyPlacements)
            {
                if (!DifficultyMatches(difficulty, placement.MinDifficulty, placement.MaxDifficulty)) continue;
                if (!selected.Contains(placement.Room, StringComparer.Ordinal)) continue;
                if (!rooms.ContainsKey(placement.Room))
                {
                    Notes.Add($"explicit placement '{placement.Mob}' targets unresolved room '{placement.Room}'; skipped");
                    continue;
                }
                var info = Known(placement.Mob, $"explicit placement '{placement.Mob}@{placement.Room}'");
                if (info is null) continue;
                var surface = EffectiveSurface(placement.Surface, info);
                if (!EnemyPlacementGeometry.ValidateExplicitCell(rooms[placement.Room], placement.Column, placement.Row, surface, out string? error))
                {
                    Notes.Add($"explicit placement '{placement.Mob}@{placement.Room}' skipped: {error}");
                    continue;
                }
                var cell = new GridCell(placement.Column, placement.Row);
                OccupiedFor(placement.Room).Add(cell);
                Spawns.Add(new PlannedEnemySpawn(placement.Mob, placement.Room, cell.Column, cell.Row, surface,
                    placement.Elite, "explicit", null, null, info.External));
            }
        }

        private void RunGuaranteedEncounters()
        {
            foreach (var rule in Biome.GuaranteedEncounters)
            {
                if (!DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                var info = Known(rule.Mob, $"guaranteed encounter '{rule.Name}'");
                if (info is null) continue;
                var surface = EffectiveSurface(rule.Surface, info);
                var targets = selected.Where(r => MatchesTargets(r, Biome, rule.Rooms, rule.RoomPools)).ToList();
                if (targets.Count == 0)
                {
                    Notes.Add($"guaranteed encounter '{rule.Name}' skipped: no target room in this run");
                    continue;
                }
                int min = Math.Max(0, rule.MinCount);
                int max = Math.Max(min, rule.MaxCount);
                int count = rng.Range(min, max);
                for (int i = 0; i < count; i++)
                {
                    var spot = PickAcross(targets, surface);
                    if (spot is null)
                    {
                        Notes.Add($"guaranteed encounter '{rule.Name}' placed fewer than {count}: no valid {surface} cell");
                        break;
                    }
                    Spawns.Add(new PlannedEnemySpawn(rule.Mob, spot.Value.Room, spot.Value.Cell.Column, spot.Value.Cell.Row,
                        surface, rule.Elite, "guaranteed", rule.Name, null, info.External));
                }
            }
        }

        private List<(EnemyPoolEntry Entry, ResolvedEnemyType Info)> EligibleEntries(IReadOnlyList<EnemyPoolEntry> entries, string context)
        {
            var eligible = new List<(EnemyPoolEntry, ResolvedEnemyType)>();
            foreach (var entry in entries)
            {
                if (!DifficultyMatches(difficulty, entry.MinDifficulty, entry.MaxDifficulty)) continue;
                if (!double.IsFinite(entry.Weight) || entry.Weight <= 0) continue;
                var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
                if (info is null || !info.Active || info.Dlc)
                {
                    Notes.Add($"{context}: mob '{entry.Mob}' is not usable for planning; skipped");
                    continue;
                }
                eligible.Add((entry, info));
            }
            return eligible;
        }

        private EnemyPoolEntry PickWeightedEntry(List<(EnemyPoolEntry Entry, ResolvedEnemyType Info)> eligible)
        {
            var weights = new List<double>(eligible.Count);
            foreach (var item in eligible) weights.Add(item.Entry.Weight);
            return eligible[SelectWeightedIndex(weights, rng.NextDouble())].Entry;
        }

        private List<EnemyPoolEntry> SelectCompositionEntries(EnemyPoolRule pool,
            List<(EnemyPoolEntry Entry, ResolvedEnemyType Info)> eligible, int count)
        {
            var composition = Biome.EnemyCompositions.FirstOrDefault(c => string.Equals(c.Pool, pool.Name, StringComparison.Ordinal));
            if (composition is null)
            {
                var plain = new List<EnemyPoolEntry>(count);
                for (int i = 0; i < count; i++) plain.Add(PickWeightedEntry(eligible));
                return plain;
            }
            var memberByMob = new Dictionary<string, EnemyCompositionMember>(StringComparer.Ordinal);
            foreach (var member in composition.Members ?? [])
                if (!string.IsNullOrWhiteSpace(member.Mob)) memberByMob.TryAdd(member.Mob, member);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var maxCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var member in memberByMob.Values)
            {
                bool present = eligible.Any(e => string.Equals(e.Entry.Mob, member.Mob, StringComparison.Ordinal));
                int min = present ? (int)Math.Floor(Math.Max(0, member.MinShare) * count + 1e-9) : 0;
                int max = member.MaxShare >= 1 - 1e-12
                    ? count
                    : (int)Math.Ceiling(Math.Max(0, member.MaxShare) * count - 1e-9);
                if (max < min) max = min;
                counts[member.Mob] = min;
                maxCounts[member.Mob] = max;
            }
            int assigned = counts.Values.Sum();
            while (assigned > count)
            {
                var over = counts.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).FirstOrDefault();
                if (over.Key is null) break;
                counts[over.Key]--;
                assigned--;
            }
            int remaining = count - assigned;
            while (remaining > 0)
            {
                var candidates = new List<string>();
                var weights = new List<double>();
                foreach (var (mob, _) in counts)
                {
                    if (counts[mob] >= maxCounts[mob]) continue;
                    double weight = eligible.Where(e => string.Equals(e.Entry.Mob, mob, StringComparison.Ordinal)).Sum(e => e.Entry.Weight);
                    if (weight <= 0) continue;
                    candidates.Add(mob);
                    weights.Add(weight);
                }
                if (candidates.Count == 0)
                {
                    Notes.Add($"composition '{composition.Name}' could not allocate all {count} encounters; placed {assigned}");
                    break;
                }
                string picked = candidates[SelectWeightedIndex(weights, rng.NextDouble())];
                counts[picked]++;
                assigned++;
                remaining--;
            }
            var chosen = new List<EnemyPoolEntry>(count);
            foreach (var member in memberByMob.Values)
            {
                int wanted = counts.GetValueOrDefault(member.Mob);
                for (int i = 0; i < wanted; i++)
                {
                    var options = eligible.Where(e => string.Equals(e.Entry.Mob, member.Mob, StringComparison.Ordinal)).ToList();
                    if (options.Count == 0) break;
                    chosen.Add(PickWeightedEntry(options));
                }
            }
            return chosen;
        }

        private void EmitPoolEntry(EnemyPoolEntry entry, ResolvedEnemyType info, string source, string? ruleName, string? forcedRoom)
        {
            var surface = EffectiveSurface(entry.Surface, info);
            int pack = entry.PackSize is { Length: 2 } p && p[0] >= 1 && p[0] <= p[1] ? rng.Range(p[0], p[1]) : 1;
            List<string> eligibleRooms;
            if (forcedRoom is not null)
                eligibleRooms = selected.Contains(forcedRoom, StringComparer.Ordinal) && PositionAllowed(entry, forcedRoom)
                    ? [forcedRoom]
                    : [];
            else
                eligibleRooms = selected.Where(r => PositionAllowed(entry, r)).ToList();
            if (eligibleRooms.Count == 0)
            {
                Notes.Add($"{source} '{ruleName}': mob '{entry.Mob}' has no eligible room at difficulty {difficulty}");
                return;
            }
            var spot = PickAcross(eligibleRooms, surface);
            if (spot is null)
            {
                Notes.Add($"{source} '{ruleName}': no valid {surface} cell for '{entry.Mob}'");
                return;
            }
            string roomName = spot.Value.Room;
            var cell = spot.Value.Cell;
            Spawns.Add(new PlannedEnemySpawn(entry.Mob, roomName, cell.Column, cell.Row, surface, entry.Elite, source, ruleName, null, info.External));
            for (int k = 1; k < pack; k++)
            {
                var extra = PickInRoom(roomName, surface);
                if (extra is null)
                {
                    Notes.Add($"{source} '{ruleName}': pack for '{entry.Mob}' truncated at {k}");
                    break;
                }
                Spawns.Add(new PlannedEnemySpawn(entry.Mob, roomName, extra.Value.Column, extra.Value.Row, surface, entry.Elite, source, ruleName, null, info.External));
            }
            if (entry.Companions is not { Count: > 0 }) return;
            foreach (var companion in entry.Companions)
            {
                if (string.IsNullOrWhiteSpace(companion.Mob)) continue;
                int min = Math.Max(0, companion.Min);
                int max = Math.Max(min, companion.Max);
                int total = rng.Range(min, max);
                if (total == 0) continue;
                var companionInfo = EnemyTypeResolver.Resolve(companion.Mob, catalog);
                var companionSurface = companionInfo?.Surface is { } cs && cs != EnemySurface.Any ? cs : surface;
                for (int i = 0; i < total; i++)
                {
                    GridCell? companionCell = PickInRoom(roomName, companionSurface);
                    string companionRoom = roomName;
                    if (companionCell is null)
                    {
                        var alternative = PickAcross(eligibleRooms, companionSurface);
                        if (alternative is not null)
                        {
                            companionCell = alternative.Value.Cell;
                            companionRoom = alternative.Value.Room;
                        }
                    }
                    if (companionCell is null)
                    {
                        Notes.Add($"{source} '{ruleName}': companion '{companion.Mob}' could not be placed");
                        break;
                    }
                    Spawns.Add(new PlannedEnemySpawn(companion.Mob, companionRoom, companionCell.Value.Column, companionCell.Value.Row,
                        companionSurface, false, source, ruleName, entry.Mob, companionInfo?.External ?? false));
                }
            }
        }

        private void RunBiomePools()
        {
            foreach (var pool in Biome.EnemyPools)
            {
                if (!DifficultyMatches(difficulty, pool.MinDifficulty, pool.MaxDifficulty)) continue;
                int min = Math.Max(0, pool.MinPopulation);
                int max = Math.Max(min, pool.MaxPopulation);
                if (max == 0) continue;
                var eligible = EligibleEntries(pool.Entries ?? [], $"pool '{pool.Name}'");
                if (eligible.Count == 0)
                {
                    if (min > 0) Notes.Add($"pool '{pool.Name}' has no eligible entries at difficulty {difficulty}");
                    continue;
                }
                int population = rng.Range(min, max);
                if (population <= 0) continue;
                var chosen = SelectCompositionEntries(pool, eligible, population);
                foreach (var entry in chosen)
                {
                    var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
                    if (info is null || !info.Active || info.Dlc) continue;
                    EmitPoolEntry(entry, info, "pool", pool.Name, null);
                }
            }
        }

        private void RunRoomPools()
        {
            foreach (var rule in Biome.RoomEnemyPools)
            {
                if (!DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                int min = Math.Max(0, rule.MinPopulation);
                int max = Math.Max(min, rule.MaxPopulation);
                if (max == 0) continue;
                var matched = selected.Where(r => MatchesTargets(r, Biome, rule.Rooms, rule.RoomPools)).ToList();
                foreach (string roomName in matched)
                {
                    var eligible = EligibleEntries(rule.Entries ?? [], $"room pool '{rule.Name}' in '{roomName}'");
                    if (eligible.Count == 0)
                    {
                        if (min > 0) Notes.Add($"room pool '{rule.Name}' has no eligible entries at difficulty {difficulty}");
                        continue;
                    }
                    int population = rng.Range(min, max);
                    for (int i = 0; i < population; i++)
                    {
                        var entry = PickWeightedEntry(eligible);
                        var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
                        if (info is null || !info.Active || info.Dlc) continue;
                        EmitPoolEntry(entry, info, "roomPool", rule.Name, roomName);
                    }
                }
            }
        }

        private void RunSpawnRules()
        {
            foreach (var rule in Biome.EnemySpawnRules)
            {
                if (!DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                var info = Known(rule.Mob, $"spawn rule '{rule.Name}'");
                if (info is null) continue;
                var surface = EffectiveSurface(rule.Surface, info);
                var targets = new List<string>();
                for (int i = 0; i < selected.Count; i++)
                {
                    if (i < rule.MinCombatRoomsBefore) continue;
                    if (MatchesTargets(selected[i], Biome, rule.Rooms, rule.RoomPools)) targets.Add(selected[i]);
                }
                if (targets.Count == 0)
                {
                    Notes.Add($"spawn rule '{rule.Name}' skipped: no target room in this run");
                    continue;
                }
                int min = Math.Max(0, rule.MinCount);
                int max = Math.Max(min, rule.MaxCount);
                int count = rng.Range(min, max);
                for (int i = 0; i < count; i++)
                {
                    var spot = PickAcross(targets, surface);
                    if (spot is null)
                    {
                        Notes.Add($"spawn rule '{rule.Name}' placed fewer than {count}: no valid {surface} cell");
                        break;
                    }
                    Spawns.Add(new PlannedEnemySpawn(rule.Mob, spot.Value.Room, spot.Value.Cell.Column, spot.Value.Cell.Row,
                        surface, rule.Elite, "spawnRule", rule.Name, null, info.External));
                }
            }
        }

        private void RunEliteEncounters()
        {
            foreach (var rule in Biome.EliteEncounters)
            {
                if (!DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                if (rule.Chance <= 0) continue;
                if (rule.Chance < 1 && rng.NextDouble() >= rule.Chance) continue;
                var info = Known(rule.Mob, $"elite encounter '{rule.Name}'");
                if (info is null) continue;
                var surface = EffectiveSurface(rule.Surface, info);
                var targets = selected.Where(r => MatchesTargets(r, Biome, rule.Rooms, rule.RoomPools)).ToList();
                if (targets.Count == 0)
                {
                    Notes.Add($"elite encounter '{rule.Name}' skipped: no target room in this run");
                    continue;
                }
                int min = Math.Max(0, rule.MinCount);
                int max = Math.Max(min, rule.MaxCount);
                int count = rng.Range(min, max);
                for (int i = 0; i < count; i++)
                {
                    var spot = PickAcross(targets, surface);
                    if (spot is null)
                    {
                        Notes.Add($"elite encounter '{rule.Name}' placed fewer than {count}: no valid {surface} cell");
                        break;
                    }
                    Spawns.Add(new PlannedEnemySpawn(rule.Mob, spot.Value.Room, spot.Value.Cell.Column, spot.Value.Cell.Row,
                        surface, true, "elite", rule.Name, null, info.External));
                }
            }
        }
    }
}
