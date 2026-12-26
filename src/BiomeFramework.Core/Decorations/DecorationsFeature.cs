using System.Runtime.CompilerServices;

// ModuleInitializer auto-registration is the shared campaign contract for optional features;
// CA2255 is suppressed locally because registration intentionally lives in the Core library.
#pragma warning disable CA2255
namespace BiomeFramework;

internal sealed class DecorationsFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "decorations";

    public void Validate(BiomeValidationContext context) => DecorationEngine.Validate(context);

    public void EmitArtifacts(BiomeArtifactContext context) => DecorationArtifacts.Emit(context);

    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new DecorationsFeature());
}
