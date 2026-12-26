using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<RouteDefinition> routes = [];
    private readonly Dictionary<string, Dictionary<string, double>> roomWeights = new(StringComparer.Ordinal);

    public IReadOnlyList<RouteDefinition> Routes => routes;

    public bool HasRouteConfiguration => routes.Count > 0 || roomWeights.Count > 0;

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> RoomWeights =>
        roomWeights.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyDictionary<string, double>)new Dictionary<string, double>(kv.Value, StringComparer.Ordinal),
            StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, Dictionary<string, double>> RoomWeightMap => roomWeights;

    public Biome AddRoute(string id, Action<RouteBuilder> configure) => AddRoute(id, 1, configure);

    /// <summary>Declares a route with an explicit route-level weight (default 1, competing with each existing way weight 1).</summary>
    public Biome AddRoute(string id, double weight, Action<RouteBuilder> configure)
    {
        ValidateRouteId(id, nameof(id));
        if (routes.Any(r => r.Id == id))
            throw new ArgumentException($"A route named '{id}' is already defined.", nameof(id));
        ArgumentNullException.ThrowIfNull(configure);
        if (!double.IsFinite(weight) || weight <= 0)
            throw new ArgumentException("Route weight must be finite and greater than 0.", nameof(weight));
        var builder = new RouteBuilder();
        configure(builder);
        routes.Add(builder.Build(id) with { Weight = weight });
        return this;
    }

    public Biome AddRoute(RouteDefinition route)
    {
        ArgumentNullException.ThrowIfNull(route);
        ValidateRouteId(route.Id, nameof(route));
        if (routes.Any(r => r.Id == route.Id))
            throw new ArgumentException($"A route named '{route.Id}' is already defined.", nameof(route));
        routes.Add(route);
        return this;
    }

    private static void ValidateRouteId(string? id, string parameter)
    {
        if (string.IsNullOrEmpty(id) || !PathRules.IsIdentifier(id, 1, 32))
            throw new ArgumentException($"Invalid route id '{id}': use 1-32 letters, digits or '_', starting with a letter.", parameter);
    }

    /// <summary>
    /// Sets one room weight in a pool (must be finite and &gt; 0). Attached pools must exist and the
    /// room must belong to the pool; those checks run in <see cref="Biome.Validate"/> (BF5418).
    /// Without explicit weights selection stays uniform and identical to legacy way.json behavior.
    /// </summary>
    public Biome SetRoomWeight(string poolName, string roomName, double weight)
    {
        ValidateRouteId(poolName, nameof(poolName));
        ValidateRouteId(roomName, nameof(roomName));
        if (!double.IsFinite(weight) || weight <= 0)
            throw new ArgumentException("Room weight must be finite and greater than 0.", nameof(weight));
        if (!roomWeights.TryGetValue(poolName, out var weights))
            roomWeights[poolName] = weights = new Dictionary<string, double>(StringComparer.Ordinal);
        weights[roomName] = weight;
        return this;
    }

    public Biome SetRoomWeights(string poolName, params (string Room, double Weight)[] weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        foreach (var (room, weight) in weights) SetRoomWeight(poolName, room, weight);
        return this;
    }

    public Biome SetRoomWeights(string poolName, IReadOnlyDictionary<string, double> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        foreach (var (room, weight) in weights) SetRoomWeight(poolName, room, weight);
        return this;
    }

    public IReadOnlyDictionary<string, double>? GetRoomWeights(string poolName) =>
        roomWeights.TryGetValue(poolName, out var weights)
            ? new Dictionary<string, double>(weights, StringComparer.Ordinal)
            : null;

    /// <summary>
    /// Returns the selection table including existing pools/ways plus compiled route alternatives and
    /// optional weights. When no route configuration exists this is the legacy table shape/content.
    /// </summary>
    public WayTable BuildRouteWayTable() => RoutePlanner.BuildWayTable(this);

    /// <summary>
    /// Deterministic route-aware plan for a seed. Way/pool choices agree with <see cref="Select"/>
    /// and <see cref="GraphPlanBuilder.Build"/>; procedural/hybrid logical rooms resolve to concrete
    /// variant rows per seed exactly like <see cref="SelectWithVariants"/> and the runtime GraphPlan.
    /// </summary>
    public RoutePlan PlanRoute(int seed) => RoutePlanner.Plan(this, seed);
}
