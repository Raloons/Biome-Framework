using System.Runtime.CompilerServices;

namespace BiomeFramework.Routing;

/// <summary>
/// Optional SDK feature entry for route validation/artifacts. It is a strict no-op when a biome has
/// no route declarations and no room weights, keeping all legacy biome output byte-identical.
/// </summary>
internal sealed class RouteFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "routes";

    public void Validate(BiomeValidationContext context)
    {
        if (!context.Biome.HasRouteConfiguration) return;
        var report = RoutePlanner.Validate(context.Biome);
        foreach (var issue in report.Issues) context.Report.Add(issue);
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (!biome.HasRouteConfiguration) return;
        var planExtension = RoutePlanner.BuildPlanExtension(biome);
        var generationExtension = RoutePlanner.BuildGenerationExtension(biome);
        if (planExtension is not null) context.AddPlanExtension("routes", planExtension);
        if (generationExtension is not null) context.AddGenerationExtension("routes", generationExtension);
    }
}

internal static class RouteFeatureRegistration
{
#pragma warning disable CA2255 // SDK feature registration is intentionally module-initialized.
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new RouteFeature());
#pragma warning restore CA2255
}
