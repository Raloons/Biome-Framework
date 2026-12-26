namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<EnemyPoolRule> enemyPools = [];
    private readonly List<RoomEnemyPoolRule> roomEnemyPools = [];
    private readonly List<EnemySpawnPlacement> enemyPlacements = [];
    private readonly List<EnemySpawnRule> enemySpawnRules = [];
    private readonly List<EliteEncounterRule> eliteEncounters = [];
    private readonly List<GuaranteedEncounter> guaranteedEncounters = [];
    private readonly List<EnemyCompositionRule> enemyCompositions = [];
    private readonly List<ExcludedEnemySpawnRegion> excludedEnemyRegions = [];
    private readonly Dictionary<EnemySpawn, (EnemyPoolRule Pool, EnemyPoolEntry Entry)> mirroredPoolEnemies =
        new(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<EnemyPoolRule> EnemyPools => enemyPools;
    public IReadOnlyList<RoomEnemyPoolRule> RoomEnemyPools => roomEnemyPools;
    public IReadOnlyList<EnemySpawnPlacement> EnemyPlacements => enemyPlacements;
    public IReadOnlyList<EnemySpawnRule> EnemySpawnRules => enemySpawnRules;
    public IReadOnlyList<EliteEncounterRule> EliteEncounters => eliteEncounters;
    public IReadOnlyList<GuaranteedEncounter> GuaranteedEncounters => guaranteedEncounters;
    public IReadOnlyList<EnemyCompositionRule> EnemyCompositions => enemyCompositions;
    public IReadOnlyList<ExcludedEnemySpawnRegion> ExcludedEnemyRegions => excludedEnemyRegions;

    public bool HasExpandedEnemyConfig =>
        enemyPools.Count > 0 || roomEnemyPools.Count > 0 || enemyPlacements.Count > 0 ||
        enemySpawnRules.Count > 0 || eliteEncounters.Count > 0 || guaranteedEncounters.Count > 0 ||
        enemyCompositions.Count > 0 || excludedEnemyRegions.Count > 0;

    /// <summary>
    /// Adds an expanded enemy pool. When <see cref="EnemyPoolRule.NativeMobs"/> is true its entries are
    /// also compiled into the native <c>mobs</c> row (the same numeric weight is written as the native
    /// <c>quantityFactor</c>, because the native mob schema has no separate weight field).
    /// </summary>
    public Biome AddEnemyPool(EnemyPoolRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var copy = ClonePoolRule(rule);
        enemyPools.Add(copy);
        if (!copy.NativeMobs) return this;
        var mirroredMobs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in copy.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Mob)) continue;
            if (!mirroredMobs.Add(entry.Mob)) continue;
            if (enemies.Any(e => e.Mob == entry.Mob)) continue;
            // Externally registered enemy types may not exist in the user-supplied catalog; they are
            // validated and emitted by the enemies feature instead of being mirrored into EnemySpawn.
            if (EnemyExtensionRegistry.TryResolve(entry.Mob, out _)) continue;
            if (!double.IsFinite(entry.Weight) || entry.Weight <= 0 || entry.Weight > 100) continue;
            if (entry.MinDifficulty is < 0 or > 5) continue;
            if (entry.MaxDifficulty is { } emax && (emax < 0 || emax > 5 || emax < entry.MinDifficulty)) continue;
            if (copy.MinDifficulty is < 0 or > 5) continue;
            if (copy.MaxDifficulty is { } pmax && (pmax < 0 || pmax > 5 || pmax < copy.MinDifficulty)) continue;
            int minDifficulty = Math.Max(copy.MinDifficulty, entry.MinDifficulty);
            int? maxDifficulty = MinMaxDifficulty(copy.MaxDifficulty, entry.MaxDifficulty);
            if (maxDifficulty is { } max && max < minDifficulty) continue;
            int? minCombat = entry.MinCombatRoomsBefore is >= 0 and <= 32 ? entry.MinCombatRoomsBefore : null;
            int? maxCombat = entry.MaxCombatRoomsBefore is { } mc && mc >= 0 && mc <= 64 ? mc : null;
            if (minCombat is null) continue;
            if (maxCombat is { } maxRooms && maxRooms < minCombat) continue;
            int[]? pack = entry.PackSize is { Length: 2 } p && p[0] >= 1 && p[1] >= p[0] && p[1] <= 20 ? p.ToArray() : null;
            if (entry.PackSize is not null && pack is null) continue;
            var spawn = new EnemySpawn(
                entry.Mob,
                entry.Weight,
                minCombat.Value,
                minDifficulty,
                maxCombat,
                pack,
                maxDifficulty);
            enemies.Add(spawn);
            mirroredPoolEnemies[spawn] = (copy, entry);
        }
        return this;
    }

    public Biome AddEnemyPool(string name, params EnemyPoolEntry[] entries) =>
        AddEnemyPool(new EnemyPoolRule(name, entries ?? []));

    public Biome AddRoomEnemyPool(RoomEnemyPoolRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var copy = new RoomEnemyPoolRule(
            rule.Name,
            rule.Entries?.Select(CloneEntry).ToArray() ?? [],
            rule.Rooms?.ToArray(),
            rule.RoomPools?.ToArray(),
            rule.MinPopulation,
            rule.MaxPopulation,
            rule.MinDifficulty,
            rule.MaxDifficulty);
        roomEnemyPools.Add(copy);
        return this;
    }

    public Biome AddRoomEnemyPool(string name, string room, params EnemyPoolEntry[] entries) =>
        AddRoomEnemyPool(new RoomEnemyPoolRule(name, entries ?? [], Rooms: [room]));

    public Biome PlaceEnemy(EnemySpawnPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        enemyPlacements.Add(placement);
        return this;
    }

    public Biome PlaceEnemy(string mob, string room, int column, int row, EnemySurface surface = EnemySurface.Any,
        bool elite = false, int minDifficulty = 0, int? maxDifficulty = null) =>
        PlaceEnemy(new EnemySpawnPlacement(mob, room, column, row, surface, elite, minDifficulty, maxDifficulty));

    public Biome AddEnemySpawnRule(EnemySpawnRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        enemySpawnRules.Add(rule with { Rooms = rule.Rooms?.ToArray(), RoomPools = rule.RoomPools?.ToArray() });
        return this;
    }

    public Biome AddEliteEncounter(EliteEncounterRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        eliteEncounters.Add(rule with { Rooms = rule.Rooms?.ToArray(), RoomPools = rule.RoomPools?.ToArray() });
        return this;
    }

    public Biome AddGuaranteedEncounter(GuaranteedEncounter rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        guaranteedEncounters.Add(rule with { Rooms = rule.Rooms?.ToArray(), RoomPools = rule.RoomPools?.ToArray() });
        return this;
    }

    public Biome AddEnemyComposition(EnemyCompositionRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        enemyCompositions.Add(rule with { Members = rule.Members?.ToArray() ?? [] });
        return this;
    }

    public Biome ExcludeEnemySpawnRegion(ExcludedEnemySpawnRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        excludedEnemyRegions.Add(region);
        return this;
    }

    public Biome ExcludeEnemySpawnRegion(string room, int x, int y, int width, int height, string? reason = null) =>
        ExcludeEnemySpawnRegion(new ExcludedEnemySpawnRegion(room, x, y, width, height, reason));

    internal bool TryGetMirroredPoolEntry(EnemySpawn spawn, out EnemyPoolRule pool, out EnemyPoolEntry entry)
    {
        if (mirroredPoolEnemies.TryGetValue(spawn, out var pair))
        {
            pool = pair.Pool;
            entry = pair.Entry;
            return true;
        }
        pool = null!;
        entry = null!;
        return false;
    }

    private static int? MinMaxDifficulty(int? poolMax, int? entryMax)
    {
        if (poolMax is null) return entryMax;
        if (entryMax is null) return poolMax;
        return Math.Min(poolMax.Value, entryMax.Value);
    }

    private static EnemyPoolEntry CloneEntry(EnemyPoolEntry entry) => entry with
    {
        PackSize = entry.PackSize?.ToArray(),
        Companions = entry.Companions?.Select(c => c with { }).ToArray(),
    };

    private static EnemyPoolRule ClonePoolRule(EnemyPoolRule rule) => new(
        rule.Name,
        rule.Entries?.Select(CloneEntry).ToArray() ?? [],
        rule.MinPopulation,
        rule.MaxPopulation,
        rule.MinDifficulty,
        rule.MaxDifficulty,
        rule.NativeMobs);
}
