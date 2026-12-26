using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BiomeFramework.Game;
using dc.level;
using Hashlink.Proxy;
using Hashlink.Proxy.Objects;
using HaxeProxy.Runtime;
using ModCore.Events.Interfaces.Game;
using ModCore.Mods;
using ModCore.Utilities;
using L = Hashlink.Virtuals.virtual_baseLootLevel_biome_bonusTripleScrollAfterBC_cellBonus_dlc_doubleUps_eliteRoomChance_eliteWanderChance_flagsProps_group_icon_id_index_loreDescriptions_mapDepth_minGold_mobDensity_mobs_name_nextLevels_parallax_props_quarterUpsBC3_quarterUpsBC4_specificLoots_specificSubBiome_transitionTo_tripleUps_worldDepth_;

namespace BiomeFramework.Playable;

public sealed class PlayableMod(ModInfo info) : ModBase(info), IOnAfterLoadingCDB, IOnGameExit
{
    private static readonly Dictionary<nint, LevelStruct> Owned = new();
    private static string? traceFile;
    private static dc._Data_? Current;
    private static DisposableIsolationSession? Isolation;
    private static bool Enabled;
    private static int Projections;
    private static string[] ExpectedIds = [];
    private static int Marks;

    private static string LevelId => BiomeProfile.Current.Level;
    private static string PassageId => BiomeProfile.Current.Passage;

    internal static bool CatalogReady => Enabled && Projections == CatalogPolicy.RequiredProjections && Current is not null
        && CatalogPolicy.IsCatalogReady(true, Projections,
            Current.level.byId.get(LevelId.AsHaxeString()) is not null,
            Current.level.byId.get(PassageId.AsHaxeString()) is not null);

    private static bool IsOursId(string? id) => id == LevelId || id == PassageId;

    public override void Initialize()
    {
        if (DisposableIsolation.ShouldAttemptRuntime())
        {
            try
            {
                traceFile = BiomeTrace.Init("biome-framework-playable.jsonl");
                Isolation = DisposableIsolation.InstallIfRequested(IsolationHost.CreateRuntime(
                    (kind, data) => Emit("isolation." + kind, data ?? new { }), () => CatalogReady));
                if (Isolation is null) throw new InvalidOperationException("disposable isolation was requested but not installed");
            }
            catch (Exception ex)
            {
                // If isolation was requested, a failed verification or hook installation must
                // stop the process rather than let mod loading continue without protection.
                System.Environment.FailFast("BiomeFramework disposable isolation could not be installed", ex);
                throw;
            }
        }
        else
        {
            if (System.Environment.GetEnvironmentVariable("BIOME_FRAMEWORK_ENABLE") != "1") return;
            traceFile = BiomeTrace.Init("biome-framework-playable.jsonl");
        }
        dc.level.Hook_LevelStruct.buildMainRooms += MainRooms;
        dc.level.Hook_LevelStruct.buildEliteRooms += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.addTeleports += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.buildLoreRooms += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.applyDifficulty += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.buildSecondaryRooms += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.buildTimedDoors += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.buildTriggeredDoors += static (orig, self, doors) => { if (!IsOwned(self)) orig(self, doors); };
        dc.level.Hook_LevelStruct.buildZChallengeDoors += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.buildEssentialLoreRooms += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.level.Hook_LevelStruct.finalize += static (orig, self) => { if (!IsOwned(self)) orig(self); };
        dc.ui.hud.Hook_LevelLogos.getLevelLogo += static (orig, self, id) =>
        {
            return orig(self, id?.ToString() == LevelId ? BiomeProfile.Current.LookBiome.AsHaxeString() : id!);
        };
        dc.cdb.Hook__MultifileLoadSave.readFile += static (orig, fullPath) =>
        {
            var original = orig(fullPath);
            if (fullPath?.ToString() != "CDBManager_Override") return original;
            var output = Projection.Apply(original.ToString());
            var n = ++Projections;
            if (n > 2) throw new InvalidOperationException("biome framework allows at most two CDB projections per start");
            var sheets = JsonNode.Parse(output)!["sheets"]!.AsArray();
            ExpectedIds = sheets.Single(s => s!["name"]!.GetValue<string>() == "level")!["lines"]!.AsArray()
                .Select(r => r!["id"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray();
            Emit("projection", new { n, sha256 = Hash(output), ids = ExpectedIds });
            return output.AsHaxeString();
        };
        dc.level.Hook__LevelStruct.get += Factory;
        Enabled = true;
        if (ArenaRuntime.HasArenas)
        {
            dc.pr.Hook_Level.postUpdate += ArenaRuntime.OnPostUpdate;
            dc.pr.Hook_Level.onDispose += ArenaRuntime.OnDispose;
        }
        if (NativeEnemyRuntime.HasSpawns)
        {
            dc.pr.Hook_Level.postUpdate += NativeEnemyRuntime.OnPostUpdate;
            dc.pr.Hook_Level.onDispose += NativeEnemyRuntime.OnDispose;
        }
        if (NativeRewardRuntime.HasSpawns)
        {
            dc.pr.Hook_Level.postUpdate += NativeRewardRuntime.OnPostUpdate;
            dc.pr.Hook_Level.onDispose += NativeRewardRuntime.OnDispose;
        }
        EntranceAdapter.Install(BiomeProfile.Current, DestinationReady, (kind, data) => Emit(kind, data ?? new { }));
        string entranceSummary = string.Join(",", EntrancePolicy.Entrances(BiomeProfile.Current).Select(e => e.Source));
        Emit("attached", new { level = LevelId, passage = PassageId, entranceMode = BiomeProfile.Current.EntranceMode, entranceSource = BiomeProfile.Current.Entrance, entrances = entranceSummary, passageServices = Projection.ServicesFor(BiomeProfile.Current).Select(s => s.Template).ToArray() });
    }

    internal static bool DestinationReady(string id) =>
        CatalogReady && Current!.level.byId.get(id.AsHaxeString()) is not null;

    void IOnGameExit.OnGameExit()
    {
        try
        {
            Isolation?.Shutdown("game exit");
            Isolation = null;
        }
        catch (Exception ex)
        {
            Emit("isolation.shutdown.failure", new { exception = ex.ToString() });
        }
    }

    private static LevelStruct Factory(dc.level.Hook__LevelStruct.orig_get orig, dc.User user, L row, dc.libs.Rand rng)
    {
        string? lid = row?.id?.ToString();
        if (!IsOursId(lid)) return orig(user, row!, rng);
        if (!CatalogReady) throw new InvalidOperationException("biome factory before final catalog publication");
        var current = Current!.level.byId.get(lid!.AsHaxeString());
        nint rowPtr = Address(row);
        nint currentPtr = Address(current);
        if (!CatalogPolicy.IsCurrentFactoryRow(CatalogReady, rowPtr, currentPtr))
            throw new InvalidOperationException("biome stale level row");
        if (!CatalogPolicy.IsExpectedGenerationFlags(lid, LevelId, row!.flagsProps.genFlags, OutdoorPolicy.GenerationFlags))
            throw new InvalidOperationException("biome generation flags differ from the qualified stock-style policy");
        var result = new LevelStruct(user, row, rng);
        if (result.lInfos?.id?.ToString() != lid || Address(result.lInfos) != Address(row)
            || result.nodes is null || result.all is null || result.all.length != 0 || result.defaultGroup != 1)
            throw new InvalidOperationException("biome native constructor field validation failed");
        // Keep the proxy rooted while the game still uses it; no custom subclass or naked-pointer rooting.
        if (Owned.Count >= 64) throw new InvalidOperationException("too many biome levels in one session");
        Owned.Add(result.HashlinkPointer, result);
        Emit("factory.constructed", new { id = lid, pointer = result.HashlinkPointer.ToString("X"), row = rowPtr.ToString("X") });
        return result;
    }

    private static bool IsOwned(LevelStruct self) => self is not null && IsOursId(self.lInfos?.id?.ToString())
        && Owned.ContainsKey(self.HashlinkPointer);

    private static RoomNode MainRooms(dc.level.Hook_LevelStruct.orig_buildMainRooms orig, LevelStruct self)
    {
        if (!IsOwned(self))
        {
            if (IsOursId(self?.lInfos?.id?.ToString())) throw new InvalidOperationException("Unowned biome structure");
            return orig(self!);
        }
        if (self.lInfos?.id?.ToString() == PassageId) return PassageRooms(self);
        Emit("graph.enter", new { id = LevelId });
        var nativeRoom = dc.Data.Class.room;
        if (nativeRoom?.byId is null) throw new InvalidOperationException("Native room index absent at biome graph time");
        int seed = (int)(System.Math.Abs((long)self.rng.seed) % int.MaxValue);
        var plan = GraphPlan.Build(seed);
        Emit("graph.seed", new { seed });
        Emit("graph.order", new { rooms = plan.MainChain });
        // BuildLibrary owns the exit attachment as well as the chain; addAfter inserts, so only the tail may receive it.
        var library = BuildLibrary(self, plan);
        Emit("graph.created", new { id = LevelId, nodes = self.all.length, rooms = plan.MainChain, exit = BiomeProfile.Current.Exit });
        return library;
    }

    private static RoomNode BuildLibrary(LevelStruct self, GraphPlan.Plan plan)
    {
        var nativeRoom = dc.Data.Class.room;
        if (nativeRoom?.byId is null) throw new InvalidOperationException("Native room index absent at biome graph time");
        // Validate every backing row before creating any node: a late throw would leave partial graph state.
        foreach (var room in plan.MainChain)
        {
            object? found = nativeRoom.byId.get(room.AsHaxeString());
            if (found is null || Address(found) == nint.Zero)
                throw new InvalidOperationException("Biome room absent from live native index: " + room);
        }
        return GraphAssembly.Build(plan,
            () =>
            {
                var start = self.createNode("Entrance".AsHaxeString(), null, null, "start".AsHaxeString());
                start.addFlag(new dc.level.RoomFlag.Outside());
                return start;
            },
            (room, uid) =>
            {
                var node = self.createNode(null!, room.AsHaxeString(), null, uid.AsHaxeString());
                if (Address(node.forcedTemplate) == nint.Zero)
                    throw new InvalidOperationException("Custom forced template missing: " + room);
                // Outside: the game puts no walls of its own round it. RightOnly: it is never turned round.
                node.addFlag(new dc.level.RoomFlag.Outside());
                node.setConstraint(new dc.level.LinkConstraint.RightOnly());
                Emit("graph.step", new { step = "chain", uid, room });
                return node;
            },
            () =>
            {
                var end = self.createExit(BiomeProfile.Current.Exit.AsHaxeString(), null, null, "end".AsHaxeString());
                end.addFlag(new dc.level.RoomFlag.Outside());
                // The exit too, or the game may fold it back over the room before it.
                end.setConstraint(new dc.level.LinkConstraint.RightOnly());
                return end;
            },
            (node, parent) => { node.addAfter(parent, null!); Emit("graph.edge", new { child = node.uid?.ToString(), parent = parent.uid?.ToString(), mode = "after" }); });
    }

    private static RoomNode PassageRooms(LevelStruct self)
    {
        string passageExit = LevelId;
        var passageServices = Projection.ServicesFor(BiomeProfile.Current);
        var passageRoomNames = passageServices.Select(s => s.Template).ToArray();
        Emit("graph.enter", new { id = PassageId, rooms = passageRoomNames });
        var nativeRoom = dc.Data.Class.room;
        if (nativeRoom?.byId is null) throw new InvalidOperationException("Native room index absent at passage graph time");
        var start = self.createNode("Entrance".AsHaxeString(), null, null, "start".AsHaxeString());
        RoomNode previous = start;
        foreach (var (template, uid) in passageServices)
        {
            object? found = nativeRoom.byId.get(template.AsHaxeString());
            nint foundPtr = Address(found);
            if (found is null || foundPtr == nint.Zero) throw new InvalidOperationException("Native stock room absent: " + template);
            var node = self.createNode(null!, template.AsHaxeString(), null, uid.AsHaxeString());
            nint tplPtr = Address(node.forcedTemplate);
            if (tplPtr == nint.Zero || tplPtr != foundPtr)
                throw new InvalidOperationException("Stock forced template does not use the live backing row: " + template);
            node.addAfter(previous, null!);
            previous = node;
            Emit("graph.step", new { step = "service", uid, template });
        }
        var end = self.createExit(passageExit.AsHaxeString(), null, null, "end".AsHaxeString());
        end.addAfter(previous, null!);
        Emit("graph.step", new { step = "exit", uid = "end", exit = passageExit });
        Emit("graph.created", new { id = PassageId, nodes = self.all.length, rooms = passageRoomNames, exit = passageExit });
        return start;
    }

    void IOnAfterLoadingCDB.OnAfterLoadingCDB(dc._Data_ cdb)
    {
        // Another module may add rows of its own, but no projected row may go missing and no
        // ID may be duplicated. This mirrors the research-backed final catalog gate.
        Current = cdb;
        var levels = cdb.level.all;
        var ids = new List<string>();
        for (int i = 0; i < levels.get_length(); i++) { dynamic r = levels.getDyn(i); ids.Add(r.id.ToString()); }
        var sorted = ids.Order(StringComparer.Ordinal).ToArray();
        bool projected = ids.Contains(LevelId, StringComparer.Ordinal);
        if (projected && (ExpectedIds.Except(sorted, StringComparer.Ordinal).Any() || ids.Count != ids.Distinct(StringComparer.Ordinal).Count()))
            throw new InvalidOperationException("native catalog differs from projected ID set");
        var tiers = new List<object>();
        if (projected)
        {
            if (cdb.difficulty.all.get_length() != 6) throw new InvalidOperationException("native difficulty parent count");
            for (int i = 0; i < 6; i++)
            {
                dynamic parent = cdb.difficulty.all.getDyn(i);
                if (parent.id.ToString() != Projection.Parents[i]) throw new InvalidOperationException("native parent order drift");
                dynamic settings = parent.levelSettings;
                int found = 0;
                for (int j = 0; j < settings.get_length(); j++)
                {
                    dynamic tier = settings.getDyn(j);
                    if (tier.level.ToString() == LevelId) found++;
                }
                if (found != 1) throw new InvalidOperationException("native biome tier missing or duplicate");
                tiers.Add(new { parent = Projection.Parents[i], entries = (int)settings.get_length(), found });
            }
        }
        if (traceFile is null) return;
        Emit("catalog", new { id = LevelId, projected, projections = Projections, levels = cdb.level.all.get_length(), roomIndex = cdb.room.all.get_length(), count = ids.Count, ids = sorted, tiers });
    }

    internal static nint Address(object? row)
    {
        HashlinkObj? obj = row is HaxeProxyBase proxy ? proxy.HashlinkObj : row as HashlinkObj;
        if (obj is HashlinkVirtual view) obj = view.GetValue();
        return obj?.HashlinkPointer ?? 0;
    }

    internal static void Emit(string point, object detail)
    {
        if (traceFile is null || Interlocked.Increment(ref Marks) > 2048) return;
        BiomeTrace.Emit(traceFile, point, detail);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
