namespace BiomeFramework;

/// <summary>
/// Shared room-target expansion for the enemies feature. Authored rooms resolve to themselves,
/// generated logical room names expand to every resolved variant, and explicit variant names
/// (<c>Room__v1</c>) resolve to that single variant.
/// </summary>
internal static class EnemyTargets
{
    public static List<string> DeclaredLogicalNames(Biome biome)
    {
        var names = new List<string>();
        foreach (var room in biome.Rooms) names.Add(room.Name);
        foreach (var procedural in biome.ProceduralRooms) names.Add(procedural.Name);
        foreach (var hybrid in biome.HybridRooms) names.Add(hybrid.Name);
        return names;
    }

    public static HashSet<string> KnownNames(Biome biome)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in DeclaredLogicalNames(biome)) names.Add(name);
        foreach (var def in biome.ProceduralRooms) AddVariantNames(biome, def.Name, def.Generation.Variants, names);
        foreach (var def in biome.HybridRooms) AddVariantNames(biome, def.Name, def.Generation.Variants, names);
        return names;
    }

    private static void AddVariantNames(Biome biome, string logicalName, int variants, HashSet<string> names)
    {
        for (int i = 0; i < variants; i++) names.Add(Biome.VariantRoomName(logicalName, i));
    }

    public static string LogicalName(Biome biome, string targetName)
    {
        foreach (var def in biome.ProceduralRooms)
            if (MatchesVariant(def.Name, def.Generation.Variants, targetName)) return def.Name;
        foreach (var def in biome.HybridRooms)
            if (MatchesVariant(def.Name, def.Generation.Variants, targetName)) return def.Name;
        return targetName;
    }

    private static bool MatchesVariant(string logicalName, int variants, string targetName)
    {
        if (string.Equals(targetName, logicalName, StringComparison.Ordinal)) return true;
        for (int i = 1; i < variants; i++)
            if (string.Equals(targetName, Biome.VariantRoomName(logicalName, i), StringComparison.Ordinal)) return true;
        return false;
    }

    public static bool IsGeneratedLogicalName(Biome biome, string name) =>
        biome.ProceduralRooms.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)) ||
        biome.HybridRooms.Any(h => string.Equals(h.Name, name, StringComparison.Ordinal));

    public static List<ResolvedRoom> ExpandName(
        string name,
        IReadOnlyList<ResolvedRoom> rooms,
        IReadOnlyDictionary<string, ResolvedRoom> roomByName)
    {
        var generated = new List<ResolvedRoom>();
        foreach (var room in rooms)
            if (string.Equals(room.LogicalRoomName, name, StringComparison.Ordinal)) generated.Add(room);
        if (generated.Count > 0)
        {
            generated.Sort(static (a, b) => a.VariantIndex.CompareTo(b.VariantIndex));
            return generated;
        }
        return roomByName.TryGetValue(name, out var single) ? [single] : [];
    }

    public static List<ResolvedRoom> ExpandTargets(
        Biome biome,
        IReadOnlyList<ResolvedRoom> rooms,
        IReadOnlyDictionary<string, ResolvedRoom> roomByName,
        IReadOnlyList<string>? targetRooms,
        IReadOnlyList<string>? targetRoomPools,
        bool sortById = false)
    {
        bool hasRooms = targetRooms is { Count: > 0 };
        bool hasPools = targetRoomPools is { Count: > 0 };
        var names = new List<string>();
        if (!hasRooms && !hasPools)
        {
            names.AddRange(DeclaredLogicalNames(biome));
        }
        else
        {
            if (hasRooms) names.AddRange(targetRooms!);
            if (hasPools)
            {
                foreach (string poolName in targetRoomPools!)
                {
                    foreach (var pool in biome.Pools)
                    {
                        if (!string.Equals(pool.Name, poolName, StringComparison.Ordinal)) continue;
                        names.AddRange(pool.Rooms);
                        break;
                    }
                }
            }
        }
        var result = new List<ResolvedRoom>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
            foreach (var room in ExpandName(name, rooms, roomByName))
                if (seen.Add(room.Id)) result.Add(room);
        if (sortById) result.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return result;
    }

    public static List<ExcludedEnemySpawnRegion> ExcludedFor(ResolvedRoom room, IReadOnlyList<ExcludedEnemySpawnRegion> exclusions)
    {
        var list = new List<ExcludedEnemySpawnRegion>();
        foreach (var region in exclusions)
        {
            if (string.Equals(region.Room, room.Name, StringComparison.Ordinal) ||
                (room.LogicalRoomName is not null && string.Equals(region.Room, room.LogicalRoomName, StringComparison.Ordinal)))
                list.Add(region);
        }
        return list;
    }

    public static string WayRoomName(ResolvedRoom room) => room.LogicalRoomName ?? room.Name;
}
