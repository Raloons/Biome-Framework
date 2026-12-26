using System.Diagnostics;
using BiomeFramework.Game;
using ModCore.Utilities;

namespace BiomeFramework.Environment;

// Without a plan it is one of the game's own rooms: the way in or the way out.
internal sealed record PlacedRoom(string Id, dc.level.Room Room, RoomPlan? Plan);

internal sealed class Scene(dc.pr.Level level, PlacedRoom[] rooms, BiomePlan biome) : IDisposable
{
    // Res.loadCache owns the textures, so views of them are never disposed.
    private static readonly Dictionary<string, dc.h2d.Tile> Files = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, dc.h2d.Tile> Cells = [];

    private readonly List<dc.h2d.Object> roots = [];
    private readonly List<(dc.h2d.Object Node, bool Visible)> hidden = [];
    private readonly List<Batch> batches = [];
    private readonly List<(Still Still, Picture Picture, int Number)> stills = [];
    private readonly List<(Still Still, Moving Moving, dc.h2d.Tile[] Pictures, int Number)> moving = [];
    private readonly List<(Still Still, Drops Drops, int Number)> drops = [];
    private readonly Still[] ranks = new Still[biome.Layers.Length * 2];
    private readonly HashSet<(int X, int Y)> loose = [], beyond = [];
    private readonly long started = Stopwatch.GetTimestamp();
    private (double X, double Y)[] doors = [];
    private Still? sky;
    private SceneAtmosphere? atmosphere;
    private bool disposed;

    internal dc.pr.Level Level => level;
    internal int Frames { get; private set; }
    internal int Quads { get; private set; }
    internal int Pictures => stills.Count + moving.Count;
    internal int Showing { get; private set; }
    internal int AtmosphereVisible => atmosphere?.VisibleSprites ?? 0;
    internal double MostMicroseconds { get; private set; }
    internal double Microseconds { get; private set; }
    internal long MostBytes { get; private set; }

    private sealed class Still(dc.h2d.Bitmap bitmap, double width, double height, double x = 0, double y = 0, double size = 1)
    {
        internal readonly dc.h2d.Bitmap Bitmap = bitmap;
        internal readonly double X = x, Y = y, Size = size;
        private readonly DisplayState state = new();
        private double alpha = 1;
        internal int Tile = -1;

        internal bool Show(ViewRect view, double x, double y, double scale = 1, double opacity = 1)
        {
            bool visible = opacity > 0 && view.Intersects(x, y, width, height, scale);
            var changes = state.Change(visible, x, y, scale);
            if ((changes & DisplayChange.X) != 0) Bitmap.x = x;
            if ((changes & DisplayChange.Y) != 0) Bitmap.y = y;
            if ((changes & DisplayChange.Scale) != 0) Bitmap.scaleX = Bitmap.scaleY = scale;
            // The engine only looks at a new place when told, even while the camera stands still.
            if ((changes & (DisplayChange.X | DisplayChange.Y | DisplayChange.Scale)) != 0) Bitmap.posChanged = true;
            if (visible && opacity != alpha) Bitmap.alpha = alpha = opacity;
            if ((changes & DisplayChange.Visibility) != 0) Bitmap.visible = visible;
            return visible;
        }
    }

    private sealed class Batch(dc.h2d.Object root, dc.h2d.TileGroup group)
    {
        private double left = double.PositiveInfinity, top = double.PositiveInfinity, right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        private bool? visible;

        internal void Add(int x, int y, int tile)
        {
            var place = Tiles.Place(tile);
            group.content.add(x, y, 1, 1, 1, 1, Cell(tile, place));
            left = Math.Min(left, root.x + x); top = Math.Min(top, root.y + y);
            right = Math.Max(right, root.x + x + place.W); bottom = Math.Max(bottom, root.y + y + place.H);
        }

        internal void Done() => group.invalidate();

        internal void Show(ViewRect view)
        {
            bool now = view.Intersects(left, top, right - left, bottom - top);
            if (visible != now) root.visible = now;
            visible = now;
        }
    }

    private static dc.h2d.Tile Load(string file, int width, int height)
    {
        if (Files.TryGetValue(file, out var tile)) return tile;
        var image = dc.hxd.Res.Class.get_loader().loadCache(file.AsHaxeString(), dc.hxd.res.Image.Class) as dc.hxd.res.Image
            ?? throw new InvalidDataException(file + " is missing");
        tile = image.toTile();
        if (tile.width != width || tile.height != height) throw new InvalidDataException($"{file} is {tile.width} x {tile.height}");
        return Files[file] = tile;
    }

    private static dc.h2d.Tile Sub(dc.h2d.Tile of, Rect at)
    {
        int dx = 0, dy = 0;
        return of.sub(at.X, at.Y, at.W, at.H, ref dx, ref dy);
    }

    private static dc.h2d.Tile Atlas() => Load(BiomeProfile.Current.Pictures + "atlas.png", Tiles.Size, Tiles.Size);
    private static dc.h2d.Tile Cell(int tile, Rect place) => Cells.TryGetValue(tile, out var view) ? view : Cells[tile] = Sub(Atlas(), place);

    internal void Build()
    {
        var depths = dc.Const.Class;
        if (depths.GRID != 24) throw new InvalidOperationException("the game's cells are not 24 pixels");
        foreach (var (id, room, plan) in rooms) if (plan is not null) Check(id, room, plan);

        foreach (var (_, room, plan) in rooms)
        {
            foreach (int cell in plan?.Loose ?? []) loose.Add((room.x + cell % plan!.Width, room.y + cell / plan.Width));
            if (plan?.Mass is [var from, var many])
                for (int x = room.x + from; x < room.x + from + many; x++)
                    for (int i = 1; i <= BiomePlan.Beyond; i++) { beyond.Add((x, room.y - i)); beyond.Add((x, room.y + plan.Height + i - 1)); }
        }
        doors = [.. rooms.Where(r => r.Plan is not null).OrderBy(r => r.Room.x).Select(r => (r.Room.x * 24.0, (r.Room.y + r.Plan!.West) * 24.0))];

        // From far to near; the order of creation is the order of drawing.
        var back = Root("back", depths.DP_BACKGROUND);
        sky = Make(back, Load(biome.Sky, biome.SkyWidth, biome.SkyHeight), biome.SkyWidth, biome.SkyHeight, smooth: true);
        for (int i = 0; i < ranks.Length; i++) ranks[i] = biome.Layers[i / 2] is var l ? Make(back, Load(l.File, l.Width, l.Height), l.Width, l.Height) : null!;
        Things("back", back);
        Things("room", Root("room", depths.DP_ROOM_BACK));
        foreach (var (_, room, plan) in rooms) Floors(room, plan, Group(room, "landings", depths.DP_ROOM_MAIN_BACK), Group(room, "stone", depths.DP_FOREGROUND));
        foreach (var (_, room, plan) in rooms) if (plan?.Mass is [var from, var many]) { Walls(room, room.y - BiomePlan.Beyond, from, many); Walls(room, room.y + plan.Height, from, many); }
        Things("over", Root("over", depths.DP_FOREGROUND));
        Things("front", Root("front", depths.DP_FOREGROUND_FX));
        // Optional additive atmosphere extension: weather/fog particles and ambient tint overlays.
        // Missing extension leaves the scene untouched; missing sprites throw before native layers hide.
        atmosphere = SceneAtmosphere.Create(level, biome, rooms, Load, Root);

        // Only now, with everything of ours in place, does the game's own picture of the level go. Remove a line to keep that part.
        Hide(level.lDisp.groupBackWalls);
        Hide(level.lDisp.groupBackWallProps);
        Hide(level.lDisp.groupBackWallProps2);
        Hide(level.lDisp.groupBackProps);
        Hide(level.lDisp.groupFrontWalls);
        Hide(level.lDisp.groupFrontWallProps);
        Hide(level.lDisp.groupGameplayProps);
        if (level.lDisp.parallaxes is { } far)
            for (int i = 0; i < far.length; i++) Hide(far.getDyn(i) as dc.h2d.Object);
    }

    private void Things(string depth, dc.h2d.Object parent)
    {
        foreach (var (_, room, plan) in rooms)
        {
            if (plan is null) continue;
            int number = 0;
            foreach (var p in plan.Pictures)
            {
                number++;
                if (p.Depth != depth) continue;
                double left = room.x * 24 + p.X, top = room.y * 24 + p.Y;
                double mx = p.Rate < 1 ? (room.x + plan.Width / 2.0) * 24 : left + p.Width * p.Size / 2, my = p.Rate < 1 ? (room.y + plan.Height / 2.0) * 24 : top + p.Height * p.Size / 2;
                stills.Add((Make(parent, Load(p.File, p.Width, p.Height), p.Width, p.Height, left - (1 - p.Rate) * mx, top - (1 - p.Rate) * my, p.Size != 1, p.Size), p, number));
            }
            foreach (var m in plan.Moving)
            {
                number++;
                if (m.Depth != depth) continue;
                var sheet = Load(m.File, m.SheetWidth, m.SheetHeight);
                dc.h2d.Tile[] pictures = [.. Enumerable.Range(0, m.Steps).Select(i => Sub(sheet, new(i % m.Across * m.Width, i / m.Across * m.Height, m.Width, m.Height)))];
                moving.Add((Make(parent, pictures[0], m.Width, m.Height, room.x * 24 + m.X, room.y * 24 + m.Y), m, pictures, number));
            }
            if (depth != "room") continue;
            foreach (var d in plan.Drops)
                for (int i = 0; i < d.Count; i++) drops.Add((Make(parent, Load(d.File, d.Width, d.Height), d.Width, d.Height, room.x * 24 + d.X, room.y * 24 + d.Y), d, i));
        }
    }

    private void Check(string id, dc.level.Room room, RoomPlan plan)
    {
        if (room.wid != plan.Width || room.hei != plan.Height) throw new InvalidOperationException($"{id} is {room.wid} x {room.hei}");
        for (int i = 0; i < plan.Collision.Length; i++)
        {
            int x = room.x + i % plan.Width, y = room.y + i / plan.Width;
            if (plan.Collision[i] != 0 && !BiomePlan.Same(plan.Collision[i], Native(x, y))) throw new InvalidOperationException($"{id}: the floor at {x},{y} is not where it was drawn");
        }
    }

    private int Native(int x, int y) => Convert.ToInt32(level.map.collisions.getDyn(x + y * level.map.wid));
    private bool SolidAt(int x, int y) => Kind(x, y) is 6 or 7 || beyond.Contains((x, y)) || Kind(x, y) == 1 && !loose.Contains((x, y));

    private int Kind(int x, int y) => x >= 0 && y >= 0 && x < level.map.wid && y < level.map.hei ? Array.Find(Kinds, k => BiomePlan.Same(k, Native(x, y))) : 0;
    private static readonly int[] Kinds = [1, 2, 3, 6, 7];

    // The stone of one room. The game's own two rooms, the way in and the way out, get the same, or the level would begin and
    // end in blocks of another place. Neighbours are asked of the level, so stone runs on from room to room.
    private void Floors(dc.level.Room room, RoomPlan? plan, Batch landings, Batch stone)
    {
        int width = room.wid;
        int[] cells = plan?.Collision ?? [.. Enumerable.Range(0, width * room.hei).Select(i => Kind(room.x + i % width, room.y + i / width))];
        for (int i = 0; i < cells.Length; i++)
            switch (cells[i])
            {
                case 1: Put(stone, i % width, i / width, Tiles.Stone(room.x + i % width, room.y + i / width, SolidAt)); break;
                case 2: Put(landings, i % width, i / width, Tiles.Landing); break;
                case 3: Put(landings, i % width, i / width, Tiles.Ladder); break;
            }
        // Edges reach over the cells beside them, so they come after all the stone, and steps lie over both.
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] == 1) Put(stone, i % width, i / width, Tiles.Border(room.x + i % width, room.y + i / width, SolidAt), Tiles.EdgeOut);
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] is 6 or 7) Put(stone, i % width, i / width, Tiles.Stair(room.x + i % width, room.y + i / width, cells[i], Kind));
        landings.Done(); stone.Done();
    }

    private void Put(Batch batch, int cx, int cy, int tile, int left = 0) { batch.Add(cx * 24 - left, cy * 24, tile); Quads++; }

    private void Walls(dc.level.Room room, int top, int from, int many)
    {
        var batch = Group(room, "beyond", dc.Const.Class.DP_FOREGROUND);
        for (int y = top; y < top + BiomePlan.Beyond; y++)
            for (int x = room.x + from; x < room.x + from + many; x++) Put(batch, x - room.x, y - room.y, Tiles.Stone(x, y, static (_, _) => true));
        batch.Done();
    }

    private dc.h2d.Object Root(string name, int depth)
    {
        var root = new dc.h2d.Object(null!);
        roots.Add(root);   // ours before it is attached, so a failure can still take it away
        root.name = ("bf.biome." + name).AsHaxeString();
        level.scroller.addChildAt(root, depth);
        return root;
    }

    private static Still Make(dc.h2d.Object parent, dc.h2d.Tile tile, int width, int height, double x = 0, double y = 0, bool smooth = false, double size = 1) =>
        new(new dc.h2d.Bitmap(tile, parent) { smooth = smooth, alpha = 1 }, width, height, x, y, size);

    private Batch Group(dc.level.Room room, string name, int depth)
    {
        var root = Root(name, depth);
        root.x = room.x * 24;
        root.y = room.y * 24;
        var batch = new Batch(root, new dc.h2d.TileGroup(Atlas(), root) { smooth = false });
        batches.Add(batch);
        return batch;
    }

    private void Hide(dc.h2d.Object? node)
    {
        if (node is null) return;
        hidden.Add((node, node.visible));
        node.visible = false;
    }

    private void Hide(dc.libs.heaps.StaticGeometryGroup group)
    {
        if (group is null) return;
        var parts = group.getTileGroups();
        for (int i = 0; i < 256 && parts.hasNext(); i++) Hide(parts.next());
    }

    internal double Seconds => Stopwatch.GetElapsedTime(started).TotalSeconds;

    private double Floor(double x)
    {
        if (doors.Length == 0) return 0;
        int i = 0;
        while (i < doors.Length - 1 && x >= doors[i + 1].X) i++;
        if (i == doors.Length - 1) return doors[i].Y;
        return doors[i].Y + (doors[i + 1].Y - doors[i].Y) * Math.Clamp((x - doors[i].X) / Math.Max(1, doors[i + 1].X - doors[i].X), 0, 1);
    }

    internal void Update(double x, double y, double width, double height, double seconds)
    {
        if (disposed) return;
        long bytes = GC.GetAllocatedBytesForCurrentThread(), from = Stopwatch.GetTimestamp();
        var view = ViewRect.Camera(x, y, width, height);
        double left = x - width / 2, top = y - height / 2, lift = Floor(x) - y;
        int showing = 0;
        foreach (var batch in batches) batch.Show(view);

        double fit = Motion.Fit(width, height, biome.SkyWidth, biome.SkyHeight);
        sky!.Show(view, x - biome.SkyWidth * fit / 2, y - biome.SkyHeight * fit / 2, fit);
        for (int i = 0; i < biome.Layers.Length; i++)
        {
            var at = Motion.Place(biome.Layers[i], x, lift, width, height, seconds);
            ranks[i * 2].Show(view, left + at.X, top + at.Y, at.Scale);
            ranks[i * 2 + 1].Show(view, left + at.X + biome.Layers[i].Width * at.Scale, top + at.Y, at.Scale);
        }
        foreach (var (still, p, number) in stills)
            if (still.Show(view, Math.Round(still.X + (1 - p.Rate) * x), Math.Round(still.Y + (1 - p.Rate) * y), still.Size, Motion.Light(p.Alpha, p.Pulse, seconds, number))) showing++;
        foreach (var (still, m, pictures, number) in moving)
        {
            if (!still.Show(view, still.X, still.Y)) continue;
            showing++;
            int now = Motion.Step(seconds, number, m.Steps, m.PerSecond);
            if (still.Tile != now) still.Bitmap.tile = pictures[still.Tile = now];
        }
        foreach (var (still, d, number) in drops)
        {
            var (dx, dy, alpha) = Motion.Drop(d, number, seconds);
            still.Show(view, still.X + dx, still.Y + dy, 1, alpha);
        }
        atmosphere?.Update(x, y, width, height, seconds);

        Showing = showing;
        Frames++;
        double took = Stopwatch.GetElapsedTime(from).TotalMicroseconds;
        Microseconds += took;
        MostMicroseconds = Math.Max(MostMicroseconds, took);
        MostBytes = Math.Max(MostBytes, GC.GetAllocatedBytesForCurrentThread() - bytes);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // The game may have cleared either of these already.
        atmosphere?.Dispose();
        atmosphere = null;
        foreach (var root in roots) { try { root.remove(); } catch { } }
        foreach (var (node, visible) in hidden) { try { node.visible = visible; } catch { } }
        roots.Clear(); hidden.Clear(); batches.Clear(); stills.Clear(); moving.Clear(); drops.Clear();
    }
}
