using BiomeFramework.Playable;

namespace BiomeFramework.Tests;

public static class NativeBossActivationTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("arena activation: native boss sequence targets hero, unlocks AI, then sets ready", () =>
        {
            var boss = new dc.en.mob.Boss();
            var hero = new dc.en.Hero();
            var errors = new List<(string Step, Exception Error)>();

            NativeBossActivation.Apply(boss, hero, (step, ex) => errors.Add((step, ex)));

            Check.SequenceEqual(["setNemesisTarget", "unlockAi", "setReady"], boss.Calls, "native EnterRoomBoss order");
            Check.True(ReferenceEquals(hero, boss.NemesisTarget), "hero is the nemesis target");
            Check.Equal(0, errors.Count, "no activation errors");
        });

        runner.Case("arena activation: missing hero still unlocks AI and sets ready, reporting the target step", () =>
        {
            var boss = new dc.en.mob.Boss();
            var errors = new List<(string Step, Exception Error)>();

            NativeBossActivation.Apply(boss, null, (step, ex) => errors.Add((step, ex)));

            Check.SequenceEqual(["unlockAi", "setReady"], boss.Calls, "unlock and ready still run without a target");
            Check.True(boss.NemesisTarget is null, "no target assigned");
            Check.Equal(1, errors.Count, "one target error reported");
            Check.Equal("setNemesisTarget", errors[0].Step, "target step named");
            Check.True(errors[0].Error is InvalidOperationException, "missing hero error type");
        });

        runner.Case("arena activation: each failing step is isolated while the remaining native steps run", () =>
        {
            var hero = new dc.en.Hero();
            foreach (string failing in new[] { "setNemesisTarget", "unlockAi", "setReady" })
            {
                var boss = new dc.en.mob.Boss { ThrowOn = failing };
                var errors = new List<(string Step, Exception Error)>();

                NativeBossActivation.Apply(boss, hero, (step, ex) => errors.Add((step, ex)));

                Check.SequenceEqual(["setNemesisTarget", "unlockAi", "setReady"], boss.Calls, failing + ": all steps attempted in order");
                Check.Equal(1, errors.Count, failing + ": one error traced");
                Check.Equal(failing, errors[0].Step, failing + ": failing step named");
                Check.Contains(errors[0].Error.Message, "simulated", failing + ": original exception preserved");
                Check.True(!ReferenceEquals(errors[0].Error, null), failing + ": error present");
            }
        });
    }
}
