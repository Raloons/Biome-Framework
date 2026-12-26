using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework;

public sealed class EnemyEstimate
{
    public int LevelsSimulated { get; init; }
    public int MinTotal { get; init; }
    public double MeanTotal { get; init; }
    public int MaxTotal { get; init; }
    public int MaxInRoom { get; init; }
    public IReadOnlyDictionary<string, double> MeanByKind { get; init; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> AbsenceRateByKind { get; init; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, int> AbsentLevelsByKind { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, int> EligibleLevelsByKind { get; init; } = new Dictionary<string, int>();
}

public static class EnemyEstimator
{
    private readonly record struct Floor(int Room, int X, int Y, int W);
    private sealed record CrowdEntry(int Room, Floor Floor, string Mob);

    public static EnemyEstimate Simulate(IReadOnlyList<ResolvedRoom> rooms, Biome biome, EnemyCatalogFile catalog)
    {
        var roomIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rooms.Count; i++) roomIndexByName[rooms[i].Name] = i;
        var floorsByRoom = rooms.Select(Floors).ToArray();
        var levels = new List<(int Difficulty, List<CrowdEntry> Crowd)>();
        const int ordersPerWay = 8;

        WayTable table;
        try
        {
            table = biome.HasRouteConfiguration
                ? biome.BuildWayTable()
                : new WayTable(
                    biome.Pools.GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Rooms.ToArray(), StringComparer.Ordinal),
                    biome.Ways.Select(w => w.ToArray()).ToArray());
        }
        catch (Exception ex) when (ex is RouteCompileException or ArgumentException)
        {
            // Invalid route/pool configuration is reported by validation; fall back to the legacy
            // tables so the estimate can still be produced for the parts that are well-formed.
            table = new WayTable(
                biome.Pools.GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Rooms.ToArray(), StringComparer.Ordinal),
                biome.Ways.Select(w => w.ToArray()).ToArray());
        }

        for (int w = 0; w < table.Ways.Length; w++)
        {
            var way = table.Ways[w];
            for (int o = 0; o < ordersPerWay; o++)
            {
                var orderRng = new DeterministicRandom(unchecked(7919 + w * 131 + o * 17));
                var pools = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
                foreach (var pool in table.Pools.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    var mixed = (string[])pool.Value.Clone();
                    orderRng.Shuffle(mixed);
                    pools[pool.Key] = new Queue<string>(mixed);
                }
                var order = new int[way.Length];
                bool complete = true;
                for (int i = 0; i < way.Length; i++)
                {
                    if (!pools.TryGetValue(way[i], out var pool) || pool.Count == 0) { complete = false; break; }
                    string roomName = pool.Dequeue();
                    if (!roomIndexByName.TryGetValue(roomName, out int idx)) { complete = false; break; }
                    order[i] = idx;
                }
                if (!complete) continue;

                for (int difficulty = 0; difficulty < 6; difficulty++)
                {
                    double density = biome.MobDensity + (difficulty >= 4 ? 0.1 : 0.0);
                    var spawns = biome.Enemies
                        .Where(e => difficulty >= e.MinDifficulty && (e.MaxDifficulty is null || difficulty <= e.MaxDifficulty))
                        .ToArray();
                    var rng = new DeterministicRandom(unchecked(295 + w * 1000 + o * 37 + difficulty * 13));
                    var crowd = Fill(order, floorsByRoom, spawns, catalog, rng, density);
                    levels.Add((difficulty, crowd));
                }
            }
        }

        if (levels.Count == 0) return new EnemyEstimate();

        var meanByKind = new Dictionary<string, double>(StringComparer.Ordinal);
        var absentByKind = new Dictionary<string, int>(StringComparer.Ordinal);
        var eligibleByKind = new Dictionary<string, int>(StringComparer.Ordinal);
        var absenceRate = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var spawn in biome.Enemies)
        {
            bool Eligible(int difficulty) => spawn.MinDifficulty <= difficulty && (spawn.MaxDifficulty is null || difficulty <= spawn.MaxDifficulty);
            int eligible = levels.Count(l => Eligible(l.Difficulty));
            int absent = levels.Count(l => Eligible(l.Difficulty) && !l.Crowd.Any(c => c.Mob == spawn.Mob));
            eligibleByKind[spawn.Mob] = eligible;
            absentByKind[spawn.Mob] = absent;
            absenceRate[spawn.Mob] = eligible == 0 ? 0 : (double)absent / eligible;
            meanByKind[spawn.Mob] = levels.Average(l => l.Crowd.Count(c => c.Mob == spawn.Mob));
        }

        int min = int.MaxValue, max = 0, maxInRoom = 0;
        double totalSum = 0;
        foreach (var (_, crowd) in levels)
        {
            int count = crowd.Count;
            min = Math.Min(min, count);
            max = Math.Max(max, count);
            totalSum += count;
            if (count > 0) maxInRoom = Math.Max(maxInRoom, crowd.GroupBy(c => c.Room).Max(g => g.Count()));
        }
        return new EnemyEstimate
        {
            LevelsSimulated = levels.Count,
            MinTotal = min == int.MaxValue ? 0 : min,
            MeanTotal = totalSum / levels.Count,
            MaxTotal = max,
            MaxInRoom = maxInRoom,
            MeanByKind = meanByKind,
            AbsenceRateByKind = absenceRate,
            AbsentLevelsByKind = absentByKind,
            EligibleLevelsByKind = eligibleByKind,
        };
    }

    private static List<Floor> Floors(ResolvedRoom room)
    {
        var floors = new List<Floor>();
        for (int y = 4; y < room.Height; y++)
        {
            int x = 0;
            while (x < room.Width)
            {
                int a = x;
                while (x < room.Width && room.Collision[y * room.Width + x] == 1 && room.Collision[(y - 1) * room.Width + x] is 0 or 2) x++;
                if (x - a >= 3) floors.Add(new Floor(0, a, y, x - a));
                if (x == a) x++;
            }
        }
        return floors;
    }

    private static List<CrowdEntry> Fill(int[] order, List<Floor>[] floorsByRoom, EnemySpawn[] spawns, EnemyCatalogFile catalog, DeterministicRandom rng, double density)
    {
        var allFloors = new List<Floor>();
        for (int pos = 0; pos < order.Length; pos++)
            foreach (var f in floorsByRoom[order[pos]]) allFloors.Add(f with { Room = pos });
        var roomMax = new Dictionary<int, int>();
        double total = 0;
        for (int pos = 0; pos < order.Length; pos++)
        {
            var mine = allFloors.Where(f => f.Room == pos).ToArray();
            double t = (2 + 0.55 * mine.Length + mine.Sum(f => f.W) / 30.0) * density;
            total += t;
            roomMax[pos] = HalfUp(t);
        }
        total = Math.Max(total, 2);
        var roomLeft = new Dictionary<Floor, double>();
        foreach (var f in allFloors) roomLeft[f] = Math.Max(1, HalfUp(f.W / 6.0 * (0.6 + 0.4 * density)));
        double share = spawns.Sum(s => s.QuantityFactor);
        var crowd = new List<CrowdEntry>();
        if (share <= 0) return crowd;

        foreach (var spawn in spawns)
        {
            if (!catalog.Enemies.TryGetValue(spawn.Mob, out var row)) continue;
            int target = Math.Max(1, HalfUp(total * (0.95 + rng.NextDouble() * 0.1) * spawn.QuantityFactor / share));
            for (int n = 0; n < target; n++)
            {
                Floor? best = null;
                double bestScore = double.NegativeInfinity;
                foreach (var p in allFloors)
                {
                    int inRoom = crowd.Count(c => c.Room == p.Room);
                    int onFloor = crowd.Count(c => c.Floor == p);
                    int kindInRoom = crowd.Count(c => c.Room == p.Room && c.Mob == spawn.Mob);
                    int kindOnFloor = crowd.Count(c => c.Floor == p && c.Mob == spawn.Mob);
                    if (p.W < row.MinPfSize || p.Room < spawn.MinCombatRoomsBefore || p.Room > (spawn.MaxCombatRoomsBefore ?? 99) ||
                        inRoom >= roomMax[p.Room] ||
                        (row.MaxPerRoom > 0 && kindInRoom >= row.MaxPerRoom) ||
                        (row.MaxPerPlatform > 0 && kindOnFloor >= row.MaxPerPlatform) ||
                        roomLeft[p] < row.PfCost)
                        continue;
                    double score = p.W * 0.6 - 10 * onFloor + rng.Next(10);
                    if (best is null || score > bestScore) { best = p; bestScore = score; }
                }
                if (best is null) break;
                int pack = spawn.PackSize is { Length: 2 } pk ? rng.Range(pk[0], pk[1]) : 1;
                for (int k = 0; k < pack; k++) crowd.Add(new CrowdEntry(best.Value.Room, best.Value, spawn.Mob));
                roomLeft[best.Value] -= row.PfCost;
            }
        }
        return crowd;
    }

    private static int HalfUp(double value) => (int)Math.Floor(value + 0.5);
}
