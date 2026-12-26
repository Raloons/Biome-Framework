namespace BiomeFramework;

public enum TileCollision
{
    None,
    Solid,
    OneWay,
}

public enum TileLayer
{
    Background,
    Terrain,
    Foreground,
}

public enum TileRole
{
    Solid,
    Platform,
    Wall,
    Ceiling,
    Stairs,
    Ladder,
    Decorative,
    Background,
    Foreground,
}

public static class TileValidationCodes
{
    public const string InvalidName = "BF5101";
    public const string DuplicateName = "BF5102";
    public const string InvalidTexture = "BF5103";
    public const string InvalidDefinition = "BF5104";
    public const string UnknownTarget = "BF5105";
    public const string UnknownRoom = "BF5106";
    public const string InvalidAssignment = "BF5107";
    public const string CollisionMismatch = "BF5108";
    public const string TooManyPictures = "BF5109";
}

public sealed record TileDefinition
{
    public string Texture { get; init; } = "";
    public TileCollision Collision { get; init; } = TileCollision.Solid;
    public TileRole Role { get; init; } = TileRole.Solid;
    public TileLayer? Layer { get; init; }
    public bool AutoSelectEdges { get; init; }
    public IReadOnlyList<string> Variants { get; init; } = [];
    public int Size { get; init; } = 24;
    public int RenderDepth { get; init; }
}

public sealed record TerrainMaterial
{
    public IReadOnlyList<string> Textures { get; init; } = [];
    public TileCollision Collision { get; init; } = TileCollision.Solid;
    public TileRole Role { get; init; } = TileRole.Solid;
    public TileLayer? Layer { get; init; }
    public bool AutoSelectEdges { get; init; }
    public int Size { get; init; } = 24;
    public int RenderDepth { get; init; }
}

public sealed record NamedTile(string Name, TileDefinition Definition);
public sealed record NamedMaterial(string Name, TerrainMaterial Material);

public sealed record TileAssignment(string Room, string Target, bool IsMaterial, bool Fill, int X, int Y, int Width, int Height);

public sealed record RoleMaterialBinding(TileRole Role, string MaterialName);
