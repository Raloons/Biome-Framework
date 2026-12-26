using BiomeFramework.Game;
using HaxeProxy.Runtime;
using ModCore.Utilities;

namespace BiomeFramework.Playable;

internal static class NativeEnemyRuntime
{
    private const string ResourceName = "enemy-spawns.json";
    private static readonly object Gate = new();
    private static readonly HashSet<nint> Spawned = [];
    private static NativeEnemyPlan? plan;
    private static bool loaded;

    internal static bool HasSpawns
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return plan is { SpawnCount: > 0 };
            }
        }
    }

    private static void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            using var stream = typeof(NativeEnemyRuntime).Assembly.GetManifestResourceStream(ResourceName);
            plan = stream is null ? null : NativeEnemyPlan.TryParse(stream);
        }
        catch
        {
            plan = null;
        }
    }

    internal static void OnPostUpdate(dc.pr.Hook_Level.orig_postUpdate orig, dc.pr.Level level)
    {
        orig(level);
        try
        {
            EnsureSpawned(level);
        }
        catch
        {
        }
    }

    internal static void OnDispose(dc.pr.Hook_Level.orig_onDispose orig, dc.pr.Level level)
    {
        try
        {
            if (level is not null)
            {
                nint pointer = level.HashlinkPointer;
                lock (Gate) Spawned.Remove(pointer);
            }
        }
        catch
        {
        }
        orig(level);
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            plan = null;
            loaded = false;
            Spawned.Clear();
        }
    }

    private static int CurrentDifficulty(dc.pr.Level level)
    {
        try
        {
            return Math.Clamp(level.game?.user?.br_getDifficulty() ?? 0, 0, 5);
        }
        catch
        {
            return 0;
        }
    }

    private static void EnsureSpawned(dc.pr.Level level)
    {
        if (level is null) return;
        var map = level.map;
        if (map is null) return;
        if (!string.Equals(map.id?.ToString(), BiomeProfile.Current.Level, StringComparison.Ordinal)) return;

        NativeEnemyPlan? currentPlan;
        lock (Gate)
        {
            EnsureLoaded();
            currentPlan = plan;
            if (currentPlan is null || currentPlan.SpawnCount == 0) return;
            nint pointer = level.HashlinkPointer;
            if (!Spawned.Add(pointer)) return;
        }

        try
        {
            var origins = new Dictionary<string, (int X, int Y)>(StringComparer.Ordinal);
            var rooms = map.rooms;
            if (rooms is not null)
            {
                for (int i = 0; i < rooms.length; i++)
                {
                    if (rooms.getDyn(i) is not dc.level.Room room) continue;
                    string? tplName = room.tplName?.ToString();
                    string? rTemplate = room.rTemplate?.ToString();
                    string? match = null;
                    if (tplName is not null && currentPlan.HasRoom(tplName)) match = tplName;
                    else if (rTemplate is not null && currentPlan.HasRoom(rTemplate)) match = rTemplate;
                    if (match is not null && !origins.ContainsKey(match))
                        origins[match] = (room.x, room.y);
                }
            }
            if (origins.Count == 0) return;

            var placements = currentPlan.ResolvePlacements(origins, CurrentDifficulty(level));
            int dmgTier = map.mobDmgTier;
            int lifeTier = map.mobLifeTier;
            foreach (var placement in placements)
            {
                try
                {
                    int life = lifeTier;
                    var mob = dc.en.Mob.Class.create.Invoke(
                        placement.Mob.AsHaxeString(), level, placement.GlobalColumn, placement.GlobalRow,
                        dmgTier, Ref<int>.From(ref life));
                    if (mob is not null && placement.Elite)
                    {
                        try { mob.setElite(true); }
                        catch { /* elite flag is best-effort; the spawn itself is kept */ }
                    }
                }
                catch
                {
                    // One bad mob id or spawn must not abort the remaining instructions or the level.
                }
            }
        }
        catch
        {
        }
    }
}
