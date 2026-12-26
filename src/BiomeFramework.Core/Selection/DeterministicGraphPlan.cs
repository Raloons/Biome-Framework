using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiomeFramework.Selection;

/// <summary>
/// A small fixed PRNG (SplitMix64). Unlike System.Random its sequence is part of this source file,
/// so room selection is identical in the CLI and in every game module, on every runtime.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong state;

    public DeterministicRandom(int seed) => state = unchecked((ulong)(uint)seed);

    private ulong NextUInt64()
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int Next(int maxExclusive)
    {
        if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        return (int)(NextUInt64() % (ulong)maxExclusive);
    }

    public int Range(int minInclusive, int maxInclusive) =>
        maxInclusive <= minInclusive ? minInclusive : minInclusive + Next(maxInclusive - minInclusive + 1);

    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);

    public void Shuffle<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>
    /// Picks an index using one weighted draw. Weights must be finite and non-negative with a
    /// positive finite total. Uses exactly one <see cref="NextDouble"/> call, so callers that add
    /// weights get a deterministic sequence independent of platforms.
    /// </summary>
    public int WeightedIndex(IReadOnlyList<double> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count == 0) throw new ArgumentException("At least one weight is required.", nameof(weights));
        double total = 0;
        for (int i = 0; i < weights.Count; i++)
        {
            double weight = weights[i];
            if (!double.IsFinite(weight) || weight < 0)
                throw new ArgumentException($"Weight at index {i} must be finite and non-negative.", nameof(weights));
            total += weight;
        }
        if (!double.IsFinite(total) || !(total > 0))
            throw new ArgumentException("Weights must have a positive finite total.", nameof(weights));
        double roll = NextDouble() * total;
        for (int i = 0; i < weights.Count; i++)
        {
            double weight = weights[i];
            if (weight <= 0) continue;
            roll -= weight;
            if (roll < 0) return i;
        }
        for (int i = weights.Count - 1; i >= 0; i--)
            if (weights[i] > 0) return i;
        return weights.Count - 1;
    }
}

public sealed record WayTable(
    [property: JsonPropertyName("pools")] Dictionary<string, string[]> Pools,
    [property: JsonPropertyName("ways")] string[][] Ways,
    [property: JsonPropertyName("poolWeights"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, Dictionary<string, double>>? PoolWeights = null,
    [property: JsonPropertyName("wayWeights"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    double[]? WayWeights = null)
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static WayTable ParseWayJson(Stream stream)
    {
        var table = JsonSerializer.Deserialize<WayTable>(stream, JsonOptions)
            ?? throw new InvalidDataException("way.json is empty");
        if (table.Pools is null || table.Ways is null) throw new InvalidDataException("way.json is incomplete");
        return table;
    }

    public static WayTable ParseWayJson(string json)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return ParseWayJson(stream);
    }

    public bool HasWeights => PoolWeights is { Count: > 0 } || WayWeights is not null;
}

public sealed record SelectionPlan(string[] Way, string[] Rooms);

public sealed record RoomVariants(Dictionary<string, string[]> Rooms)
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static RoomVariants Parse(Stream stream)
    {
        var parsed = JsonSerializer.Deserialize<RoomVariants>(stream, JsonOptions)
            ?? throw new InvalidDataException("room-variants.json is empty");
        if (parsed.Rooms is null) throw new InvalidDataException("room-variants.json has no rooms map");
        foreach (var (logical, list) in parsed.Rooms)
        {
            if (string.IsNullOrWhiteSpace(logical) || list is null || list.Length == 0 || list.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("room-variants.json has an invalid room entry: " + logical);
        }
        return parsed;
    }

    public static RoomVariants Parse(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return Parse(stream);
    }
}

/// <summary>
/// Deterministic room selection from pools and ways. This file is compiled into both the framework
/// core and every exported game module, so the seed produces the same run everywhere.
/// </summary>
public static class GraphPlanBuilder
{
    public static string[] AllRooms(WayTable table, string roomPrefix = "", RoomVariants? variants = null)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string id)
        {
            if (seen.Add(id)) names.Add(id);
        }
        foreach (var pool in table.Pools.OrderBy(p => p.Key, StringComparer.Ordinal))
            foreach (var room in pool.Value)
            {
                string id = roomPrefix + room;
                if (variants is not null && variants.Rooms.TryGetValue(id, out var list) && list.Length > 0)
                    foreach (string variant in list) Add(variant);
                else
                    Add(id);
            }
        return [.. names];
    }

    public static SelectionPlan Build(WayTable table, int seed, string roomPrefix = "")
    {
        if (table.Ways.Length == 0) throw new InvalidDataException("way.json has no ways");
        if (table.WayWeights is not null && table.WayWeights.Length != table.Ways.Length)
            throw new InvalidDataException($"wayWeights has {table.WayWeights.Length} entries but there are {table.Ways.Length} ways");
        var rng = new DeterministicRandom(seed);
        int wayIndex;
        if (table.WayWeights is { } wayWeights)
        {
            try
            {
                wayIndex = rng.WeightedIndex(wayWeights);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("wayWeights is invalid: " + ex.Message, ex);
            }
        }
        else
        {
            // Original uniform way selection: must stay byte-for-byte compatible with old way.json.
            wayIndex = rng.Next(table.Ways.Length);
        }
        var way = table.Ways[wayIndex];
        var left = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
        foreach (var (name, rooms) in table.Pools.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var mixed = (string[])rooms.Clone();
            if (table.PoolWeights is not null && table.PoolWeights.TryGetValue(name, out var weights) && weights is { Count: > 0 })
                WeightedShuffle(rng, mixed, weights);
            else
                rng.Shuffle(mixed);
            left[name] = new Queue<string>(mixed);
        }
        var chosen = new string[way.Length];
        for (int i = 0; i < way.Length; i++)
        {
            if (!left.TryGetValue(way[i], out var pool) || pool.Count == 0)
                throw new InvalidDataException("way.json asks pool '" + way[i] + "' for more rooms than it holds");
            chosen[i] = roomPrefix + pool.Dequeue();
        }
        return new(way, chosen);
    }

    public static SelectionPlan BuildWithVariants(WayTable table, int seed, string roomPrefix = "", RoomVariants? variants = null)
    {
        var plan = Build(table, seed, roomPrefix);
        if (variants is null || variants.Rooms.Count == 0) return plan;
        return plan with { Rooms = SelectVariants(plan.Rooms, seed, variants) };
    }

    public static string[] BuildRooms(WayTable table, int seed, string roomPrefix = "", RoomVariants? variants = null) =>
        BuildWithVariants(table, seed, roomPrefix, variants).Rooms;

    public static string[] SelectVariants(string[] logicalRooms, int seed, RoomVariants? variants)
    {
        var chosen = new string[logicalRooms.Length];
        for (int i = 0; i < logicalRooms.Length; i++)
        {
            string id = logicalRooms[i];
            if (variants is not null && variants.Rooms.TryGetValue(id, out var list) && list.Length > 0)
                chosen[i] = list[VariantIndex(seed, id, list.Length)];
            else
                chosen[i] = id;
        }
        return chosen;
    }

    public static int VariantIndex(int seed, string logicalRoomId, int count)
    {
        if (count <= 1) return 0;
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(logicalRoomId))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        int derived = unchecked((int)(hash ^ (hash >> 32)) ^ seed);
        return new DeterministicRandom(derived).Next(count);
    }

    /// <summary>
    /// Deterministic weighted shuffle without replacement (successive weighted sampling). Rooms
    /// without an explicit weight default to 1. Each selection consumes one NextDouble call.
    /// </summary>
    private static void WeightedShuffle(DeterministicRandom rng, string[] items, Dictionary<string, double> weights)
    {
        for (int i = 0; i < items.Length - 1; i++)
        {
            int remaining = items.Length - i;
            var slice = new double[remaining];
            for (int j = 0; j < remaining; j++)
            {
                string room = items[i + j];
                double weight = weights.TryGetValue(room, out double configured) ? configured : 1.0;
                if (!double.IsFinite(weight) || weight <= 0)
                    throw new InvalidDataException($"poolWeights for room '{room}' must be a finite positive number");
                slice[j] = weight;
            }
            int pick = i + rng.WeightedIndex(slice);
            (items[i], items[pick]) = (items[pick], items[i]);
        }
    }

    public static long Variety(WayTable table)
    {
        long total = 0;
        foreach (var way in table.Ways)
        {
            long product = 1;
            foreach (var group in way.GroupBy(p => p, StringComparer.Ordinal))
            {
                if (!table.Pools.TryGetValue(group.Key, out var pool)) { product = 0; break; }
                int take = group.Count();
                for (int i = 0; i < take; i++)
                {
                    long factor = pool.Length - i;
                    if (factor <= 0) { product = 0; break; }
                    product = product > long.MaxValue / factor ? long.MaxValue : product * factor;
                }
                if (product == 0) break;
            }
            total = total > long.MaxValue - product ? long.MaxValue : total + product;
        }
        return total;
    }
}
