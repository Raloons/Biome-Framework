using BiomeFramework.Rooms;

namespace BiomeFramework;

public static class ProceduralCodes
{
    public const string InvalidRule = "BF5001";
    public const string VariantLibraryInvalid = "BF5002";
    public const string GenerationFailed = "BF5003";
    public const string HybridBaseInvalid = "BF5004";
    public const string HybridRegionInvalid = "BF5005";
    public const string HybridAccessUnreachable = "BF5006";
    public const string GeneratedRoomInvalid = "BF5007";
    public const string PlacementTargetGeneratedRoom = "BF5008";
    public const string PreviewTargetInvalid = "BF5009";
}

public enum CeilingMode
{
    OpenAir,
    Enclosed,
    Mixed,
}

public enum GeneratedRoomKind
{
    None,
    Procedural,
    Hybrid,
}

public readonly record struct RoomRegion(int X, int Y, int Width, int Height)
{
    public int Right => X + Width - 1;
    public int Bottom => Y + Height - 1;

    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;

    public static RoomRegion Cell(int x, int y) => new(x, y, 1, 1);

    public static RoomRegion FromInclusive(int x0, int y0, int x1, int y1) => new(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
}

public sealed record RoomGeneration
{
    public int MinWidth { get; init; } = 40;
    public int MaxWidth { get; init; } = 56;
    public int MinHeight { get; init; } = 24;
    public int MaxHeight { get; init; } = 32;

    public double HorizontalBias { get; init; } = 0;
    public double VerticalBias { get; init; } = 0;

    public int MinDoorFloorRow { get; init; } = 10;
    public int MaxDoorFloorRow { get; init; } = 20;
    public int MaxDoorElevationDelta { get; init; } = 6;

    public CeilingMode CeilingMode { get; init; } = CeilingMode.OpenAir;

    public int MinPlatforms { get; init; } = 1;
    public int MaxPlatforms { get; init; } = 3;
    public int MinPlatformLength { get; init; } = 4;
    public int MaxPlatformLength { get; init; } = 9;
    public int MinPlatformElevation { get; init; } = 3;
    public int MaxPlatformElevation { get; init; } = 9;

    public int MinGaps { get; init; } = 0;
    public int MaxGaps { get; init; } = 2;
    public int MinGapWidth { get; init; } = 1;
    public int MaxGapWidth { get; init; } = 2;

    public double SolidDensity { get; init; } = 0.35;
    public double GeometryDensity { get; init; } = 0.5;

    public bool AllowStairs { get; init; } = true;
    public bool AllowLadders { get; init; } = false;
    public bool AllowVerticalRoutes { get; init; } = true;

    /// <summary>
    /// When true (default) generated candidates must pass the RoomRules door-to-door and return-route
    /// walk proof; when false the generator only checks structural rules (full validation still applies
    /// when the biome is validated).
    /// </summary>
    public bool RequireReachableExit { get; init; } = true;

    public int Variants { get; init; } = 3;
    public string? Salt { get; init; }
    public int MaxAttempts { get; init; } = 32;
}

public sealed record HybridRoomGeneration
{
    public double Variation { get; init; } = 0.5;
    public int Variants { get; init; } = 3;
    public int MinFeatures { get; init; } = 0;
    public int MaxFeatures { get; init; } = 4;
    public int MinPlatformLength { get; init; } = 3;
    public int MaxPlatformLength { get; init; } = 8;
    public bool AllowPlatforms { get; init; } = true;
    public bool AllowFloorBumps { get; init; } = true;
    public string? Salt { get; init; }
    public int MaxAttempts { get; init; } = 32;

    public IReadOnlyList<RoomRegion> FixedGeometry { get; init; } = [];
    public IReadOnlyList<RoomRegion> ReservedEmpty { get; init; } = [];
    public IReadOnlyList<RoomRegion> Procedural { get; init; } = [];
    public IReadOnlyList<RoomRegion> ProtectedLandmarks { get; init; } = [];
    public IReadOnlyList<RoomRegion> MandatoryAccessPoints { get; init; } = [];
    public IReadOnlyList<RoomRegion> CandidateObjectPlacement { get; init; } = [];
    public IReadOnlyList<RoomRegion> Excluded { get; init; } = [];
}

public sealed record ProceduralRoomDefinition(string Name, RoomGeneration Generation);

public sealed record HybridRoomDefinition(string Name, string TemplatePath, HybridRoomGeneration Generation);

public sealed class GeneratedRoomResult
{
    public required RoomTemplate Template { get; init; }
    public required int VariantIndex { get; init; }
    public required int Seed { get; init; }
    public required int Attempts { get; init; }
    public IReadOnlyList<RoomRegion> ObjectPlacementRegions { get; init; } = [];
}

public sealed record ProceduralGenerationOutcome(bool Success, GeneratedRoomResult? Result, ValidationReport Report, int Attempts, int Seed);

internal sealed record RoomVariantMetadata(
    int VariantIndex,
    GeneratedRoomKind Kind,
    string LogicalName,
    int Seed,
    IReadOnlyList<RoomRegion>? CandidatePlacementRegions = null);

internal static class RoomGenerationRules
{
    public static bool Validate(RoomGeneration g, string path, ValidationReport report)
    {
        int before = report.ErrorCount;
        void Error(string message) => report.Error(ProceduralCodes.InvalidRule, path, message);

        if (g is null)
        {
            Error("RoomGeneration is required.");
            return false;
        }
        CheckRange(g.MinWidth, g.MaxWidth, 16, 200, "width", Error);
        CheckRange(g.MinHeight, g.MaxHeight, 16, 200, "height", Error);
        CheckBias(g.HorizontalBias, "HorizontalBias", Error);
        CheckBias(g.VerticalBias, "VerticalBias", Error);
        CheckRange(g.MinDoorFloorRow, g.MaxDoorFloorRow, 5, 199, "door floor row", Error);
        if (g.MaxDoorElevationDelta is < 0 or > 32)
            Error($"MaxDoorElevationDelta must be between 0 and 32 (got {g.MaxDoorElevationDelta}).");
        if (!Enum.IsDefined(g.CeilingMode))
            Error($"CeilingMode '{g.CeilingMode}' is not supported.");
        CheckRange(g.MinPlatforms, g.MaxPlatforms, 0, 16, "platform count", Error);
        if (g.MaxPlatforms > 12 || g.MinPlatforms > 12)
            Error("Platform counts must be at most 12.");
        CheckRange(g.MinPlatformLength, g.MaxPlatformLength, 2, 40, "platform length", Error);
        CheckRange(g.MinPlatformElevation, g.MaxPlatformElevation, 2, 32, "platform elevation", Error);
        if (g.MinPlatformElevation > 4)
            Error($"MinPlatformElevation must be between 2 and 4 (got {g.MinPlatformElevation}); the walk model reaches at most 4 rows up per jump and a thin platform one row above stone is rejected, so higher routes need stacked platforms.");
        CheckRange(g.MinGaps, g.MaxGaps, 0, 8, "gap count", Error);
        if (g.MaxGaps > 6 || g.MinGaps > 6) Error("Gap counts must be at most 6.");
        CheckRange(g.MinGapWidth, g.MaxGapWidth, 1, 4, "gap width", Error);
        CheckUnit(g.SolidDensity, "SolidDensity", Error);
        CheckUnit(g.GeometryDensity, "GeometryDensity", Error);
        if (g.Variants is < 1 or > 16)
            Error($"Variants must be between 1 and 16 (got {g.Variants}).");
        if (g.MaxAttempts is < 1 or > 256)
            Error($"MaxAttempts must be between 1 and 256 (got {g.MaxAttempts}).");
        if (g.Salt is { Length: > 64 })
            Error($"Salt must be at most 64 characters (got {g.Salt.Length}).");

        if (report.ErrorCount == before)
        {
            int maxCeiling = g.CeilingMode == CeilingMode.OpenAir ? 0 : 1 + (int)Math.Round(Math.Clamp(g.SolidDensity, 0, 1));
            int minFloor = Math.Max(5, Math.Max(g.MinDoorFloorRow, maxCeiling + 6));
            if (g.MaxDoorFloorRow < minFloor)
                Error($"MaxDoorFloorRow {g.MaxDoorFloorRow} is smaller than the required floor row {minFloor} (MinDoorFloorRow {g.MinDoorFloorRow}, ceiling rows {maxCeiling} plus 5-cell doorway and headroom).");
            else if (g.MaxHeight < minFloor + 2)
                Error($"MaxHeight {g.MaxHeight} cannot fit floor row {minFloor} with the required rows below (need at least {minFloor + 2}).");
            else if (g.MaxWidth < 16)
                Error("MaxWidth is too small for a room.");
        }
        return report.ErrorCount == before;
    }

    public static bool Validate(HybridRoomGeneration g, string path, ValidationReport report)
    {
        int before = report.ErrorCount;
        void Error(string message) => report.Error(ProceduralCodes.InvalidRule, path, message);

        if (g is null)
        {
            Error("HybridRoomGeneration is required.");
            return false;
        }
        CheckUnit(g.Variation, "Variation", Error);
        if (g.Variants is < 1 or > 16)
            Error($"Variants must be between 1 and 16 (got {g.Variants}).");
        CheckRange(g.MinFeatures, g.MaxFeatures, 0, 32, "feature count", Error);
        if (g.MinFeatures > 16 || g.MaxFeatures > 16)
            Error("Feature counts must be at most 16.");
        CheckRange(g.MinPlatformLength, g.MaxPlatformLength, 2, 20, "platform length", Error);
        if (g.MaxPlatformLength > 32) Error("Platform length must be at most 32.");
        if (g.MaxAttempts is < 1 or > 256)
            Error($"MaxAttempts must be between 1 and 256 (got {g.MaxAttempts}).");
        if (g.Salt is { Length: > 64 })
            Error($"Salt must be at most 64 characters (got {g.Salt.Length}).");
        if (!g.AllowPlatforms && !g.AllowFloorBumps && (g.Variation > 0 || g.MinFeatures > 0))
            Error("At least one of AllowPlatforms or AllowFloorBumps must be true when hybrid variation/features are requested.");
        return report.ErrorCount == before;
    }

    private static void CheckRange(int min, int max, int low, int high, string name, Action<string> error)
    {
        if (min < low || max > high)
            error($"{Name(name)} range {min}..{max} must be inside {low}..{high}.");
        if (min > max)
            error($"{Name(name)} min {min} is greater than max {max}.");
    }

    private static void CheckBias(double value, string name, Action<string> error)
    {
        if (!double.IsFinite(value) || value is < -1 or > 1)
            error($"{name} must be finite and between -1 and 1 (got {value}).");
    }

    private static void CheckUnit(double value, string name, Action<string> error)
    {
        if (!double.IsFinite(value) || value is < 0 or > 1)
            error($"{name} must be finite and between 0 and 1 (got {value}).");
    }

    private static string Name(string name) => char.ToUpperInvariant(name[0]) + name[1..];
}
