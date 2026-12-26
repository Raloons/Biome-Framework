using System.Text;

namespace BiomeFramework.TileSupport;

internal static class TileRules
{
    public const int Cell = 24;
    public const int MaxChunkCells = 64;
    public const int MaxPictureCount = 64;

    public static string CollisionName(TileCollision collision) => collision switch
    {
        TileCollision.None => "none",
        TileCollision.Solid => "solid",
        TileCollision.OneWay => "oneway",
        _ => collision.ToString().ToLowerInvariant(),
    };

    public static string LayerName(TileLayer layer) => layer switch
    {
        TileLayer.Background => "background",
        TileLayer.Terrain => "terrain",
        TileLayer.Foreground => "foreground",
        _ => layer.ToString().ToLowerInvariant(),
    };

    public static string RoleName(TileRole role) => role switch
    {
        TileRole.Background => "background",
        TileRole.Foreground => "foreground",
        TileRole.Decorative => "decorative",
        TileRole.Platform => "platform",
        TileRole.Ceiling => "ceiling",
        TileRole.Stairs => "stairs",
        TileRole.Ladder => "ladder",
        TileRole.Solid => "solid",
        TileRole.Wall => "wall",
        _ => role.ToString().ToLowerInvariant(),
    };

    public static TileLayer DefaultLayer(TileRole role) => role switch
    {
        TileRole.Background => TileLayer.Background,
        TileRole.Foreground => TileLayer.Foreground,
        _ => TileLayer.Terrain,
    };

    public static TileLayer EffectiveLayer(TileLayer? layer, TileRole role) => layer ?? DefaultLayer(role);

    public static TileCollision RequiredCollision(TileRole role) => role switch
    {
        TileRole.Solid or TileRole.Wall or TileRole.Ceiling or TileRole.Stairs => TileCollision.Solid,
        TileRole.Platform => TileCollision.OneWay,
        _ => TileCollision.None,
    };

    public static bool LayerAllowsRole(TileLayer layer, TileRole role) => layer switch
    {
        TileLayer.Terrain => role is TileRole.Solid or TileRole.Wall or TileRole.Ceiling or TileRole.Stairs or
            TileRole.Platform or TileRole.Ladder or TileRole.Decorative,
        TileLayer.Background => role is TileRole.Background or TileRole.Decorative,
        TileLayer.Foreground => role is TileRole.Foreground or TileRole.Decorative,
        _ => false,
    };

    public static bool IsFillableRole(TileRole role) =>
        role is TileRole.Solid or TileRole.Wall or TileRole.Ceiling or TileRole.Stairs or TileRole.Platform or TileRole.Ladder;

    public static bool CellMatchesRole(ResolvedRoom room, int x, int y, TileRole role)
    {
        int cell = room.Collision[y * room.Width + x];
        return role switch
        {
            TileRole.Solid or TileRole.Wall or TileRole.Ceiling => cell == 1,
            TileRole.Platform => cell == 2,
            TileRole.Ladder => cell == 3,
            TileRole.Stairs => cell is 6 or 7,
            _ => true,
        };
    }

    public static string CellDescription(int cell) => cell switch
    {
        0 => "air",
        1 => "solid stone",
        2 => "one-way platform",
        3 => "ladder",
        6 => "stairs (right)",
        7 => "stairs (left)",
        _ => $"collision {cell}",
    };

    public static string RequiredCellDescription(TileRole role) => role switch
    {
        TileRole.Solid or TileRole.Wall or TileRole.Ceiling => "solid stone (collision 1)",
        TileRole.Platform => "a one-way platform (collision 2)",
        TileRole.Ladder => "a ladder cell (collision 3)",
        TileRole.Stairs => "a stair cell (collision 6 or 7)",
        _ => "any cell",
    };

    public static string PlanDepth(TileLayer layer) => layer switch
    {
        TileLayer.Background => "room",
        TileLayer.Terrain => "over",
        TileLayer.Foreground => "front",
        _ => "over",
    };

    public static string[] Textures(TileDefinition definition) =>
        definition.Variants is null || definition.Variants.Count == 0
            ? [definition.Texture]
            : [definition.Texture, .. definition.Variants];

    public static string[] Textures(TerrainMaterial material) =>
        material.Textures is null ? [] : [.. material.Textures];

    public static TileVisual ToVisual(NamedTile tile) => new(
        tile.Name,
        IsMaterial: false,
        tile.Definition.Collision,
        tile.Definition.Role,
        EffectiveLayer(tile.Definition.Layer, tile.Definition.Role),
        tile.Definition.AutoSelectEdges,
        tile.Definition.Size,
        tile.Definition.RenderDepth,
        Textures(tile.Definition));

    public static TileVisual ToVisual(NamedMaterial material) => new(
        material.Name,
        IsMaterial: true,
        material.Material.Collision,
        material.Material.Role,
        EffectiveLayer(material.Material.Layer, material.Material.Role),
        material.Material.AutoSelectEdges,
        material.Material.Size,
        material.Material.RenderDepth,
        Textures(material.Material));

    public static string Key(TileVisual visual) => (visual.IsMaterial ? "m:" : "t:") + visual.Name;

    public static uint StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            unchecked
            {
                hash ^= b;
                hash *= 16777619;
            }
        }
        return hash;
    }

    public static string FileName(string roomName, string roomId, TileLayer layer, int index)
    {
        string stem = PathRules.SafeFileStem(roomName) ?? "room";
        uint hash = StableHash(roomId + "|" + roomName);
        return $"tile-{stem}-{hash:x8}-{LayerName(layer)}-{index}.png";
    }
}

internal sealed record TileVisual(
    string Name,
    bool IsMaterial,
    TileCollision Collision,
    TileRole Role,
    TileLayer Layer,
    bool AutoSelectEdges,
    int Size,
    int RenderDepth,
    string[] Textures);
