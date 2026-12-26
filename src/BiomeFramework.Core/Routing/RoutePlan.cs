using BiomeFramework.Selection;

namespace BiomeFramework.Routing;

public sealed record RoutePlanStep(
    string RoomId,
    string RoomName,
    string Pool,
    string? SourcePool,
    string? RouteId,
    string? BranchId,
    string? StepId,
    RouteNodeRole Role,
    int Region,
    RouteConnection Connection,
    int Occurrence);

public sealed record RouteBranchInfo(
    string RouteId,
    string BranchId,
    RouteBranchKind Kind,
    double Probability,
    int AfterStep,
    int? RejoinStep,
    bool RuntimeCompiled,
    bool OfflineOnly,
    RouteConnection Connection,
    int Region);

public sealed record RoutePlan(
    int Seed,
    int WayIndex,
    string[] Way,
    string[] Rooms,
    string[] RoomNames,
    string? RouteId,
    string? ExitBranchId,
    IReadOnlyList<string> IncludedBranchIds,
    IReadOnlyList<RoutePlanStep> Steps,
    IReadOnlyList<RouteBranchInfo> OfflineBranches)
{
    public SelectionPlan Selection => new(Way, Rooms);
    public string Describe() => RoutePlanner.DescribePlan(this);
}

public enum RouteGraphNodeKind
{
    Entry,
    Step,
    Exit,
}

public enum RouteGraphEdgeKind
{
    Sequence,
    BranchEntry,
    BranchRejoin,
}

public sealed record RouteGraphNode(
    string Id,
    string RouteId,
    string? BranchId,
    string? StepId,
    RouteGraphNodeKind Kind,
    RouteNodeRole Role,
    int Region,
    RouteConnection Connection,
    bool OfflineOnly,
    bool RuntimeCompiled,
    string? Pool,
    IReadOnlyList<string> Rooms,
    double Probability,
    bool Required);

public sealed record RouteGraphEdge(
    string From,
    string To,
    RouteGraphEdgeKind Kind,
    string RouteId,
    string? BranchId);

public sealed record RouteGraphBranch(
    string RouteId,
    string BranchId,
    RouteBranchKind Kind,
    double Probability,
    int AfterStep,
    int? RejoinStep,
    bool RuntimeCompiled,
    bool OfflineOnly,
    RouteConnection Connection,
    int Region);

public sealed record RouteGraphRoute(
    string RouteId,
    double Weight,
    string EntryNodeId,
    IReadOnlyList<string> MainNodeIds,
    IReadOnlyList<string> ExitNodeIds,
    IReadOnlyList<string> OfflineBranchIds);

/// <summary>
/// Offline route graph model: main chains, compiled branches (rejoin/alternate exit) and offline-only
/// topology (dead ends/reconnecting paths). It describes structure; the native runtime remains linear.
/// </summary>
public sealed record RouteGraph(
    string BiomeId,
    IReadOnlyList<RouteGraphRoute> Routes,
    IReadOnlyList<RouteGraphNode> Nodes,
    IReadOnlyList<RouteGraphEdge> Edges,
    IReadOnlyList<RouteGraphBranch> Branches,
    IReadOnlyList<string> Exits,
    IReadOnlyList<string> OfflineFeatures)
{
    public bool HasRoutes => Routes.Count > 0;
}
