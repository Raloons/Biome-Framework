using BiomeFramework.Game;
using ModCore.Utilities;

namespace BiomeFramework.Playable;

internal static class ArenaRuntime
{
    private enum ArenaPhase { Waiting, Active, Cleared, Failed }

    private sealed class ArenaStage(ArenaSpec spec, dc.level.Room room, RoomBounds bounds)
    {
        public ArenaSpec Spec { get; } = spec;
        public dc.level.Room Room { get; } = room;
        public RoomBounds Bounds { get; } = bounds;
        public ArenaPhase Phase { get; set; } = ArenaPhase.Waiting;
        public dc.en.mob.Boss? Boss { get; set; }
        public HashSet<int> Locked { get; } = [];
    }

    private sealed class LevelStage(dc.pr.Level level, dc.level.LevelMap map, dc.hl.types.ArrayBytes_Int? collisions)
    {
        public dc.pr.Level Level { get; } = level;
        public dc.level.LevelMap Map { get; } = map;
        public dc.hl.types.ArrayBytes_Int? Collisions { get; } = collisions;
        public Dictionary<int, int> Originals { get; } = [];
        public List<ArenaStage> Arenas { get; } = [];
    }

    private static readonly Dictionary<nint, LevelStage> Stages = new();
    private static ArenaSpec[]? plan;
    private static bool planRead;
    private static string? loadError;
    private static string? traceFile;
    private static bool traceReady;
    private static int traces;

    internal static bool HasArenas
    {
        get
        {
            EnsurePlan();
            return plan is { Length: > 0 };
        }
    }

    internal static string? LoadError => loadError;

    private static void EnsurePlan()
    {
        if (planRead) return;
        planRead = true;
        try
        {
            using var stream = typeof(ArenaRuntime).Assembly.GetManifestResourceStream("biome.json")
                ?? throw new InvalidDataException("biome.json is missing");
            plan = ArenaPlan.Parse(stream);
            loadError = null;
        }
        catch (Exception ex)
        {
            plan = null;
            loadError = ex.Message;
            Trace("arena.error", new { phase = "plan", exception = ex.ToString() });
        }
    }

    internal static void OnPostUpdate(dc.pr.Hook_Level.orig_postUpdate orig, dc.pr.Level level)
    {
        orig(level);
        try
        {
            if (level is null || !HasArenas) return;
            Update(level);
        }
        catch (Exception ex)
        {
            Fail(level, "update", ex);
        }
    }

    /// <summary>Hook target for dc.pr.Hook_Level.onDispose. Barriers are restored before the native dispose.</summary>
    internal static void OnDispose(dc.pr.Hook_Level.orig_onDispose orig, dc.pr.Level level)
    {
        try
        {
            if (level is not null) DisposeLevel(level);
        }
        catch (Exception ex)
        {
            Trace("arena.error", new { phase = "dispose", exception = ex.ToString() });
        }
        orig(level);
    }

    internal static void ResetForTests()
    {
        foreach (var stage in Stages.Values.ToArray())
        {
            try { RestoreAll(stage); }
            catch {  }
        }
        Stages.Clear();
        plan = null;
        planRead = false;
        loadError = null;
        traceFile = null;
        traceReady = false;
        Interlocked.Exchange(ref traces, 0);
    }

    private static void Update(dc.pr.Level level)
    {
        nint pointer = level.HashlinkPointer;
        Stages.TryGetValue(pointer, out var stage);
        if (stage is not null && !ReferenceEquals(stage.Level, level))
        {
            // A recycled native pointer must never reuse a previous level's arena state.
            Stages.Remove(pointer);
            stage = null;
        }
        var map = level.map;
        if (map is null) return;
        if (!string.Equals(map.id?.ToString(), BiomeProfile.Current.Level, StringComparison.Ordinal)) return;
        if (stage is null)
        {
            stage = CreateStage(level, map);
            Stages.Add(pointer, stage);
        }
        UpdateStage(level, stage);
    }

    private static LevelStage CreateStage(dc.pr.Level level, dc.level.LevelMap map)
    {
        var profile = BiomeProfile.Current;
        var stage = new LevelStage(level, map, map.collisions);
        var rooms = map.rooms;
        foreach (var spec in plan!)
        {
            dc.level.Room? found = null;
            if (rooms is not null)
            {
                for (int i = 0; i < rooms.length; i++)
                {
                    if (rooms.getDyn(i) is not dc.level.Room room) continue;
                    if (ArenaPlan.RoomMatches(spec, room.tplName?.ToString(), profile.RoomPrefix) ||
                        ArenaPlan.RoomMatches(spec, room.rTemplate?.ToString(), profile.RoomPrefix))
                    {
                        found = room;
                        break;
                    }
                }
            }
            if (found is null)
            {
                Trace("arena.missing", new { arena = spec.Name, room = spec.Room });
                continue;
            }
            var bounds = ArenaPlan.Bounds(found.x, found.y, found.wid, found.hei);
            if (!bounds.IsValid || !ArenaPlan.FitsRoom(bounds, spec) || ArenaPlan.IsSpawnInBarrier(spec))
            {
                Trace("arena.invalid", new { arena = spec.Name, room = spec.Room, reason = "spawn-or-bounds" });
                continue;
            }
            stage.Arenas.Add(new ArenaStage(spec, found, bounds));
        }
        return stage;
    }

    private static void UpdateStage(dc.pr.Level level, LevelStage stage)
    {
        if (stage.Arenas.Count == 0) return;
        var hero = level.game?.hero;
        foreach (var arena in stage.Arenas)
        {
            switch (arena.Phase)
            {
                case ArenaPhase.Waiting:
                    if (hero is null) continue;
                    if (arena.Bounds.Contains(hero.cx, hero.cy)) Activate(level, stage, arena, hero);
                    break;
                case ArenaPhase.Active:
                    UpdateActive(stage, arena, hero);
                    break;
            }
        }
    }

    private static void Activate(dc.pr.Level level, LevelStage stage, ArenaStage arena, dc.en.Hero hero)
    {
        var spec = arena.Spec;
        var map = stage.Map;
        var collisions = stage.Collisions;
        if (collisions is null || map.wid <= 0)
        {
            arena.Phase = ArenaPhase.Failed;
            Trace("arena.failed", new { arena = spec.Name, reason = "collisions" });
            return;
        }
        var (sx, sy) = ArenaPlan.SpawnCell(arena.Bounds, spec);
        var cells = ArenaPlan.ArenaCells(arena.Bounds, spec)
            .Where(c => c.X >= 0 && c.X < map.wid && c.Y >= 0 && c.Y < map.hei)
            .ToList();
        if (cells.Count == 0)
        {
            arena.Phase = ArenaPhase.Failed;
            Trace("arena.failed", new { arena = spec.Name, reason = "no-barrier-cells" });
            return;
        }

        // Spawn the native boss before touching collisions: if creation fails, barriers stay open.
        dc.en.mob.Boss? boss;
        try
        {
            int lifeTier = map.mobLifeTier;
            boss = dc.en.Mob.Class.create.Invoke(
                spec.Boss.AsHaxeString(), level, sx, sy, map.mobDmgTier, HaxeProxy.Runtime.Ref<int>.From(ref lifeTier)) as dc.en.mob.Boss;
        }
        catch (Exception ex)
        {
            arena.Phase = ArenaPhase.Failed;
            Trace("arena.spawn.failed", new { arena = spec.Name, bossId = spec.Boss, exception = ex.ToString() });
            return;
        }
        if (boss is null)
        {
            arena.Phase = ArenaPhase.Failed;
            Trace("arena.spawn.failed", new { arena = spec.Name, bossId = spec.Boss, reason = "null" });
            return;
        }

        arena.Boss = boss;
        arena.Phase = ArenaPhase.Active;
        level.boss = boss;
        // Native EnterRoomBoss order: setNemesisTarget(hero) -> unlockAi() -> setReady().
        NativeBossActivation.Apply(boss, hero, (step, ex) =>
            Trace("arena.activation.failed", new { arena = spec.Name, step, exception = ex.ToString() }));
        LockCells(stage, arena, cells);
        Trace("arena.start", new
        {
            arena = spec.Name,
            room = spec.Room,
            boss = spec.Boss,
            sx,
            sy,
            cells = cells.Count,
            life = boss.life,
            targeted = hero.life > 0 && !hero.destroyed,
        });
    }

    private static void LockCells(LevelStage stage, ArenaStage arena, List<(int X, int Y)> cells)
    {
        var collisions = stage.Collisions ?? throw new InvalidOperationException("arena collisions are missing");
        int wid = stage.Map.wid;
        int length = collisions.length;
        foreach (var (x, y) in cells)
        {
            int index = ArenaPlan.CellIndex(x, y, wid);
            if (index < 0 || index >= length) continue;
            if (!stage.Originals.TryGetValue(index, out int original))
            {
                original = ReadCell(collisions, index);
                stage.Originals[index] = original;
            }
            if (!arena.Locked.Add(index)) continue;
            WriteCell(collisions, index, original | 3);
        }
    }

    private static void UpdateActive(LevelStage stage, ArenaStage arena, dc.en.Hero? hero)
    {
        if (hero is null || hero.destroyed || hero.life <= 0)
        {
            EndArena(stage, arena, ArenaPhase.Failed, "hero");
            return;
        }
        var boss = arena.Boss;
        if (boss is null)
        {
            EndArena(stage, arena, ArenaPhase.Failed, "boss-missing");
            return;
        }
        bool defeated;
        try
        {
            defeated = boss.destroyed || boss.life <= 0;
        }
        catch (Exception ex)
        {
            arena.Phase = ArenaPhase.Failed;
            arena.Boss = null;
            UnlockArena(stage, arena);
            Trace("arena.error", new { phase = "boss-state", arena = arena.Spec.Name, exception = ex.ToString() });
            return;
        }
        if (defeated) EndArena(stage, arena, ArenaPhase.Cleared, "defeated");
    }

    private static void EndArena(LevelStage stage, ArenaStage arena, ArenaPhase phase, string reason)
    {
        arena.Phase = phase;
        arena.Boss = null;
        UnlockArena(stage, arena);
        Trace(phase == ArenaPhase.Cleared ? "arena.cleared" : "arena.failed",
            new { arena = arena.Spec.Name, room = arena.Spec.Room, boss = arena.Spec.Boss, reason });
    }

    private static void UnlockArena(LevelStage stage, ArenaStage arena)
    {
        if (arena.Locked.Count == 0) return;
        var collisions = stage.Collisions;
        foreach (int index in arena.Locked.Order().ToArray())
        {
            bool shared = false;
            foreach (var other in stage.Arenas)
            {
                if (!ReferenceEquals(other, arena) && other.Locked.Contains(index))
                {
                    shared = true;
                    break;
                }
            }
            if (!shared && collisions is not null && stage.Originals.TryGetValue(index, out int original))
            {
                WriteCell(collisions, index, original);
                stage.Originals.Remove(index);
            }
            arena.Locked.Remove(index);
        }
    }

    private static int ReadCell(dc.hl.types.ArrayBytes_Int collisions, int index) =>
        Convert.ToInt32(collisions.getDyn(index));

    private static void WriteCell(dc.hl.types.ArrayBytes_Int collisions, int index, int value) =>
        collisions.setDyn(index, value);

    private static void RestoreAll(LevelStage stage)
    {
        var collisions = stage.Collisions;
        if (collisions is not null && stage.Originals.Count > 0)
        {
            Exception? first = null;
            foreach (var (index, original) in stage.Originals.OrderBy(pair => pair.Key).ToArray())
            {
                try { WriteCell(collisions, index, original); }
                catch (Exception ex) { first ??= ex; }
            }
            if (first is not null) Trace("arena.error", new { phase = "restore", exception = first.ToString() });
        }
        stage.Originals.Clear();
        foreach (var arena in stage.Arenas) arena.Locked.Clear();
    }

    private static void DisposeLevel(dc.pr.Level level)
    {
        if (!Stages.Remove(level.HashlinkPointer, out var stage)) return;
        if (!ReferenceEquals(stage.Level, level))
        {
            // The pointer was recycled; the old native level is gone, so do not touch its memory.
            Trace("arena.stale", new { phase = "dispose" });
            return;
        }
        int restored = stage.Originals.Count;
        RestoreAll(stage);
        Trace("arena.dispose", new { arenas = stage.Arenas.Count, restored });
    }

    private static void Fail(dc.pr.Level? level, string phase, Exception ex)
    {
        try
        {
            if (level is not null && Stages.TryGetValue(level.HashlinkPointer, out var stage) && ReferenceEquals(stage.Level, level))
            {
                RestoreAll(stage);
                foreach (var arena in stage.Arenas)
                {
                    if (arena.Phase is ArenaPhase.Waiting or ArenaPhase.Active)
                    {
                        arena.Phase = ArenaPhase.Failed;
                        arena.Boss = null;
                    }
                }
            }
        }
        catch (Exception inner)
        {
            Trace("arena.error", new { phase = phase + ".recovery", exception = inner.ToString() });
        }
        Trace("arena.error", new { phase, exception = ex.ToString() });
    }

    private static void Trace(string kind, object data)
    {
        try
        {
            if (!traceReady)
            {
                traceReady = true;
                traceFile = BiomeTrace.Init("biome-framework-playable.jsonl");
            }
            if (traceFile is null || Interlocked.Increment(ref traces) > 2048) return;
            BiomeTrace.Emit(traceFile, kind, data);
        }
        catch
        {
        }
    }
}
