// Realistic stand-ins for the stock native LevelStruct/RoomNode graph and the per-class
// Hook_* event seams used by EntranceAdapter. They model only the native graph operations the
// entrance adapter uses (createExit, addBefore, addAfter, set_parent, node registration,
// failed insertion) and never launch the game.

using System.Collections.Generic;

namespace dc.hl.types
{
    public sealed class ArrayObj
    {
        public readonly List<object> Items = [];
        public int length => Items.Count;
        public object getDyn(int i) => Items[i];
        public void setDyn(int i, object value) => Items[i] = value;
        public int push(object value) { Items.Add(value); return Items.Count; }
        public object pop() { var last = Items[^1]; Items.RemoveAt(Items.Count - 1); return last; }
        public bool remove(object value) => Items.Remove(value);
        public ArrayObj splice(int pos, int len)
        {
            var removed = new ArrayObj();
            removed.Items.AddRange(Items.GetRange(pos, len));
            Items.RemoveRange(pos, len);
            return removed;
        }
        public void insert(int pos, object value) => Items.Insert(pos, value);
        public void clear() => Items.Clear();
    }
}

namespace dc.haxe.ds
{
    public sealed class StringMap
    {
        private readonly Dictionary<string, object?> map = new(StringComparer.Ordinal);
        public void set(string key, object? value) => map[key] = value;
        public object? get(string key) => map.GetValueOrDefault(key);
        public bool exists(string key) => map.ContainsKey(key);
        public bool remove(string key) => map.Remove(key);
        public void clear() => map.Clear();
    }
}

namespace dc.level
{
    public sealed class LevelInfo
    {
        public string? id;
    }

    public class LevelStruct
    {
        public LevelInfo? lInfos;
        public dc.hl.types.ArrayObj all = new();
        public dc.haxe.ds.StringMap nodes = new();

        public RoomNode createNode(string? type, string? templateId, int? group, string? id)
        {
            if (type is null && templateId is null) throw new InvalidOperationException("Need at least type or templateId in createNode()");
            var node = new RoomNode { uid = id ?? type ?? templateId, rType = type ?? "Combat", @struct = this };
            if (node.uid is not null)
            {
                string baseUid = node.uid;
                int suffix = 0;
                while (nodes.exists(node.uid)) node.uid = baseUid + "_" + (++suffix);
                nodes.set(node.uid, node);
            }
            all.push(node);
            return node;
        }

        public RoomNode createExit(string destination, string? templateId, int? group, string? uid)
        {
            var node = createNode("Exit", templateId, group, uid);
            node.exitLevel = destination;
            return node;
        }

        public RoomNode? getId(string id) => nodes.get(id) as RoomNode;

        public RoomNode? FindByUid(string? uid)
        {
            foreach (object item in all.Items)
                if (item is RoomNode node && node.uid == uid) return node;
            return null;
        }
    }

    public class RoomNode
    {
        public LevelStruct? @struct;
        public string? uid;
        public string? rType;
        public string? exitLevel;
        public int exitColor;
        public RoomNode? parent;
        public dc.hl.types.ArrayObj children = new();

        // Test fault injection for rollback coverage.
        public static string? FailAddAfterMode;
        public static string? FailAddBeforeMode;

        // Matches native RoomNode.addBefore: resolve id when e is null, then reparent this node
        // under e's parent and reparent e under this node.
        public RoomNode addBefore(RoomNode? e, string? id)
        {
            if (e is null)
            {
                if (id is null) throw new InvalidOperationException("addBefore requires e or id");
                e = @struct?.getId(id) ?? throw new InvalidOperationException("Node " + id + " not found");
            }
            if (FailAddBeforeMode == "before-attach") throw new InvalidOperationException("simulated addBefore failure");
            set_parent(e.parent);
            if (FailAddBeforeMode == "after-attach") throw new InvalidOperationException("simulated addBefore failure after attach");
            e.set_parent(this);
            if (FailAddBeforeMode == "after-reparent") throw new InvalidOperationException("simulated addBefore failure after reparent");
            return this;
        }

        public RoomNode addAfter(RoomNode? e, string? id)
        {
            if (e is null)
            {
                if (id is null) throw new InvalidOperationException("addAfter requires e or id");
                e = @struct?.getId(id) ?? throw new InvalidOperationException("Node " + id + " not found");
            }
            if (FailAddAfterMode == "before-move") throw new InvalidOperationException("simulated addAfter failure");
            if (e.children.length > 0)
            {
                var first = e.children.getDyn(0) as RoomNode ?? throw new InvalidOperationException("first child is null");
                if (FailAddAfterMode == "after-detach")
                {
                    first.set_parent(null);
                    throw new InvalidOperationException("simulated addAfter failure after detach");
                }
                first.set_parent(null);
                set_parent(e);
                first.set_parent(this);
            }
            else set_parent(e);
            if (FailAddAfterMode == "after-attach") throw new InvalidOperationException("simulated addAfter failure after attach");
            return this;
        }

        public RoomNode? set_parent(RoomNode? p)
        {
            if (ReferenceEquals(this, p)) throw new InvalidOperationException("RoomNode cannot be its own parent");
            if (parent is not null) parent.children.remove(this);
            parent = p;
            p?.children.push(this);
            return p;
        }
    }
}

namespace dc.level.@struct
{
    public class PrisonStart : dc.level.LevelStruct { public PrisonStart() => lInfos = new dc.level.LevelInfo { id = "PrisonStart" }; }
    public class PrisonCourtyard : dc.level.LevelStruct { public PrisonCourtyard() => lInfos = new dc.level.LevelInfo { id = "PrisonCourtyard" }; }
    public class SewerShort : dc.level.LevelStruct { public SewerShort() => lInfos = new dc.level.LevelInfo { id = "SewerShort" }; }
    public class PrisonRoof : dc.level.LevelStruct { public PrisonRoof() => lInfos = new dc.level.LevelInfo { id = "PrisonRoof" }; }
    public class Ossuary : dc.level.LevelStruct { public Ossuary() => lInfos = new dc.level.LevelInfo { id = "Ossuary" }; }
    public class SewerDepths : dc.level.LevelStruct { public SewerDepths() => lInfos = new dc.level.LevelInfo { id = "SewerDepths" }; }
    public class AncientTemple : dc.level.LevelStruct { public AncientTemple() => lInfos = new dc.level.LevelInfo { id = "AncientTemple" }; }
    public class Cemetery : dc.level.LevelStruct { public Cemetery() => lInfos = new dc.level.LevelInfo { id = "Cemetery" }; }
    public class Crypt : dc.level.LevelStruct { public Crypt() => lInfos = new dc.level.LevelInfo { id = "Crypt" }; }
    public class Swamp : dc.level.LevelStruct { public Swamp() => lInfos = new dc.level.LevelInfo { id = "Swamp" }; }
    public class Cavern : dc.level.LevelStruct { public Cavern() => lInfos = new dc.level.LevelInfo { id = "Cavern" }; }
    public class Castle : dc.level.LevelStruct { public Castle() => lInfos = new dc.level.LevelInfo { id = "Castle" }; }
    public class Distillery : dc.level.LevelStruct { public Distillery() => lInfos = new dc.level.LevelInfo { id = "Distillery" }; }
    public class PurpleGarden : dc.level.LevelStruct { public PurpleGarden() => lInfos = new dc.level.LevelInfo { id = "PurpleGarden" }; }
    public class CursedLevel : dc.level.LevelStruct { public CursedLevel() => lInfos = new dc.level.LevelInfo { id = "CursedLevel" }; }
    public class PrisonDepths : CursedLevel { public PrisonDepths() => lInfos = new dc.level.LevelInfo { id = "PrisonDepths" }; }
    public class PrisonCorrupt : CursedLevel { public PrisonCorrupt() => lInfos = new dc.level.LevelInfo { id = "PrisonCorrupt" }; }

    public static class Hook_PrisonStart
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(PrisonStart self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, PrisonStart self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, PrisonStart self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_PrisonCourtyard
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(PrisonCourtyard self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, PrisonCourtyard self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, PrisonCourtyard self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_SewerShort
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(SewerShort self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, SewerShort self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, SewerShort self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_PrisonRoof
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(PrisonRoof self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, PrisonRoof self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, PrisonRoof self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Ossuary
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Ossuary self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Ossuary self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Ossuary self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_SewerDepths
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(SewerDepths self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, SewerDepths self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, SewerDepths self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_AncientTemple
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(AncientTemple self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, AncientTemple self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, AncientTemple self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Cemetery
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Cemetery self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Cemetery self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Cemetery self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Crypt
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Crypt self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Crypt self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Crypt self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Swamp
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Swamp self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Swamp self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Swamp self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Cavern
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Cavern self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Cavern self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Cavern self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Castle
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Castle self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Castle self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Castle self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_Distillery
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(Distillery self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, Distillery self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, Distillery self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_PurpleGarden
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(PurpleGarden self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, PurpleGarden self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, PurpleGarden self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }

    public static class Hook_CursedLevel
    {
        public delegate dc.level.RoomNode orig_buildMainRooms(CursedLevel self);
        public delegate dc.level.RoomNode hook_buildMainRooms(orig_buildMainRooms orig, CursedLevel self);
        public static hook_buildMainRooms? buildMainRooms;
        public static dc.level.RoomNode Invoke(orig_buildMainRooms orig, CursedLevel self) =>
            buildMainRooms is null ? orig(self) : buildMainRooms(orig, self);
    }
}
