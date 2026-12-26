namespace BiomeFramework;

public enum HazardType
{
    UnstablePF = 0,
    Spikes = 1,
    LightningWall = 2,
}

[Flags]
public enum HazardSurface
{
    None = 0,
    Floor = 1 << 0,
    Wall = 1 << 1,
    Ceiling = 1 << 2,
    Platform = 1 << 3,
    ThinFloor = 1 << 4,
    All = Floor | Wall | Ceiling | Platform | ThinFloor,
}

public sealed record HazardRegion(int X, int Y, int Width, int Height);

public sealed record HazardPlacement(
    string Room,
    HazardType Type,
    int X,
    int Y,
    int Width = 1,
    int Height = 1,
    HazardSurface Surface = HazardSurface.Floor);

public sealed record HazardRule
{
    public string Room { get; init; } = "";
    public HazardType Type { get; init; }
    public HazardSurface Surfaces { get; init; } = HazardSurface.Floor;
    public int MinCount { get; init; }
    public int MaxCount { get; init; } = 1;
    public double? Density { get; init; }
    public int MinSpacing { get; init; }
    public bool Mandatory { get; init; }
    public int? MinWidth { get; init; }
    public int? MaxWidth { get; init; }
    public HazardRegion? Bounds { get; init; }
    public IReadOnlyList<HazardRegion>? Regions { get; init; }
}

public static class HazardValidationCodes
{
    public const string TypeUnsupported = "BF5201";
    public const string SurfaceUnsupported = "BF5202";
    public const string RuleInvalid = "BF5203";
    public const string UnknownRoom = "BF5204";
    public const string PlacementBounds = "BF5205";
    public const string PlacementIneligible = "BF5206";
    public const string PlacementOverlap = "BF5207";
    public const string InsufficientEligible = "BF5208";
    public const string SpacingImpossible = "BF5209";
    public const string NoCandidates = "BF5210";
    public const string LimitExceeded = "BF5211";
    public const string Duplicate = "BF5212";
    public const string RouteUnsafe = "BF5213";
}

internal sealed class ResolvedHazard
{
    public required string Room { get; init; }
    public required string RoomId { get; init; }
    public required HazardType Type { get; init; }
    public required string MarkerType { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required HazardSurface Surface { get; init; }
    public required string Source { get; init; }
    public int? RuleIndex { get; init; }
}

internal sealed class ResolvedHazardRule
{
    public required string Room { get; init; }
    public required int Index { get; init; }
    public required HazardRule Rule { get; init; }
    public required int RequiredCount { get; init; }
    public required int RequestedCount { get; init; }
    public required int PlacedCount { get; init; }
    public required int EligibleCells { get; init; }
    public required int CandidateCount { get; init; }
}

internal sealed class HazardResolution
{
    public List<ResolvedHazard> Placements { get; } = [];
    public List<ResolvedHazardRule> Rules { get; } = [];
}
