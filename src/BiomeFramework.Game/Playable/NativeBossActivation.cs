using BiomeFramework.Game;

namespace BiomeFramework.Playable;

/// <summary>
/// Native boss encounter activation shared by generated arenas. Mirrors the native
/// <c>EnterRoomBoss</c> cinematic callbacks in order: target the hero as nemesis, release the
/// native AI lock, then mark the boss ready (HUD/boss-fight state). Each step is isolated so a
/// failure is reported without skipping the remaining native setup.
/// </summary>
internal static class NativeBossActivation
{
    internal static void Apply(dc.en.mob.Boss boss, dc.en.Hero? hero, Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(boss);

        if (hero is not null)
        {
            try { boss.setNemesisTarget(hero); }
            catch (Exception ex) { onError?.Invoke("setNemesisTarget", ex); }
        }
        else
        {
            onError?.Invoke("setNemesisTarget", new InvalidOperationException("hero is missing"));
        }

        try { boss.unlockAi(); }
        catch (Exception ex) { onError?.Invoke("unlockAi", ex); }

        try { boss.setReady(); }
        catch (Exception ex) { onError?.Invoke("setReady", ex); }
    }
}
