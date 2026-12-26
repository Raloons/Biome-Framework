using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Playable;

namespace BiomeFramework.Tests;

public static class EntranceExpansionTests
{
    private static readonly JsonSerializerOptions ProfileJson = new() { PropertyNameCaseInsensitive = true };

    private static BiomeProfile ParseProfile(IReadOnlyDictionary<string, byte[]> files) =>
        JsonSerializer.Deserialize<BiomeProfile>(files["game/biome.json"], ProfileJson)
        ?? throw new AssertionException("biome.json did not deserialize");

    private static dc.level.RoomNode LinearGraph(dc.level.LevelStruct self)
    {
        var start = self.createNode("Entrance", "StartTemplate", null, "start");
        var room = self.createNode(null, "Template", null, "roomA");
        room.set_parent(start);
        var exit = self.createExit("T_Courtyard", "Exit_LR", null, "end");
        exit.set_parent(room);
        return start;
    }

    private static JsonObject BaseCdb(params string[] sourceIds)
    {
        JsonArray Donors() =>
        [
            new JsonObject { ["level"] = "PrisonStart", ["mobDensity"] = 0.4, ["enemyHealth"] = 2 },
            new JsonObject { ["level"] = "OtherLevel", ["mobDensity"] = 1.0 },
        ];
        var difficulties = new JsonArray();
        foreach (string name in Projection.Parents)
            difficulties.Add(new JsonObject { ["id"] = name, ["levelSettings"] = Donors() });
        var levels = new JsonArray();
        foreach (string source in sourceIds)
            levels.Add(new JsonObject
            {
                ["id"] = source, ["name"] = source, ["biome"] = source,
                ["nextLevels"] = new JsonArray(new JsonObject { ["gates"] = 5, ["level"] = "T_Other" }),
            });
        levels.Add(new JsonObject { ["id"] = "T_Courtyard", ["name"] = "Courtyard", ["biome"] = "PrisonStart", ["nextLevels"] = new JsonArray() });
        return new JsonObject
        {
            ["sheets"] = new JsonArray(
                new JsonObject { ["name"] = "level", ["separators"] = new JsonArray(0, levels.Count), ["lines"] = levels },
                new JsonObject
                {
                    ["name"] = "room", ["separators"] = new JsonArray(0, 1),
                    ["lines"] = new JsonArray(new JsonObject { ["id"] = "StockRoom", ["type"] = "Combat", ["active"] = false, ["flags"] = 4 }),
                },
                new JsonObject { ["name"] = "difficulty", ["separators"] = new JsonArray(0, 6), ["lines"] = difficulties }),
        };
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("entrance diagnostics: classify stock sources, unknown ids and suggest descriptive names", () =>
        {
            Check.Equal(EntranceSourceKind.Supported, EntranceAdapters.Classify("SewerShort"));
            Check.Equal(EntranceSourceKind.UnsupportedStock, EntranceAdapters.Classify("ClockTower"));
            Check.Equal(EntranceSourceKind.UnsupportedStock, EntranceAdapters.Classify("T_Courtyard"));
            Check.Equal(EntranceSourceKind.Unknown, EntranceAdapters.Classify("ToxicSewers"));
            Check.Equal(EntranceSourceKind.Unknown, EntranceAdapters.Classify(null));
            Check.Equal("SewerShort (Toxic Sewers)", EntranceAdapters.SuggestSource("ToxicSewers"));
            Check.Equal("PrisonRoof (Ramparts)", EntranceAdapters.SuggestSource("ramparts"));
            Check.Equal(null, EntranceAdapters.SuggestSource("NowhereAtAll"));
            Check.Equal("bf-entrance-T_TestBiome", EntranceAdapters.DefaultUid("T_TestBiome"));
            Check.Equal("bf-entrance-T_TestBiome-sewershort", EntranceAdapters.DefaultUid("T_TestBiome", "SewerShort"));
            Check.True(EntranceAdapters.Classify("SewerShort") is not EntranceSourceKind.Unknown, "supported is not unknown");
        });

        runner.Case("entrance multiple: distinct supported sources validate, emit profiles and preserve single-source bytes", () =>
        {
            using var p = new TestProject();
            var single = p.MinimalBiome();
            single.UsePhysicalEntrance();
            var singleFiles = BiomeCompiler.CreateFiles(single, p.Root).Files!;
            using (var doc = JsonDocument.Parse(singleFiles["game/biome.json"]))
            {
                Check.False(doc.RootElement.TryGetProperty("entrances", out _), "single entrance keeps legacy profile shape");
                Check.False(doc.RootElement.TryGetProperty("passageServices", out _), "default services keep profile shape");
            }
            var singleProfile = ParseProfile(singleFiles);
            Check.Equal(1, EntrancePolicy.Entrances(singleProfile).Count, "legacy profile resolves to one entrance");
            Check.True(EntrancePolicy.IsSupported(singleProfile), "legacy single profile supported");

            var multi = p.MinimalBiome();
            multi.UsePhysicalEntrance("PrisonStart", exitColor: 0x112233)
                 .AddPhysicalEntrance("SewerShort", exitColor: 0x445566)
                 .AddPhysicalEntrance("AncientTemple", uid: "temple-gate", exitColor: 0x778899);
            Fixtures.Clean(multi.Validate(p.Root));
            var files = BiomeCompiler.CreateFiles(multi, p.Root).Files!;
            using (var doc = JsonDocument.Parse(files["game/biome.json"]))
            {
                var root = doc.RootElement;
                Check.Equal("physical", root.GetProperty("entranceMode").GetString());
                Check.Equal("PrisonStart", root.GetProperty("entrance").GetString());
                Check.Equal("bf-entrance-T_TestBiome", root.GetProperty("entranceUid").GetString());
                var entrances = root.GetProperty("entrances");
                Check.Equal(3, entrances.GetArrayLength());
                Check.Equal("PrisonStart", entrances[0].GetProperty("source").GetString());
                Check.Equal("bf-entrance-T_TestBiome", entrances[0].GetProperty("uid").GetString());
                Check.Equal("SewerShort", entrances[1].GetProperty("source").GetString());
                Check.Equal("bf-entrance-T_TestBiome-sewershort", entrances[1].GetProperty("uid").GetString());
                Check.Equal(0x445566, entrances[1].GetProperty("color").GetInt32());
                Check.Equal("AncientTemple", entrances[2].GetProperty("source").GetString());
                Check.Equal("temple-gate", entrances[2].GetProperty("uid").GetString());
                Check.Equal("T_TestBiome", entrances[2].GetProperty("destination").GetString());
            }
            using (var gen = JsonDocument.Parse(files["generation.json"]))
                Check.Equal(3, gen.RootElement.GetProperty("entrances").GetArrayLength(), "generation summary lists all entrances");

            var profile = ParseProfile(files);
            Check.Equal("physical", profile.EntranceMode);
            Check.Equal(3, EntrancePolicy.Entrances(profile).Count);
            Check.True(EntrancePolicy.IsSupported(profile), "multi profile supported");
            Check.Equal("bf-entrance-T_TestBiome-sewershort", EntrancePolicy.Find(profile, "SewerShort")!.Uid);
            Check.Equal("temple-gate", EntrancePolicy.Find(profile, "AncientTemple")!.Uid);
            Check.Equal(null, EntrancePolicy.Find(profile, "Crypt"));
            var events = new List<string>();
            EntranceAdapter.ResetForTests();
            EntranceAdapter.Install(profile, _ => true, (kind, _) => events.Add(kind));
            Check.True(EntranceAdapter.Installed, "multi-source adapter installed");

            var sewer = new dc.level.@struct.SewerShort();
            dc.level.RoomNode built = LinearGraph(sewer);
            var returned = dc.level.@struct.Hook_SewerShort.Invoke(_ => built, sewer);
            Check.True(ReferenceEquals(returned, built), "sewer hook returns original root");
            var gate = sewer.all.Items.OfType<dc.level.RoomNode>().Single(n => n.uid == "bf-entrance-T_TestBiome-sewershort");
            Check.Equal("T_TestBiome", gate.exitLevel);
            Check.Equal(0x445566, gate.exitColor);
            Check.True(events.Contains("entrance.attached"), "sewer entrance attached");
            Check.Equal(4, sewer.all.Items.OfType<dc.level.RoomNode>().Count(), "one sewer gate added");

            var temple = new dc.level.@struct.AncientTemple();
            dc.level.RoomNode templeRoot = LinearGraph(temple);
            dc.level.@struct.Hook_AncientTemple.Invoke(_ => templeRoot, temple);
            var templeGate = temple.all.Items.OfType<dc.level.RoomNode>().Single(n => n.uid == "temple-gate");
            Check.Equal("T_TestBiome", templeGate.exitLevel);

            var crypt = new dc.level.@struct.Crypt();
            dc.level.RoomNode cryptRoot = LinearGraph(crypt);
            int cryptBefore = crypt.all.length;
            dc.level.@struct.Hook_Crypt.Invoke(_ => cryptRoot, crypt);
            Check.Equal(cryptBefore, crypt.all.length, "unconfigured source hook leaves graph untouched");
            EntranceAdapter.ResetForTests();
        });

        runner.Case("entrance multiple: duplicate sources/uids and conflicts produce specific diagnostics", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> mutate)
            {
                var b = p.MinimalBiome();
                mutate(b);
                return b.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("PrisonStart")),
                ValidationCodes.DuplicateEntranceSource, "configured more than once");
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart", uid: "same").AddPhysicalEntrance("SewerShort", uid: "same")),
                ValidationCodes.DuplicateEntranceUid, "distinct uid");
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("SewerShort").AddPhysicalEntrance("Crypt").ConnectFrom("PrisonStart")),
                ValidationCodes.ConflictingEntranceSource, "conflicts");
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("ClockTower")),
                ValidationCodes.EntranceSourceUnsupported, "ClockTower map builder");
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("ToxicSewers")),
                ValidationCodes.UnknownEntrance, "SewerShort");
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart", uid: "bad uid")),
                ValidationCodes.InvalidEntranceUid);
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("SewerShort", exitColor: -1)),
                ValidationCodes.InvalidEntranceColor);
            Fixtures.HasError(V(b => b.UsePhysicalEntrance("PrisonStart", condition: (EntranceCondition)99)),
                ValidationCodes.InvalidEntranceCondition);
            var clean = V(b => b.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("SewerShort"));
            Fixtures.Clean(clean);
        });

        runner.Case("passage services: defaults, custom subsets, empty direct passage and validation diagnostics", () =>
        {
            using var p = new TestProject();
            var defaultBiome = p.MinimalBiome();
            Fixtures.Clean(defaultBiome.Validate(p.Root));
            Check.SequenceEqual(["collector", "fountain"], defaultBiome.PassageServiceIds);
            var defaultFiles = BiomeCompiler.CreateFiles(defaultBiome, p.Root).Files!;
            var defaultProfile = ParseProfile(defaultFiles);
            Check.Equal(null, defaultProfile.PassageServices, "default does not emit custom passageServices");
            Check.SequenceEqual(["Collector_LR1", "Fountain_LR1"],
                Projection.ServicesFor(defaultProfile).Select(s => s.Template));

            var custom = p.MinimalBiome();
            custom.UsePassageServices("collector", "shop");
            Fixtures.Clean(custom.Validate(p.Root));
            var files = BiomeCompiler.CreateFiles(custom, p.Root).Files!;
            using (var doc = JsonDocument.Parse(files["game/biome.json"]))
            {
                var services = doc.RootElement.GetProperty("passageServices");
                Check.Equal(2, services.GetArrayLength());
                Check.Equal("Collector_LR1", services[0].GetProperty("template").GetString());
                Check.Equal("t-collector", services[0].GetProperty("uid").GetString());
                Check.Equal("Shop_LR1", services[1].GetProperty("template").GetString());
                Check.Equal("t-shop", services[1].GetProperty("uid").GetString());
            }
            var profile = ParseProfile(files);
            Check.SequenceEqual(["Collector_LR1", "Shop_LR1"], Projection.ServicesFor(profile).Select(s => s.Template));
            using (var gen = JsonDocument.Parse(files["generation.json"]))
                Check.Equal(2, gen.RootElement.GetProperty("passageServices").GetArrayLength(), "generation lists services");

            var empty = p.MinimalBiome();
            empty.UsePassageServices();
            Fixtures.Clean(empty.Validate(p.Root));
            var emptyFiles = BiomeCompiler.CreateFiles(empty, p.Root).Files!;
            var emptyProfile = ParseProfile(emptyFiles);
            Check.Equal(0, emptyProfile.PassageServices!.Length, "explicit empty service list survives profile roundtrip");
            Check.Equal(0, Projection.ServicesFor(emptyProfile).Length, "empty service list makes direct passage");

            var reset = p.MinimalBiome();
            reset.UsePassageServices("shop").ResetPassageServices();
            Fixtures.Clean(reset.Validate(p.Root));
            Check.SequenceEqual(["collector", "fountain"], reset.PassageServiceIds, "reset restores default");

            var bad = p.MinimalBiome();
            bad.UsePassageServices("merchant");
            var invalidService = bad.Validate(p.Root);
            Fixtures.HasError(invalidService, ValidationCodes.InvalidPassageService, "merchant");
            Check.Contains(invalidService.Format(), "collector", "invalid service lists supported services");
            var dup = p.MinimalBiome();
            dup.UsePassageServices("collector", "Collector_LR1");
            Fixtures.HasError(dup.Validate(p.Root), ValidationCodes.DuplicatePassageService, "Collector_LR1");
        });

        runner.Case("entrance multiple: projection adds edges for every configured source and keeps vanilla exits", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.UsePhysicalEntrance("PrisonStart").AddPhysicalEntrance("SewerShort").AddPhysicalEntrance("AncientTemple");
            var files = BiomeCompiler.CreateFiles(biome, p.Root).Files!;
            var profile = ParseProfile(files);

            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }

            var roomIds = biome.Rooms.Select(r => biome.RoomPrefix + r.Name).ToArray();
            var cdb = BaseCdb("PrisonStart", "SewerShort", "AncientTemple");
            var output = Projection.Apply(cdb.ToJsonString(), profile, Resource, roomIds);
            var root = JsonNode.Parse(output)!.AsObject();
            var levels = root["sheets"]![0]!["lines"]!.AsArray();
            foreach (string source in new[] { "PrisonStart", "SewerShort", "AncientTemple" })
            {
                var row = levels.Single(l => l!["id"]!.GetValue<string>() == source)!.AsObject();
                var edges = row["nextLevels"]!.AsArray();
                Check.Equal(2, edges.Count, source + " keeps vanilla edge and adds passage edge");
                Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == "T_Other" && e["gates"]!.GetValue<int>() == 5),
                    source + " vanilla gate/exit preserved");
                Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == biome.PassageId && e["gates"]!.GetValue<int>() == 0),
                    source + " passage edge added");
            }
            var unconfigured = BaseCdb("PrisonStart", "SewerShort", "AncientTemple", "Crypt");
            var output2 = Projection.Apply(unconfigured.ToJsonString(), profile, Resource, roomIds);
            var crypt = JsonNode.Parse(output2)!["sheets"]![0]!["lines"]!.AsArray()
                .Single(l => l!["id"]!.GetValue<string>() == "Crypt")!.AsObject();
            Check.Equal(1, crypt["nextLevels"]!.AsArray().Count, "unconfigured source untouched");
            Check.Equal("T_Other", crypt["nextLevels"]![0]!["level"]!.GetValue<string>(), "unconfigured source edge preserved");

            // Two independently projected biomes with distinct ids and sources coexist additively.
            var second = BiomeCompiler.CreateFiles(new Biome("BF_SecondBiome")
            {
                DisplayName = "Second Biome",
                FloorPattern = "assets/floor.png",
                Background = "assets/bg.png",
                EnemyCatalog = "data/enemies.json",
            }.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p").UsePhysicalEntrance("Crypt").ConnectTo("T_Courtyard"), p.Root).Files!;
            var secondProfile = ParseProfile(second);
            string SecondResource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(second["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(second["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }
            var secondRoomIds = new[] { "BF_SecondBiome_A" };
            var combined = Projection.Apply(output2, secondProfile, SecondResource, secondRoomIds);
            var combinedLevels = JsonNode.Parse(combined)!["sheets"]![0]!["lines"]!.AsArray();
            Check.True(combinedLevels.Any(l => l!["id"]!.GetValue<string>() == biome.Id), "first biome row kept");
            Check.True(combinedLevels.Any(l => l!["id"]!.GetValue<string>() == "BF_SecondBiome"), "second biome row added");
            Check.True(combinedLevels.Any(l => l!["id"]!.GetValue<string>() == "Crypt"), "second source row preserved");
        });
    }
}
