using BiomeFramework.Game;
using dc.level;
using ModCore.Utilities;
using PS = dc.level.@struct;

namespace BiomeFramework.Playable;

internal static class EntranceAdapter
{
    private static bool installed;
    private static BiomeProfile? activeProfile;
    private static Func<string, bool>? activeReady;
    private static Action<string, object?>? activeEmit;

    internal static bool Installed => installed;

    internal static void Install(BiomeProfile profile, Func<string, bool> destinationReady, Action<string, object?>? emit = null)
    {
        if (!EntrancePolicy.IsSupported(profile)) return;
        activeProfile = profile;
        activeReady = destinationReady;
        activeEmit = emit;
        if (installed) return;
        PS.Hook_PrisonStart.buildMainRooms += OnPrisonStartBuild;
        PS.Hook_PrisonCourtyard.buildMainRooms += OnPrisonCourtyardBuild;
        PS.Hook_SewerShort.buildMainRooms += OnSewerShortBuild;
        PS.Hook_PrisonRoof.buildMainRooms += OnPrisonRoofBuild;
        PS.Hook_Ossuary.buildMainRooms += OnOssuaryBuild;
        PS.Hook_SewerDepths.buildMainRooms += OnSewerDepthsBuild;
        PS.Hook_AncientTemple.buildMainRooms += OnAncientTempleBuild;
        PS.Hook_Cemetery.buildMainRooms += OnCemeteryBuild;
        PS.Hook_Crypt.buildMainRooms += OnCryptBuild;
        PS.Hook_Swamp.buildMainRooms += OnSwampBuild;
        PS.Hook_Cavern.buildMainRooms += OnCavernBuild;
        PS.Hook_Castle.buildMainRooms += OnCastleBuild;
        PS.Hook_Distillery.buildMainRooms += OnDistilleryBuild;
        PS.Hook_PurpleGarden.buildMainRooms += OnPurpleGardenBuild;
        PS.Hook_CursedLevel.buildMainRooms += OnCursedLevelBuild;
        installed = true;
    }

    private static RoomNode OnPrisonStartBuild(PS.Hook_PrisonStart.orig_buildMainRooms orig, PS.PrisonStart self)
    {
        var start = orig(self);
        return TryAttach("PrisonStart", self, start);
    }

    private static RoomNode OnPrisonCourtyardBuild(PS.Hook_PrisonCourtyard.orig_buildMainRooms orig, PS.PrisonCourtyard self)
    {
        var start = orig(self);
        return TryAttach("PrisonCourtyard", self, start);
    }

    private static RoomNode OnSewerShortBuild(PS.Hook_SewerShort.orig_buildMainRooms orig, PS.SewerShort self)
    {
        var start = orig(self);
        return TryAttach("SewerShort", self, start);
    }

    private static RoomNode OnPrisonRoofBuild(PS.Hook_PrisonRoof.orig_buildMainRooms orig, PS.PrisonRoof self)
    {
        var start = orig(self);
        return TryAttach("PrisonRoof", self, start);
    }

    private static RoomNode OnOssuaryBuild(PS.Hook_Ossuary.orig_buildMainRooms orig, PS.Ossuary self)
    {
        var start = orig(self);
        return TryAttach("Ossuary", self, start);
    }

    private static RoomNode OnSewerDepthsBuild(PS.Hook_SewerDepths.orig_buildMainRooms orig, PS.SewerDepths self)
    {
        var start = orig(self);
        return TryAttach("SewerDepths", self, start);
    }

    private static RoomNode OnAncientTempleBuild(PS.Hook_AncientTemple.orig_buildMainRooms orig, PS.AncientTemple self)
    {
        var start = orig(self);
        return TryAttach("AncientTemple", self, start);
    }

    private static RoomNode OnCemeteryBuild(PS.Hook_Cemetery.orig_buildMainRooms orig, PS.Cemetery self)
    {
        var start = orig(self);
        return TryAttach("Cemetery", self, start);
    }

    private static RoomNode OnCryptBuild(PS.Hook_Crypt.orig_buildMainRooms orig, PS.Crypt self)
    {
        var start = orig(self);
        return TryAttach("Crypt", self, start);
    }

    private static RoomNode OnSwampBuild(PS.Hook_Swamp.orig_buildMainRooms orig, PS.Swamp self)
    {
        var start = orig(self);
        return TryAttach("Swamp", self, start);
    }

    private static RoomNode OnCavernBuild(PS.Hook_Cavern.orig_buildMainRooms orig, PS.Cavern self)
    {
        var start = orig(self);
        return TryAttach("Cavern", self, start);
    }

    private static RoomNode OnCastleBuild(PS.Hook_Castle.orig_buildMainRooms orig, PS.Castle self)
    {
        var start = orig(self);
        return TryAttach("Castle", self, start);
    }

    private static RoomNode OnDistilleryBuild(PS.Hook_Distillery.orig_buildMainRooms orig, PS.Distillery self)
    {
        var start = orig(self);
        return TryAttach("Distillery", self, start);
    }

    private static RoomNode OnPurpleGardenBuild(PS.Hook_PurpleGarden.orig_buildMainRooms orig, PS.PurpleGarden self)
    {
        var start = orig(self);
        return TryAttach("PurpleGarden", self, start);
    }

    // PrisonDepths and PrisonCorrupt inherit CursedLevel.buildMainRooms; the profile's source id
    // disambiguates which subclass is being generated.
    private static RoomNode OnCursedLevelBuild(PS.Hook_CursedLevel.orig_buildMainRooms orig, PS.CursedLevel self)
    {
        var start = orig(self);
        string? id = self.lInfos?.id?.ToString();
        if (id is "PrisonDepths" or "PrisonCorrupt") return TryAttach(id, self, start);
        return start;
    }

    private static RoomNode TryAttach(string source, dc.level.LevelStruct self, RoomNode start)
    {
        if (activeProfile is not { } profile) return start;
        var entrance = EntrancePolicy.Find(profile, source);
        if (entrance is null) return start;
        string destination = string.IsNullOrWhiteSpace(entrance.Destination) ? profile.Passage : entrance.Destination;
        try
        {
            string? actual = self.lInfos?.id?.ToString();
            if (actual is not null && actual != source) return start;
            if (start is null)
            {
                activeEmit?.Invoke("entrance.skipped", new { source = entrance.Source, destination, reason = "source graph root missing" });
                return start!;
            }

            var uids = new List<string>();
            for (int i = 0; i < self.all.length; i++)
                if (self.all.getDyn(i) is RoomNode node && node.uid is not null)
                    uids.Add(node.uid.ToString());
            bool ready = activeReady?.Invoke(destination) ?? false;
            bool existing = uids.Contains(entrance.Uid);
            if (!EntrancePolicy.ShouldAttach(profile, source, enabled: true, destinationReady: ready, existingUids: uids))
            {
                activeEmit?.Invoke("entrance.skipped", new { source = entrance.Source, destination, ready, existing });
                return start;
            }

            RoomNode? anchor = null;
            RoomNode? anchorParent = null;
            int anchorIndex = -1;
            RoomNode? gate = null;
            try
            {
                anchor = FindMainExit(self, start);
                if (anchor is null || anchor.parent is null)
                {
                    activeEmit?.Invoke("entrance.skipped", new { source = entrance.Source, destination, ready, existing, reason = "no-vanilla-exit-anchor" });
                    return start;
                }
                anchorParent = anchor.parent;
                anchorIndex = ChildIndex(anchorParent.children, anchor);
                gate = self.createExit(destination.AsHaxeString(), null, null, entrance.Uid.AsHaxeString());
                gate.exitColor = entrance.Color;
                gate.addBefore(anchor, null!);
                activeEmit?.Invoke("entrance.attached", new
                {
                    source = entrance.Source,
                    destination,
                    uid = gate.uid?.ToString() ?? entrance.Uid,
                    color = gate.exitColor,
                    anchor = anchor.uid?.ToString(),
                    anchorParent = anchorParent.uid?.ToString(),
                    anchorIndex,
                });
            }
            catch
            {
                if (gate is not null) RollbackAttachment(self, start, gate, anchor, anchorParent, anchorIndex);
                throw;
            }
        }
        catch (Exception ex)
        {
            // Never break the stock level's own graph if an entrance cannot be attached.
            activeEmit?.Invoke("entrance.error", new { source = entrance.Source, exception = ex.ToString() });
        }
        return start;
    }

    private static RoomNode? FindMainExit(LevelStruct self, RoomNode start)
    {
        if (self.all is null) return null;
        // Creation order identifies the stock main exit: stock sources create it before the
        // ordinary main-route rooms that are later inserted ahead of it. Skip disconnected
        // exits and any node that cannot be walked back to the returned root.
        for (int i = 0; i < self.all.length; i++)
        {
            if (self.all.getDyn(i) is not RoomNode node || SameNode(node, start)) continue;
            if (!IsExitNode(node)) continue;
            if (IsReachableFrom(node, start)) return node;
        }
        return null;
    }

    private static bool IsExitNode(RoomNode node) =>
        string.Equals(node.rType?.ToString(), "Exit", StringComparison.Ordinal) ||
        !string.IsNullOrEmpty(node.exitLevel?.ToString());

    private static bool SameNode(RoomNode? a, RoomNode? b)
    {
        if (a is null || b is null) return false;
        if (ReferenceEquals(a, b)) return true;
        string? au = a.uid?.ToString(), bu = b.uid?.ToString();
        return !string.IsNullOrEmpty(au) && string.Equals(au, bu, StringComparison.Ordinal);
    }

    private static bool IsReachableFrom(RoomNode node, RoomNode root)
    {
        RoomNode? cursor = node;
        // Bound the walk so a malformed cyclic graph can never hang the game's build hook.
        for (int depth = 0; depth < 100000 && cursor is not null; depth++)
        {
            if (SameNode(cursor, root)) return true;
            cursor = cursor.parent;
        }
        return false;
    }

    private static int ChildIndex(dc.hl.types.ArrayObj? children, RoomNode target)
    {
        if (children is null) return -1;
        for (int i = 0; i < children.length; i++)
            if (children.getDyn(i) is RoomNode node && SameNode(node, target)) return i;
        return -1;
    }

    private static void RollbackAttachment(LevelStruct self, RoomNode start, RoomNode gate, RoomNode? anchor, RoomNode? oldParent, int oldIndex)
    {
        try
        {
            string gateUid = gate.uid?.ToString() ?? "";
            if (anchor is not null)
            {
                if (SameNode(anchor.parent, gate)) anchor.set_parent(null!);
                if (oldParent is not null && !SameNode(anchor.parent, oldParent))
                {
                    if (anchor.parent is not null) anchor.set_parent(null!);
                    anchor.set_parent(oldParent);
                }
                MoveChildToIndex(oldParent?.children, anchor.uid?.ToString(), oldIndex);
            }
            if (gate.parent is not null) gate.set_parent(null!);
            RemoveNodeLike(start.children, gateUid);
            RemoveNodeLike(self.all, gateUid);
            if (!string.IsNullOrEmpty(gateUid)) self.nodes?.remove(gateUid.AsHaxeString());
        }
        catch
        {
            // Best effort only; the original graph was built before this node existed.
        }
    }

    private static void MoveChildToIndex(dc.hl.types.ArrayObj? children, string? childUid, int index)
    {
        if (children is null || string.IsNullOrEmpty(childUid) || index < 0) return;
        for (int i = 0; i < children.length; i++)
            if (children.getDyn(i) is RoomNode node && node.uid?.ToString() == childUid)
            {
                if (i == index) return;
                object item = children.getDyn(i);
                children.splice(i, 1);
                children.insert(Math.Min(index, children.length), item);
                return;
            }
    }

    private static void RemoveNodeLike(dc.hl.types.ArrayObj? nodes, string uid)
    {
        if (nodes is null || string.IsNullOrEmpty(uid)) return;
        for (int i = nodes.length - 1; i >= 0; i--)
            if (nodes.getDyn(i) is RoomNode node && node.uid?.ToString() == uid)
                nodes.splice(i, 1);
    }

    internal static void ResetForTests()
    {
        if (installed)
        {
            PS.Hook_PrisonStart.buildMainRooms -= OnPrisonStartBuild;
            PS.Hook_PrisonCourtyard.buildMainRooms -= OnPrisonCourtyardBuild;
            PS.Hook_SewerShort.buildMainRooms -= OnSewerShortBuild;
            PS.Hook_PrisonRoof.buildMainRooms -= OnPrisonRoofBuild;
            PS.Hook_Ossuary.buildMainRooms -= OnOssuaryBuild;
            PS.Hook_SewerDepths.buildMainRooms -= OnSewerDepthsBuild;
            PS.Hook_AncientTemple.buildMainRooms -= OnAncientTempleBuild;
            PS.Hook_Cemetery.buildMainRooms -= OnCemeteryBuild;
            PS.Hook_Crypt.buildMainRooms -= OnCryptBuild;
            PS.Hook_Swamp.buildMainRooms -= OnSwampBuild;
            PS.Hook_Cavern.buildMainRooms -= OnCavernBuild;
            PS.Hook_Castle.buildMainRooms -= OnCastleBuild;
            PS.Hook_Distillery.buildMainRooms -= OnDistilleryBuild;
            PS.Hook_PurpleGarden.buildMainRooms -= OnPurpleGardenBuild;
            PS.Hook_CursedLevel.buildMainRooms -= OnCursedLevelBuild;
        }
        installed = false;
        activeProfile = null;
        activeReady = null;
        activeEmit = null;
    }
}
