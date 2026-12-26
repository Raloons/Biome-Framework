namespace BiomeFramework;

/// <summary>
/// Resolves generated room references for reward configuration. Authored room names are exact;
/// a logical generated room name (for example <c>Hall</c>) refers to every concrete variant
/// (<c>Hall</c>, <c>Hall__v1</c>, ...) while a concrete variant name refers to that variant only.
/// </summary>
internal static class RewardRoomResolver
{
    public static string? LogicalName(Biome biome, string roomName)
    {
        if (biome.IsGeneratedRoom(roomName)) return roomName;
        foreach (var def in biome.ProceduralRooms)
        {
            int count = Math.Max(0, def.Generation.Variants);
            for (int i = 1; i < count; i++)
                if (string.Equals(Biome.VariantRoomName(def.Name, i), roomName, StringComparison.Ordinal)) return def.Name;
        }
        foreach (var def in biome.HybridRooms)
        {
            int count = Math.Max(0, def.Generation.Variants);
            for (int i = 1; i < count; i++)
                if (string.Equals(Biome.VariantRoomName(def.Name, i), roomName, StringComparison.Ordinal)) return def.Name;
        }
        return null;
    }

    public static bool IsConcreteVariant(Biome biome, string roomName) => LogicalName(biome, roomName) is not null;

    public static int VariantCount(Biome biome, string logicalName)
    {
        var procedural = biome.ProceduralRooms.FirstOrDefault(d => string.Equals(d.Name, logicalName, StringComparison.Ordinal));
        if (procedural is not null) return Math.Max(0, procedural.Generation.Variants);
        var hybrid = biome.HybridRooms.FirstOrDefault(d => string.Equals(d.Name, logicalName, StringComparison.Ordinal));
        if (hybrid is not null) return Math.Max(0, hybrid.Generation.Variants);
        return 0;
    }

    public static IReadOnlyList<string> TargetVariants(Biome biome, string roomRef)
    {
        if (!biome.IsGeneratedRoom(roomRef)) return [roomRef];
        int count = VariantCount(biome, roomRef);
        if (count <= 0) return [];
        var names = new List<string>(count);
        for (int i = 0; i < count; i++) names.Add(Biome.VariantRoomName(roomRef, i));
        return names;
    }

    public static IReadOnlyList<string> KnownReferences(Biome biome)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string name)
        {
            if (seen.Add(name)) names.Add(name);
        }
        foreach (var room in biome.Rooms) Add(room.Name);
        foreach (var def in biome.ProceduralRooms)
            for (int i = 0; i < Math.Max(0, def.Generation.Variants); i++) Add(Biome.VariantRoomName(def.Name, i));
        foreach (var def in biome.HybridRooms)
            for (int i = 0; i < Math.Max(0, def.Generation.Variants); i++) Add(Biome.VariantRoomName(def.Name, i));
        return names;
    }

    public static bool ReferenceMatchesRoom(Biome biome, string reference, string concreteRoomName)
    {
        if (string.Equals(reference, concreteRoomName, StringComparison.Ordinal)) return true;
        string? logical = LogicalName(biome, concreteRoomName);
        return logical is not null && string.Equals(reference, logical, StringComparison.Ordinal);
    }

    public static bool ConcreteOnlyMatch(Biome biome, RewardRule rule, string concreteRoomName)
    {
        string? logical = LogicalName(biome, concreteRoomName);
        if (logical is null) return false;
        bool hasRooms = rule.Rooms is { Length: > 0 };
        bool hasPools = rule.RoomPools is { Length: > 0 };
        if (!hasRooms && !hasPools) return false;
        bool logicalMatch = false;
        bool concreteMatch = false;
        if (hasRooms)
        {
            foreach (string reference in rule.Rooms!)
            {
                if (string.Equals(reference, concreteRoomName, StringComparison.Ordinal))
                {
                    if (string.Equals(reference, logical, StringComparison.Ordinal)) logicalMatch = true;
                    else concreteMatch = true;
                }
                else if (string.Equals(reference, logical, StringComparison.Ordinal))
                {
                    logicalMatch = true;
                }
            }
        }
        if (hasPools)
        {
            foreach (string poolName in rule.RoomPools!)
                foreach (var pool in biome.Pools)
                {
                    if (!string.Equals(pool.Name, poolName, StringComparison.Ordinal)) continue;
                    foreach (string entry in pool.Rooms)
                    {
                        if (string.Equals(entry, concreteRoomName, StringComparison.Ordinal))
                        {
                            if (string.Equals(entry, logical, StringComparison.Ordinal)) logicalMatch = true;
                            else concreteMatch = true;
                        }
                        else if (string.Equals(entry, logical, StringComparison.Ordinal))
                        {
                            logicalMatch = true;
                        }
                    }
                }
        }
        return concreteMatch && !logicalMatch;
    }
}
