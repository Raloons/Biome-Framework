namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<AtmosphereDefinition> atmospheres = [];

    public IReadOnlyList<AtmosphereDefinition> Atmospheres => atmospheres;

    /// <summary>
    /// Adds an atmosphere layer (rain, snow, dust, fog or mist preset, or a custom
    /// <see cref="AtmosphereDefinition"/>). When <see cref="AtmosphereDefinition.MusicIntro"/> or
    /// <see cref="AtmosphereDefinition.MusicLoop"/> is supplied, the corresponding music path on
    /// this biome is pointed at the file staged into the environment pak (validated before build).
    /// </summary>
    public Biome AddAtmosphere(AtmosphereDefinition atmosphere)
    {
        ArgumentNullException.ThrowIfNull(atmosphere);
        atmospheres.Add(atmosphere);
        if (atmosphere.MusicIntro is not null)
            MusicIntro = AtmospherePackaging.PackagedMusicPath(Id, "intro", atmosphere.MusicIntro);
        if (atmosphere.MusicLoop is not null)
            MusicLoop = AtmospherePackaging.PackagedMusicPath(Id, "loop", atmosphere.MusicLoop);
        return this;
    }
}
