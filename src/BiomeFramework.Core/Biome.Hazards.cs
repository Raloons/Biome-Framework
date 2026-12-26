namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<HazardPlacement> hazardPlacements = [];
    private readonly List<HazardRule> hazardRules = [];

    internal HazardResolution? ResolvedHazards { get; set; }

    public IReadOnlyList<HazardPlacement> Hazards => hazardPlacements;

    public IReadOnlyList<HazardRule> HazardRules => hazardRules;

    /// <summary>
    /// Adds an explicit native hazard marker. Coordinates and size are in room cells and must be
    /// validated against the room geometry, door/ladder/stair/lift/marker clearances and marker caps.
    /// Target an authored room or a concrete generated variant name (for example <c>Combat__v1</c>);
    /// coordinate-fixed placements on a logical generated room are rejected because variants differ.
    /// </summary>
    public Biome AddHazard(
        string room,
        HazardType type,
        int x,
        int y,
        int width = 1,
        int height = 1,
        HazardSurface surface = HazardSurface.Floor)
    {
        hazardPlacements.Add(new HazardPlacement(room ?? "", type, x, y, width, height, surface));
        return this;
    }

    /// <summary>
    /// Adds a declarative procedural hazard rule. Rules are resolved deterministically during
    /// validation/build; invalid rules are reported with BF5201-BF5299 codes. Rules without
    /// Bounds/Regions targeting a logical generated room expand to every resolved variant; rules
    /// with coordinate bounds/regions must target an authored room or concrete variant name.
    /// </summary>
    public Biome AddHazardRule(HazardRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        hazardRules.Add(rule.Regions is null ? rule : rule with { Regions = rule.Regions.ToArray() });
        return this;
    }
}
