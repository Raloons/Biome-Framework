using System.Text;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Game;
using dc.h2d;
using ExampleBiome;

namespace BiomeFramework.Tests;

public static class DrawingTests
{
    private const double W = 640, H = 361;

    private sealed class BuiltState : IDisposable
    {
        public TempDir Temp { get; } = new();
        public string OutputDir { get; }
        public BiomePlan Plan { get; }
        public string PlanJson { get; }
        public ResolvedBiome Resolved { get; }

        public BuiltState()
        {
            var biome = ExampleDefinition.Create();
            OutputDir = Path.Combine(Temp.Path, "build");
            var result = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, OutputDir, new BiomeBuildOptions { UseGameTools = false });
            if (!result.Success) throw new InvalidOperationException("example offline build failed:\n" + result.Report.Format());
            Resolved = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Resolved!;
            dc.hxd.Loader.Root = Path.Combine(OutputDir, "plan");
            PlanJson = File.ReadAllText(Path.Combine(OutputDir, "plan", "biome-plan.json"));
            using var stream = File.OpenRead(Path.Combine(OutputDir, "plan", "biome-plan.json"));
            Plan = BiomePlan.Parse(stream);
        }

        public void Dispose() => Temp.Dispose();
    }

    private static readonly Lazy<BuiltState> Built = new(() => new BuiltState());
    private static BuiltState State => Built.Value;
    private static Biome ExampleBiome => ExampleDefinition.Create();

    public static void Cleanup()
    {
        if (Built.IsValueCreated) Built.Value.Dispose();
    }

    private sealed record Shown(Tile Tile, double X, double Y, double Scale, double Alpha, bool Smooth, int Depth);

    private static IEnumerable<dc.h2d.Object> All(dc.h2d.Object node) => node.Children.SelectMany(c => All(c).Prepend(c));
    private static bool Seen(dc.h2d.Object? node) => node is null || node.visible && Seen(node.Parent);

    private static List<Shown> Drawn(dc.pr.Level level, bool tiles = false) =>
        [.. level.scroller.Children.Select((root, order) => (root, order)).OrderBy(r => r.root.Depth).ThenBy(r => r.order).SelectMany(r => All(r.root)).Where(Seen).SelectMany(node => node switch
        {
            Bitmap b => [new Shown(b.tile, b.Parent!.x + b.x, b.Parent.y + b.y, b.scaleX, b.alpha, b.smooth, b.Parent.Depth)],
            TileGroup g when tiles => g.content.Quads.Select(q => new Shown(q.Tile, g.Parent!.x + q.X, g.Parent.y + q.Y, 1.0, 1.0, false, g.Parent.Depth)),
            _ => Enumerable.Empty<Shown>(),
        })];

    private static (dc.pr.Level Level, List<PlacedRoom> Rooms, Scene Scene) World(int seed = 0, bool build = true, BiomePlan? planOverride = null)
    {
        var plan = planOverride ?? State.Plan;
        var selected = ExampleBiome.Select(seed).Rooms;
        var placed = new List<(string Id, int X, int Y, int W, int H)>();
        int x = 20, floor = 200;
        foreach (string id in selected)
        {
            var room = plan.Rooms[id];
            placed.Add((id, x, floor - room.West, room.Width, room.Height));
            string roomName = id.StartsWith(BiomeProfile.Current.RoomPrefix, StringComparison.Ordinal) ? id[BiomeProfile.Current.RoomPrefix.Length..] : id;
            if (State.Resolved.RoomByName.TryGetValue(roomName, out var resolvedRoom)) floor = floor - room.West + resolvedRoom.East;
            x += room.Width - 1;
        }
        var level = new dc.pr.Level();
        void Set(int px, int py, int flags) => level.map.collisions.Values[px + py * level.map.wid] = flags;
        var rooms = new List<PlacedRoom>();
        foreach (var (id, rx, ry, rw, rh) in placed)
        {
            var room = new dc.level.Room { x = rx, y = ry, wid = rw, hei = rh, tplName = id };
            var p = plan.Rooms[id];
            for (int i = 0; i < p.Collision.Length; i++)
                if (p.Collision[i] != 0)
                    Set(room.x + i % p.Width, room.y + i / p.Width, p.Collision[i] switch { 1 => 3, 2 => 11, 6 => 512, 7 => 1536, _ => 16 });
            foreach (int i in p.Loose) Set(room.x + i % p.Width, room.y + i / p.Width, 3);
            rooms.Add(new PlacedRoom(id, room, p));
        }
        // A stock room before the run: its own walls, a ladder cell and a non-floor native flag.
        var way = new dc.level.Room { x = 0, y = rooms[0].Room.y + 5, wid = 21, hei = 24, tplName = "StockEntrance" };
        for (int yy = 0; yy < way.hei; yy++)
            for (int xx = 0; xx < way.wid - 1; xx++)
                if (yy is < 6 or > 14 || xx < 4)
                    Set(way.x + xx, way.y + yy, 3);
        Set(way.x + 10, way.y + 10, 64);
        Set(way.x + 12, way.y + 12, 16);
        rooms = [new("StockEntrance", way, null), .. rooms];
        var scene = new Scene(level, [.. rooms], plan);
        if (build) scene.Build();
        return (level, rooms, scene);
    }

    private static PlacedRoom Room(List<PlacedRoom> rooms, string name) => rooms.Single(r => r.Id == BiomeProfile.Current.RoomPrefix + name);
    private static (double X, double Y) Middle(PlacedRoom r) => ((r.Room.x + r.Room.wid / 2.0) * 24, (r.Room.y + (r.Plan?.West ?? 10)) * 24 - 60);
    private static bool IsPart(Shown d, string name) => d.Tile.File.EndsWith("/" + name + ".png", StringComparison.Ordinal);

    public static void Register(TestRunner runner)
    {
        runner.Case("drawing: every planned floor cell is painted once, with edges where needed, and stock rooms fall back to native cells", () =>
        {
            var seeds = new List<int> { 0, 1, 2 };
            foreach (string special in new[] { "Climb", "Lift", "Bridge", "Hall" })
            {
                int found = Enumerable.Range(0, 500).First(s => ExampleBiome.Select(s).Rooms.Contains(BiomeProfile.Current.RoomPrefix + special));
                if (!seeds.Contains(found)) seeds.Add(found);
            }
            foreach (int seed in seeds)
            {
                var (level, rooms, scene) = World(seed);
                int At(int x, int y) => level.map.collisions.getDyn(x + y * level.map.wid);
                var loose = rooms.Where(r => r.Plan is not null).SelectMany(r => r.Plan!.Loose.Select(i => (r.Room.x + i % r.Plan.Width, r.Room.y + i / r.Plan.Width))).ToHashSet();
                var beyond = rooms.Where(r => r.Plan?.Mass.Length == 2).SelectMany(r => Enumerable.Range(r.Room.x + r.Plan!.Mass[0], r.Plan.Mass[1])
                    .SelectMany(x => Enumerable.Range(1, 24).SelectMany(i => new[] { (x, r.Room.y - i), (x, r.Room.y + r.Room.hei + i - 1) }))).ToHashSet();
                bool Firm(int x, int y) => (At(x, y) & 11) == 3 && !loose.Contains((x, y)) || (At(x, y) & 512) != 0 || beyond.Contains((x, y));
                var painted = new Dictionary<(int, int), List<(Rect Part, int Order, int Depth)>>();
                int order = 0;
                foreach (var group in level.scroller.Children.SelectMany(All).OfType<TileGroup>())
                {
                    Check.True(group.Sent, "tiles were never sent to the card");
                    foreach (var q in group.content.Quads)
                    {
                        double qx = group.Parent!.x + q.X + (q.Tile.width == Tiles.EdgeWidth ? Tiles.EdgeOut : 0), qy = group.Parent.y + q.Y;
                        Check.True(qx % 24 == 0 && qy % 24 == 0, "tile is off the 24px grid");
                        var key = ((int)qx / 24, (int)qy / 24);
                        (painted.TryGetValue(key, out var there) ? there : painted[key] = []).Add((new Rect(q.Tile.X, q.Tile.Y, q.Tile.width, q.Tile.height), order++, group.Parent.Depth));
                    }
                }
                foreach (var ((x, y), parts) in painted)
                {
                    int native = At(x, y);
                    int kind = (native & 11) == 3 && !loose.Contains((x, y)) ? 1 : (native & 11) == 11 ? 2 : (native & 27) == 16 ? 3 : (native & 512) != 0 ? 6 : 0;
                    Check.True(kind != 0 || beyond.Contains((x, y)), $"{x},{y}: painted where nothing is");
                    Rect[] want = kind switch
                    {
                        1 => [Tiles.Place(Tiles.Stone(x, y, Firm)), Tiles.Place(Tiles.Border(x, y, Firm))],
                        2 => [Tiles.Place(Tiles.Landing)],
                        3 => [Tiles.Place(Tiles.Ladder)],
                        6 => [Tiles.Place(Tiles.Stair(x, y, (native & 1024) == 0 ? 6 : 7, (a, b) => (At(a, b) & 1536) switch { 512 => 6, 1536 => 7, _ => 0 }))],
                        _ => [Tiles.Place(Tiles.Stone(x, y, (_, _) => true))],
                    };
                    Check.True(want.All(w => parts.Any(p => p.Part == w)) && parts.All(p => want.Contains(p.Part)), $"{x},{y}: painted {string.Join(' ', parts.Select(p => p.Part))}, expected {string.Join(' ', want)}");
                    Check.True(parts.All(p => p.Depth == (kind is 2 or 3 ? 7 : 15)), $"{x},{y}: wrong depth");
                }
                int stone = 0;
                foreach (var (at, native) in level.map.collisions.Values)
                {
                    var cell = (at % level.map.wid, at / level.map.wid);
                    if (native is 0 or 64 || loose.Contains(cell)) continue;
                    stone++;
                    Check.True(painted.ContainsKey(cell), $"{cell} is not painted");
                }
                Check.True(beyond.All(painted.ContainsKey), "mass stone above/below rooms is missing");
                Check.Equal(order, scene.Quads, "quad count matches");
                Check.True(scene.Quads > 500, "expected a substantial floor");
                scene.Dispose();
            }
        });

        runner.Case("drawing: camera sweep never leaves out a visible picture, light or floor", () =>
        {
            var (level, rooms, scene) = World(0);
            var random = new Random(303);
            double right = rooms.Max(r => r.Room.x + r.Room.wid) * 24;
            var room0 = rooms[1].Room;
            for (int i = 0; i < 800; i++)
            {
                double x = random.NextDouble() * (right + 1000) - 500, y = (room0.y - 40 + random.NextDouble() * 120) * 24, w = 300 + random.NextDouble() * 1800, h = 200 + random.NextDouble() * 900;
                scene.Update(x, y, w, h, i * .37);
                var drawn = Drawn(level).ToLookup(d => d.Tile.File);
                foreach (var (_, room, p) in rooms)
                    foreach (var q in p?.Pictures ?? [])
                    {
                        double px = room.x * 24 + q.X + (x - (room.x + room.wid / 2.0) * 24) * (1 - q.Rate), py = room.y * 24 + q.Y + (y - (room.y + room.hei / 2.0) * 24) * (1 - q.Rate);
                        bool inside = px < x + w / 2 && px + q.Width * q.Size > x - w / 2 && py < y + h / 2 && py + q.Height * q.Size > y - h / 2;
                        Check.True(!inside || drawn[q.File].Any(d => Math.Abs(d.X - px) <= .5 && Math.Abs(d.Y - py) <= .5 && d.Scale == q.Size), q.File + " is missing or out of place");
                    }
                foreach (var group in level.scroller.Children.SelectMany(All).OfType<TileGroup>())
                    if (!Seen(group))
                        Check.False(group.content.Quads.Any(q => group.Parent!.x + q.X < x + w / 2 && group.Parent.x + q.X + q.Tile.width > x - w / 2 && group.Parent.y + q.Y < y + h / 2 && group.Parent.y + q.Y + q.Tile.height > y - h / 2), "a visible floor was hidden");
            }
            scene.Dispose();
        });

        runner.Case("drawing: sky fills every view, parallax ranks cover the width in order, hero depth stays free", () =>
        {
            var (level, rooms, scene) = World(0);
            foreach (var (w, h) in new[] { (640d, 361d), (2560d, 1080d), (400d, 1200d) })
                foreach (var room in rooms.Where(r => r.Plan is not null))
                {
                    var (x, y) = Middle(room);
                    scene.Update(x, y, w, h, 5);
                    var drawn = Drawn(level);
                    Check.True(drawn[0].Tile.File == State.Plan.Sky && drawn[0].X <= x - w / 2 && drawn[0].Y <= y - h / 2 &&
                               drawn[0].X + drawn[0].Tile.width * drawn[0].Scale >= x + w / 2 && drawn[0].Y + drawn[0].Tile.height * drawn[0].Scale >= y + h / 2, "sky does not fill the view");
                    int last = 0;
                    foreach (var layer in State.Plan.Layers)
                    {
                        int first = drawn.FindIndex(d => d.Tile.File == layer.File);
                        if (first < 0) continue;
                        Check.True(first > last, layer.File + " is out of order");
                        last = first;
                        double end = x - w / 2;
                        foreach (var d in drawn.Where(d => d.Tile.File == layer.File).OrderBy(d => d.X))
                        {
                            Check.True(d.X <= end + .01, "gap in " + layer.File);
                            end = d.X + d.Tile.width * d.Scale;
                        }
                        Check.True(end >= x + w / 2, layer.File + " ends before the view edge");
                    }
                    Check.True(level.scroller.Children.All(r => r.Depth is 0 or 5 or 7 or 15 or 16), "unexpected depth");
                    Check.True(drawn.All(d => d.Depth != 7), "a picture lies on the floor depth");
                }
            double Left(double x) { scene.Update(x, Middle(rooms[2]).Y, W, H, 5); return Drawn(level).Where(d => d.Tile.File == State.Plan.Layers[1].File).Min(d => d.X - x); }
            double at = Middle(rooms[2]).X;
            Check.True(Math.Abs(Left(at) - Left(at + 10) - 10 * State.Plan.Layers[1].RateX) < .26, "parallax ratio");
            scene.Dispose();
        });

        runner.Case("drawing: the lamp stands on its floor, its light breathes and the flame cycles through all frames", () =>
        {
            var (level, rooms, scene) = World(0);
            var start = Room(rooms, "Entrance");
            var (x, y) = Middle(start);
            var steps = new HashSet<int>();
            var lights = new HashSet<double>();
            for (int i = 0; i < 80; i++)
            {
                scene.Update(x, y, W, H, i / 20.0);
                var drawn = Drawn(level);
                var lamp = drawn.Single(d => IsPart(d, "pic-lamp"));
                var flame = drawn.Single(d => IsPart(d, "move-flame"));
                var glow = drawn.Single(d => IsPart(d, "pic-glow"));
                Check.Equal((start.Room.y + start.Plan!.West) * 24, lamp.Y + lamp.Tile.height, "lamp foot on floor");
                Check.Equal(5, lamp.Depth, "lamp behind hero");
                Check.True(drawn.IndexOf(glow) < drawn.IndexOf(lamp) && drawn.IndexOf(lamp) < drawn.IndexOf(flame), "glow, lamp, flame order");
                steps.Add(flame.Tile.X);
                lights.Add(glow.Alpha);
                Check.True(glow.Alpha is > .6 and < 1, "glow alpha pulses within bounds");
            }
            Check.Equal(8, steps.Count, "all 8 flame frames shown");
            Check.True(lights.Count > 10, "light value changes over time");
            scene.Dispose();
        });

        runner.Case("drawing: falling particles stay in their rectangle, fade and vary", () =>
        {
            int run = Enumerable.Range(0, 500).First(seed => ExampleBiome.Select(seed).Rooms.Contains(BiomeProfile.Current.RoomPrefix + "Hall"));
            var (level, rooms, scene) = World(run);
            var hall = Room(rooms, "Hall");
            var drop = hall.Plan!.Drops.Single();
            var (x, y) = Middle(hall);
            var seen = new HashSet<double>();
            int most = 0;
            for (double t = 0; t < drop.Seconds * 3; t += .05)
            {
                scene.Update(x, y, 1600, 900, t);
                var all = Drawn(level).Where(q => IsPart(q, "drop-mote")).ToArray();
                Check.True(all.All(q => q.X >= hall.Room.x * 24 && q.X <= (hall.Room.x + hall.Room.wid) * 24 &&
                                        q.Y >= hall.Room.y * 24 + drop.Y - .01 && q.Y <= hall.Room.y * 24 + drop.Y + drop.Fall &&
                                        q.Alpha is > 0 and <= 1), "particle out of bounds");
                foreach (var q in all) seen.Add(q.X);
                most = Math.Max(most, all.Length);
            }
            Check.True(most > drop.Count / 2, "enough particles at once");
            Check.True(seen.Count > drop.Count, "particles appear in different columns");
            scene.Dispose();
        });

        runner.Case("drawing: dispose restores hidden native layers, removes our roots, is idempotent and leaves textures cached", () =>
        {
            var (level, _, scene) = World(0);
            var d = level.lDisp;
            var theirs = new[] { d.groupBackWalls, d.groupBackWallProps, d.groupBackWallProps2, d.groupBackProps, d.groupFrontWalls, d.groupFrontWallProps, d.groupGameplayProps }
                .Select(g => g.Node).Append(d.parallaxes!.Node).ToArray();
            Check.True(theirs.All(n => !n.visible), "native layers hidden after build");
            var ours = level.scroller.Children.ToArray();
            scene.Dispose();
            scene.Dispose();
            Check.True(theirs.All(n => n.visible), "native layers restored");
            Check.Equal(0, level.scroller.Children.Count, "our roots removed");
            Check.True(ours.All(o => o.Removed), "roots marked removed");
            int frames = scene.Frames;
            scene.Update(0, 0, W, H, 1);
            Check.Equal(frames, scene.Frames, "update after dispose is a no-op");
            var (level2, _, scene2) = World(0);
            Check.True(scene2.Quads > 500, "second scene builds from cached textures");
            Check.True(level2.scroller.Children.Count > 0, "second scene attached");
            scene2.Dispose();
        });

        runner.Case("drawing: a failed build leaves the game's own picture alone and a failure can be cleaned up", () =>
        {
            var (level, _, scene) = World(0, build: false);
            TileGroup.Broken = true;
            try { Check.Throws<InvalidOperationException>(() => scene.Build(), "no more groups"); }
            finally { TileGroup.Broken = false; }
            Check.True(level.lDisp.groupBackWalls.Node.visible && level.lDisp.groupBackWalls.Node.visible, "native display untouched on failed build");
            scene.Dispose();
            Check.Equal(0, level.scroller.Children.Count, "partial roots removed on dispose");
            Check.True(level.lDisp.groupBackWalls.Node.visible, "native display still visible");

            // Missing texture in a plan is refused and cleans up too.
            string firstId = ExampleBiome.Select(0).Rooms[0];
            var brokenPlan = State.Plan with
            {
                Rooms = new(State.Plan.Rooms)
                {
                    [firstId] = State.Plan.Rooms[firstId] with { Pictures = [new(BiomeProfile.Current.Pictures + "missing.png", 0, 0, 10, 10)] },
                },
            };
            var (level2, _, scene2) = World(0, build: false, planOverride: brokenPlan);
            Check.Throws<InvalidDataException>(() => scene2.Build(), "is missing");
            Check.True(level2.lDisp.groupBackWalls.Node.visible, "native display untouched for missing texture");
            scene2.Dispose();
            Check.Equal(0, level2.scroller.Children.Count, "partial roots removed after missing texture");
        });

        runner.Case("drawing: floors that differ from the native collision are refused before hiding anything", () =>
        {
            var (level, rooms, scene) = World(0, build: false);
            var firstPlan = rooms[1].Plan!;
            int index = -1;
            for (int i = 0; i < firstPlan.Collision.Length; i++) if (firstPlan.Collision[i] == 1) { index = i; break; }
            Check.True(index >= 0, "stone cell exists");
            int px = rooms[1].Room.x + index % firstPlan.Width, py = rooms[1].Room.y + index / firstPlan.Width;
            level.map.collisions.Values[px + py * level.map.wid] = 0;
            Check.Throws<InvalidOperationException>(() => scene.Build(), "not where it was drawn");
            Check.True(level.lDisp.groupBackWalls.Node.visible, "native display still visible after refusal");
            scene.Dispose();

            var (level2, rooms2, scene2) = World(0, build: false);
            rooms2[1].Room.wid++;
            Check.Throws<InvalidOperationException>(() => scene2.Build(), "is");
            Check.True(level2.lDisp.groupBackWalls.Node.visible, "native display visible after size refusal");
            scene2.Dispose();

            Check.True(BiomePlan.Same(1, 3) && !BiomePlan.Same(1, 1), "stone flags");
            Check.True(BiomePlan.Same(2, 11) && !BiomePlan.Same(2, 3), "thin floor flags");
            Check.True(BiomePlan.Same(3, 16) && !BiomePlan.Same(3, 27), "ladder flags");
            Check.True(BiomePlan.Same(6, 512) && !BiomePlan.Same(6, 1536), "right stair flags");
            Check.True(BiomePlan.Same(7, 1536) && !BiomePlan.Same(7, 512), "left stair flags");
            Check.False(BiomePlan.Same(4, 0), "unknown plan cell never matches");
        });

        runner.Case("drawing: a wrong or unsafe plan is refused before anything is drawn", () =>
        {
            string text = State.PlanJson;
            BiomePlan Read(string json) => BiomePlan.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)));
            Read(text);
            var replacements = new (string From, string To)[]
            {
                ("\"schema\":\"bf-biome/1\"", "\"schema\":\"bf-biome/0\""),
                ("biomes/examplebiome/pic-lamp.png", "biomes/other/pic-lamp.png"),
                ("biomes/examplebiome/pic-lamp.png", "biomes/examplebiome/../pic-lamp.png"),
                ("\"width\":48", "\"width\":49"),
                ("\"collision\":[0", "\"collision\":[1"),
                ("\"collision\":[0", "\"collision\":[4"),
                ("\"alpha\":0.8", "\"alpha\":8"),
                ("\"steps\":8", "\"steps\":80"),
                ("\"across\":8", "\"across\":4"),
                ("\"width\":12,\"height\":16", "\"width\":13,\"height\":16"),
                ("\"rateX\":0.06", "\"rateX\":1.5"),
                (",\"at\":0.8,", ",\"at\":1.5,"),
                ("\"drift\":0}", "\"drift\":2000}"),
                ("\"sky\":\"biomes/examplebiome/sky.png\"", "\"sky\":\"biomes/other/sky.png\""),
                ("BF_ExampleBiome_Entrance", "Entrance"),
                ("\"seconds\":8", "\"seconds\":0"),
            };
            foreach (var (from, to) in replacements)
            {
                Check.Contains(text, from, "plan sample text");
                Check.Throws<InvalidDataException>(() => Read(text.Replace(from, to)));
            }
            Check.Throws<InvalidDataException>(() => Read("not json"), "plan");
        });

        runner.Case("drawing: readable things open only in this biome and by their own id; stock ones keep their behaviour", () =>
        {
            NativeTexts.Install();
            int theirs = 0;
            var hero = new dc.en.Hero();
            dc.en.inter.Examinable Thing(string id, string map)
            {
                var thing = new dc.en.inter.Examinable { customId = id, _level = new() };
                thing._level.map.id = map;
                dc.en.inter.Hook_Examinable.initGfx!(_ => { }, thing);
                dc.en.inter.Hook_Examinable.onActivate!((_, _, _) => theirs++, thing, hero, false);
                return thing;
            }
            var ours = Thing("example.notice", BiomeProfile.Current.Level);
            Check.Contains(ours.Tip, "Conservatory Notice");
            Check.True(ours.Said.Length > 10 && theirs == 0, "our notice opens without the stock handler");
            Check.True(Thing("example.notice", "PrisonStart").Said == "" && Thing("other.id", BiomeProfile.Current.Level) is { Said: "", Tip: "" } && theirs == 2, "other levels and ids use the stock handler");
        });

        runner.Case("drawing: native clutter stays out of this biome and nowhere else", () =>
        {
            NativeClutter.Install();
            int made = 0, relax = 0;
            bool wall = false;
            var tile = new Tile("x", 0, 0, 1, 1);
            foreach (string map in new[] { BiomeProfile.Current.Level, "PrisonStart" })
            {
                var display = new dc.level.disp.Prison();
                display.lmap!.id = map;
                var level = new dc.pr.Level();
                level.map.id = map;
                var zone = new dc.level.DecoZone();
                dc.pr.Hook_Level.generateBreakableProps!(_ => made++, level);
                dc.level.Hook_BiomeDisp._addFloorJunk!((_, _, _) => made++, display, zone, 1);
                dc.level.Hook_BiomeDisp._addWallJunk!((_, _, _, _) => made++, display, zone, 1, new HaxeProxy.Runtime.Ref<int>(ref relax));
                dc.level.Hook_BiomeDisp.renderFrontVegetation!(_ => made++, display);
                dc.level.Hook_BiomeDisp.addCeilingStamps!((_, _, _, _) => made++, display, new("x"), 1, 1);
                dc.level.Hook_BiomeDisp.addTorch!((_, _, _, _, _) => made++, display, 1, 1, tile, new HaxeProxy.Runtime.Ref<bool>(ref wall));
                dc.level.disp.Hook_Prison.addSuspendedCage!((_, _, _, _) => made++, display, 1, 1, 1);
                Check.Equal(map == "PrisonStart" ? 7 : 0, made, "clutter calls in " + map);
            }
        });

        runner.Case("drawing: lift safety net only calls lifts for a hero waiting beside the shaft", () =>
        {
            int Calls(int column, int row, double seconds, bool falling = false, int wall = -1)
            {
                var level = new dc.pr.Level();
                var lift = new dc.en.inter.elevator.SimpleElevator(20, 10, 4, 20, false);
                level.entities.All.Add(lift);
                if (wall >= 0) level.map.collisions.Values[wall + row * level.map.wid] = 3;
                level.game!.hero!.cx = column;
                level.game.hero.cy = row;
                level.game.hero.dy = falling ? 1 : 0;
                var lifts = new Lifts(level);
                for (double t = 0; t < seconds; t += 1 / 60.0) { lifts.Update(1 / 60.0); lift.Move(); }
                return lift.Calls;
            }
            Check.Equal(1, Calls(18, 10, 2), "comes from the left");
            Check.Equal(1, Calls(25, 10, 2), "comes from the right");
            Check.Equal(0, Calls(18, 10, 1), "does not come at once");
            Check.Equal(0, Calls(15, 10, 3), "too far");
            Check.Equal(0, Calls(21, 10, 3), "inside the shaft");
            Check.Equal(0, Calls(18, 29, 3), "beyond the bottom");
            Check.Equal(0, Calls(18, 10, 3, falling: true), "while falling");
            Check.Equal(0, Calls(18, 10, 3, wall: 19), "through a wall");
        });

        runner.Case("drawing: still camera writes nothing and update allocates nothing", () =>
        {
            var (_, rooms, scene) = World(0);
            var (x, y) = Middle(rooms[2]);
            for (int i = 0; i < 400; i++) scene.Update(x + i, y, W, H, i * .1);
            scene.Update(x, y, W, H, 40.001);
            int writes = dc.h2d.Object.Writes;
            scene.Update(x, y, W, H, 40.001);
            Check.Equal(writes, dc.h2d.Object.Writes, "setters called with nothing changed");
            long memory = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 300; i++) scene.Update(x + i * 3, y, W, H, 41 + i * .1);
            memory = GC.GetAllocatedBytesForCurrentThread() - memory;
            Check.Equal(0L, memory, "bytes allocated during updates");
            scene.Dispose();
        });

        runner.Case("drawing: the engine is told of every new place so pictures do not stay stale", () =>
        {
            var (level, rooms, scene) = World(0);
            var (x, y) = Middle(rooms[1]);
            for (int i = 0; i < 60; i++)
            {
                scene.Update(x + i * 7, y + i % 5, W, H, i * .2);
                Check.False(level.scroller.Children.Where(Seen).SelectMany(All).Any(o => Seen(o) && o.Stale()), "an object stayed where it was");
            }
            scene.Dispose();
        });

        runner.Case("drawing: pure motion helpers are deterministic and bounded", () =>
        {
            Check.True(Math.Abs(Motion.Fit(400, 1200, 480, 270) - 1200.0 / 270) < 1e-12, "fit uses the larger dimension");
            Check.Equal(1.25, Motion.Quarter(1.24), "quarter rounding");
            var frames = Enumerable.Range(0, 40).Select(i => Motion.Step(i / 10.0, 3, 8, 10)).ToHashSet();
            Check.Equal(8, frames.Count, "step cycles through every frame");
            Check.Equal(0.5, Motion.Light(0.5, 0, 12.3, 4), "no pulse returns alpha");
            Check.True(Enumerable.Range(0, 100).Select(i => Motion.Light(0.6, 0.2, i / 20.0, 1)).All(a => a is >= 0 and <= 1), "pulsed light stays in 0..1");
            var drop = new Drops("x", 2, 2, 50, 20, 80, 200, 10, 4);
            foreach (int n in Enumerable.Range(0, 20))
            {
                var (dx, dy, alpha) = Motion.Drop(drop, n, n * 0.7);
                Check.True(dx >= -40 && dx <= 40 && dy >= 0 && dy < 200 && alpha is >= 0 and <= 1, "drop stays in bounds");
            }
            // pure LiftCall rules: 1.5 seconds of waiting beside the shaft, max 0.1 s credited per call
            var call = new LiftCall();
            Check.True(LiftCall.Beside(17, 20, 23) && LiftCall.Beside(26, 20, 23) && !LiftCall.Beside(20, 20, 23), "beside shaft only");
            Check.False(call.Step(1.0, still: false, at: 10, top: 10, bottom: 30, row: 15, resting: true, open: true), "not still");
            bool called = false;
            for (int i = 0; i < 14; i++) called |= call.Step(0.1, still: true, at: 10, top: 10, bottom: 30, row: 15, resting: true, open: true);
            Check.False(called, "does not call before 1.5 seconds");
            Check.True(call.Step(0.1, still: true, at: 10, top: 10, bottom: 30, row: 15, resting: true, open: true), "calls after 1.5 seconds");
            Check.False(call.Step(0.1, still: true, at: 10, top: 10, bottom: 30, row: 15, resting: true, open: true), "resets the timer after calling");
        });
    }
}
