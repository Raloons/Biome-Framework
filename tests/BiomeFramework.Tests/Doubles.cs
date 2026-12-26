// Stand-ins for the parts of the game the environment drawing code talks to. They remember
// every setter and tile so tests can inspect what would be drawn. They do not model the real
// renderer, lighting or native engine behaviour.
using System.Buffers.Binary;

namespace HaxeProxy.Runtime
{
    public ref struct Ref<T>(ref T value) { public ref T Value = ref value; }
}

namespace ModCore.Utilities
{
    internal static class Strings { public static string AsHaxeString(this string value) => value; }
}

namespace dc.h2d
{
    public abstract class BlendMode { public sealed class Add : BlendMode; }
    public class Object
    {
        public BlendMode? blendMode;
        public static int Writes;
        public readonly List<Object> Children = [];
        public Object? Parent;
        public bool Removed;
        public int Depth;
        public string name = "";
        private double px, py, sx = 1, sy = 1, opacity = 1;
        public bool posChanged;
        private (double, double, double, double) drawn = (0, 0, 1, 1);
        public bool Stale() { bool stale = !posChanged && drawn != (px, py, sx, sy); if (posChanged) drawn = (px, py, sx, sy); posChanged = false; return stale || Children.Any(c => c.Stale()); }
        public Object(Object? parent) { Parent = parent; posChanged = parent is not null; parent?.Children.Add(this); }
        public bool visible = true;
        private bool listed = true;
        public bool set_visible(bool value) { visible = listed = value; Writes++; return value; }
        public bool Unlisted => visible && !listed || Children.Any(c => c.visible && c.Unlisted);
        public void List() { listed = visible; foreach (var c in Children) c.List(); }
        public double x { get => px; set { px = value; Writes++; } }
        public double y { get => py; set { py = value; Writes++; } }
        public double rotation; public double scaleX { get => sx; set { sx = value; Writes++; } }
        public double scaleY { get => sy; set { sy = value; Writes++; } }
        public double alpha { get => opacity; set { opacity = value; Writes++; } }
        public void addChildAt(Object child, int depth) { child.Parent = this; child.Depth = depth; child.posChanged = true; Children.Add(child); }
        public void addChild(Object child) { child.Parent = this; child.posChanged = true; Children.Add(child); }
        public void remove() { Removed = true; Parent?.Children.Remove(this); }
    }
    public sealed class Colour
    {
        private double a = 1, b = 1, c = 1;
        public double x { get => a; set { a = value; Object.Writes++; } }
        public double y { get => b; set { b = value; Object.Writes++; } }
        public double z { get => c; set { c = value; Object.Writes++; } }
    }
    public class Drawable(Object? parent) : Object(parent) { public readonly Colour color = new(); }
    public sealed class Tile(string file, int x, int y, int w, int h)
    {
        public static int Created;
        public readonly string File = file;
        public readonly int X = x, Y = y;
        public readonly int Number = ++Created;
        public int width => w;
        public int height => h;
        public Tile sub(int sx, int sy, int sw, int sh, ref int dx, ref int dy)
        {
            if (sx < 0 || sy < 0 || sx + sw > w || sy + sh > h) throw new InvalidOperationException($"{File}: {sx},{sy} {sw} x {sh} is outside the picture");
            return new(File, X + sx, Y + sy, sw, sh);
        }
    }
    public sealed class Bitmap : Drawable
    {
        private Tile t;
        public Bitmap(Tile tile, Object parent) : base(parent) => t = tile;
        public Tile tile { get => t; set { t = value; Writes++; } }
        public bool smooth;
    }
    public sealed class TileGroup : Drawable
    {
        public static bool Broken;
        public TileGroup(Tile tile, Object parent) : base(parent) { if (Broken) throw new InvalidOperationException("no more groups"); }
        public bool smooth, Sent;
        public readonly Content content = new();
        public void invalidate() => Sent = true;
    }
    public sealed class Content
    {
        public readonly List<(int X, int Y, Tile Tile)> Quads = [];
        public void add(int x, int y, double r, double g, double b, double a, Tile tile) => Quads.Add((x, y, tile));
    }
}

namespace dc.h3d { public sealed class Vector { public double x = .25, y = .18, z = .56; } }

namespace dc.hxd.res
{
    public sealed class Image(string file, string path)
    {
        public static readonly object Class = new();
        public dc.h2d.Tile toTile()
        {
            var head = File.ReadAllBytes(path);
            return new(file, 0, 0, BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16, 4)), BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20, 4)));
        }
    }

    public sealed class Sound(string file)
    {
        public static readonly object Class = new();
        public readonly string File = file;
    }
}

namespace dc.hxd.snd
{
    public sealed class Channel
    {
        public string? File;
        public double? StartVolume;
        public int StopCalls;
        public bool Stopped;
        public void stop() { Stopped = true; StopCalls++; }
    }
}

namespace dc.hxd
{
    public static class Res { public static readonly Loader Class = new(); }
    public sealed class Loader
    {
        public static string Root = "";
        public readonly List<string> Requested = [];
        public Loader get_loader() => this;
        public object? loadCache(string file, object type)
        {
            Requested.Add(file);
            string path = Path.Combine(Root, file);
            if (!File.Exists(path)) return null;
            return type == dc.hxd.res.Sound.Class ? new dc.hxd.res.Sound(file) : new dc.hxd.res.Image(file, path);
        }
    }
}

namespace dc.libs.heaps
{
    public sealed class StaticGeometryGroup
    {
        public readonly dc.h2d.Object Node = new(null);
        public Walk getTileGroups() => new([Node]);
    }
    public sealed class Walk(dc.h2d.Object[] items) { private int at; public bool hasNext() => at < items.Length; public dc.h2d.Object next() => items[at++]; }
}

namespace dc.level
{
    public sealed class Room { public int x, y, wid, hei; public string? tplName; public string? rTemplate; }
    public sealed class LevelAudio
    {
        public readonly List<string> AmbientLoops = [];
        public readonly List<double?> AmbientVolumes = [];
        public readonly List<dc.hxd.snd.Channel> Channels = [];
        public readonly List<string> Events = [];
        public readonly List<double?> EventVolumes = [];
        public dc.hxd.snd.Channel addAmbientLoop(dc.hxd.res.Sound snd, double? volume)
        {
            var channel = new dc.hxd.snd.Channel { File = snd.File, StartVolume = volume };
            Channels.Add(channel);
            AmbientLoops.Add(snd.File);
            AmbientVolumes.Add(volume);
            return channel;
        }
        public object playEvent(dc.hxd.res.Sound snd, double? volume, double? pitch, dc.String? group)
        {
            Events.Add(snd.File);
            EventVolumes.Add(volume);
            return new object();
        }
    }
    public sealed class LevelMap { public int wid = 1300, hei = 440; public string? id = "BF_ExampleBiome"; public readonly Cells collisions = new(); }
    public sealed class Cells { public readonly Dictionary<int, int> Values = []; public int getDyn(int at) => Values.GetValueOrDefault(at); }
    public sealed class DecoZone;
    public class BiomeDisp
    {
        public LevelMap? lmap = new();
        public dc.libs.heaps.StaticGeometryGroup groupBackWalls = new(), groupBackWallProps = new(), groupBackWallProps2 = new(), groupBackProps = new(), groupFrontWalls = new(), groupFrontWallProps = new(), groupGameplayProps = new();
        public Far? parallaxes = new();
    }
    public sealed class Far { public readonly dc.h2d.Object Node = new(null); public int length => 1; public object getDyn(int i) => Node; }
    public static class Hook_BiomeDisp
    {
        public delegate void orig__addFloorJunk(BiomeDisp self, DecoZone z, double density);
        public delegate void hook__addFloorJunk(orig__addFloorJunk orig, BiomeDisp self, DecoZone z, double density);
        public delegate void orig__addWallJunk(BiomeDisp self, DecoZone z, double density, HaxeProxy.Runtime.Ref<int> nrelax);
        public delegate void hook__addWallJunk(orig__addWallJunk orig, BiomeDisp self, DecoZone z, double density, HaxeProxy.Runtime.Ref<int> nrelax);
        public delegate void orig_renderFrontVegetation(BiomeDisp self);
        public delegate void hook_renderFrontVegetation(orig_renderFrontVegetation orig, BiomeDisp self);
        public delegate void orig_addCeilingStamps(BiomeDisp self, String name, double? scale, double? ratio);
        public delegate void hook_addCeilingStamps(orig_addCeilingStamps orig, BiomeDisp self, String name, double? scale, double? ratio);
        public delegate void orig_addTorch(BiomeDisp self, double px, double py, dc.h2d.Tile back, HaxeProxy.Runtime.Ref<bool> checkWallUsed);
        public delegate void hook_addTorch(orig_addTorch orig, BiomeDisp self, double px, double py, dc.h2d.Tile back, HaxeProxy.Runtime.Ref<bool> checkWallUsed);
        public static hook_addTorch? addTorch;
        public static hook__addFloorJunk? _addFloorJunk;
        public static hook__addWallJunk? _addWallJunk;
        public static hook_renderFrontVegetation? renderFrontVegetation;
        public static hook_addCeilingStamps? addCeilingStamps;
    }
}

namespace dc.level.disp
{
    public sealed class Prison : BiomeDisp;
    public static class Hook_Prison
    {
        public delegate void orig_addSuspendedCage(Prison self, int px, int py, int height);
        public delegate void hook_addSuspendedCage(orig_addSuspendedCage orig, Prison self, int px, int py, int height);
        public static hook_addSuspendedCage? addSuspendedCage;
    }
}

namespace dc
{
    public sealed class String(string text) { public override string ToString() => text; }
    public static class Const { public static readonly Numbers Class = new(); }
    public sealed class Numbers { public int GRID => 24; public int DP_BACKGROUND => 0; public int DP_ROOM_BACK => 5; public int DP_ROOM_MAIN_BACK => 7; public int DP_ROOM_MAIN => 8; public int DP_ROOM_MAIN_FX => 11; public int DP_FOREGROUND => 15; public int DP_FOREGROUND_FX => 16; }
}

namespace dc.pr
{
    public sealed class Game { public dc.en.Hero? hero = new(); }
    public sealed class Things { public readonly List<object> All = []; public int length => All.Count; public object getDyn(int i) => All[i]; }
    public sealed class Level { public dc.level.LevelMap map = new(); public Game? game = new(); public readonly Things entities = new(); public readonly dc.level.BiomeDisp lDisp = new(); public readonly dc.level.LevelAudio lAudio = new(); public readonly dc.h2d.Object scroller = new(null); }
    public static class Hook_Level
    {
        public delegate void orig_generateBreakableProps(Level self);
        public delegate void hook_generateBreakableProps(orig_generateBreakableProps orig, Level self);
        public static hook_generateBreakableProps? generateBreakableProps;
    }
}

namespace dc.en
{
    public class Entity { public int life = 100; public bool destroyed; }
    public sealed class Hero : Entity { public int cx, cy; public double dy; }
}

namespace dc.en.mob
{
    // Records the native encounter-activation calls made by NativeBossActivation.
    public class Boss : dc.en.Entity
    {
        public readonly List<string> Calls = [];
        public dc.en.Entity? NemesisTarget;
        public string? ThrowOn;

        public void setNemesisTarget(dc.en.Entity target)
        {
            Calls.Add("setNemesisTarget");
            if (ThrowOn == "setNemesisTarget") throw new InvalidOperationException("simulated target failure");
            NemesisTarget = target;
        }

        public void unlockAi()
        {
            Calls.Add("unlockAi");
            if (ThrowOn == "unlockAi") throw new InvalidOperationException("simulated unlock failure");
        }

        public void setReady()
        {
            Calls.Add("setReady");
            if (ThrowOn == "setReady") throw new InvalidOperationException("simulated ready failure");
        }
    }
}

namespace dc.en.inter.elevator
{
    public sealed class SimpleElevator(int left, int top, int width, int height, bool above)
    {
        public int xLeft = left, xRight = left + width - 1, yTop = top, yBottom = top + height - 1, cy = above ? top : top + height - 1, Goal = above ? top : top + height - 1, Calls;
        public bool isReady() => cy == Goal;
        public void onActivate(dc.en.Hero by, bool longPress) { if (by is null || longPress) throw new InvalidOperationException("called the wrong way"); Calls++; Goal = cy == yTop ? yBottom : yTop; }
        public void Move() => cy += Math.Sign(Goal - cy);
    }
}

namespace dc.en.inter
{
    public sealed class Examinable
    {
        public dc.pr.Level? _level;
        public string? customId;
        public int cx, cy;
        public string Tip = "", Said = "";
        public void setTip(string text) => Tip = text;
        public void narrate(dc.en.Hero by, string text, object? more) => Said = text;
    }
    public static class Hook_Examinable
    {
        public delegate void orig_initGfx(Examinable self);
        public delegate void hook_initGfx(orig_initGfx orig, Examinable self);
        public delegate void orig_onActivate(Examinable self, dc.en.Hero by, bool longPress);
        public delegate void hook_onActivate(orig_onActivate orig, Examinable self, dc.en.Hero by, bool longPress);
        public static hook_initGfx? initGfx;
        public static hook_onActivate? onActivate;
    }
}

namespace BiomeFramework.Environment
{
    // Test stand-in for the real EnvironmentMod (which is excluded from this test assembly).
    internal static class EnvironmentMod
    {
        public static readonly List<string> Told = [];
        public static void Emit(string kind, object data) => Told.Add(kind);
    }
}

namespace dc.haxe.io
{
    public sealed class Bytes(string? tag = null)
    {
        public string? Tag = tag;
    }
}

namespace dc
{
    public sealed class User
    {
        public string? Name;
    }
}

namespace ModCore.Modules
{
    /// <summary>Test stand-in for DCCM's raw Haxe hook registry; records only, never touches a game.</summary>
    public sealed class HashlinkHooks
    {
        public sealed class HookHandle(string type, string method, Delegate hook, int index, HashlinkHooks owner)
        {
            public readonly string Type = type;
            public readonly string Method = method;
            public readonly Delegate Hook = hook;
            public readonly int Index = index;
            public bool Enabled { get; private set; }
            public int EnableCalls { get; private set; }
            public int DisableCalls { get; private set; }

            public void Enable()
            {
                EnableCalls++;
                if (owner.FailEnableAt == Index) throw new InvalidOperationException("simulated hook Enable failure");
                owner.EnabledOrder.Add(Type + "." + Method);
                Enabled = true;
            }

            public void Disable()
            {
                DisableCalls++;
                Enabled = false;
            }
        }

        public static readonly HashlinkHooks Instance = new();
        public readonly List<HookHandle> Hooks = [];
        public readonly List<string> EnabledOrder = [];
        public int? FailCreateAt;
        public int? NullCreateAt;
        public int? FailEnableAt;

        public void Reset()
        {
            Hooks.Clear();
            EnabledOrder.Clear();
            FailCreateAt = NullCreateAt = FailEnableAt = null;
        }

        public HookHandle CreateHook(string typeName, string protoName, Delegate hook, bool enableByDefault)
        {
            int index = Hooks.Count;
            if (FailCreateAt == index) throw new InvalidOperationException("simulated hook CreateHook failure");
            if (NullCreateAt == index) return null!;
            var handle = new HookHandle(typeName, protoName, hook, index, this);
            Hooks.Add(handle);
            if (enableByDefault) handle.Enable();
            return handle;
        }

        public HookHandle? Find(string typeName, string methodName) =>
            Hooks.FirstOrDefault(h => h.Type == typeName && h.Method == methodName);
    }
}

namespace ModCore.Storage
{
    public sealed class FolderInfo
    {
        public string FullPath { get; set; } = "";
        public static FolderInfo SaveRoot { get; set; } = new();
    }
}

namespace dc.tool
{
    public sealed class FilePathClass
    {
        public dc.String PATH { get; set; } = new("save");
    }

    public static class File
    {
        public static readonly FilePathClass Class = new();
    }

    public sealed class SaveFileName
    {
        public dc.String Result { get; set; } = new("user_0.dat");
        public dc.String Invoke(object? _) => Result;
    }

    public sealed class SaveClass
    {
        public SaveFileName fileName = new();
    }

    public static class Save
    {
        public static readonly SaveClass Class = new();
    }

    public static class Hook__Save
    {
        public delegate dc.User orig_tryLoad();
        public delegate dc.User hook_tryLoad(orig_tryLoad orig);
        public static hook_tryLoad? tryLoad;
    }
}

namespace dc
{
    public sealed class MainOptions
    {
        public int? curSlot;
    }

    public sealed class MainInstance
    {
        public MainOptions options = new();
    }

    public sealed class MainClass
    {
        public MainInstance ME = new();
    }

    public static class Main
    {
        public static readonly MainClass Class = new();
    }
}
