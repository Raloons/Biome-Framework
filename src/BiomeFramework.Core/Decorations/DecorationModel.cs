using System.Globalization;

namespace BiomeFramework;

public static class DecorationCodes
{
    public const string DefinitionInvalid = "BF5301";
    public const string AssetInvalid = "BF5302";
    public const string TransformInvalid = "BF5303";
    public const string RuleInvalid = "BF5304";
    public const string RuleUnsatisfied = "BF5305";
    public const string CapacityExceeded = "BF5306";
    public const string PlacementInvalid = "BF5307";
    public const string ObjectTypeInvalid = "BF5308";
    public const string ExaminableInvalid = "BF5309";
    public const string MetadataOnlyObject = "BF5310";
    public const string RegionInvalid = "BF5311";
    public const string CapacityLimited = "BF5312";
}

public enum DecorationRenderKind
{
    Still,
    Animated,
}

[Flags]
public enum DecorationAnchors
{
    None = 0,
    Floor = 1,
    Platform = 2,
    Ceiling = 4,
    Wall = 8,
    Corner = 16,
    Point = 32,
    Default = Floor,
    All = Floor | Platform | Ceiling | Wall | Corner,
}

public enum DecorationAnchorOrientation
{
    AsAuthored,
    /// <summary>
    /// Bake an extra mirror so wall/corner artwork has one canonical orientation: wall on the west
    /// side (artwork extends to the right of the wall) is canonical; an east wall is mirrored
    /// horizontally. Ceiling anchors and ceiling corners are mirrored vertically. Combined with
    /// definition FlipX/FlipY by XOR; transforms are baked into the generated PNG asset.
    /// </summary>
    AutoFlip,
}

/// <summary>
/// Native wiring available to a decoration object type. Only <see cref="Examinable"/> emits a
/// real, validated native room marker (<c>Examinable</c> with customId/xr/yr properties).
/// <see cref="MetadataOnly"/> is an explicit extension point for external mods: it is recorded in
/// plan/generation metadata and is never emitted as a marker or advertised as native-playable.
/// </summary>
public enum DecorationObjectInteraction
{
    None,
    Examinable,
    MetadataOnly,
}

public sealed record DecorationVariant(string File, double Weight = 1);

/// <summary>
/// Optional glow/light emission for a decoration. The glow PNG is emitted as a second plan picture
/// (drawn behind the decoration) and uses the existing picture alpha/pulse light curve. Radius is
/// metadata only: the runtime picture pipeline has no radius binding.
/// </summary>
public sealed record DecorationLight(
    string GlowFile,
    double Alpha = 0.8,
    double Pulse = 0.1,
    double Radius = 64,
    int OffsetX = 0,
    int OffsetY = 0,
    string? Depth = null);

public sealed record DecorationDefinition
{
    public string Name { get; init; } = "";
    public IReadOnlyList<DecorationVariant> Variants { get; init; } = [];
    public DecorationRenderKind Kind { get; init; } = DecorationRenderKind.Still;
    public double Rotation { get; init; }
    public double Scale { get; init; } = 1;
    public bool FlipX { get; init; }
    public bool FlipY { get; init; }
    public double Opacity { get; init; } = 1;
    public string? Tint { get; init; }
    public string Depth { get; init; } = "room";
    public DecorationLight? Light { get; init; }
}

public sealed record DecorationObjectType
{
    public string Name { get; init; } = "";
    public DecorationObjectInteraction Interaction { get; init; } = DecorationObjectInteraction.None;
    public string? TextId { get; init; }
    public double Xr { get; init; } = 0.5;
    public double Yr { get; init; }
    public string? Note { get; init; }

    public static DecorationObjectType Examinable(string name, string textId, double xr = 0.5, double yr = 0) =>
        new() { Name = name, Interaction = DecorationObjectInteraction.Examinable, TextId = textId, Xr = xr, Yr = yr };

    public static DecorationObjectType MetadataOnly(string name, string? note = null) =>
        new() { Name = name, Interaction = DecorationObjectInteraction.MetadataOnly, Note = note };
}

public static class DecorationObjectTypes
{
    public static IReadOnlyList<DecorationObjectInteraction> NativeInteractions { get; } = [DecorationObjectInteraction.Examinable];

    public static bool IsNativePlayable(DecorationObjectInteraction interaction) =>
        interaction == DecorationObjectInteraction.Examinable;

    public const string MetadataOnlyNotice =
        "MetadataOnly object types produce plan metadata only and are not native-playable without an external runtime mod that implements them.";
}

public sealed record DecorationRule
{
    public string Name { get; init; } = "";
    public string Decoration { get; init; } = "";
    public IReadOnlyList<string> Rooms { get; init; } = [];
    public IReadOnlyList<string> ExcludeRooms { get; init; } = [];
    public DecorationAnchors Anchors { get; init; } = DecorationAnchors.Floor;
    public DecorationAnchorOrientation Orientation { get; init; } = DecorationAnchorOrientation.AsAuthored;
    public IReadOnlyList<string> EligibleRegions { get; init; } = [];
    public IReadOnlyList<string> ExcludedRegions { get; init; } = [];
    public bool AvoidEntrances { get; init; } = true;
    public int EntranceMargin { get; init; } = 1;
    public bool AvoidMarkers { get; init; } = true;
    public int MarkerMargin { get; init; }
    public int? CountPerRoom { get; init; }
    public int MinPerRoom { get; init; }
    public int? MaxPerRoom { get; init; } = 1;
    public int? MaxPerBiome { get; init; }
    public int MinPerBiome { get; init; }
    public int SpacingCells { get; init; }
    public bool Repeat { get; init; } = true;
    public bool Required { get; init; }
    public int PointX { get; init; }
    public int PointY { get; init; }
    public string? ObjectType { get; init; }
}

public sealed record DecorationExplicitPlacement(string Room, string Decoration, int X, int Y, string? ObjectType = null);

public sealed record DecorationRegionDefinition(string Name, string Room, int X, int Y, int Width, int Height);

internal static class DecorationFormat
{
    public static string Coordinate(double value)
    {
        if (value == 0) value = 0;
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
