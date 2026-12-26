using System.Text.Json.Nodes;

namespace BiomeFramework;

internal static class EnemyNativeMobBuilder
{
    public static bool HasNativePoolRows(Biome biome) =>
        biome.EnemyPools.Any(p => p.NativeMobs && p.Entries is { Count: > 0 });

    /// <summary>
    /// Builds the full native <c>mobs</c> array: existing user <see cref="EnemySpawn"/> rows (with
    /// mirrored pool rows enriched with verified <c>spawnWith</c> companions) followed by any
    /// non-mirrored native pool entries (for example disjoint-difficulty rows for the same mob).
    /// </summary>
    public static JsonArray BuildMobs(Biome biome)
    {
        var mobs = new JsonArray();
        var mirroredEntries = new HashSet<EnemyPoolEntry>(ReferenceEqualityComparer.Instance);
        foreach (var spawn in biome.Enemies)
        {
            if (biome.TryGetMirroredPoolEntry(spawn, out _, out var entry))
            {
                mirroredEntries.Add(entry);
                mobs.Add(NativeMobJson(spawn, entry));
            }
            else
            {
                mobs.Add(NativeMobJson(spawn, null));
            }
        }
        foreach (var pool in biome.EnemyPools)
        {
            if (!pool.NativeMobs) continue;
            foreach (var entry in pool.Entries ?? [])
            {
                if (string.IsNullOrWhiteSpace(entry.Mob)) continue;
                if (mirroredEntries.Contains(entry)) continue;
                int minDifficulty = Math.Max(pool.MinDifficulty, entry.MinDifficulty);
                int? maxDifficulty;
                if (pool.MaxDifficulty is null) maxDifficulty = entry.MaxDifficulty;
                else if (entry.MaxDifficulty is null) maxDifficulty = pool.MaxDifficulty;
                else maxDifficulty = Math.Min(pool.MaxDifficulty.Value, entry.MaxDifficulty.Value);
                if (maxDifficulty is { } max && max < minDifficulty) continue;
                int? minCombat = entry.MinCombatRoomsBefore is >= 0 and <= 32 ? entry.MinCombatRoomsBefore : 0;
                int? maxCombat = entry.MaxCombatRoomsBefore is { } mc && mc >= 0 && mc <= 64 ? mc : null;
                int[]? pack = entry.PackSize is { Length: 2 } p && p[0] >= 1 && p[1] >= p[0] && p[1] <= 20 ? p.ToArray() : null;
                var spawn = new EnemySpawn(entry.Mob, entry.Weight, minCombat ?? 0, minDifficulty, maxCombat, pack, maxDifficulty);
                mobs.Add(NativeMobJson(spawn, entry));
            }
        }
        return mobs;
    }

    private static JsonObject NativeMobJson(EnemySpawn spawn, EnemyPoolEntry? poolEntry)
    {
        var mob = new JsonObject
        {
            ["mob"] = spawn.Mob,
            ["quantityFactor"] = spawn.QuantityFactor,
            ["singleRoom"] = false,
            ["minCombatRoomsBefore"] = spawn.MinCombatRoomsBefore,
        };
        if (spawn.MaxCombatRoomsBefore is { } maxRooms) mob["maxCombatRoomsBefore"] = maxRooms;
        mob["minDifficulty"] = spawn.MinDifficulty;
        if (spawn.MaxDifficulty is { } maxDifficulty) mob["maxDifficulty"] = maxDifficulty;
        mob["props"] = new JsonObject();
        var spawnWith = new JsonArray();
        if (poolEntry?.Companions is { Count: > 0 })
        {
            foreach (var companion in poolEntry.Companions)
            {
                if (string.IsNullOrWhiteSpace(companion.Mob)) continue;
                int min = Math.Max(0, companion.Min);
                int max = Math.Max(min, companion.Max);
                spawnWith.Add(new JsonObject
                {
                    ["type"] = companion.Mob,
                    ["number"] = new JsonArray(min, max),
                });
            }
        }
        mob["spawnWith"] = spawnWith;
        if (spawn.PackSize is { Length: 2 } pack) mob["packSize"] = new JsonArray(pack[0], pack[1]);
        return mob;
    }
}
