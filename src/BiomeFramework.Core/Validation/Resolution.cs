using BiomeFramework.Imaging;

namespace BiomeFramework;

public sealed class ResolvedLayer
{
    public required string File { get; init; }
    public required string SourcePath { get; init; }
    public required PngImage Image { get; init; }
    public required byte[] Bytes { get; init; }
    public required double RateX { get; init; }
    public required double RateY { get; init; }
    public required int Ground { get; init; }
    public required double At { get; init; }
    public required double Drift { get; init; }
}

public sealed class ResolvedPicture
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public required string SourcePath { get; init; }
    public required PngImage Image { get; init; }
    public required byte[] Bytes { get; init; }
}

public sealed class ResolvedMoving
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public required string SourcePath { get; init; }
    public required PngImage Image { get; init; }
    public required byte[] Bytes { get; init; }
    public required int FrameWidth { get; init; }
    public required int FrameHeight { get; init; }
    public required int Steps { get; init; }
    public required int Across { get; init; }
    public required double PerSecond { get; init; }
}

public sealed class ResolvedDrop
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public required string SourcePath { get; init; }
    public required PngImage Image { get; init; }
    public required byte[] Bytes { get; init; }
}

public sealed class ResolvedMarker
{
    public required string Type { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int W { get; init; }
    public required int H { get; init; }
    public required Dictionary<string, string> Properties { get; init; }
}

public sealed class ResolvedPlacement
{
    public required int X { get; init; }
    public required int Y { get; init; }
    public required string Depth { get; init; }
    public double Rate { get; init; } = 1;
    public double Size { get; init; } = 1;
    public double Alpha { get; init; } = 1;
    public double Pulse { get; init; }
    public ResolvedPicture? Picture { get; init; }
    public ResolvedMoving? Moving { get; init; }
    public ResolvedDrop? Drop { get; init; }
    public int Wide { get; init; }
    public int Fall { get; init; }
    public int Count { get; init; }
    public double Seconds { get; init; }
}

public sealed class ResolvedRoom
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public required string TemplatePath { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int West { get; init; }
    public required int East { get; init; }
    public required int[] Collision { get; init; }
    public required int[] Link { get; init; }
    public required int[]? Mass { get; init; }
    public required (int X0, int Y0, int X1, int Y1)[] Indoors { get; init; }
    public required ResolvedMarker[] Markers { get; set; }
    public List<ResolvedPlacement> Pictures { get; } = [];
    public List<ResolvedPlacement> Moving { get; } = [];
    public List<ResolvedPlacement> Drops { get; } = [];
    public int VariantIndex { get; init; } = -1;
    public GeneratedRoomKind GeneratedKind { get; init; }
    public string? LogicalRoomName { get; init; }
    public int GenerationSeed { get; init; }
    public IReadOnlyList<RoomRegion> CandidatePlacementRegions { get; init; } = [];
    public int At(int x, int y) => Collision[y * Width + x];
}

public sealed record ResolvedGeneratedRoomVariant(
    int Index,
    string Name,
    string Id,
    int Seed,
    IReadOnlyList<RoomRegion> CandidatePlacementRegions);

public sealed record ResolvedGeneratedRoom(
    string LogicalName,
    string LogicalId,
    GeneratedRoomKind Kind,
    IReadOnlyList<ResolvedGeneratedRoomVariant> Variants);

public sealed class ResolvedBiome
{
    public required Biome Biome { get; init; }
    public required string ProjectRoot { get; init; }
    public required PngImage FloorPattern { get; init; }
    public required ArtPalette Palette { get; init; }
    public required string SkyFile { get; init; }
    public required PngImage SkyImage { get; init; }
    public required byte[] SkyBytes { get; init; }
    public required List<ResolvedLayer> Layers { get; init; }
    public required Dictionary<string, ResolvedPicture> Pictures { get; init; }
    public required Dictionary<string, ResolvedMoving> Moving { get; init; }
    public required Dictionary<string, ResolvedDrop> Drops { get; init; }
    public required List<ResolvedRoom> Rooms { get; init; }
    public required Dictionary<string, ResolvedRoom> RoomByName { get; init; }
    public Dictionary<string, string[]> RoomVariants { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<ResolvedGeneratedRoom> GeneratedRooms { get; init; } = [];
    public long Variety { get; set; }
    public double CrowdEstimate { get; set; }
    public EnemyCatalogFile? EnemyCatalog { get; set; }
    public EnemyEstimate? EnemyEstimate { get; set; }
    public double CrowdPerRoom => Rooms.Count == 0 ? 0 : CrowdEstimate / Rooms.Count;

    public string PlanFile(string outputName) => Biome.PicturesFolder + outputName;
}

public sealed record ResolveResult(ValidationReport Report, ResolvedBiome? Resolved);

public static class BiomeValidator
{
    public static ValidationReport Validate(Biome biome, string projectRoot) => BiomeResolver.Resolve(biome, projectRoot).Report;
}
