namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<NamedTile> tiles = [];
    private readonly List<NamedMaterial> materials = [];
    private readonly List<TileAssignment> tileAssignments = [];
    private readonly List<RoleMaterialBinding> roleMaterials = [];

    public IReadOnlyList<NamedTile> Tiles => tiles;

    public IReadOnlyList<NamedMaterial> Materials => materials;

    public IReadOnlyList<TileAssignment> TileAssignments => tileAssignments;

    public IReadOnlyList<RoleMaterialBinding> RoleMaterials => roleMaterials;

    public bool HasCustomTiles =>
        tiles.Count > 0 || materials.Count > 0 || tileAssignments.Count > 0 || roleMaterials.Count > 0;

    /// <summary>
    /// Declares a single custom tile with its own artwork and collision/role semantics.
    /// Names are 1-32 letters, digits or '_', starting with a letter, and share one namespace
    /// with terrain materials. Asset paths and PNG dimensions are checked by feature validation.
    /// </summary>
    public Biome AddTile(string name, TileDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!PathRules.IsIdentifier(name, 1, 32))
            throw new ArgumentException($"Invalid tile name '{name}': use 1-32 letters, digits or '_', starting with a letter.", nameof(name));
        if (tiles.Any(t => string.Equals(t.Name, name, StringComparison.Ordinal)) ||
            materials.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
            throw new ArgumentException($"A tile or material named '{name}' is already defined.", nameof(name));
        tiles.Add(new NamedTile(name, definition with { Variants = definition.Variants is null ? [] : [.. definition.Variants] }));
        return this;
    }

    /// <summary>
    /// Declares a terrain material: one collision/role semantic with one or more texture tiles
    /// selected deterministically per cell. Materials can be painted, filled per room or bound
    /// to a role with <see cref="UseMaterialForRole"/> so every resolved room (including rooms
    /// contributed by other features) receives the material on matching cells.
    /// </summary>
    public Biome AddMaterial(string name, TerrainMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (!PathRules.IsIdentifier(name, 1, 32))
            throw new ArgumentException($"Invalid material name '{name}': use 1-32 letters, digits or '_', starting with a letter.", nameof(name));
        if (tiles.Any(t => string.Equals(t.Name, name, StringComparison.Ordinal)) ||
            materials.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
            throw new ArgumentException($"A tile or material named '{name}' is already defined.", nameof(name));
        materials.Add(new NamedMaterial(name, material with { Textures = material.Textures is null ? [] : [.. material.Textures] }));
        return this;
    }

    /// <summary>Paints a rectangular cell region with a custom tile. Purely visual; collision is never changed.</summary>
    public Biome PaintTile(string room, string tileName, int x, int y, int width = 1, int height = 1) =>
        AddTileAssignment(room, tileName, isMaterial: false, fill: false, x, y, width, height);

    /// <summary>Paints a rectangular cell region with a terrain material. Purely visual; collision is never changed.</summary>
    public Biome PaintMaterial(string room, string materialName, int x, int y, int width = 1, int height = 1) =>
        AddTileAssignment(room, materialName, isMaterial: true, fill: false, x, y, width, height);

    /// <summary>
    /// Fills every cell of a room whose collision semantics match the material's role
    /// (solid stone for Solid/Wall/Ceiling, one-way platforms for Platform, ladders, stairs).
    /// Explicit paint directives take precedence over a fill; fills take precedence over role mappings.
    /// </summary>
    public Biome FillRoomMaterial(string room, string materialName) =>
        AddTileAssignment(room, materialName, isMaterial: true, fill: true, 0, 0, 0, 0);

    /// <summary>
    /// Maps a terrain role to a material for every resolved room. A material's role must match the
    /// mapped role exactly. Explicit fills and paint directives override this default per cell.
    /// </summary>
    public Biome UseMaterialForRole(TileRole role, string materialName)
    {
        if (!Enum.IsDefined(role))
            throw new ArgumentException($"Unknown tile role '{role}'.", nameof(role));
        if (string.IsNullOrWhiteSpace(materialName))
            throw new ArgumentException("Material name is required.", nameof(materialName));
        roleMaterials.RemoveAll(b => b.Role == role);
        roleMaterials.Add(new RoleMaterialBinding(role, materialName));
        return this;
    }

    private Biome AddTileAssignment(string room, string target, bool isMaterial, bool fill, int x, int y, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(room))
            throw new ArgumentException("Room name is required.", nameof(room));
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException(isMaterial ? "Material name is required." : "Tile name is required.", nameof(target));
        if (!fill)
        {
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width), "Paint width must be at least 1 cell.");
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height), "Paint height must be at least 1 cell.");
        }
        tileAssignments.Add(new TileAssignment(room, target, isMaterial, fill, x, y, width, height));
        return this;
    }
}
