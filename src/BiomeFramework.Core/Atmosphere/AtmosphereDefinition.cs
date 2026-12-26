namespace BiomeFramework;

public enum AtmosphereKind
{
    Rain,
    Snow,
    Dust,
    Fog,
    Mist,
}

public enum AtmosphereZone
{
    Everywhere,
    Indoors,
    Outdoors,
}

public sealed class AtmosphereLight
{
    public required string Room { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Radius { get; init; } = 128;
    public string Color { get; init; } = "#FFE0A0";
    public double Alpha { get; init; } = 0.7;
    public double Pulse { get; init; } = 0.12;
    public string Depth { get; init; } = "room";
}

public sealed class AmbientSoundDefinition
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public string? Room { get; init; }
    public AtmosphereZone Zone { get; init; } = AtmosphereZone.Everywhere;
    public bool Loop { get; init; } = true;
    public double Volume { get; init; } = 0.6;
}

public class AtmosphereDefinition
{
    public AtmosphereDefinition() { }

    protected AtmosphereDefinition(AtmosphereKind kind) => Kind = kind;

    public string? Name { get; init; }
    public AtmosphereKind Kind { get; init; } = AtmosphereKind.Rain;
    public IReadOnlyList<string> Rooms { get; init; } = [];
    public AtmosphereZone Zone { get; init; } = AtmosphereZone.Everywhere;
    public double Intensity { get; init; } = 0.5;
    public string? Sprite { get; init; }
    public double Wind { get; init; }
    public double Speed { get; init; } = 1;
    public double HeightStart { get; init; }
    public double HeightEnd { get; init; } = 1;
    public double HeightFade { get; init; } = 0.15;
    public double TransitionSeconds { get; init; } = 1.5;
    public string? AmbientColor { get; init; }
    public double AmbientAlpha { get; init; }
    public IReadOnlyList<AtmosphereLight> Lights { get; init; } = [];
    public string? MusicIntro { get; init; }
    public string? MusicLoop { get; init; }
    public IReadOnlyList<AmbientSoundDefinition> AmbientSounds { get; init; } = [];
}

public sealed class RainAtmosphere : AtmosphereDefinition
{
    public RainAtmosphere() : base(AtmosphereKind.Rain) { }
}

public sealed class SnowAtmosphere : AtmosphereDefinition
{
    public SnowAtmosphere() : base(AtmosphereKind.Snow) { }
}

public sealed class DustAtmosphere : AtmosphereDefinition
{
    public DustAtmosphere() : base(AtmosphereKind.Dust) { }
}

public sealed class FogAtmosphere : AtmosphereDefinition
{
    public FogAtmosphere() : base(AtmosphereKind.Fog) { }
}

public sealed class MistAtmosphere : AtmosphereDefinition
{
    public MistAtmosphere() : base(AtmosphereKind.Mist) { }
}

public static class AtmosphereDefaults
{
    public const int MaxDefinitions = 8;
    public const int MaxTotalParticles = 256;
    public const int MaxLights = 32;
    public const int MaxAmbientSounds = 8;
    public const int MaxParticleSpriteSize = 256;
    public const int GlowSize = 64;
    public const int TintSize = 8;
    public const int MaxGlowRadius = 512;
    public const long MaxAudioBytes = 32L * 1024 * 1024;

    public static int ParticleCount(AtmosphereKind kind, double intensity)
    {
        intensity = Math.Clamp(intensity, 0, 1);
        (int Min, int Max) bounds = kind switch
        {
            AtmosphereKind.Rain => (8, 56),
            AtmosphereKind.Snow => (6, 48),
            AtmosphereKind.Dust => (4, 32),
            AtmosphereKind.Fog => (2, 10),
            AtmosphereKind.Mist => (3, 14),
            _ => (4, 32),
        };
        return Math.Clamp((int)Math.Round(bounds.Min + (bounds.Max - bounds.Min) * intensity, MidpointRounding.AwayFromZero), bounds.Min, bounds.Max);
    }

    public static double BaseOpacity(AtmosphereKind kind) => kind switch
    {
        AtmosphereKind.Rain => 0.72,
        AtmosphereKind.Snow => 0.85,
        AtmosphereKind.Dust => 0.60,
        AtmosphereKind.Fog => 0.22,
        AtmosphereKind.Mist => 0.30,
        _ => 0.70,
    };

    public static double BaseScale(AtmosphereKind kind) => kind switch
    {
        AtmosphereKind.Fog => 3.0,
        AtmosphereKind.Mist => 2.5,
        _ => 1.0,
    };
}
