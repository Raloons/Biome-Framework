namespace BiomeFramework;

public sealed partial class Biome
{
    /// <summary>
    /// Optional guarded gameplay properties. Null (the default) disables the gameplay extension.
    /// The base framework validates and publishes these values but does not enforce native
    /// movement, gravity, friction or damage behaviour; see <see cref="GameplayLifecycle"/>.
    /// </summary>
    public GameplayProperties? Gameplay { get; set; }

    /// <summary>
    /// Sets the optional gameplay properties (extension-point data; base runtime does not enforce them).
    /// Coordinate regions must target authored rooms or concrete generated variant names.
    /// </summary>
    public Biome AddGameplay(GameplayProperties properties)
    {
        Gameplay = properties ?? throw new ArgumentNullException(nameof(properties));
        return this;
    }
}
