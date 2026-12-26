using System.Text;
using System.Text.Json;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Playable;
using ExampleBiome;

namespace BiomeFramework.Tests;

public static class FeatureTests
{
    private static string RoomFromGrid(char[][] g, int west, int east, object[]? markers = null, int[]? mass = null, int[][]? indoors = null, bool allowUnreachable = false)
    {
        int h = g.Length, w = g[0].Length;
        var doc = new Dictionary<string, object?>
        {
            ["width"] = w, ["height"] = h, ["west"] = west, ["east"] = east,
            ["rows"] = g.Select(row => new string(row)).ToArray(),
        };
        if (markers is not null) doc["markers"] = markers;
        if (mass is not null) doc["mass"] = mass;
        if (indoors is not null) doc["indoors"] = indoors;
        if (allowUnreachable) doc["allowUnreachablePlatforms"] = true;
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static char[][] Air(int w, int h) => Enumerable.Range(0, h).Select(_ => new string('.', w).ToCharArray()).ToArray();

    private static void Fill(char[][] g, char ch, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) g[y][x] = ch;
    }

    private static ValidationReport ValidateRoom(TestProject p, string roomJson)
    {
        p.WriteText("rooms/a.json", roomJson);
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome.Validate(p.Root);
    }

    private static CompileFilesResult CompileRoom(TestProject p, string roomJson)
    {
        p.WriteText("rooms/a.json", roomJson);
        var biome = p.BaseBiome();
        biome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return BiomeCompiler.CreateFiles(biome, p.Root);
    }

    private static object Marker(string type, int x, int y, int w = 1, int h = 1, Dictionary<string, string>? props = null) =>
        new Dictionary<string, object?> { ["type"] = type, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["properties"] = props };

    private static string StairsRoom(bool matchingMarker = false, bool withMarker = false)
    {
        // width 36, height 24, west floor 18, east floor 12, flight foot=10 head=15 (6 cells, top landing row 12)
        var g = Air(36, 24);
        Fill(g, '#', 0, 18, 9, 23);
        for (int i = 0; i < 6; i++)
        {
            int x = 10 + i, y = 17 - i;
            g[y][x] = '/';
            Fill(g, '#', x, y + 1, x, 23);
        }
        Fill(g, '#', 16, 12, 35, 23);
        var markers = new List<object>();
        if (withMarker) markers.Add(Marker("InvisibleSlopes", matchingMarker ? 10 : 2, matchingMarker ? 12 : 10, 6, 6));
        return RoomFromGrid(g, 18, 12, [.. markers]);
    }

    private static string LadderRoom()
    {
        // width 24, height 20, flat floor row 16, tower cols 10..13 rows 12..15, one-way landing
        // at (14,12) above the 3-cell ladder run at col 14 rows 13..15 (native RoomTemplate rule).
        var g = Air(24, 20);
        Fill(g, '#', 0, 16, 23, 19);
        Fill(g, '#', 10, 12, 13, 15);
        g[12][14] = '=';
        for (int y = 13; y <= 15; y++) g[y][14] = 'H';
        return RoomFromGrid(g, 16, 16);
    }

    private static string LiftRoom(char[][]? custom = null, object[]? markers = null)
    {
        // width 40, height 44, top floor 16, bottom floor 36, shaft cols 16..19
        var g = custom ?? Air(40, 44);
        if (custom is null)
        {
            Fill(g, '#', 0, 36, 39, 43);
            Fill(g, '#', 20, 16, 39, 35);
            Fill(g, '#', 12, 5, 25, 8);
        }
        markers ??= [Marker("Elevator", 16, 15, 4, 21), Marker("MultiPressurePlate", 20, 15), Marker("MultiPressurePlate", 15, 35)];
        return RoomFromGrid(g, 36, 16, markers, allowUnreachable: true);
    }

    private static dc.level.RoomNode BuildLinearGraph(dc.level.LevelStruct self)
    {
        var start = self.createNode("Entrance", "StartTemplate", null, "start");
        var roomA = self.createNode(null, "HLinear1", null, "roomA");
        roomA.set_parent(start);
        var roomB = self.createNode(null, "HLinear1", null, "roomB");
        roomB.set_parent(roomA);
        var exit = self.createExit("T_Courtyard", "Exit_LR", null, "end");
        exit.set_parent(roomB);
        return start;
    }

    private static BiomeProfile PhysicalProfile(string source) =>
        SystemTests.ProfileFor(ExampleDefinition.Create()) with
        {
            Entrance = source,
            EntranceMode = "physical",
            EntranceCondition = "Always",
        };

    private static void ExerciseSource<TSelf>(
        string source,
        Func<TSelf> create,
        Func<Func<TSelf, dc.level.RoomNode>, TSelf, dc.level.RoomNode> invoke)
        where TSelf : dc.level.LevelStruct
    {
        EntranceAdapter.ResetForTests();
        var profile = PhysicalProfile(source);
        var events = new List<string>();
        EntranceAdapter.Install(profile, _ => true, (kind, _) => events.Add(kind));
        Check.True(EntranceAdapter.Installed, "installed for " + source);

        var self = create();
        dc.level.RoomNode? built = null;
        dc.level.RoomNode Orig(TSelf s) { built = BuildLinearGraph(s); return built; }
        var returned = invoke(Orig, self);
        Check.True(ReferenceEquals(returned, built), source + " hook returns original root");
        Check.True(events.Contains("entrance.attached"), source + " attached event");

        var gate = self.all.Items.OfType<dc.level.RoomNode>().Single(n => n.uid == EntrancePolicy.Uid(profile));
        Check.Equal(profile.Passage, gate.exitLevel, source + " gate destination");
        Check.Equal(profile.EntranceColor, gate.exitColor, source + " gate color");
        var roomB = self.all.Items.OfType<dc.level.RoomNode>().Single(n => n.uid == "roomB");
        Check.Equal(roomB.uid, gate.parent?.uid, source + " gate replaces the vanilla exit edge on the late parent");
        Check.True(roomB.children.Items.Contains(gate), source + " late parent lists gate child");
        Check.False(built!.children.Items.Contains(gate), source + " gate is not beside the start room");
        var exit = self.all.Items.OfType<dc.level.RoomNode>().Single(n => n.uid == "end");
        Check.Equal(gate.uid, exit.parent?.uid, source + " vanilla exit follows gate");
        Check.True(gate.children.Items.Contains(exit), source + " gate keeps vanilla exit as its continuation");
        Check.Equal(5, self.all.Items.Count, source + " one node added");
        foreach (string uid in new[] { "start", "roomA", "roomB", "end" })
            Check.True(self.all.Items.OfType<dc.level.RoomNode>().Any(n => n.uid == uid), source + " kept " + uid);
        Check.True(self.nodes.get(EntrancePolicy.Uid(profile)) is dc.level.RoomNode, source + " gate registered");

        // Repeated generation/hook call on the same live graph must not add a second gate.
        int count = self.all.Items.Count;
        var again = invoke(_ => built!, self);
        Check.True(ReferenceEquals(again, built), source + " repeated call returns root");
        Check.Equal(count, self.all.Items.Count, source + " repeated call does not duplicate");
        Check.True(events.Contains("entrance.skipped"), source + " repeated call skipped");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("entrance: physical configuration, validation and generated profile", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", Destination = "T_TestBiome", ExitColor = 0x112233, Uid = "my-gate" };
            Fixtures.Clean(biome.Validate(p.Root));
            var files = BiomeCompiler.CreateFiles(biome, p.Root).Files!;
            using var profile = JsonDocument.Parse(files["game/biome.json"]);
            Check.Equal("physical", profile.RootElement.GetProperty("entranceMode").GetString());
            Check.Equal("PrisonStart", profile.RootElement.GetProperty("entrance").GetString());
            Check.Equal("my-gate", profile.RootElement.GetProperty("entranceUid").GetString());
            Check.Equal(0x112233, profile.RootElement.GetProperty("entranceColor").GetInt32());
            Check.Equal("Always", profile.RootElement.GetProperty("entranceCondition").GetString());
            using var generation = JsonDocument.Parse(files["generation.json"]);
            Check.Equal("physical", generation.RootElement.GetProperty("entrance").GetProperty("mode").GetString());
            Check.Equal("T_TestBiome", generation.RootElement.GetProperty("entrance").GetProperty("destination").GetString());

            // Entrance alone (no ConnectFrom) is enough for the physical source.
            var standalone = p.MinimalBiome();
            standalone.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart" };
            Fixtures.Clean(standalone.Validate(p.Root));

            // Logical-only mode keeps mode "logical".
            var logical = BiomeCompiler.CreateFiles(p.MinimalBiome(), p.Root).Files!;
            using var logicalProfile = JsonDocument.Parse(logical["game/biome.json"]);
            Check.Equal("logical", logicalProfile.RootElement.GetProperty("entranceMode").GetString());

            ValidationReport V(Action<Biome> mutate)
            {
                var b = p.MinimalBiome();
                mutate(b);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", Destination = "T_Other" }), ValidationCodes.EntranceDestinationInvalid, "must be this biome's passage id");
            foreach (string source in BiomeFramework.EntranceAdapters.SupportedSources)
            {
                var supported = p.MinimalBiome();
                supported.ConnectFrom(source);
                supported.UsePhysicalEntrance(source);
                Fixtures.Clean(supported.Validate(p.Root));
            }
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "ClockTower" }), ValidationCodes.EntranceSourceUnsupported, "ClockTower map builder");
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "Throne" }), ValidationCodes.EntranceSourceUnsupported, "boss arena");
            var passageEntrance = V(b => b.Entrance = new BiomeEntrance { SourceLevel = "T_Courtyard" });
            Fixtures.HasError(passageEntrance, ValidationCodes.EntranceSourceUnsupported, "transition passage");
            Check.False(passageEntrance.Issues.Any(i => i.Code == ValidationCodes.UnknownEntrance), "a known passage is unsupported, not unknown");
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "NoSuchLevel" }), ValidationCodes.UnknownEntrance);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "ToxicSewers" }), ValidationCodes.UnknownEntrance);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "SlumberingSanctuary" }), ValidationCodes.UnknownEntrance);
            foreach (string stockId in StockCatalog.LevelIds)
            {
                ValidationReport candidate = V(b =>
                {
                    b.ConnectFrom(stockId);
                    b.Entrance = new BiomeEntrance { SourceLevel = stockId };
                });
                if (BiomeFramework.EntranceAdapters.IsSupportedSource(stockId))
                    Fixtures.Clean(candidate);
                else
                {
                    Fixtures.HasError(candidate, ValidationCodes.EntranceSourceUnsupported, stockId);
                    Check.False(candidate.Issues.Any(i => i.Code == ValidationCodes.UnknownEntrance), stockId + " is a known unsupported source, not unknown");
                }
            }
            // Logical-only ConnectFrom remains valid for a known stock level without a physical adapter.
            Fixtures.Clean(V(b => b.ConnectFrom("ClockTower")));
            Fixtures.Clean(V(b => b.ConnectFrom("SewerShort")));
            Fixtures.HasError(V(b => { b.ConnectFrom("Throne"); b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart" }; }), ValidationCodes.ConflictingEntranceSource);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", Uid = "bad uid" }), ValidationCodes.InvalidEntranceUid);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", ExitColor = -1 }), ValidationCodes.InvalidEntranceColor);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", ExitColor = 0x1000000 }), ValidationCodes.InvalidEntranceColor);
            Fixtures.HasError(V(b => b.Entrance = new BiomeEntrance { SourceLevel = "PrisonStart", Condition = (EntranceCondition)99 }), ValidationCodes.InvalidEntranceCondition);
        });

        runner.Case("entrance: every supported source hook attaches through the shared adapter", () =>
        {
            Check.SequenceEqual(
                ["PrisonStart", "PrisonCourtyard", "SewerShort", "PrisonRoof", "Ossuary", "SewerDepths",
                 "PrisonDepths", "PrisonCorrupt", "AncientTemple", "Cemetery", "Crypt", "Swamp", "Cavern",
                 "Castle", "Distillery", "PurpleGarden"],
                BiomeFramework.EntranceAdapters.SupportedSources,
                "supported source catalog");

            ExerciseSource("PrisonStart", () => new dc.level.@struct.PrisonStart(),
                (orig, self) => dc.level.@struct.Hook_PrisonStart.Invoke(x => orig(x), self));
            ExerciseSource("PrisonCourtyard", () => new dc.level.@struct.PrisonCourtyard(),
                (orig, self) => dc.level.@struct.Hook_PrisonCourtyard.Invoke(x => orig(x), self));
            ExerciseSource("SewerShort", () => new dc.level.@struct.SewerShort(),
                (orig, self) => dc.level.@struct.Hook_SewerShort.Invoke(x => orig(x), self));
            ExerciseSource("PrisonRoof", () => new dc.level.@struct.PrisonRoof(),
                (orig, self) => dc.level.@struct.Hook_PrisonRoof.Invoke(x => orig(x), self));
            ExerciseSource("Ossuary", () => new dc.level.@struct.Ossuary(),
                (orig, self) => dc.level.@struct.Hook_Ossuary.Invoke(x => orig(x), self));
            ExerciseSource("SewerDepths", () => new dc.level.@struct.SewerDepths(),
                (orig, self) => dc.level.@struct.Hook_SewerDepths.Invoke(x => orig(x), self));
            ExerciseSource("AncientTemple", () => new dc.level.@struct.AncientTemple(),
                (orig, self) => dc.level.@struct.Hook_AncientTemple.Invoke(x => orig(x), self));
            ExerciseSource("Cemetery", () => new dc.level.@struct.Cemetery(),
                (orig, self) => dc.level.@struct.Hook_Cemetery.Invoke(x => orig(x), self));
            ExerciseSource("Crypt", () => new dc.level.@struct.Crypt(),
                (orig, self) => dc.level.@struct.Hook_Crypt.Invoke(x => orig(x), self));
            ExerciseSource("Swamp", () => new dc.level.@struct.Swamp(),
                (orig, self) => dc.level.@struct.Hook_Swamp.Invoke(x => orig(x), self));
            ExerciseSource("Cavern", () => new dc.level.@struct.Cavern(),
                (orig, self) => dc.level.@struct.Hook_Cavern.Invoke(x => orig(x), self));
            ExerciseSource("Castle", () => new dc.level.@struct.Castle(),
                (orig, self) => dc.level.@struct.Hook_Castle.Invoke(x => orig(x), self));
            ExerciseSource("Distillery", () => new dc.level.@struct.Distillery(),
                (orig, self) => dc.level.@struct.Hook_Distillery.Invoke(x => orig(x), self));
            ExerciseSource("PurpleGarden", () => new dc.level.@struct.PurpleGarden(),
                (orig, self) => dc.level.@struct.Hook_PurpleGarden.Invoke(x => orig(x), self));
            ExerciseSource<dc.level.@struct.CursedLevel>("PrisonDepths", () => new dc.level.@struct.PrisonDepths(),
                (orig, self) => dc.level.@struct.Hook_CursedLevel.Invoke(x => orig(x), self));
            ExerciseSource<dc.level.@struct.CursedLevel>("PrisonCorrupt", () => new dc.level.@struct.PrisonCorrupt(),
                (orig, self) => dc.level.@struct.Hook_CursedLevel.Invoke(x => orig(x), self));
            EntranceAdapter.ResetForTests();
        });

        runner.Case("entrance: unsupported sources, missing destinations, branching, duplicates and rollback are safe", () =>
        {
            // Unsupported / logical / unknown policy distinctions.
            var example = SystemTests.ProfileFor(ExampleDefinition.Create());
            Check.True(EntrancePolicy.IsSupported(example), "example profile supported");
            Check.False(EntrancePolicy.ShouldAttach(example, enabled: false, destinationReady: true, existingUids: []), "disabled");
            Check.False(EntrancePolicy.ShouldAttach(example, enabled: true, destinationReady: false, existingUids: []), "destination not ready");
            Check.False(EntrancePolicy.ShouldAttach(example, enabled: true, destinationReady: true, existingUids: [EntrancePolicy.Uid(example)]), "already attached");
            Check.True(EntrancePolicy.ShouldAttach(example, enabled: true, destinationReady: true, existingUids: ["vanilla"]), "attaches once");
            Check.False(EntrancePolicy.IsSupported(example with { Entrance = "ClockTower" }), "special map builder rejected");
            Check.False(EntrancePolicy.IsSupported(example with { Entrance = "Throne" }), "boss arena rejected");
            Check.False(EntrancePolicy.IsSupported(example with { EntranceMode = "logical" }), "logical mode is not physical");
            Check.False(EntrancePolicy.IsSupported(example with { EntranceCondition = "Switch" }), "unsupported condition");
            Check.False(EntrancePolicy.ShouldAttach(example with { Entrance = "T_Courtyard" }, true, true, []), "passage rejected");
            foreach (string stockId in StockCatalog.LevelIds)
            {
                if (BiomeFramework.EntranceAdapters.IsSupportedSource(stockId))
                    Check.Equal(null, BiomeFramework.EntranceAdapters.UnsupportedReason(stockId), "supported source has no rejection reason: " + stockId);
                else
                    Check.False(string.IsNullOrWhiteSpace(BiomeFramework.EntranceAdapters.UnsupportedReason(stockId)), "unsupported source has a reason: " + stockId);
            }

            // Install is idempotent and subscribes each typed hook exactly once.
            EntranceAdapter.ResetForTests();
            var events = new List<string>();
            bool ready = true;
            var sewer = PhysicalProfile("SewerShort");
            EntranceAdapter.Install(sewer, _ => ready, (kind, _) => events.Add(kind));
            EntranceAdapter.Install(sewer, _ => ready, (kind, _) => events.Add(kind));
            Check.True(EntranceAdapter.Installed, "installed");
            Delegate?[] hooks =
            [
                dc.level.@struct.Hook_PrisonStart.buildMainRooms,
                dc.level.@struct.Hook_PrisonCourtyard.buildMainRooms,
                dc.level.@struct.Hook_SewerShort.buildMainRooms,
                dc.level.@struct.Hook_PrisonRoof.buildMainRooms,
                dc.level.@struct.Hook_Ossuary.buildMainRooms,
                dc.level.@struct.Hook_SewerDepths.buildMainRooms,
                dc.level.@struct.Hook_AncientTemple.buildMainRooms,
                dc.level.@struct.Hook_Cemetery.buildMainRooms,
                dc.level.@struct.Hook_Crypt.buildMainRooms,
                dc.level.@struct.Hook_Swamp.buildMainRooms,
                dc.level.@struct.Hook_Cavern.buildMainRooms,
                dc.level.@struct.Hook_Castle.buildMainRooms,
                dc.level.@struct.Hook_Distillery.buildMainRooms,
                dc.level.@struct.Hook_PurpleGarden.buildMainRooms,
                dc.level.@struct.Hook_CursedLevel.buildMainRooms,
            ];
            Check.True(hooks.All(h => h is not null && h.GetInvocationList().Length == 1), "all hooks subscribed once");

            // Non-matching source hook returns the vanilla graph untouched.
            var prison = new dc.level.@struct.PrisonStart();
            dc.level.RoomNode prisonRoot = null!;
            dc.level.RoomNode PrisonOrig(dc.level.@struct.PrisonStart s) { prisonRoot = BuildLinearGraph(s); return prisonRoot; }
            var untouched = dc.level.@struct.Hook_PrisonStart.Invoke(PrisonOrig, prison);
            Check.True(ReferenceEquals(untouched, prisonRoot), "non-matching hook returns root");
            Check.Equal(4, prison.all.Items.Count, "non-matching hook adds nothing");
            Check.False(prison.all.Items.OfType<dc.level.RoomNode>().Any(n => n.uid == EntrancePolicy.Uid(sewer)), "no wrong-source gate");

            // Missing destination registration skips cleanly and leaves the vanilla graph intact.
            ready = false;
            var unavailable = new dc.level.@struct.SewerShort();
            dc.level.RoomNode unavailableRoot = null!;
            dc.level.RoomNode SewerOrig(dc.level.@struct.SewerShort s) { unavailableRoot = BuildLinearGraph(s); return unavailableRoot; }
            var unavailableResult = dc.level.@struct.Hook_SewerShort.Invoke(SewerOrig, unavailable);
            Check.True(ReferenceEquals(unavailableResult, unavailableRoot), "missing destination returns root");
            Check.Equal(4, unavailable.all.Items.Count, "missing destination adds no node");
            Check.True(events.Contains("entrance.skipped"), "skip event emitted");
            ready = true;

            // A fresh generation/reload with the same profile re-attaches once to the new graph.
            var reload = new dc.level.@struct.SewerShort();
            dc.level.RoomNode reloadRoot = null!;
            dc.level.RoomNode ReloadOrig(dc.level.@struct.SewerShort s) { reloadRoot = BuildLinearGraph(s); return reloadRoot; }
            var reloadResult = dc.level.@struct.Hook_SewerShort.Invoke(ReloadOrig, reload);
            Check.True(ReferenceEquals(reloadResult, reloadRoot), "reload returns root");
            Check.Equal(1, reload.all.Items.OfType<dc.level.RoomNode>().Count(n => n.uid == EntrancePolicy.Uid(sewer)), "reload attaches once");

            // A destination-readiness exception is contained and leaves the graph unchanged.
            EntranceAdapter.ResetForTests();
            var errorEvents = new List<string>();
            EntranceAdapter.Install(sewer, _ => throw new InvalidOperationException("catalog unavailable"), (kind, _) => errorEvents.Add(kind));
            var failing = new dc.level.@struct.SewerShort();
            dc.level.RoomNode failingRoot = null!;
            dc.level.RoomNode FailingOrig(dc.level.@struct.SewerShort s) { failingRoot = BuildLinearGraph(s); return failingRoot; }
            var failingResult = dc.level.@struct.Hook_SewerShort.Invoke(FailingOrig, failing);
            Check.True(ReferenceEquals(failingResult, failingRoot), "error path returns root");
            Check.Equal(4, failing.all.Items.Count, "error path adds no node");
            Check.True(errorEvents.Contains("entrance.error"), "error event emitted");
            EntranceAdapter.Install(sewer, _ => true, (kind, _) => events.Add(kind));

            // A non-called CursedLevel base instance is left untouched.
            var baseCursed = new dc.level.@struct.CursedLevel();
            dc.level.RoomNode baseCursedRoot = null!;
            dc.level.RoomNode BaseCursedOrig(dc.level.@struct.CursedLevel s) { baseCursedRoot = BuildLinearGraph(s); return baseCursedRoot; }
            var baseCursedResult = dc.level.@struct.Hook_CursedLevel.Invoke(BaseCursedOrig, baseCursed);
            Check.True(ReferenceEquals(baseCursedResult, baseCursedRoot), "base CursedLevel untouched");
            Check.Equal(4, baseCursed.all.Items.Count, "base CursedLevel adds no node");

            // Branching graph: only the branch holding the first reachable vanilla exit gets
            // the gate, and that branch is not moved to the root.
            EntranceAdapter.ResetForTests();
            var branchEvents = new List<string>();
            var branchProfile = PhysicalProfile("PrisonStart");
            EntranceAdapter.Install(branchProfile, _ => true, (kind, _) => branchEvents.Add(kind));
            var branchSelf = new dc.level.@struct.PrisonStart();
            dc.level.RoomNode branchRoot = null!;
            dc.level.RoomNode BranchOrig(dc.level.@struct.PrisonStart s)
            {
                branchRoot = s.createNode("Entrance", "StartTemplate", null, "start");
                var first = s.createNode(null, "HLinear1", null, "first");
                first.set_parent(branchRoot);
                var second = s.createNode(null, "HLinear1", null, "second");
                second.set_parent(branchRoot);
                var exitA = s.createExit("T_Courtyard", "Exit_LR", null, "exitA");
                exitA.set_parent(first);
                var exitB = s.createExit("T_Courtyard", "Exit_LR", null, "exitB");
                exitB.set_parent(second);
                return branchRoot;
            }
            var branchResult = dc.level.@struct.Hook_PrisonStart.Invoke(BranchOrig, branchSelf);
            Check.True(ReferenceEquals(branchResult, branchRoot), "branching root returned");
            var branchGate = branchSelf.FindByUid(EntrancePolicy.Uid(branchProfile))!;
            Check.Equal("first", branchGate.parent?.uid, "gate inserted on the vanilla exit branch");
            Check.Equal(branchGate.uid, branchSelf.FindByUid("exitA")!.parent?.uid, "branch A exit follows gate");
            Check.Equal("start", branchSelf.FindByUid("first")!.parent?.uid, "branch A stays attached to root");
            Check.Equal("start", branchSelf.FindByUid("second")!.parent?.uid, "second branch kept on root");
            Check.SequenceEqual(["first", "second"], branchRoot.children.Items.OfType<dc.level.RoomNode>().Select(n => n.uid), "root child order preserved");
            Check.False(branchRoot.children.Items.Contains(branchGate), "root does not list the late gate");
            Check.Equal("second", branchSelf.FindByUid("exitB")!.parent?.uid, "branch B exit intact");
            Check.Equal(6, branchSelf.all.Items.Count, "branching graph gets one gate only");

            // Duplicate uid already in the live graph: skip, never insert twice.
            var duplicate = new dc.level.@struct.SewerShort();
            duplicate.createNode("Exit", null, null, EntrancePolicy.Uid(sewer));
            dc.level.RoomNode duplicateRoot = null!;
            dc.level.RoomNode DupOrig(dc.level.@struct.SewerShort s) { duplicateRoot = BuildLinearGraph(s); return duplicateRoot; }
            var dupResult = dc.level.@struct.Hook_SewerShort.Invoke(DupOrig, duplicate);
            Check.True(ReferenceEquals(dupResult, duplicateRoot), "duplicate returns root");
            Check.Equal(1, duplicate.all.Items.OfType<dc.level.RoomNode>().Count(n => n.uid == EntrancePolicy.Uid(sewer)), "duplicate skipped");

            // Failed native insertion rolls back the gate, node map and original child order.
            foreach (string mode in new[] { "before-attach", "after-attach", "after-reparent" })
            {
                EntranceAdapter.ResetForTests();
                var rollbackEvents = new List<string>();
                EntranceAdapter.Install(sewer, _ => true, (kind, _) => rollbackEvents.Add(kind));
                var rollbackSelf = new dc.level.@struct.SewerShort();
                dc.level.RoomNode rollbackRoot = null!;
                dc.level.RoomNode RollbackOrig(dc.level.@struct.SewerShort s)
                {
                    rollbackRoot = s.createNode("Entrance", "StartTemplate", null, "start");
                    var branchA = s.createNode(null, "HLinear1", null, "branchA");
                    branchA.set_parent(rollbackRoot);
                    var branchB = s.createNode(null, "HLinear1", null, "branchB");
                    branchB.set_parent(rollbackRoot);
                    var exit = s.createExit("T_Courtyard", "Exit_LR", null, "end");
                    exit.set_parent(branchB);
                    return rollbackRoot;
                }
                dc.level.RoomNode.FailAddBeforeMode = mode;
                try
                {
                    var failResult = dc.level.@struct.Hook_SewerShort.Invoke(RollbackOrig, rollbackSelf);
                    Check.True(ReferenceEquals(failResult, rollbackRoot), mode + " returns root");
                    Check.True(rollbackEvents.Contains("entrance.error"), mode + " logs error");
                    Check.False(rollbackSelf.all.Items.OfType<dc.level.RoomNode>().Any(n => n.uid == EntrancePolicy.Uid(sewer)), mode + " gate removed from all");
                    Check.False(rollbackSelf.nodes.exists(EntrancePolicy.Uid(sewer)), mode + " gate removed from nodes");
                    Check.Equal(4, rollbackSelf.all.Items.Count, mode + " all count restored");
                    Check.SequenceEqual(["branchA", "branchB"], rollbackRoot.children.Items.OfType<dc.level.RoomNode>().Select(n => n.uid), mode + " child order restored");
                    Check.Equal("start", rollbackSelf.FindByUid("branchA")!.parent?.uid, mode + " branchA parent restored");
                    Check.Equal("start", rollbackSelf.FindByUid("branchB")!.parent?.uid, mode + " branchB parent restored");
                    Check.Equal("branchB", rollbackSelf.FindByUid("end")!.parent?.uid, mode + " exit parent restored");
                    Check.SequenceEqual(["end"], rollbackSelf.FindByUid("branchB")!.children.Items.OfType<dc.level.RoomNode>().Select(n => n.uid), mode + " exit is branchB's only child again");
                }
                finally
                {
                    dc.level.RoomNode.FailAddBeforeMode = null;
                }
            }
            EntranceAdapter.ResetForTests();

            // Stock-like creation order: the main exit is created first, ordinary rooms are
            // then inserted ahead of it, and branch exits are created later. The gate must land
            // before the main exit at the end of the route, not before the branch exits.
            var stockProfile = PhysicalProfile("PrisonCourtyard");
            EntranceAdapter.Install(stockProfile, _ => true, null);
            var stock = new dc.level.@struct.PrisonCourtyard();
            dc.level.RoomNode stockRoot = stock.createNode("Entrance", "StartTemplate", null, "start");
            var mainExit = stock.createExit("T_Roof", "CEndExit", null, "eRoof");
            mainExit.set_parent(stockRoot);
            var room1 = stock.createNode(null, "HLinear1", null, "room1");
            room1.addBefore(mainExit, null!);
            var room2 = stock.createNode(null, "HLinear2", null, "room2");
            room2.addBefore(mainExit, null!);
            var branchRoom = stock.createNode(null, "HBranch", null, "branchRoom");
            branchRoom.set_parent(room2);
            var branchExit = stock.createExit("T_PrisonDepths", "COssuaryExit", null, "branchExit");
            branchExit.set_parent(branchRoom);
            dc.level.RoomNode StockOrig(dc.level.@struct.PrisonCourtyard s) => stockRoot;
            dc.level.@struct.Hook_PrisonCourtyard.Invoke(StockOrig, stock);
            var stockGate = stock.FindByUid(EntrancePolicy.Uid(stockProfile))!;
            Check.Equal("room2", stockGate.parent?.uid, "gate immediately precedes the late main exit");
            Check.Equal("eRoof", stockGate.children.Items.OfType<dc.level.RoomNode>().Single().uid, "vanilla main exit remains under gate");
            Check.Equal(stockGate.uid, mainExit.parent?.uid, "main exit reparented under gate");
            Check.Equal("branchRoom", branchExit.parent?.uid, "branch exit untouched");
            Check.Equal("room1", room2.parent?.uid, "main route rooms still lead into gate");
            Check.Equal("room2", branchRoom.parent?.uid, "branch room stays on main route");
            Check.Equal("room2", stockGate.parent?.uid, "gate anchors to the late main-route parent");
            EntranceAdapter.ResetForTests();

            // No vanilla exit node: fail closed without guessing a near-start anchor.
            var noExitProfile = PhysicalProfile("SewerShort");
            var noExitEvents = new List<string>();
            EntranceAdapter.Install(noExitProfile, _ => true, (kind, _) => noExitEvents.Add(kind));
            var noExit = new dc.level.@struct.SewerShort();
            dc.level.RoomNode noExitRoot = noExit.createNode("Entrance", "StartTemplate", null, "start");
            var onlyRoom = noExit.createNode(null, "HLinear1", null, "onlyRoom");
            onlyRoom.set_parent(noExitRoot);
            dc.level.RoomNode NoExitOrig(dc.level.@struct.SewerShort s) => noExitRoot;
            dc.level.@struct.Hook_SewerShort.Invoke(NoExitOrig, noExit);
            Check.Equal(2, noExit.all.Items.Count, "missing exit anchor adds no node");
            Check.True(noExitEvents.Contains("entrance.skipped"), "missing exit anchor emits skipped");
            Check.Equal(0, noExitRoot.children.Items.OfType<dc.level.RoomNode>().Count(n => n.uid == EntrancePolicy.Uid(noExitProfile)), "no misplaced gate");
            EntranceAdapter.ResetForTests();
        });

        runner.Case("rooms: stairs validate flights and auto-generate InvisibleSlopes markers", () =>
        {
            using var p = new TestProject();
            var report = ValidateRoom(p, StairsRoom());
            Check.True(report.IsValid, report.Format());
            var compiled = CompileRoom(p, StairsRoom());
            var room = compiled.Resolved!.RoomByName["A"];
            Check.Equal(6, room.Collision.Count(v => v == 6), "six stair cells");
            Check.True(room.Markers.Any(m => m.Type == "InvisibleSlopes" && m.X == 10 && m.Y == 12 && m.W == 6 && m.H == 6), "automatic InvisibleSlopes marker");
            using var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]);
            Check.Equal(6, plan.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A").GetProperty("collision").EnumerateArray().Count(v => v.GetInt32() == 6));
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]), "InvisibleSlopes");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["layout/A.txt"]), "/");

            // An explicit matching marker is accepted and not duplicated.
            var withMarker = CompileRoom(p, StairsRoom(matchingMarker: true, withMarker: true)).Resolved!.RoomByName["A"];
            Check.Equal(1, withMarker.Markers.Count(m => m.Type == "InvisibleSlopes"), "matching explicit InvisibleSlopes kept once");
            // A mismatching explicit marker is refused.
            Fixtures.HasError(ValidateRoom(p, StairsRoom(matchingMarker: false, withMarker: true)), ValidationCodes.RoomStairMarkerMismatch);

            // Missing support stone under a stair cell.
            string Mut(string json, Action<char[][]> change)
            {
                using var doc = JsonDocument.Parse(json);
                int w = doc.RootElement.GetProperty("width").GetInt32(), h = doc.RootElement.GetProperty("height").GetInt32();
                var g = doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => e.GetString()!.ToCharArray()).ToArray();
                change(g);
                int west = doc.RootElement.GetProperty("west").GetInt32(), east = doc.RootElement.GetProperty("east").GetInt32();
                var markers = doc.RootElement.TryGetProperty("markers", out var ms) ? ms.EnumerateArray().Select(m => (object)new Dictionary<string, object?>
                {
                    ["type"] = m.GetProperty("type").GetString(), ["x"] = m.GetProperty("x").GetInt32(), ["y"] = m.GetProperty("y").GetInt32(),
                    ["w"] = m.GetProperty("w").GetInt32(), ["h"] = m.GetProperty("h").GetInt32(),
                }).ToArray() : [];
                return RoomFromGrid(g, west, east, markers);
            }
            var baseStairs = StairsRoom();
            Fixtures.HasError(ValidateRoom(p, Mut(baseStairs, g => g[16][12] = '.')), ValidationCodes.RoomStairInvalid, "stone directly below");
            Fixtures.HasError(ValidateRoom(p, Mut(baseStairs, g => g[14][12] = '#')), ValidationCodes.RoomStairInvalid, "low ceiling");
            Fixtures.HasError(ValidateRoom(p, Mut(baseStairs, g => g[12][16] = '.')), ValidationCodes.RoomStairInvalid, "stone landing");
            Fixtures.HasError(ValidateRoom(p, Mut(baseStairs, g => g[2][2] = '/')), ValidationCodes.RoomStairInvalid);
        });

        runner.Case("rooms: ladders validate native endpoints and one-way top support; experimental warning", () =>
        {
            using var p = new TestProject();
            var report = ValidateRoom(p, LadderRoom());
            Check.True(report.IsValid, report.Format());
            Fixtures.HasWarning(report, ValidationCodes.RoomLadderExperimental);

            char[][] FromJson(string json, Action<char[][]> change)
            {
                using var doc = JsonDocument.Parse(json);
                var g = doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => e.GetString()!.ToCharArray()).ToArray();
                change(g);
                return g;
            }
            string LadderFrom(char[][] g, object[]? markers = null) => RoomFromGrid(g, 16, 16, markers);
            // Native RoomTemplate rejects air immediately above a top rung (the retry's [12,32] defect).
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => g[12][14] = 'H'))), ValidationCodes.RoomLadderInvalid, "immediately above");
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => g[11][14] = 'H'))), ValidationCodes.RoomLadderInvalid, "immediately above");
            // Native RoomTemplate also rejects air immediately below the bottom rung.
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => g[16][14] = '.'))), ValidationCodes.RoomLadderInvalid, "immediately below");
            // Ladder cells on the top or bottom boundary are rejected.
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => { for (int y = 0; y <= 12; y++) g[y][14] = 'H'; }))), ValidationCodes.RoomLadderInvalid, "boundary");
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => g[19][14] = 'H'))), ValidationCodes.RoomLadderInvalid, "boundary");
            // A ladder in a door zone is refused by the door air check.
            Fixtures.HasError(ValidateRoom(p, LadderFrom(FromJson(LadderRoom(), g => g[15][1] = 'H'))), ValidationCodes.RoomDoorBlocked);
        });

        runner.Case("rooms: ladder with one-way top landing is a bidirectional route", () =>
        {
            using var p = new TestProject();
            // West floor row 18, upper east floor row 8, solid tower cols 21..28 rows 8..17.
            // The only route is the ladder at col 20 rows 9..17 below the one-way landing (20,8).
            var g = Air(29, 20);
            Fill(g, '#', 0, 18, 28, 19);
            Fill(g, '#', 21, 8, 28, 17);
            g[8][20] = '=';
            for (int y = 9; y <= 17; y++) g[y][20] = 'H';
            var report = ValidateRoom(p, RoomFromGrid(g, 18, 8));
            Check.True(report.IsValid, report.Format());
            Fixtures.HasWarning(report, ValidationCodes.RoomLadderExperimental);
        });

        runner.Case("rooms: lifts validate shaft, chains, landings, plates and emit loose air cells", () =>
        {
            using var p = new TestProject();
            var report = ValidateRoom(p, LiftRoom());
            Check.True(report.IsValid, report.Format());
            var compiled = CompileRoom(p, LiftRoom());
            using var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]);
            var planRoom = plan.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A");
            var loose = planRoom.GetProperty("loose").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            Check.Equal(4, loose.Length, "lift top feet are loose cells");
            Check.True(loose.All(i => i == 16 * 40 + 16 || i == 16 * 40 + 17 || i == 16 * 40 + 18 || i == 16 * 40 + 19), "loose indices at top row");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]), "Elevator");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["layout/A.txt"]), "|");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["layout/A.txt"]), "_");

            char[][] GridFrom(string json, Action<char[][]> change)
            {
                using var doc = JsonDocument.Parse(json);
                var g = doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => e.GetString()!.ToCharArray()).ToArray();
                change(g);
                return g;
            }
            Fixtures.HasError(ValidateRoom(p, LiftRoom(GridFrom(LiftRoom(), g => g[12][17] = '#'))), ValidationCodes.RoomLiftInvalid, "blocked");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(GridFrom(LiftRoom(), g => g[36][17] = '.'))), ValidationCodes.RoomLiftInvalid, "pit floor");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(GridFrom(LiftRoom(), g => { g[5][18] = '.'; g[6][18] = '.'; g[7][18] = '.'; g[8][18] = '.'; g[4][18] = '.'; g[3][18] = '.'; g[2][18] = '.'; g[1][18] = '.'; g[0][18] = '.'; }))), ValidationCodes.RoomLiftInvalid, "chains");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(GridFrom(LiftRoom(), g => g[16][20] = '.'))), ValidationCodes.RoomLiftInvalid, "landing");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(markers: [Marker("Elevator", 16, 15, 4, 21), Marker("MultiPressurePlate", 20, 15)])), ValidationCodes.RoomLiftInvalid, "needs a MultiPressurePlate");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(markers: [Marker("MultiPressurePlate", 4, 35)])), ValidationCodes.RoomLiftInvalid, "no Elevator marker");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(markers: [Marker("Elevator", 16, 15, 4, 21), Marker("MultiPressurePlate", 20, 15), Marker("MultiPressurePlate", 4, 35)])), ValidationCodes.RoomLiftInvalid, "door zone");
            Fixtures.HasError(ValidateRoom(p, LiftRoom(markers: [Marker("Elevator", 16, 15, 4, 21), Marker("MultiPressurePlate", 20, 15), Marker("Examinable", 22, 15, 1, 1, new() { ["customId"] = "test.notice" })])), ValidationCodes.RoomLiftInvalid);
            Fixtures.HasError(ValidateRoom(p, LiftRoom(markers: [Marker("Elevator", 16, 15, 4, 21, new() { ["customId"] = "bottom" }), Marker("MultiPressurePlate", 20, 15), Marker("MultiPressurePlate", 15, 35)])), ValidationCodes.RoomMarkerInvalid, "customId must be 'top'");
        });

        runner.Case("rooms: breakable planks validate bridge cells and affect the walk model only when present", () =>
        {
            using var p = new TestProject();
            // width 30 height 20 flat floor row 12 with a shallow dip (row 13 floor) under a 6-cell plank bridge
            char[][] Bridge()
            {
                var g = Air(30, 20);
                Fill(g, '#', 0, 12, 29, 19);
                Fill(g, '.', 12, 12, 17, 12);
                return g;
            }
            var withPlank = RoomFromGrid(Bridge(), 12, 12, [Marker("UnstablePF", 12, 11, 6, 1)]);
            var report = ValidateRoom(p, withPlank);
            Check.True(report.IsValid, report.Format());
            var compiled = CompileRoom(p, withPlank);
            using var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]);
            var planRoom = plan.RootElement.GetProperty("rooms").GetProperty("BF_TestBiome_A");
            var collision = planRoom.GetProperty("collision").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            var loose = planRoom.GetProperty("loose").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            Check.Equal(6, loose.Length, "six plank cells are loose");
            Check.True(Enumerable.Range(12, 6).All(x => collision[12 * 30 + x] == 0), "plank cells stay air in collision");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files["layout/A.txt"]), "~");

            char[][] Mutate(Action<char[][]> change) { var g = Bridge(); change(g); return g; }
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(Mutate(g => g[12][12] = '#'), 12, 12, [Marker("UnstablePF", 12, 11, 6, 1)])), ValidationCodes.RoomPlankInvalid, "must be air");
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(Bridge(), 12, 12, [Marker("UnstablePF", 12, 11, 6, 2)])), ValidationCodes.RoomPlankInvalid, "1 cell high");
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(Bridge(), 12, 12, [Marker("UnstablePF", 12, 11, 6, 1, new() { ["x"] = "1" })])), ValidationCodes.RoomMarkerInvalid, "does not accept properties");
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(Bridge(), 12, 12, [Marker("UnstablePF", 12, 12, 6, 1)])), ValidationCodes.RoomPlankInvalid, "must be air");
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(Bridge(), 12, 12, [Marker("UnstablePF", 12, 18, 6, 1)])), ValidationCodes.RoomMarkerInStone);

            // A deep chasm with planks would only be passable with planks: refused because doors must connect without them.
            var chasm = Air(30, 20);
            Fill(chasm, '#', 0, 12, 10, 19);
            Fill(chasm, '#', 19, 12, 29, 19);
            Fill(chasm, '#', 0, 19, 29, 19);
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(chasm, 12, 12, [Marker("UnstablePF", 11, 11, 8, 1)])), ValidationCodes.RoomWalkDisconnected, "without breakable planks");
        });

        runner.Case("rooms: walkability refuses disconnected doors, one-way traps and unreachable platforms", () =>
        {
            using var p = new TestProject();
            // Disconnected: a tall wall between the doors.
            var wall = Air(30, 20);
            Fill(wall, '#', 0, 12, 29, 19);
            Fill(wall, '#', 14, 0, 15, 11);
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(wall, 12, 12)), ValidationCodes.RoomWalkDisconnected, "east door cannot be reached");

            // One-way trap: a reachable deep pit (5 rows below the floor) that cannot return to a door.
            var pit = Air(30, 22);
            Fill(pit, '#', 0, 10, 29, 21);
            Fill(pit, '.', 12, 10, 14, 15); // 6-row-deep pit, floor remains at row 16
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(pit, 10, 10)), ValidationCodes.RoomReturnRouteBroken, "cannot return");

            // Unreachable platform: a floating stone ledge 6+ rows above the walkable floor.
            var ledge = Air(30, 24);
            Fill(ledge, '#', 0, 18, 29, 23);
            Fill(ledge, '#', 10, 6, 15, 7);
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(ledge, 18, 18)), ValidationCodes.RoomUnreachablePlatform, "standing surface");
            // The same room with allowUnreachablePlatforms is accepted.
            var allowed = ValidateRoom(p, RoomFromGrid(ledge, 18, 18, allowUnreachable: true));
            Check.True(allowed.IsValid, allowed.Format());
            // An Examinable on the unreachable ledge is still refused.
            Fixtures.HasError(ValidateRoom(p, RoomFromGrid(ledge, 18, 18, [Marker("Examinable", 12, 5, 1, 1, new() { ["customId"] = "x.notice" })], allowUnreachable: true)), ValidationCodes.RoomMarkerTextMissing);
            // Text exists but is unreachable.
            var biome = p.BaseBiome();
            p.WriteText("rooms/a.json", RoomFromGrid(ledge, 18, 18, [Marker("Examinable", 12, 5, 1, 1, new() { ["customId"] = "x.notice" })], allowUnreachable: true));
            biome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p").ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddText("x.notice", "Notice", "Unreachable notice");
            Fixtures.HasError(biome.Validate(p.Root), ValidationCodes.RoomMarkerUnreachable, "cannot be reached");
        });

        runner.Case("enemy catalog: explicitly supplied file, schema errors and planning estimate", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<TestProject, Biome> mutate)
            {
                var b = p.MinimalBiome();
                mutate(p, b);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{ nope")), ValidationCodes.EnemyCatalogInvalid, "invalid enemy catalog JSON");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"wrong/1\",\"enemies\":{}}")), ValidationCodes.EnemyCatalogInvalid, "schema");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"bf-enemy-catalog/1\",\"enemies\":{}}")), ValidationCodes.EnemyCatalogInvalid, "no enemies");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"bf-enemy-catalog/1\",\"enemies\":{\"Zombie\":{\"active\":true,\"dlc\":false,\"minPfSize\":8,\"pfCost\":0.5,\"maxPerRoom\":0}}}")), ValidationCodes.EnemyCatalogInvalid, "invalid enemy catalog JSON");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"bf-enemy-catalog/1\",\"enemies\":{\"Zombie\":{\"active\":true,\"dlc\":false,\"minPfSize\":8,\"pfCost\":0,\"maxPerRoom\":0,\"maxPerPlatform\":3}}}")), ValidationCodes.EnemyCatalogInvalid, "pfCost");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"bf-enemy-catalog/1\",\"enemies\":{\"Zombie\":{\"active\":true,\"dlc\":false,\"minPfSize\":-1,\"pfCost\":1,\"maxPerRoom\":0,\"maxPerPlatform\":0}}}")), ValidationCodes.EnemyCatalogInvalid, "minPfSize");
            Fixtures.HasError(V((t, b) => t.WriteText("data/enemies.json", "{\"schema\":\"bf-enemy-catalog/1\",\"enemies\":{\"Zombie\":{\"active\":true,\"dlc\":false,\"minPfSize\":8,\"pfCost\":1,\"maxPerRoom\":0,\"maxPerPlatform\":0,\"extra\":1}}}")), ValidationCodes.EnemyCatalogInvalid, "invalid enemy catalog JSON");
            Fixtures.HasError(V((t, b) => b.EnemyCatalog = "data/missing.json"), ValidationCodes.EnemyCatalogMissing);
            Fixtures.HasError(V((t, b) => b.EnemyCatalog = null), ValidationCodes.EnemyCatalogMissing);
            p.WriteText("data/enemies.json", TestProject.EnemyCatalogJson);
            Check.False(File.Exists(Path.Combine(Fixtures.RepoRoot(), "data", "stock-enemies.json")), "no bundled enemy database file");
            var resources = typeof(Biome).Assembly.GetManifestResourceNames();
            Check.False(resources.Any(n => n.Contains("stock-enemies", StringComparison.OrdinalIgnoreCase)), "no bundled enemy database resource");

            // Estimator is deterministic and respects difficulty ranges + catalog constraints.
            var biome = ExampleDefinition.Create();
            var first = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Resolved!;
            var second = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Resolved!;
            var est = first.EnemyEstimate!;
            Check.Equal(240, est.LevelsSimulated, "5 compiled ways (3 legacy + 2 route) x 8 orders x 6 difficulties");
            Check.True(est.MeanTotal > 0 && est.MaxInRoom > 0, "example has a populated planning estimate");
            Check.Equal(est.MeanTotal, second.EnemyEstimate!.MeanTotal, "estimate deterministic");
            Check.True(est.MeanByKind.ContainsKey("Zombie") && est.MeanByKind["Zombie"] > 0, "Zombie estimate");
            Check.True(est.MeanByKind.ContainsKey("Archer") && est.MeanByKind["Archer"] > 0, "Archer estimate");
            Check.Equal(120, est.EligibleLevelsByKind["Archer"], "Archer eligible at difficulties 0..2 across 5 compiled ways");

            var ranged = p.BaseBiome();
            ranged.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddPool("p", "A", "B").AddWay("p", "p");
            ranged.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            ranged.AddEnemy("Archer", quantityFactor: 1, minCombatRoomsBefore: 0, minDifficulty: 2, maxDifficulty: 4);
            var report = ranged.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            var compiled = BiomeCompiler.CreateFiles(ranged, p.Root).Resolved!;
            Check.Equal(24, compiled.EnemyEstimate!.EligibleLevelsByKind["Archer"], "eligible difficulties 2,3,4 = 3/6 of 48 levels");
            Check.True(compiled.EnemyEstimate.MeanByKind["Archer"] > 0, "Archer appears when eligible");
        });

        runner.Case("catalog policy: final two-projection publication and live factory row are required", () =>
        {
            Check.Equal(2, CatalogPolicy.RequiredProjections, "exactly two CDB projections per start");
            Check.False(CatalogPolicy.IsCatalogReady(false, 2, true, true), "disabled");
            Check.False(CatalogPolicy.IsCatalogReady(true, 0, true, true), "no projection");
            Check.False(CatalogPolicy.IsCatalogReady(true, 1, true, true), "first projection is not final");
            Check.False(CatalogPolicy.IsCatalogReady(true, 2, false, true), "level row missing");
            Check.False(CatalogPolicy.IsCatalogReady(true, 2, true, false), "passage row missing");
            Check.True(CatalogPolicy.IsCatalogReady(true, 2, true, true), "final projection with both rows");

            Check.False(CatalogPolicy.IsCurrentFactoryRow(false, 100, 100), "catalog not ready");
            Check.False(CatalogPolicy.IsCurrentFactoryRow(true, 0, 0), "zero pointer");
            Check.False(CatalogPolicy.IsCurrentFactoryRow(true, 100, 200), "stale factory row");
            Check.True(CatalogPolicy.IsCurrentFactoryRow(true, 100, 100), "live factory row");

            Check.True(CatalogPolicy.IsExpectedGenerationFlags("OtherLevel", "BF_Test", 0, 525), "other levels untouched");
            Check.False(CatalogPolicy.IsExpectedGenerationFlags("BF_Test", "BF_Test", 0, 525), "biome flags mismatch");
            Check.True(CatalogPolicy.IsExpectedGenerationFlags("BF_Test", "BF_Test", 525, 525), "biome flags match");
        });

        runner.Case("cli: validate/inspect summaries and actionable messages", () =>
        {
            using var p = new TestProject();
            var broken = p.BaseBiome();
            broken.AddRoom("A", "rooms/a.json").AddPool("end", "MissingRoom").AddWay("end");
            broken.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            broken.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            string Original(TextWriter writer, Action action) { var old = Console.Out; Console.SetOut(writer); try { action(); } finally { Console.SetOut(old); } return writer.ToString() ?? ""; }
            var sw = new StringWriter();
            int code = 0;
            Original(sw, () => code = BiomeCommandLine.Run(broken, ["--root", p.Root, "validate"], p.Root));
            Check.Equal(1, code);
            string text = sw.ToString();
            Check.Contains(text, "BF2104");
            Check.Contains(text, "MissingRoom");
            Check.Contains(text, "not defined");
            Check.Contains(text, "error(s)");

            sw = new StringWriter();
            Original(sw, () => code = BiomeCommandLine.Run(ExampleDefinition.Create(), ["--root", Fixtures.ExampleRoot, "validate"], Fixtures.ExampleRoot));
            Check.Equal(0, code);
            Check.Contains(sw.ToString(), "is valid: 13 room(s), 5 way(s), 40 run(s)");

            sw = new StringWriter();
            Original(sw, () => code = BiomeCommandLine.Run(ExampleDefinition.Create(), ["--root", Fixtures.ExampleRoot, "inspect", "--seed", "7"], Fixtures.ExampleRoot));
            Check.Equal(0, code);
            string inspect = sw.ToString();
            Check.Contains(inspect, "entrance mode: physical via PrisonStart adapter");
            Check.Contains(inspect, "stairs 18");
            Check.Contains(inspect, "ladders 3");
            Check.Contains(inspect, "lifts 1");
            Check.Contains(inspect, "planks 1");
            Check.Contains(inspect, "planning estimate only");
            Check.Contains(inspect, "catalog data/enemy-catalog.json");
            Check.Contains(inspect, "seed 7:");
        });
    }
}
