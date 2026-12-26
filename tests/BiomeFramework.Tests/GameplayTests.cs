using System.Globalization;
using System.Text.Json;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class GameplayTests
{
    private static void Near(double expected, double actual, string message)
    {
        if (Math.Abs(expected - actual) > 1e-9) throw new AssertionException($"{message}: expected {expected}, got {actual}");
    }

    private static GameplayRegion Region(string name, string room, int x, int y, int width, int height,
        double gravity = 1, double movement = 1, double jump = 1, double friction = 1,
        GameplaySurfaceKind surface = GameplaySurfaceKind.Default, double damage = 0, string? damageType = null,
        string[]? effects = null, string[]? triggers = null) => new()
    {
        Name = name, Room = room, X = x, Y = y, Width = width, Height = height,
        GravityScale = gravity, MovementSpeedScale = movement, JumpScale = jump, FrictionScale = friction,
        Surface = surface, DamagePerSecond = damage, DamageType = damageType,
        Effects = effects ?? [], Triggers = triggers ?? [],
    };

    private static GameplayProperties ExampleProperties() => new()
    {
        GravityScale = 0.8,
        MovementSpeedScale = 1.1,
        JumpScale = 0.9,
        FrictionScale = 1.2,
        DamagePerSecond = 1.5,
        Effects = ["chill"],
        Regions =
        [
            Region("IceFloor", "A", 2, 8, 4, 2, gravity: 1.5, movement: 0.7, friction: 0.2, surface: GameplaySurfaceKind.Ice, damage: 5, effects: ["slip"], triggers: ["bell", "warn"]),
            Region("MudBank", "A", 3, 8, 2, 2, movement: 1.2, jump: 0.5, damage: 7, damageType: "poison", surface: GameplaySurfaceKind.Slippery, effects: ["burn"], triggers: ["trap"]),
            Region("Spikes", "B", 4, 8, 2, 1, damage: 12.5, damageType: "spike", surface: GameplaySurfaceKind.Mud, effects: ["bleed"]),
        ],
    };

    private static GameplayProperties Props(double gravity = 1, double movement = 1, double jump = 1, double friction = 1,
        double damage = 0, IReadOnlyList<string>? effects = null, IReadOnlyList<GameplayRegion>? regions = null,
        bool nullRegions = false, bool nullEffects = false) => new()
    {
        GravityScale = gravity,
        MovementSpeedScale = movement,
        JumpScale = jump,
        FrictionScale = friction,
        DamagePerSecond = damage,
        Effects = nullEffects ? null! : effects ?? [],
        Regions = nullRegions ? null! : regions ?? [Region("R", "A", 1, 8, 2, 1)],
    };

    private sealed class Recorder : IBiomeGameplayRuntime
    {
        public readonly List<(string Kind, string Detail)> Events = [];

        private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        private static string StateText(BiomeGameplayState s) =>
            $"{Fmt(s.GravityScale)}/{Fmt(s.MovementSpeedScale)}/{Fmt(s.JumpScale)}/{Fmt(s.FrictionScale)}/{Fmt(s.DamagePerSecond)}/[{string.Join(",", s.ActiveRegions)}]/[{string.Join(",", s.ActiveEffects)}]/[{string.Join(",", s.ActiveSurfaces)}]/in={s.InBiome}";

        public void BiomeEntered(BiomeGameplayState state) => Events.Add(("BiomeEntered", StateText(state)));
        public void RegionEntered(BiomeGameplayState state, GameplayRegion region) => Events.Add(("RegionEntered:" + region.Name, StateText(state)));
        public void RegionLeft(BiomeGameplayState state, GameplayRegion region) => Events.Add(("RegionLeft:" + region.Name, StateText(state)));
        public void Triggered(BiomeGameplayState state, GameplayRegion region, string trigger) => Events.Add(("Triggered:" + region.Name + ":" + trigger, StateText(state)));
        public void BiomeExited(BiomeGameplayState state) => Events.Add(("BiomeExited", StateText(state)));
        public void Cleanup(BiomeGameplayState state) => Events.Add(("Cleanup", StateText(state)));
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("gameplay: unused by default; configured properties validate and publish deterministic extension-only data", () =>
        {
            using var p = new TestProject();
            var plain = p.MinimalBiome();
            Fixtures.Clean(plain.Validate(p.Root));
            var plainFiles = BiomeCompiler.CreateFiles(plain, p.Root).Files!;
            using (var plan = JsonDocument.Parse(plainFiles["plan/biome-plan.json"]))
                Check.False(plan.RootElement.TryGetProperty("extensions", out _), "no plan extensions when unused");
            using (var plainGeneration = JsonDocument.Parse(plainFiles["generation.json"]))
                Check.False(plainGeneration.RootElement.TryGetProperty("extensions", out _), "no generation extensions when unused");

            var biome = p.MinimalBiome();
            biome.AddGameplay(ExampleProperties());
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(1, report.Issues.Count, "one honest warning");
            Fixtures.HasWarning(report, GameplayCodes.ExtensionOnly);
            Check.Equal(IssueSeverity.Warning, report.Issues[0].Severity, "extension-only warning severity");

            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(first.Files!.Keys.Order(StringComparer.Ordinal), second.Files!.Keys.Order(StringComparer.Ordinal), "same files");
            foreach (var (file, bytes) in first.Files) Check.SequenceEqual(bytes, second.Files[file], "deterministic " + file);

            using (var doc = JsonDocument.Parse(first.Files["plan/biome-plan.json"]))
            {
                var gameplay = doc.RootElement.GetProperty("extensions").GetProperty("gameplay");
                Check.Equal("bf-gameplay/1", gameplay.GetProperty("schema").GetString());
                Check.Equal("extension-point", gameplay.GetProperty("mode").GetString());
                Check.False(gameplay.GetProperty("baseRuntimeEnforced").GetBoolean(), "baseRuntimeEnforced false");
                Check.Contains(gameplay.GetProperty("enforcedBy").GetString()!, "external");
                var baseObj = gameplay.GetProperty("biome");
                Check.Equal(0.8, baseObj.GetProperty("gravityScale").GetDouble());
                Check.Equal(1.1, baseObj.GetProperty("movementSpeedScale").GetDouble());
                Check.Equal(0.9, baseObj.GetProperty("jumpScale").GetDouble());
                Check.Equal(1.2, baseObj.GetProperty("frictionScale").GetDouble());
                Check.Equal(1.5, baseObj.GetProperty("damagePerSecond").GetDouble());
                Check.SequenceEqual(["chill"], baseObj.GetProperty("effects").EnumerateArray().Select(e => e.GetString()!));
                var regions = gameplay.GetProperty("regions").EnumerateArray().ToArray();
                Check.Equal(3, regions.Length);
                Check.Equal("IceFloor", regions[0].GetProperty("name").GetString());
                Check.Equal("BF_TestBiome_A", regions[0].GetProperty("room").GetString());
                Check.Equal(2, regions[0].GetProperty("x").GetInt32());
                Check.Equal(8, regions[0].GetProperty("y").GetInt32());
                Check.Equal(4, regions[0].GetProperty("width").GetInt32());
                Check.Equal(2, regions[0].GetProperty("height").GetInt32());
                Check.Equal(1.5, regions[0].GetProperty("gravityScale").GetDouble());
                Check.Equal(0.7, regions[0].GetProperty("movementSpeedScale").GetDouble());
                Check.Equal(0.2, regions[0].GetProperty("frictionScale").GetDouble());
                Check.Equal("Ice", regions[0].GetProperty("surface").GetString());
                Check.Equal(5, regions[0].GetProperty("damagePerSecond").GetDouble());
                Check.SequenceEqual(["slip"], regions[0].GetProperty("effects").EnumerateArray().Select(e => e.GetString()!));
                Check.SequenceEqual(["bell", "warn"], regions[0].GetProperty("triggers").EnumerateArray().Select(e => e.GetString()!));
                Check.Equal("poison", regions[1].GetProperty("damageType").GetString());
                Check.Equal("Mud", regions[2].GetProperty("surface").GetString());
                Check.Equal("spike", regions[2].GetProperty("damageType").GetString());
            }

            using var generation = JsonDocument.Parse(first.Files["generation.json"]);
            var gen = generation.RootElement.GetProperty("extensions").GetProperty("gameplay");
            Check.Equal("extension-point", gen.GetProperty("mode").GetString());
            Check.False(gen.GetProperty("baseRuntimeEnforced").GetBoolean(), "generation baseRuntimeEnforced false");
            Check.Equal(3, gen.GetProperty("regions").GetInt32());
            Check.Equal(1, gen.GetProperty("biomeEffects").GetInt32());
        });

        runner.Case("gameplay: validation rejects invalid modifiers, regions, surfaces, effects, triggers and limits", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Func<GameplayProperties> make)
            {
                var biome = p.MinimalBiome();
                biome.Gameplay = make();
                return biome.Validate(p.Root);
            }

            Fixtures.HasError(V(() => Props(gravity: -0.1)), GameplayCodes.InvalidProperties, "GravityScale");
            Fixtures.HasError(V(() => Props(movement: 0)), GameplayCodes.InvalidProperties, "MovementSpeedScale");
            Fixtures.HasError(V(() => Props(jump: 5)), GameplayCodes.InvalidProperties, "JumpScale");
            Fixtures.HasError(V(() => Props(friction: -1)), GameplayCodes.InvalidProperties, "FrictionScale");
            Fixtures.HasError(V(() => Props(damage: 1001)), GameplayCodes.InvalidProperties, "DamagePerSecond");
            Fixtures.HasError(V(() => Props(effects: ["bad effect"])), GameplayCodes.InvalidProperties, "effect identifier");
            Fixtures.HasError(V(() => Props(effects: ["a", "a"])), GameplayCodes.InvalidProperties, "more than once");
            Fixtures.HasError(V(() => Props(effects: [.. Enumerable.Range(0, 17).Select(i => "e" + i)])), GameplayCodes.InvalidProperties, "at most");

            Fixtures.HasError(V(() => Props(nullRegions: true)), GameplayCodes.InvalidProperties, "Regions");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "Missing", 1, 8, 2, 1)])), GameplayCodes.InvalidRegion, "Missing");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 19, 8, 2, 1)])), GameplayCodes.InvalidRegion, "must fit inside");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 0, 1)])), GameplayCodes.InvalidRegion, "must fit inside");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, gravity: 5)])), GameplayCodes.InvalidRegion, "GravityScale");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, movement: 0)])), GameplayCodes.InvalidRegion, "MovementSpeedScale");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, jump: 0)])), GameplayCodes.InvalidRegion, "JumpScale");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, friction: 5)])), GameplayCodes.InvalidRegion, "FrictionScale");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, damage: -1)])), GameplayCodes.InvalidRegion, "DamagePerSecond");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, surface: (GameplaySurfaceKind)99)])), GameplayCodes.InvalidRegion, "Surface");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, damageType: "bad type")])), GameplayCodes.InvalidRegion, "DamageType");
            Fixtures.HasError(V(() => Props(regions: [new GameplayRegion { Name = "R", Room = "A", X = 1, Y = 8, Width = 2, Height = 1, Effects = null! }])), GameplayCodes.InvalidRegion, "Effects");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, effects: ["ok", "ok"])])), GameplayCodes.InvalidRegion, "more than once");
            Fixtures.HasError(V(() => Props(regions: [new GameplayRegion { Name = "R", Room = "A", X = 1, Y = 8, Width = 2, Height = 1, Triggers = null! }])), GameplayCodes.InvalidTrigger, "Triggers");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, triggers: ["bad trigger"])])), GameplayCodes.InvalidTrigger, "trigger identifier");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, triggers: ["t", "t"])])), GameplayCodes.InvalidTrigger, "more than once");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1, triggers: [.. Enumerable.Range(0, 9).Select(i => "t" + i)])])), GameplayCodes.InvalidTrigger, "at most");
            Fixtures.HasError(V(() => Props(regions: [Region("R", "A", 1, 8, 2, 1), Region("R", "B", 1, 8, 2, 1)])), GameplayCodes.InvalidRegion, "more than once");
            Fixtures.HasError(V(() => Props(regions: [.. Enumerable.Range(0, 65).Select(i => Region("r" + i, "A", 0, 8, 1, 1))])), GameplayCodes.LimitExceeded, "64");
        });

        runner.Case("gameplay: lifecycle callbacks fire in order, overlap combines modifiers and leaving resets state", () =>
        {
            var props = ExampleProperties();
            var recorder = new Recorder();
            using var life = new GameplayLifecycle(props, recorder);
            Check.False(life.InBiome, "not in biome");
            Check.Throws<InvalidOperationException>(() => life.UpdatePosition("A", 0, 0), "EnterBiome must be called before UpdatePosition");
            life.EnterBiome();
            life.EnterBiome();
            Check.Equal(1, recorder.Events.Count, "BiomeEntered idempotent");
            Check.Equal("BiomeEntered", recorder.Events[0].Kind);
            Check.Equal("0.8/1.1/0.9/1.2/1.5/[]/[chill]/[]/in=True", recorder.Events[0].Detail);
            Near(0.8, life.State.GravityScale, "base gravity");

            Check.False(life.UpdatePosition("A", 0, 0), "outside regions changes nothing");
            Check.Equal(1, recorder.Events.Count, "no callbacks outside regions");

            Check.True(life.UpdatePosition("A", 2, 8), "entered IceFloor");
            Check.SequenceEqual(["RegionEntered:IceFloor", "Triggered:IceFloor:bell", "Triggered:IceFloor:warn"], recorder.Events.Skip(1).Select(e => e.Kind), "enter and triggers");
            Check.Equal("1.2/0.77/0.9/0.24/6.5/[IceFloor]/[chill,slip]/[Ice]/in=True", recorder.Events[1].Detail);
            Near(1.2, life.State.GravityScale, "region gravity");
            Near(0.77, life.State.MovementSpeedScale, "region movement");
            Near(0.24, life.State.FrictionScale, "region friction");
            Near(6.5, life.State.DamagePerSecond, "region damage");
            Check.SequenceEqual(["IceFloor"], life.State.ActiveRegions);
            Check.SequenceEqual(["chill", "slip"], life.State.ActiveEffects);
            Check.SequenceEqual([GameplaySurfaceKind.Ice], life.State.ActiveSurfaces);

            Check.False(life.UpdatePosition("A", 2, 8), "same cell does not re-fire");
            Check.True(life.UpdatePosition("A", 3, 8), "entered MudBank overlapping IceFloor");
            Check.SequenceEqual(["RegionEntered:MudBank", "Triggered:MudBank:trap"], recorder.Events.Skip(4).Select(e => e.Kind), "overlap enter order");
            Check.Equal("1.2/0.924/0.45/0.24/13.5/[IceFloor,MudBank]/[chill,slip,burn]/[Ice,Slippery]/in=True", recorder.Events[4].Detail);
            Near(13.5, life.State.DamagePerSecond, "overlap damage sum");

            Check.True(life.UpdatePosition("B", 0, 0), "left both regions");
            Check.SequenceEqual(["RegionLeft:MudBank", "RegionLeft:IceFloor"], recorder.Events.Skip(6).Select(e => e.Kind), "leave in reverse declaration order");
            Check.Equal("0.8/1.1/0.9/1.2/1.5/[]/[chill]/[]/in=True", recorder.Events[^1].Detail);
            Near(0.8, life.State.GravityScale, "gravity restored");
            Near(1.1, life.State.MovementSpeedScale, "movement restored");
            Near(1.5, life.State.DamagePerSecond, "damage restored");

            Check.True(life.UpdatePosition("B", 4, 8), "entered Spikes in room B");
            Check.SequenceEqual(["RegionEntered:Spikes"], recorder.Events.Skip(8).Select(e => e.Kind));
            Check.SequenceEqual([GameplaySurfaceKind.Mud], life.State.ActiveSurfaces);
            Near(14.0, life.State.DamagePerSecond, "base + spikes damage");

            int beforeExit = recorder.Events.Count;
            life.ExitBiome();
            Check.SequenceEqual(["RegionLeft:Spikes", "BiomeExited", "Cleanup"], recorder.Events.Skip(beforeExit).Select(e => e.Kind), "exit order");
            Check.Equal("1/1/1/1/0/[]/[]/[]/in=False", recorder.Events[^1].Detail);
            Check.False(life.InBiome, "not in biome after exit");
            Check.Equal(0, life.State.ActiveRegions.Count);
            Check.Equal(0, life.State.ActiveEffects.Count);
            Check.Equal(0, life.State.ActiveSurfaces.Count);
            Near(1, life.State.GravityScale, "neutral gravity after cleanup");
            Near(0, life.State.DamagePerSecond, "neutral damage after cleanup");

            int afterExit = recorder.Events.Count;
            life.ExitBiome();
            Check.Equal(afterExit, recorder.Events.Count, "second exit is idempotent");
            Check.Throws<InvalidOperationException>(() => life.UpdatePosition("A", 2, 8), "EnterBiome must be called");
            var firstRun = recorder.Events.ToArray();

            // Reusable after exit; the same script produces identical callbacks.
            life.EnterBiome();
            Check.True(life.UpdatePosition("A", 2, 8), "re-entered region after exit");
            life.ExitBiome();
            var replayRecorder = new Recorder();
            using var replay = new GameplayLifecycle(props, replayRecorder);
            replay.EnterBiome();
            replay.UpdatePosition("A", 0, 0);
            replay.UpdatePosition("A", 2, 8);
            replay.UpdatePosition("A", 2, 8);
            replay.UpdatePosition("A", 3, 8);
            replay.UpdatePosition("B", 0, 0);
            replay.UpdatePosition("B", 4, 8);
            replay.ExitBiome();
            replay.ExitBiome();
            Check.SequenceEqual(firstRun, replayRecorder.Events, "deterministic replay");
        });

        runner.Case("gameplay: dispose cleans up active lifecycles and lifecycle works without a runtime", () =>
        {
            var recorder = new Recorder();
            var life = new GameplayLifecycle(ExampleProperties(), recorder);
            life.EnterBiome();
            life.UpdatePosition("A", 2, 8);
            int before = recorder.Events.Count;
            life.Dispose();
            Check.SequenceEqual(["RegionLeft:IceFloor", "BiomeExited", "Cleanup"], recorder.Events.Skip(before).Select(e => e.Kind), "dispose cleans active encounter");
            Check.False(life.InBiome, "disposed lifecycle inactive");
            int after = recorder.Events.Count;
            life.Dispose();
            Check.Equal(after, recorder.Events.Count, "second dispose no callbacks");
            Check.Throws<ObjectDisposedException>(() => life.EnterBiome(), "disposed object");

            using var silent = new GameplayLifecycle(ExampleProperties());
            silent.EnterBiome();
            Check.True(silent.UpdatePosition("A", 2, 8), "state tracked without runtime");
            Near(1.2, silent.State.GravityScale, "state without runtime");
            silent.ExitBiome();
            Check.Equal(0, silent.State.ActiveRegions.Count, "state reset without runtime");
            Near(1, silent.State.GravityScale, "neutral without runtime");
        });
    }
}
