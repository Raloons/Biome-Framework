using System.Text.Json;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class ReleaseRegressionTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("identity: custom T_BF_* exit passage links two BF biomes without stock override", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.ConnectTo("T_BF_OtherBiome");
            Fixtures.Clean(biome.Validate(p.Root));
            var files = BiomeCompiler.CreateFiles(biome, p.Root).Files!;
            using var profile = JsonDocument.Parse(files["mods/playable/biome.json"]);
            Check.Equal("T_BF_OtherBiome", profile.RootElement.GetProperty("exit").GetString());

            var unknown = p.MinimalBiome();
            unknown.ConnectTo("T_NotBfPassage");
            Fixtures.HasError(unknown.Validate(p.Root), ValidationCodes.UnknownExit);
        });

        runner.Case("identity: long multi-entrance default uid is valid and unique within 40 characters", () =>
        {
            string first = EntranceAdapters.DefaultUid("T_BF_ExampleBiome", "PrisonCourtyard");
            string second = EntranceAdapters.DefaultUid("T_BF_ExampleBiome", "AncientTemple");
            Check.True(first.Length is >= 1 and <= 40, "first uid within 40");
            Check.True(second.Length is >= 1 and <= 40, "second uid within 40");
            Check.True(PathRules.IsIdentifier(first, 1, 40, allowHyphen: true), "first uid identifier");
            Check.True(PathRules.IsIdentifier(second, 1, 40, allowHyphen: true), "second uid identifier");
            Check.True(first != second, "source-specific uids differ");
            Check.Equal("bf-entrance-T_TestBiome-sewershort", EntranceAdapters.DefaultUid("T_TestBiome", "SewerShort"),
                "short uid shape unchanged");

            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("PrisonCourtyard");
            Fixtures.Clean(biome.Validate(p.Root));
            string primary = biome.EntranceUidFor(biome.PhysicalEntrances[0]);
            string secondUid = biome.EntranceUidFor(biome.PhysicalEntrances[1]);
            Check.True(secondUid.Length <= 40 && secondUid != primary, "configured default uids valid and distinct");
        });
    }
}
