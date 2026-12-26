namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<EncounterDefinition> encounters = [];

    public IReadOnlyList<EncounterDefinition> Encounters => encounters;

    /// <summary>
    /// Adds a declarative encounter definition (extension-point data; no native boss/gate wiring).
    /// Room roles may name authored rooms, concrete generated variant names or logical generated
    /// rooms; logical names expand to every resolved variant in emitted metadata.
    /// </summary>
    public Biome AddEncounter(EncounterDefinition encounter)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        encounters.Add(encounter);
        return this;
    }
}
