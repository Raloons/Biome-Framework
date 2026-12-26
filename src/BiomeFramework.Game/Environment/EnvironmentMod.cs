using System.Diagnostics;
using BiomeFramework.Game;
using ModCore.Events.Interfaces;
using ModCore.Events.Interfaces.Game;
using ModCore.Mods;
using ModCore.Modules;
using ModCore.Utilities;

namespace BiomeFramework.Environment;

public sealed class EnvironmentMod(ModInfo info) : ModBase(info), IOnAfterLoadingAssets
{
    private static bool enabled;
    private static string? traceFile;
    private static BiomePlan? plan;
    private static Scene? scene;
    private static Lifts? lifts;
    private static long before;

    public override void Initialize()
    {
        // Both framework modules stay dormant unless a test copy arms them explicitly.
        if (System.Environment.GetEnvironmentVariable("BIOME_FRAMEWORK_ENABLE") != "1") return;
        traceFile = BiomeTrace.Init("biome-framework-environment.jsonl");
        using (var source = typeof(EnvironmentMod).Assembly.GetManifestResourceStream("biome-plan.json") ?? throw new InvalidDataException("biome-plan.json is missing"))
            plan = BiomePlan.Parse(source);
        enabled = true;
        NativeTexts.Install();
        NativeClutter.Install();
        dc.pr.Hook_Level.initRender += InitRender;
        dc.pr.Hook_Level.postUpdate += PostUpdate;
        dc.pr.Hook_Level.onDispose += DisposeLevel;
        Emit("armed", new { rooms = plan.Rooms.Count, level = BiomeProfile.Current.Level });
    }

    void IOnAfterLoadingAssets.OnAfterLoadingAssets()
    {
        if (enabled) FsPak.Instance.FileSystem.loadPak(Info.ModRoot!.GetFilePath("biome_environment.pak").AsHaxeString());
    }

    private static void InitRender(dc.pr.Hook_Level.orig_initRender orig, dc.pr.Level level)
    {
        Release("another level is drawn");
        orig(level);
        lifts = null;
        if (level.map?.id?.ToString() != BiomeProfile.Current.Level) return;
        lifts = new Lifts(level);
        try
        {
            long from = Stopwatch.GetTimestamp();
            var found = new List<PlacedRoom>();
            var native = level.map.rooms;
            for (int i = 0; i < native.length; i++)
                if (native.getDyn(i) is dc.level.Room room)
                {
                    string?[] names = [room.tplName?.ToString(), room.rTemplate?.ToString()];
                    string? ours = names.FirstOrDefault(n => n is not null && plan!.Rooms.ContainsKey(n));
                    found.Add(new(ours ?? names.FirstOrDefault(n => n is not null) ?? "?", room, ours is null ? null : plan!.Rooms[ours]));
                }
            if (found.All(r => r.Plan is null)) { Emit("skip", new { reason = "no room of ours" }); return; }
            scene = new Scene(level, [.. found], plan!);
            scene.Build();
            Follow(level);
            Emit("built", new { rooms = found.Select(r => new { r.Id, r.Room.x, r.Room.y, drawn = r.Plan is not null }), scene.Quads, scene.Pictures, milliseconds = Stopwatch.GetElapsedTime(from).TotalMilliseconds });
        }
        catch (Exception ex) { Fail("build", ex); }
    }

    private static void PostUpdate(dc.pr.Hook_Level.orig_postUpdate orig, dc.pr.Level level)
    {
        orig(level);
        try { Follow(level); }
        catch (Exception ex) { Fail("update", ex); }
        if (lifts is null || lifts.Level.HashlinkPointer != level.HashlinkPointer) return;
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(before, now).TotalSeconds;
        before = now;
        int called = lifts.Called;
        try { lifts.Update(seconds); }
        catch (Exception ex) { Emit("error", new { phase = "lifts", exception = ex.ToString() }); lifts = null; return; }
        if (lifts.Called != called) Emit("lift", new { lifts.Count, lifts.Called, lifts.Steps });
    }

    private static void Follow(dc.pr.Level level)
    {
        if (scene is null || scene.Level.HashlinkPointer != level.HashlinkPointer) return;
        var viewport = level.viewport;
        double rawWidth = viewport.wid, rawHeight = viewport.hei, zoom = viewport.zoom;
        double x = viewport.realX - rawWidth / 2 + rawWidth / (2 * zoom), y = viewport.realY - rawHeight / 2 + rawHeight / (2 * zoom);
        scene.Update(x, y, rawWidth / zoom, rawHeight / zoom, scene.Seconds);
        if (scene.Frames == 1 || scene.Frames % 600 == 0)
            Emit("camera", new { scene.Frames, x, y, zoom, scene.Showing, mean = scene.Microseconds / scene.Frames, most = scene.MostMicroseconds, bytes = scene.MostBytes });
    }

    private static void DisposeLevel(dc.pr.Hook_Level.orig_onDispose orig, dc.pr.Level level)
    {
        if (scene?.Level.HashlinkPointer == level.HashlinkPointer) Release("the level ended");
        if (lifts?.Level.HashlinkPointer == level.HashlinkPointer) lifts = null;
        orig(level);
    }

    // The game goes on with its own picture; nothing of the level is lost.
    private static void Fail(string phase, Exception ex)
    {
        Emit("error", new { phase, exception = ex.ToString() });
        Release("an error");
    }

    private static void Release(string reason)
    {
        if (scene is null) return;
        Emit("released", new { reason, scene.Frames, mean = scene.Frames == 0 ? 0 : scene.Microseconds / scene.Frames, most = scene.MostMicroseconds, bytes = scene.MostBytes });
        scene.Dispose();
        scene = null;
    }

    internal static void Emit(string kind, object data) => BiomeTrace.Emit(traceFile, kind, data);
}
