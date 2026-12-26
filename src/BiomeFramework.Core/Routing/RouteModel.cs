using System.Runtime.CompilerServices;

namespace BiomeFramework.Routing;

public static class RouteValidationCodes
{
    public const string InvalidRoute = "BF5401";
    public const string InvalidStepId = "BF5402";
    public const string InvalidStepSource = "BF5403";
    public const string UnknownPool = "BF5404";
    public const string UnknownRoom = "BF5405";
    public const string InvalidCountRange = "BF5406";
    public const string InvalidWeight = "BF5407";
    public const string InvalidProbability = "BF5408";
    public const string InvalidRole = "BF5409";
    public const string InvalidBranch = "BF5410";
    public const string DuplicateRoom = "BF5411";
    public const string PoolCapacity = "BF5412";
    public const string AlternateExitSum = "BF5413";
    public const string WayBudgetExceeded = "BF5414";
    public const string Progression = "BF5415";
    public const string OfflineOnlyBranch = "BF5416";
    public const string InvalidMetadata = "BF5417";
    public const string InvalidPoolWeight = "BF5418";
    public const string CompileFailed = "BF5419";
}

public enum RouteNodeRole
{
    Main,
    Entrance,
    Landmark,
    Treasure,
    Secret,
    Encounter,
    Exit,
}

/// <summary>
/// Vertical connection metadata for a route step or branch. This is offline/plan metadata only; the
/// linear runtime executes a plain sequence of rooms regardless of the declared connection.
/// </summary>
public enum RouteConnection
{
    Any,
    Horizontal,
    Vertical,
}

public enum RouteBranchKind
{
    Rejoin,
    AlternateExit,
    /// <summary>Offline-only topology: a branch that terminates without returning or exiting. Never compiled into ways.</summary>
    DeadEnd,
    /// <summary>Offline-only topology: a branch that leaves after AfterStep and rejoins later at RejoinStep. Never compiled into ways.</summary>
    Reconnect,
}

public sealed record RouteNodeDefinition
{
    public string Id { get; init; } = "";
    public string? Pool { get; init; }
    public IReadOnlyList<string> Rooms { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, double>? Weights { get; init; }
    public int Min { get; init; } = 1;
    public int Max { get; init; } = 1;
    public bool Required { get; init; } = true;
    public double Probability { get; init; } = 1;
    public RouteNodeRole Role { get; init; } = RouteNodeRole.Main;
    public int Region { get; init; }
    public RouteConnection Connection { get; init; } = RouteConnection.Any;
}

public sealed record RouteBranch
{
    public string Id { get; init; } = "";
    public RouteBranchKind Kind { get; init; } = RouteBranchKind.Rejoin;
    public double Probability { get; init; } = 1;
    public int AfterStep { get; init; }
    public int? RejoinStep { get; init; }
    public IReadOnlyList<RouteNodeDefinition> Steps { get; init; } = Array.Empty<RouteNodeDefinition>();
    public RouteConnection Connection { get; init; } = RouteConnection.Any;
    public int Region { get; init; }
}

public sealed record RouteDefinition
{
    public string Id { get; init; } = "";
    public double Weight { get; init; } = 1;
    public IReadOnlyList<RouteNodeDefinition> Steps { get; init; } = Array.Empty<RouteNodeDefinition>();
    public IReadOnlyList<RouteBranch> Branches { get; init; } = Array.Empty<RouteBranch>();
}

public sealed class RouteBuilder
{
    private readonly bool allowBranches;
    private readonly List<RouteNodeDefinition> steps = [];
    private readonly List<RouteBranch> branches = [];
    private int autoId;

    internal RouteBuilder(bool allowBranches = true) => this.allowBranches = allowBranches;

    internal IReadOnlyList<RouteNodeDefinition> StepsSnapshot => steps.ToArray();

    internal RouteDefinition Build(string id) => new()
    {
        Id = id,
        Weight = 1,
        Steps = steps.ToArray(),
        Branches = branches.ToArray(),
    };

    private string NextId() => "step" + (++autoId);

    private RouteBuilder Add(RouteNodeDefinition step)
    {
        steps.Add(step);
        return this;
    }

    private static Dictionary<string, double>? CopyWeights(IReadOnlyDictionary<string, double>? weights) =>
        weights is null ? null : new Dictionary<string, double>(weights, StringComparer.Ordinal);

    public RouteBuilder Room(string room, RouteNodeRole role = RouteNodeRole.Main, int region = 0,
        RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Rooms = [room], Min = 1, Max = 1, Required = true, Probability = 1,
            Role = role, Region = region, Connection = connection,
        });

    public RouteBuilder Entrance(string room, int region = 0, RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Room(room, RouteNodeRole.Entrance, region, connection, id);

    public RouteBuilder Landmark(string room, int region = 0, RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Room(room, RouteNodeRole.Landmark, region, connection, id);

    public RouteBuilder Exit(string room, int region = 0, RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Room(room, RouteNodeRole.Exit, region, connection, id);

    public RouteBuilder Pool(string pool, int min = 1, int max = 1, RouteNodeRole role = RouteNodeRole.Main,
        int region = 0, RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Pool = pool, Min = min, Max = max, Required = true, Probability = 1,
            Role = role, Region = region, Connection = connection,
        });

    public RouteBuilder Rooms(IEnumerable<string> rooms, int min = 1, int max = 1, RouteNodeRole role = RouteNodeRole.Main,
        int region = 0, RouteConnection connection = RouteConnection.Any,
        IReadOnlyDictionary<string, double>? weights = null, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        return Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Rooms = rooms.ToArray(), Weights = CopyWeights(weights), Min = min, Max = max,
            Required = true, Probability = 1, Role = role, Region = region, Connection = connection,
        });
    }

    public RouteBuilder OptionalRoom(string room, double probability, RouteNodeRole role = RouteNodeRole.Main,
        int region = 0, RouteConnection connection = RouteConnection.Any, string? id = null) =>
        Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Rooms = [room], Min = 1, Max = 1, Required = false, Probability = probability,
            Role = role, Region = region, Connection = connection,
        });

    public RouteBuilder OptionalPool(string pool, double probability, int min = 1, int max = 1,
        RouteNodeRole role = RouteNodeRole.Main, int region = 0, RouteConnection connection = RouteConnection.Any,
        string? id = null) =>
        Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Pool = pool, Min = min, Max = max, Required = false, Probability = probability,
            Role = role, Region = region, Connection = connection,
        });

    public RouteBuilder OptionalRooms(IEnumerable<string> rooms, double probability, int min = 1, int max = 1,
        RouteNodeRole role = RouteNodeRole.Main, int region = 0, RouteConnection connection = RouteConnection.Any,
        IReadOnlyDictionary<string, double>? weights = null, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        return Add(new RouteNodeDefinition
        {
            Id = id ?? NextId(), Rooms = rooms.ToArray(), Weights = CopyWeights(weights), Min = min, Max = max,
            Required = false, Probability = probability, Role = role, Region = region, Connection = connection,
        });
    }

    public RouteBuilder Branch(string id, double probability, Action<RouteBuilder> configure,
        RouteBranchKind kind = RouteBranchKind.Rejoin, int? rejoinStep = null,
        RouteConnection connection = RouteConnection.Any, int region = 0)
    {
        if (!allowBranches) throw new InvalidOperationException("Nested branches are not supported; declare branches on the route itself.");
        ArgumentNullException.ThrowIfNull(configure);
        var inner = new RouteBuilder(allowBranches: false);
        configure(inner);
        branches.Add(new RouteBranch
        {
            Id = id,
            Kind = kind,
            Probability = probability,
            AfterStep = steps.Count,
            RejoinStep = rejoinStep,
            Steps = inner.StepsSnapshot,
            Connection = connection,
            Region = region,
        });
        return this;
    }

    public RouteBuilder OptionalBranch(string id, double probability, Action<RouteBuilder> configure,
        RouteConnection connection = RouteConnection.Any, int region = 0) =>
        Branch(id, probability, configure, RouteBranchKind.Rejoin, null, connection, region);

    public RouteBuilder AlternateExitBranch(string id, double probability, Action<RouteBuilder> configure,
        RouteConnection connection = RouteConnection.Any, int region = 0) =>
        Branch(id, probability, configure, RouteBranchKind.AlternateExit, null, connection, region);

    public RouteBuilder DeadEndBranch(string id, Action<RouteBuilder> configure, double probability = 1,
        RouteConnection connection = RouteConnection.Any, int region = 0) =>
        Branch(id, probability, configure, RouteBranchKind.DeadEnd, null, connection, region);

    public RouteBuilder ReconnectBranch(string id, int rejoinStep, Action<RouteBuilder> configure, double probability = 1,
        RouteConnection connection = RouteConnection.Any, int region = 0) =>
        Branch(id, probability, configure, RouteBranchKind.Reconnect, rejoinStep, connection, region);
}

public sealed class RouteCompileOptions
{
    public int MaxWays { get; init; } = 256;
    public static RouteCompileOptions Default { get; } = new();
}

public sealed class RouteCompileException : Exception
{
    public IReadOnlyList<ValidationIssue> Issues { get; }

    public RouteCompileException(IReadOnlyList<ValidationIssue> issues)
        : base("Route configuration is invalid: " + string.Join("; ", issues.Select(i => $"{i.Code} {i.Message}")))
    {
        Issues = issues;
    }
}

internal sealed class RouteReferenceComparer : IEqualityComparer<RouteNodeDefinition>
{
    public static readonly RouteReferenceComparer Instance = new();
    public bool Equals(RouteNodeDefinition? x, RouteNodeDefinition? y) => ReferenceEquals(x, y);
    public int GetHashCode(RouteNodeDefinition obj) => RuntimeHelpers.GetHashCode(obj);
}
