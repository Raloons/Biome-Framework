using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

/// <summary>Small probe feature that only acts on the probe biome id, exercising the public feature pipeline.</summary>
internal sealed class FeaturePipelineProbe : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "test.probe";

    public void Validate(BiomeValidationContext context)
    {
        if (context.Biome.Id != "BF_PipelineProbe") return;
        context.Report.Warning("BFPROBE", "feature:test.probe", "probe validation hook ran");
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        if (context.Resolved.Biome.Id != "BF_PipelineProbe") return;
        var image = new PngImage(2, 2);
        image.Fill(200, 100, 50, 255);
        context.PutPlanAsset("probe.png", image.Encode());
        context.AddPlanPicture("A", "probe.png", 0, 0, 2, 2, depth: "front");
        context.AddPlanExtension("probe", new JsonObject { ["answer"] = 42 });
        context.AddGenerationExtension("probe", new JsonObject { ["ok"] = true });
        context.AddLevelField("probeField", "value");
        context.PutText("probe/hello.txt", "hello\n");
    }

    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new FeaturePipelineProbe());
}

public static class FeaturePipelineTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("features: registry is idempotent and ordered by name", () =>
        {
            var probe = new FeaturePipelineProbe();
            BiomeFeatures.Register(probe);
            BiomeFeatures.Register(probe);
            var names = BiomeFeatures.All.Select(f => f.Name).ToArray();
            Check.SequenceEqual(names.OrderBy(n => n, StringComparer.Ordinal), names, "features sorted by name");
            Check.True(names.Contains("test.probe"), "probe registered");
        });

        runner.Case("features: validation and artifact hooks extend validation, plan, generation and level", () =>
        {
            using var probe = new TestProject();
            var probeBiome = new Biome("BF_PipelineProbe")
            {
                DisplayName = "Pipeline Probe",
                FloorPattern = "assets/floor.png",
                Background = "assets/bg.png",
                EnemyCatalog = "data/enemies.json",
            };
            probeBiome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p");
            probeBiome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            probeBiome.AddEnemy("Zombie", minCombatRoomsBefore: 0);

            var compiled = BiomeCompiler.CreateFiles(probeBiome, probe.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            Check.True(compiled.Report.Issues.Any(i => i.Code == "BFPROBE" && i.Severity == IssueSeverity.Warning), "validation feature ran");
            Check.True(compiled.Files is not null, "files built");

            var plan = JsonNode.Parse(compiled.Files!["plan/biome-plan.json"])!.AsObject();
            Check.Equal(42, plan["extensions"]!["probe"]!["answer"]!.GetValue<int>(), "plan extension");
            var room = plan["rooms"]!["BF_PipelineProbe_A"]!.AsObject();
            Check.Equal("biomes/pipelineprobe/probe.png", room["pictures"]![0]!["file"]!.GetValue<string>(), "plan picture file");
            Check.True(compiled.Files.ContainsKey("plan/biomes/pipelineprobe/probe.png"), "plan asset file");
            var generation = JsonNode.Parse(compiled.Files["generation.json"])!.AsObject();
            Check.True(generation["extensions"]!["probe"]!["ok"]!.GetValue<bool>(), "generation extension");
            var level = JsonNode.Parse(compiled.Files["mods/playable/level.json"])!.AsObject();
            Check.Equal("value", level["probeField"]!.GetValue<string>(), "level field");
            Check.Equal("hello\n", System.Text.Encoding.UTF8.GetString(compiled.Files["probe/hello.txt"]), "extra file");
        });
    }
}
