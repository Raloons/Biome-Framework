using System.Diagnostics;
using System.Text;

namespace BiomeFramework.Tests;

/// <summary>
/// BF-M021 CLI/discovery contract tests: native arena/spawn/generated-room capability entries,
/// live feature registry synchronization and accurate help/listing output.
/// </summary>
public static class CliM021Tests
{
    private static readonly string[] NewCapabilities =
    [
        "native-boss-arena-barriers",
        "native-enemy-spawns",
        "native-reward-spawns",
        "generated-room-targeting",
    ];

    private sealed record RunResult(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + "\n" + StdErr;
    }

    private static string CliDll()
    {
        string tfmDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string configuration = Path.GetFileName(Path.GetDirectoryName(tfmDir)!);
        string path = Path.Combine(Fixtures.RepoRoot(), "src", "BiomeFramework.Cli", "bin", configuration, "net10.0", "biome.dll");
        Check.True(File.Exists(path), $"CLI assembly not built: {path}");
        return path;
    }

    private static RunResult RunCli(string workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(CliDll());
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(info) ?? throw new AssertionException("could not start CLI process");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(240_000))
        {
            try { process.Kill(true); } catch { }
            throw new AssertionException("CLI process timed out: " + string.Join(' ', args));
        }
        process.WaitForExit();
        return new RunResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static IReadOnlyList<IBiomeFeature> CoreFeatures() =>
        BiomeFeatures.All.Where(f => f.GetType().Assembly == typeof(Biome).Assembly).ToArray();

    private static string FeatureKinds(SdkFeatureInfo feature)
    {
        var kinds = new List<string>();
        if (feature.Validates) kinds.Add("validation");
        if (feature.EmitsArtifacts) kinds.Add("artifacts");
        return kinds.Count == 0 ? "no hooks" : string.Join(", ", kinds);
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("cli m021: sdk capabilities advertise native arenas, spawn artifacts and generated-room targeting honestly", () =>
        {
            var caps = SdkDiscovery.BuiltInCapabilities;
            Check.Equal(caps.Count, caps.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count(), "capability names unique");
            foreach (string name in NewCapabilities)
            {
                var matches = caps.Where(c => c.Name == name).ToArray();
                Check.Equal(1, matches.Length, "capability listed once: " + name);
                var cap = matches[0];
                Check.True(cap.Description.Length > 0, name + " description");
                Check.Contains(cap.Description, "native playthrough unverified", name + " verification status");
                Check.NotContains(cap.Description, "native playthrough verified", name + " must not overclaim verification");
            }

            var arena = caps.Single(c => c.Name == "native-boss-arena-barriers").Description;
            Check.Contains(arena, "BossArenaDefinition", "arena API named");
            Check.Contains(arena, "biome.json", "arena profile field named");
            Check.Contains(arena, "barrier", "arena barrier hooks described");

            var enemySpawns = caps.Single(c => c.Name == "native-enemy-spawns").Description;
            Check.Contains(enemySpawns, "enemy-spawns.json", "enemy spawn artifact named");
            var rewardSpawns = caps.Single(c => c.Name == "native-reward-spawns").Description;
            Check.Contains(rewardSpawns, "reward-spawns.json", "reward spawn artifact named");
            var generated = caps.Single(c => c.Name == "generated-room-targeting").Description;
            Check.Contains(generated, "generated room", "generated room targeting named");

            var encounter = caps.Single(c => c.Name == "encounter-extension-point").Description;
            Check.Contains(encounter, "extension", "generic encounter extension point clearly scoped");
            Check.Contains(encounter, "arenas feature", "native arenas feature distinguished");
            Check.NotContains(encounter, "no native bosses, gates or victory progression are wired", "stale global encounter claim removed");
            Check.Contains(encounter, "native playthrough unverified", "encounter native status honest");

            // Native ambient playback is only listed if the runtime implements it; any future entry
            // must stay honest about native verification rather than silently claiming playthrough.
            var ambient = caps.FirstOrDefault(c => c.Name == "native-ambient-audio");
            if (ambient is not null)
                Check.Contains(ambient.Description, "unverified", "ambient capability must not overclaim native verification");
            Check.Contains(caps.Single(c => c.Name == "atmosphere-weather").Description, "ambient-cue", "atmosphere wording remains truthful");

            var routes = caps.Single(c => c.Name == "advanced-routes-weighted-selection").Description;
            Check.Contains(routes, "linear ways", "route model remains linear ways");
            Check.Contains(routes, "dead-end/reconnect", "route offline topology wording");
            Check.Contains(routes, "offline-only", "route topology offline-only wording");

            // Registered features are read live and synchronized with BiomeFeatures.All.
            var registered = SdkDiscovery.RegisteredFeatures;
            Check.SequenceEqual(BiomeFeatures.All.Select(f => f.Name), registered.Select(f => f.Name), "registered feature names");
            Check.SequenceEqual(BiomeFeatures.All.Select(f => f.GetType().FullName ?? f.GetType().Name), registered.Select(f => f.TypeName), "registered feature types");
            Check.SequenceEqual(BiomeFeatures.All.Select(f => f is IBiomeValidationFeature), registered.Select(f => f.Validates), "registered validation flags");
            Check.SequenceEqual(BiomeFeatures.All.Select(f => f is IBiomeArtifactFeature), registered.Select(f => f.EmitsArtifacts), "registered artifact flags");
            if (BiomeFeatures.All.Any(f => f.Name == "arenas"))
            {
                var arenas = registered.Single(f => f.Name == "arenas");
                Check.True(arenas.Validates && arenas.EmitsArtifacts, "arenas feature exposes validation and artifact hooks");
            }
        });

        runner.Case("cli m021: features, inventory and list capabilities output matches SdkDiscovery", () =>
        {
            using var temp = new TempDir();
            var capabilities = SdkDiscovery.BuiltInCapabilities;
            var coreFeatures = CoreFeatures();
            var expectedFeatures = coreFeatures
                .Select(f => new SdkFeatureInfo(
                    f.Name,
                    f.GetType().FullName ?? f.GetType().Name,
                    f is IBiomeValidationFeature,
                    f is IBiomeArtifactFeature))
                .ToArray();

            foreach (string[] args in new[]
                     {
                         new[] { "features" },
                         new[] { "list", "features" },
                         new[] { "inventory" },
                         new[] { "list" },
                     })
            {
                var result = RunCli(temp.Path, args);
                Check.Equal(0, result.ExitCode, string.Join(' ', args) + ": " + result.All);
                Check.Contains(result.StdOut, $"Registered SDK features (BiomeFeatures.All): {expectedFeatures.Length}", "feature count for " + string.Join(' ', args));
                foreach (var feature in expectedFeatures)
                {
                    Check.Contains(result.StdOut, feature.Name, "feature listed: " + feature.Name);
                    Check.Contains(result.StdOut, feature.TypeName, "feature type listed: " + feature.Name);
                    Check.Contains(result.StdOut, $"[{FeatureKinds(feature)}]", "feature hooks listed: " + feature.Name);
                }
                Check.Contains(result.StdOut, $"Built-in SDK capabilities ({capabilities.Count})", "capability count");
                foreach (var capability in capabilities)
                {
                    Check.Contains(result.StdOut, capability.Name, "capability listed: " + capability.Name);
                    Check.Contains(result.StdOut, capability.Description, "capability description listed: " + capability.Name);
                }
                foreach (string name in NewCapabilities)
                    Check.Contains(result.StdOut, name, "new capability listed: " + name);
                if (coreFeatures.Any(f => f.Name == "arenas"))
                    Check.Contains(result.StdOut, "arenas", "arenas feature listed once merged");
            }

            var capabilitiesOnly = RunCli(temp.Path, "list", "capabilities");
            Check.Equal(0, capabilitiesOnly.ExitCode, capabilitiesOnly.All);
            Check.Contains(capabilitiesOnly.StdOut, $"Built-in SDK capabilities ({capabilities.Count})");
            foreach (string name in NewCapabilities)
                Check.Contains(capabilitiesOnly.StdOut, name);
            Check.NotContains(capabilitiesOnly.StdOut, "Registered SDK features");
            Check.NotContains(capabilitiesOnly.StdOut, "Supported room markers");
            Check.NotContains(capabilitiesOnly.StdOut, "Room template tiles");
        });

        runner.Case("cli m021: help reports release-candidate status and live listing descriptions", () =>
        {
            using var temp = new TempDir();
            var help = RunCli(temp.Path, "--help");
            Check.Equal(0, help.ExitCode, help.All);
            Check.Contains(help.StdOut, "release candidate");
            Check.Contains(help.StdOut, "native acceptance pending");
            Check.NotContains(help.StdOut, "MERCHANT CLEANUP RETEST PENDING");
            Check.NotContains(help.StdOut, "merchant cleanup retest pending");
            Check.NotContains(help.StdOut, "native playability verified");
            Check.Contains(help.StdOut, "live build catalogs");
            Check.Contains(help.StdOut, "list capabilities");
            Check.Contains(help.StdOut, "features | list features");
            Check.Contains(help.StdOut, "inventory | list");
            Check.Contains(help.StdOut, "offline/unverified");

            var listHelp = RunCli(temp.Path, "list", "--help");
            Check.Equal(0, listHelp.ExitCode, listHelp.All);
            Check.Contains(listHelp.StdOut, "biome list [entrances|markers|traps|features|capabilities|all]");

            // No speculative BF-M021 commands were added; the existing command set stays intact.
            var unknown = RunCli(temp.Path, "arenas");
            Check.Equal(2, unknown.ExitCode, "arenas is not a CLI command");
            Check.Contains(unknown.StdErr, "Unknown command 'arenas'");
        });
    }
}
