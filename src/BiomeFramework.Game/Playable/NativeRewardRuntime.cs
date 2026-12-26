using BiomeFramework.Game;
using HaxeProxy.Runtime;
using ModCore.Utilities;

namespace BiomeFramework.Playable;

internal static class NativeRewardRuntime
{
    private const string ResourceName = "reward-spawns.json";
    private const string TraceName = "biome-framework-rewards.jsonl";
    private static readonly object Gate = new();
    private static readonly HashSet<nint> SpawnedLevels = [];
    private static bool loaded;
    private static NativeRewardPlan? plan;
    private static bool traceInit;
    private static string? traceFile;

    internal static bool HasSpawns
    {
        get
        {
            EnsureLoaded();
            return plan is { NativeWired: true, Spawns.Length: > 0 };
        }
    }

    internal static void OnPostUpdate(dc.pr.Hook_Level.orig_postUpdate orig, dc.pr.Level level)
    {
        orig(level);
        try
        {
            if (!HasSpawns || level is null) return;
            if (!IsOurLevel(level)) return;
            nint pointer = level.HashlinkPointer;
            lock (Gate)
            {
                if (SpawnedLevels.Contains(pointer)) return;
                if (SpawnedLevels.Count >= 16) SpawnedLevels.Clear();
                SpawnedLevels.Add(pointer);
            }
            SpawnLevel(level);
        }
        catch (Exception ex)
        {
            Trace("error", new { phase = "postUpdate", exception = ex.Message });
        }
    }

    internal static void OnDispose(dc.pr.Hook_Level.orig_onDispose orig, dc.pr.Level level)
    {
        try
        {
            if (level is not null)
                lock (Gate)
                    SpawnedLevels.Remove(level.HashlinkPointer);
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
            loaded = false;
            plan = null;
            SpawnedLevels.Clear();
            traceInit = false;
            traceFile = null;
        }
    }

    private static void EnsureLoaded()
    {
        if (loaded) return;
        lock (Gate)
        {
            if (loaded) return;
            loaded = true;
            try
            {
                using var stream = typeof(NativeRewardRuntime).Assembly.GetManifestResourceStream(ResourceName);
                if (stream is null) return;
                var parsed = NativeRewardPlan.Parse(stream);
                if (parsed.NativeWired && parsed.Spawns.Length > 0) plan = parsed;
            }
            catch (Exception ex)
            {
                plan = null;
                Trace("load.error", new { exception = ex.Message });
            }
        }
    }

    private static bool IsOurLevel(dc.pr.Level level)
    {
        try
        {
            return string.Equals(level.map?.id?.ToString(), BiomeProfile.Current.Level, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void SpawnLevel(dc.pr.Level level)
    {
        var nativePlan = plan;
        if (nativePlan is null) return;
        int difficulty;
        try
        {
            difficulty = level.game?.user?.br_getDifficulty() ?? 0;
        }
        catch
        {
            difficulty = 0;
        }
        if (difficulty < nativePlan.DifficultyMin) difficulty = nativePlan.DifficultyMin;
        if (difficulty > nativePlan.DifficultyMax) difficulty = nativePlan.DifficultyMax;

        var roomLookup = new Dictionary<string, dc.level.Room>(StringComparer.Ordinal);
        var nativeRooms = level.map?.rooms;
        if (nativeRooms is not null)
        {
            for (int i = 0; i < nativeRooms.length; i++)
            {
                if (nativeRooms.getDyn(i) is not dc.level.Room room) continue;
                RegisterRoom(roomLookup, room.tplName?.ToString(), room);
                RegisterRoom(roomLookup, room.rTemplate?.ToString(), room);
                RegisterRoom(roomLookup, room.name?.ToString(), room);
            }
        }

        int spawned = 0, skipped = 0, failed = 0;
        foreach (var spawn in nativePlan.Spawns)
        {
            if (spawn.Difficulty != difficulty) continue;
            if (!roomLookup.TryGetValue(spawn.RoomId, out var room) &&
                !roomLookup.TryGetValue(spawn.Room, out room))
            {
                skipped++;
                continue;
            }
            if (room is null || spawn.Column < 0 || spawn.Row < 0 || spawn.Column >= room.wid || spawn.Row >= room.hei)
            {
                skipped++;
                continue;
            }
            int cx = room.x + spawn.Column;
            int cy = room.y + spawn.Row;
            try
            {
                if (SpawnOne(level, spawn, cx, cy)) spawned++;
                else skipped++;
            }
            catch (Exception ex)
            {
                failed++;
                Trace("spawn.error", new
                {
                    kind = spawn.Kind,
                    room = spawn.RoomId,
                    column = spawn.Column,
                    row = spawn.Row,
                    exception = ex.Message,
                });
            }
        }
        Trace("level.spawned", new
        {
            level = BiomeProfile.Current.Level,
            difficulty,
            spawned,
            skipped,
            failed,
        });
    }

    private static void RegisterRoom(Dictionary<string, dc.level.Room> lookup, string? key, dc.level.Room room)
    {
        if (!string.IsNullOrEmpty(key) && !lookup.ContainsKey(key!)) lookup[key!] = room;
    }

    private static bool SpawnOne(dc.pr.Level level, NativeRewardSpawnInfo spawn, int x, int y)
    {
        switch (spawn.Kind)
        {
            case "PowerScroll":
                return SpawnShrine(level, x, y, spawn.NativeItem ?? "AnyUp");
            case "DualStatScroll":
                return SpawnShrine(level, x, y, spawn.NativeItem ?? "BTUp");
            case "Chest":
                return SpawnTreasureChest(level, x, y, spawn.Contents);
            case "CursedChest":
                return SpawnCursedChest(level, x, y, spawn.Contents);
            case "Equipment":
                return SpawnItemDrop(level, x, y, spawn.NativeItem ?? "StartSword");
            case "Food":
                return SpawnItemDrop(level, x, y, spawn.NativeItem ?? "SmallMeat");
            case "Healing":
                return SpawnHealDrop(level, x, y, spawn.HealPct ?? 0.1);
            case "Gold":
                return SpawnGold(level, x, y, spawn.GoldValue ?? 100);
            case "Cells":
                return SpawnCell(level, x, y);
            default:
                Trace("spawn.skipped", new { kind = spawn.Kind, reason = "unsupported native kind" });
                return false;
        }
    }

    private static bool SpawnShrine(dc.pr.Level level, int x, int y, string itemId)
    {
        var item = CreateItem(itemId);
        if (item is null) return false;
        // Native full scroll pedestals are UpgradeShrine; RunicShrine is only used for QuarterUp.
        var shrine = new dc.en.inter.UpgradeShrine(level, x, y, item);
        shrine.init();
        return true;
    }

    private static bool SpawnTreasureChest(dc.pr.Level level, int x, int y, string[]? contents)
    {
        var items = BuildItems(contents);
        var chest = new dc.en.inter.TreasureChest(level, x, y, items);
        chest.init();
        return true;
    }

    private static bool SpawnCursedChest(dc.pr.Level level, int x, int y, string[]? contents)
    {
        var items = BuildItems(contents);
        var chest = new dc.en.inter.CursedChest(level, x, y, items);
        chest.init();
        return true;
    }

    private static bool SpawnItemDrop(dc.pr.Level level, int x, int y, string itemId)
    {
        var item = CreateItem(itemId);
        if (item is null) return false;
        bool inArmory = false;
        var inArmoryRef = Ref<bool>.From(ref inArmory);
        var drop = new dc.en.inter.ItemDrop(level, x, y, item, true, inArmoryRef);
        drop.init();
        return true;
    }

    private static bool SpawnHealDrop(dc.pr.Level level, int x, int y, double healPct)
    {
        var drop = new dc.en.loot.HealDrop(level, x, y, healPct);
        drop.init();
        return true;
    }

    private static bool SpawnGold(dc.pr.Level level, int x, int y, int value)
    {
        bool combo = false;
        var comboRef = Ref<bool>.From(ref combo);
        var gold = new dc.en.loot.GoldOre(level, x, y, value, comboRef);
        gold.init();
        return true;
    }

    private static bool SpawnCell(dc.pr.Level level, int x, int y)
    {
        bool hasLight = true;
        double scale = 1.0;
        var hasLightRef = Ref<bool>.From(ref hasLight);
        var scaleRef = Ref<double>.From(ref scale);
        var cell = new dc.en.loot.GenericCell(level, x, y, hasLightRef, scaleRef, null);
        cell.init();
        return true;
    }

    private static dc.hl.types.ArrayObj BuildItems(string[]? ids)
    {
        var items = new dc.hl.types.ArrayObj();
        if (ids is not null)
        {
            foreach (string id in ids)
            {
                var item = CreateItem(id);
                if (item is not null) items.push(item);
            }
        }
        return items;
    }

    private static dc.tool.InventItem? CreateItem(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try
        {
            var factory = dc.tool.InventItem.Class.fromItem;
            if (factory is null) return null;
            var item = factory.Invoke(id.AsHaxeString(), null);
            if (item is null) Trace("item.missing", new { item = id });
            return item;
        }
        catch (Exception ex)
        {
            Trace("item.error", new { item = id, exception = ex.Message });
            return null;
        }
    }

    private static void Trace(string kind, object data)
    {
        try
        {
            if (!traceInit)
            {
                traceInit = true;
                traceFile = BiomeTrace.Init(TraceName);
            }
            if (traceFile is not null) BiomeTrace.Emit(traceFile, "rewards." + kind, data);
        }
        catch
        {
        }
    }
}
