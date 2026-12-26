namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<DecorationDefinition> decorations = [];
    private readonly List<DecorationRule> decorationRules = [];
    private readonly List<DecorationExplicitPlacement> decorationPlacements = [];
    private readonly List<DecorationObjectType> decorationObjectTypes = [];
    private readonly List<DecorationRegionDefinition> decorationRegions = [];

    public IReadOnlyList<DecorationDefinition> Decorations => decorations;
    public IReadOnlyList<DecorationRule> DecorationRules => decorationRules;
    public IReadOnlyList<DecorationExplicitPlacement> DecorationPlacements => decorationPlacements;
    public IReadOnlyList<DecorationObjectType> DecorationObjectTypes => decorationObjectTypes;
    public IReadOnlyList<DecorationRegionDefinition> DecorationRegions => decorationRegions;

    public Biome AddDecoration(string name, DecorationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        decorations.Add(definition with { Name = name ?? string.Empty });
        return this;
    }

    /// <summary>Registers a procedural placement rule (applied to all rooms when Rooms is empty).</summary>
    public Biome AddDecorationRule(DecorationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        decorationRules.Add(rule);
        return this;
    }

    /// <summary>
    /// Registers an interactive/environmental object type. Only Examinable emits a native marker;
    /// MetadataOnly is a plan-metadata extension point for external runtime mods.
    /// </summary>
    public Biome AddObjectType(DecorationObjectType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        decorationObjectTypes.Add(type);
        return this;
    }

    /// <summary>Places a decoration explicitly at top-left pixel coordinates (x, y) inside a room.</summary>
    public Biome PlaceDecoration(string room, string decoration, int x, int y, string? objectType = null)
    {
        decorationPlacements.Add(new DecorationExplicitPlacement(room ?? string.Empty, decoration ?? string.Empty, x, y, objectType));
        return this;
    }

    /// <summary>
    /// Registers a named cell rectangle (room coordinates) for rule EligibleRegions/ExcludedRegions.
    /// Built-in geometry regions are always available and cannot be redefined.
    /// </summary>
    public Biome AddDecorationRegion(string name, string room, int x, int y, int width, int height)
    {
        decorationRegions.Add(new DecorationRegionDefinition(name ?? string.Empty, room ?? string.Empty, x, y, width, height));
        return this;
    }
}
