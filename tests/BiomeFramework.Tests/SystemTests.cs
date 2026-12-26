using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Game;
using BiomeFramework.Imaging;
using BiomeFramework.Playable;
using BiomeFramework.Selection;
using ExampleBiome;

namespace BiomeFramework.Tests;

public static class SystemTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("selection: fixed PRNG sequence, variety and deterministic runs", () =>
        {
            int[] Draw(DeterministicRandom random) => [.. Enumerable.Range(0, 5).Select(_ => random.Next(100))];
            Check.SequenceEqual([35, 0, 79, 44, 47], Draw(new DeterministicRandom(0)), "seed 0");
            Check.SequenceEqual([87, 4, 46, 3, 74], Draw(new DeterministicRandom(7)), "seed 7");

            var biome = ExampleDefinition.Create();
            Check.Equal(40L, biome.Variety(), "example variety");
            var expected = new HashSet<string>(StringComparer.Ordinal);
            var combat = new[] { "Courtyard", "Hall", "Gallery", "Bridge", "Climb", "Lift" };
            foreach (var first in combat)
                foreach (var second in combat)
                    if (first != second)
                        expected.Add($"Entrance {first} {second} Exit");
            foreach (var only in combat) expected.Add($"Entrance {only} Exit");
            expected.Add("Entrance Procedural Exit");
            expected.Add("Entrance Hybrid Exit");
            expected.Add("Entrance Procedural Hybrid Exit");
            expected.Add("Entrance Procedural Gallery Hybrid Exit");
            Check.Equal(40, expected.Count, "enumerated runs");

            var table = biome.BuildWayTable();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int seed = 0; seed < 4000; seed++)
            {
                var a = biome.Select(seed);
                var b = biome.Select(seed);
                Check.SequenceEqual(a.Rooms, b.Rooms, "same seed");
                Check.SequenceEqual(a.Way, b.Way, "same way");
                Check.True(table.Ways.Any(w => w.SequenceEqual(a.Way)), "way is declared in the compiled table");
                string order = string.Join(' ', a.Rooms.Select(r => r.StartsWith(biome.RoomPrefix, StringComparison.Ordinal) ? r[biome.RoomPrefix.Length..] : r));
                Check.True(expected.Contains(order), "unexpected run: " + order);
                seen.Add(order);
                for (int i = 0; i < a.Rooms.Length; i++)
                {
                    string room = a.Rooms[i][biome.RoomPrefix.Length..];
                    Check.True(table.Pools[a.Way[i]].Contains(room), "room from the named compiled pool");
                }
                Check.Equal(a.Rooms.Length, a.Rooms.Distinct().Count(), "no room twice in a run");
            }
            Check.Equal(40, seen.Count, "all 40 possible runs are reachable");
        });

        runner.Case("example: validation is valid and compiled resources match the embedded test copies", () =>
        {
            var biome = ExampleDefinition.Create();
            var report = biome.Validate(Fixtures.ExampleRoot);
            Check.True(report.IsValid, "example must validate:\n" + report.Format());
            Check.True(report.Issues.All(i => i.Severity == IssueSeverity.Warning && i.Code == ValidationCodes.RoomLadderExperimental), "only the expected experimental-ladder warning is allowed:\n" + report.Format());
            Check.True(report.Issues.Any(i => i.Code == ValidationCodes.RoomLadderExperimental), "Climb's experimental ladder warning is present");
            var compiled = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot);
            Check.True(compiled.Report.IsValid && compiled.Files is not null && compiled.Resolved is not null, "compiled");
            var files = compiled.Files!;
            foreach (var (file, logical) in new[]
                     {
                         ("game/biome.json", "biome.json"),
                         ("mods/playable/way.json", "way.json"),
                         ("mods/playable/level.json", "level.json"),
                         ("mods/environment/texts.json", "texts.json"),
                         ("plan/biome-plan.json", "biome-plan.json"),
                     })
            {
                using var stream = typeof(SystemTests).Assembly.GetManifestResourceStream(logical)!;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                Check.SequenceEqual(memory.ToArray(), files[file], logical + " differs from TestResources; refresh tests/BiomeFramework.Tests/TestResources from the example build");
            }
            foreach (var roomFile in files.Keys.Where(k => k.StartsWith("mods/playable/rooms/", StringComparison.Ordinal)))
            {
                string logical = "room-" + Path.GetFileName(roomFile);
                using var stream = typeof(SystemTests).Assembly.GetManifestResourceStream(logical)!;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                Check.SequenceEqual(memory.ToArray(), files[roomFile], logical + " differs from TestResources");
            }
        });

        runner.Case("example: generated plan, artwork, level row, way and layout are coherent", () =>
        {
            var compiled = BiomeCompiler.CreateFiles(ExampleDefinition.Create(), Fixtures.ExampleRoot);
            var files = compiled.Files!;
            Check.False(files.Keys.Any(k => k.EndsWith(".pak", StringComparison.Ordinal)), "offline compiler does not invoke DCCMTool");
            foreach (var required in new[]
                     {
                         "plan/biome-plan.json", "plan/biomes/examplebiome/atlas.png", "plan/biomes/examplebiome/sky.png",
                         "plan/biomes/examplebiome/bg-0-background-far.png", "plan/biomes/examplebiome/bg-1-background-mid.png", "plan/biomes/examplebiome/bg-2-background-near.png",
                         "plan/biomes/examplebiome/pic-lamp.png", "plan/biomes/examplebiome/pic-glow.png", "plan/biomes/examplebiome/pic-banner.png",
                         "plan/biomes/examplebiome/move-flame.png", "plan/biomes/examplebiome/drop-mote.png",
                         "plan/biomes/examplebiome/wall-hall-0.png",
                         "mods/playable/level.json", "mods/playable/way.json", "mods/environment/texts.json", "mods/environment/biome-plan.json",
                         "layout/rooms.json", "layout/Entrance.txt", "layout/Climb.txt", "layout/Lift.txt", "layout/Bridge.txt", "game/biome.json",
                         "game/rooms/tmx/Common/BF_ExampleBiome_Climb.tmx", "game/rooms/tmx/Common/BF_ExampleBiome_Lift.tmx", "game/rooms/tmx/Common/BF_ExampleBiome_Bridge.tmx",
                     })
                Check.True(files.ContainsKey(required), "missing output " + required);

            using var planDoc = JsonDocument.Parse(files["plan/biome-plan.json"]);
            var root = planDoc.RootElement;
            Check.Equal("bf-biome/1", root.GetProperty("schema").GetString());
            Check.Equal("biomes/examplebiome/sky.png", root.GetProperty("sky").GetString());
            Check.Equal(480, root.GetProperty("skyWidth").GetInt32());
            Check.Equal(270, root.GetProperty("skyHeight").GetInt32());
            var layers = root.GetProperty("layers");
            Check.Equal(3, layers.GetArrayLength());
            Check.Equal(0.06, layers[0].GetProperty("rateX").GetDouble());
            Check.Equal(400, layers[0].GetProperty("height").GetInt32());
            Check.Equal(300, layers[0].GetProperty("ground").GetInt32());
            Check.Equal(0.12, layers[1].GetProperty("rateX").GetDouble());
            Check.Equal(0.18, layers[2].GetProperty("rateX").GetDouble());
            var rooms = root.GetProperty("rooms");
            Check.Equal(13, rooms.EnumerateObject().Count());
            foreach (var room in rooms.EnumerateObject())
            {
                Check.True(room.Name.StartsWith("BF_ExampleBiome_", StringComparison.Ordinal), "room id prefix");
                var obj = room.Value;
                int w = obj.GetProperty("width").GetInt32(), h = obj.GetProperty("height").GetInt32();
                var collision = obj.GetProperty("collision").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                Check.Equal(w * h, collision.Length, "collision length");
                var bytes = new byte[collision.Length * 4];
                for (int i = 0; i < collision.Length; i++) System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), collision[i]);
                Check.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), obj.GetProperty("collisionSha256").GetString(), "collision digest");
                Check.True(collision.All(v => v is 0 or 1 or 2 or 3 or 6 or 7), "supported collision cell kinds");
            }
            var entrance = rooms.GetProperty("BF_ExampleBiome_Entrance");
            Check.Equal(4, entrance.GetProperty("pictures").GetArrayLength(), "glow + lamp + atmosphere light + decoration plaque");
            var entrancePictures = entrance.GetProperty("pictures").EnumerateArray().Select(p => p.GetProperty("file").GetString()!).ToArray();
            Check.True(entrancePictures.Contains("biomes/examplebiome/pic-glow.png") && entrancePictures.Contains("biomes/examplebiome/pic-lamp.png"), "original entrance pictures kept");
            Check.True(entrancePictures.Any(f => f.Contains("atmo-glow", StringComparison.Ordinal)), "atmosphere light picture");
            Check.True(entrancePictures.Any(f => f.StartsWith("biomes/examplebiome/dec-", StringComparison.Ordinal)), "decoration picture");
            Check.Equal(1, entrance.GetProperty("moving").GetArrayLength(), "flame");
            Check.Equal(0, entrance.GetProperty("drops").GetArrayLength());
            var hall = rooms.GetProperty("BF_ExampleBiome_Hall");
            Check.Equal(3, hall.GetProperty("pictures").GetArrayLength(), "generated indoor wall + banner + background tile overlay");
            Check.Equal(0, hall.GetProperty("pictures")[0].GetProperty("x").GetInt32(), "wall x");
            Check.Equal(9 * 24, hall.GetProperty("pictures")[0].GetProperty("y").GetInt32(), "wall y");
            Check.Equal(1, hall.GetProperty("drops").GetArrayLength());
            Check.Equal(2, hall.GetProperty("mass").GetArrayLength());
            Check.Equal(0, hall.GetProperty("mass")[0].GetInt32());
            Check.Equal(55, hall.GetProperty("mass")[1].GetInt32());
            var bridge = rooms.GetProperty("BF_ExampleBiome_Bridge");
            Check.Equal(12, bridge.GetProperty("loose").GetArrayLength(), "bridge plank cells are loose");
            Check.Equal(0, bridge.GetProperty("collision")[20 * 52 + 20].GetInt32(), "bridge plank cells are air in collision");
            var liftRoom = rooms.GetProperty("BF_ExampleBiome_Lift");
            Check.Equal(4, liftRoom.GetProperty("loose").GetArrayLength(), "lift top feet are loose");
            var climb = rooms.GetProperty("BF_ExampleBiome_Climb");
            var climbCells = climb.GetProperty("collision").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            Check.Equal(18, climbCells.Count(v => v == 6), "18 stair cells");
            Check.Equal(3, climbCells.Count(v => v == 3), "3 ladder cells");
            Check.Equal(2, climbCells[32 * 64 + 12], "one-way landing above the ladder top");
            Check.True(Enumerable.Range(33, 3).All(y => climbCells[y * 64 + 12] == 3), "contiguous ladder below the landing");

            using var layoutDoc = JsonDocument.Parse(files["layout/rooms.json"]);
            var climbMarkers = layoutDoc.RootElement.GetProperty("rooms").GetProperty("BF_ExampleBiome_Climb").GetProperty("markers").EnumerateArray().ToArray();
            Check.True(climbMarkers.Any(m => m.GetProperty("type").GetString() == "InvisibleSlopes" && m.GetProperty("x").GetInt32() == 24 && m.GetProperty("y").GetInt32() == 18 && m.GetProperty("w").GetInt32() == 18 && m.GetProperty("h").GetInt32() == 18), "stairs get an automatic InvisibleSlopes marker");
            var liftMarkers = layoutDoc.RootElement.GetProperty("rooms").GetProperty("BF_ExampleBiome_Lift").GetProperty("markers").EnumerateArray().ToArray();
            Check.True(liftMarkers.Any(m => m.GetProperty("type").GetString() == "Elevator" && m.GetProperty("w").GetInt32() == 4 && m.GetProperty("h").GetInt32() == 25), "Elevator marker serialized");
            Check.Equal(2, liftMarkers.Count(m => m.GetProperty("type").GetString() == "MultiPressurePlate"), "two pressure plates");
            var extensions = root.GetProperty("extensions");
            foreach (string key in new[] { "atmosphere", "decorations", "enemies", "hazards", "rewards", "routes", "tiles" })
                Check.True(extensions.TryGetProperty(key, out _), "plan extension " + key);
            Check.True(rooms.TryGetProperty("BF_ExampleBiome_Procedural", out _) && rooms.TryGetProperty("BF_ExampleBiome_Procedural__v1", out _) &&
                       rooms.TryGetProperty("BF_ExampleBiome_Procedural__v2", out _), "procedural variant rows");
            Check.True(rooms.TryGetProperty("BF_ExampleBiome_Hybrid", out _) && rooms.TryGetProperty("BF_ExampleBiome_Hybrid__v1", out _), "hybrid variant rows");
            var entranceMarkers = layoutDoc.RootElement.GetProperty("rooms").GetProperty("BF_ExampleBiome_Entrance").GetProperty("markers").EnumerateArray().ToArray();
            Check.Equal(2, entranceMarkers.Count(m => m.GetProperty("type").GetString() == "Examinable"), "authored notice + decoration Examinable object");
            var galleryMarkers = layoutDoc.RootElement.GetProperty("rooms").GetProperty("BF_ExampleBiome_Gallery").GetProperty("markers").EnumerateArray().ToArray();
            Check.True(galleryMarkers.Count(m => m.GetProperty("type").GetString() == "Spikes") >= 1, "procedural hazard marker");
            Check.True(files.ContainsKey("mods/playable/room-variants.json"), "variant map embedded resource emitted");

            var atlasImage = PngImage.Decode(files["plan/biomes/examplebiome/atlas.png"]);
            Check.Equal(2048, atlasImage.Width);
            Check.Equal(2048, atlasImage.Height);
            Check.Equal(480, PngImage.Decode(files["plan/biomes/examplebiome/sky.png"]).Width);
            Check.Equal(270, PngImage.Decode(files["plan/biomes/examplebiome/sky.png"]).Height);
            Check.Equal(1024, PngImage.Decode(files["plan/biomes/examplebiome/bg-0-background-far.png"]).Width);
            Check.Equal(400, PngImage.Decode(files["plan/biomes/examplebiome/bg-1-background-mid.png"]).Height);
            Check.Equal(400, PngImage.Decode(files["plan/biomes/examplebiome/bg-2-background-near.png"]).Height);
            var wall = PngImage.Decode(files["plan/biomes/examplebiome/wall-hall-0.png"]);
            Check.Equal(56 * 24, wall.Width);
            Check.Equal(11 * 24, wall.Height);
            Check.Equal(24, PngImage.Decode(files["plan/biomes/examplebiome/pic-banner.png"]).Width);
            Check.Equal(48, PngImage.Decode(files["plan/biomes/examplebiome/pic-banner.png"]).Height);
        });

        runner.Case("example: atlas layout constants match Tiles.Place and every tile region is populated", () =>
        {
            Check.Equal(AtlasLayout.Count, Tiles.Count, "tile count");
            Check.Equal(47, AtlasLayout.Masks.Length, "47 stone edge masks");
            var used = new bool[AtlasLayout.Size, AtlasLayout.Size];
            for (int tile = 0; tile < Tiles.Count; tile++)
            {
                var expected = AtlasLayout.Place(tile);
                var placed = Tiles.Place(tile);
                Check.Equal((expected.X, expected.Y, expected.W, expected.H), (placed.X, placed.Y, placed.W, placed.H), "tile " + tile);
                Check.True(placed.X >= 0 && placed.Y >= 0 && placed.X + placed.W <= Tiles.Size && placed.Y + placed.H <= Tiles.Size, "tile inside atlas " + tile);
                for (int y = placed.Y; y < placed.Y + placed.H; y++)
                    for (int x = placed.X; x < placed.X + placed.W; x++)
                    {
                        Check.False(used[x, y], "tiles overlap at " + x + "," + y);
                        used[x, y] = true;
                    }
            }
            Check.Throws<ArgumentOutOfRangeException>(() => Tiles.Place(Tiles.Count));
            // spot checks pin the layout: deep stone sheet, landing, first stair tile
            Check.Equal(new Rect(3 * AtlasLayout.Stride + 1, (2 * 24 + 5) * AtlasLayout.Stride + 1, 24, 24), Tiles.Place(Tiles.Stone(3, 5, (_, _) => true)));
            Check.Equal(new Rect(1665, 191, 24, 24), Tiles.Place(Tiles.Landing));
            Check.Equal(new Rect(1665, 341, 24, 48), Tiles.Place(Tiles.Stairs));
            Check.Equal(new Rect(1665, 391, 24, 48), Tiles.Place(Tiles.Stairs + 8));
            var compiled = BiomeCompiler.CreateFiles(ExampleDefinition.Create(), Fixtures.ExampleRoot);
            var atlas = PngImage.Decode(compiled.Files!["plan/biomes/examplebiome/atlas.png"]);
            for (int tile = 0; tile < Tiles.Count; tile++)
            {
                var rect = Tiles.Place(tile);
                if (tile >= AtlasLayout.Stones && tile < AtlasLayout.Landing) continue; // a fully enclosed stone cell has no border overlay
                bool any = false;
                for (int y = rect.Y; y < rect.Y + rect.H && !any; y++)
                    for (int x = rect.X; x < rect.X + rect.W; x++)
                        if (atlas.GetPixel(x, y).A > 0) { any = true; break; }
                Check.True(any, "atlas region of tile " + tile + " is empty");
            }
            Check.True(Tiles.Border(10, 10, (x, y) => x < 10 || y < 10) >= Tiles.Landing - 47, "border tile index in mask range");
        });

        runner.Case("example: level row, way file and exported mod manifests are complete", () =>
        {
            var biome = ExampleDefinition.Create();
            var files = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Files!;
            using var level = JsonDocument.Parse(files["mods/playable/level.json"]);
            var lr = level.RootElement;
            Check.Equal("PrisonStart", lr.GetProperty("biome").GetString());
            Check.Equal(0.6, lr.GetProperty("mobDensity").GetDouble());
            Check.Equal(525, lr.GetProperty("flagsProps").GetProperty("genFlags").GetInt32());
            var mobs = lr.GetProperty("mobs");
            Check.Equal(2, mobs.GetArrayLength());
            Check.Equal("Zombie", mobs[0].GetProperty("mob").GetString());
            Check.Equal("Archer", mobs[1].GetProperty("mob").GetString());
            Check.Equal(1.0, mobs[1].GetProperty("quantityFactor").GetDouble());
            Check.Equal(2, mobs[1].GetProperty("maxDifficulty").GetInt32());
            Check.Equal(1000, lr.GetProperty("__original_Index").GetInt32());

            using var profileDoc = JsonDocument.Parse(files["game/biome.json"]);
            var profile = profileDoc.RootElement;
            Check.Equal("BF_ExampleBiome", profile.GetProperty("level").GetString());
            Check.Equal("T_BF_ExampleBiome", profile.GetProperty("passage").GetString());
            Check.Equal("T_Courtyard", profile.GetProperty("exit").GetString());
            Check.Equal("PrisonStart", profile.GetProperty("entrance").GetString());
            Check.Equal("physical", profile.GetProperty("entranceMode").GetString());
            Check.Equal("bf-entrance-T_BF_ExampleBiome", profile.GetProperty("entranceUid").GetString());
            Check.Equal(0x8B2BE2, profile.GetProperty("entranceColor").GetInt32());
            Check.Equal("Always", profile.GetProperty("entranceCondition").GetString());
            Check.Equal("biomes/examplebiome/", profile.GetProperty("pictures").GetString());

            var table = WayTable.ParseWayJson(Encoding.UTF8.GetString(files["mods/playable/way.json"]));
            Check.SequenceEqual(["start", "combat", "generated", "end"], table.Pools.Keys.Take(4), "pool order");
            Check.True(table.Pools.Keys.Skip(4).All(k => k.StartsWith("route:generated_wing:", StringComparison.Ordinal)), "compiled route pools follow legacy pools");
            Check.Equal(5, table.Ways.Length, "three legacy ways + two route alternatives");
            for (int seed = 0; seed < 300; seed++)
                Check.SequenceEqual(biome.Select(seed).Rooms, GraphPlanBuilder.BuildRooms(table, seed, biome.RoomPrefix), "exported way selection seed " + seed);

            using var layout = JsonDocument.Parse(files["layout/rooms.json"]);
            Check.Equal(13, layout.RootElement.GetProperty("rooms").EnumerateObject().Count());
            string text = Encoding.UTF8.GetString(files["layout/Entrance.txt"]);
            Check.Contains(text, "?");
            Check.Contains(text, ":");
            string climbText = Encoding.UTF8.GetString(files["layout/Climb.txt"]);
            Check.Contains(climbText, "/");
            Check.Contains(climbText, "H");
            string liftText = Encoding.UTF8.GetString(files["layout/Lift.txt"]);
            Check.Contains(liftText, "|");
            Check.Contains(liftText, "_");
            string bridgeText = Encoding.UTF8.GetString(files["layout/Bridge.txt"]);
            Check.Contains(bridgeText, "~");
            string tmx = Encoding.UTF8.GetString(files["game/rooms/tmx/Common/BF_ExampleBiome_Entrance.tmx"]);
            Check.Contains(tmx, "<map version=\"1.4\"");
            Check.Contains(tmx, "name=\"Examinable\"");
            Check.Contains(tmx, "customId");
            string climbTmx = Encoding.UTF8.GetString(files["game/rooms/tmx/Common/BF_ExampleBiome_Climb.tmx"]);
            Check.Contains(climbTmx, "InvisibleSlopes");
            string liftTmx = Encoding.UTF8.GetString(files["game/rooms/tmx/Common/BF_ExampleBiome_Lift.tmx"]);
            Check.Contains(liftTmx, "MultiPressurePlate");
            Check.Contains(liftTmx, "Elevator");
            Check.Contains(Encoding.UTF8.GetString(files["mods/environment/modinfo.json"]), "BF_ExampleBiomeEnv.dll");
            Check.Contains(Encoding.UTF8.GetString(files["mods/playable/modinfo.json"]), "BF_ExampleBiomePlayable.dll");
            using var generation = JsonDocument.Parse(files["generation.json"]);
            Check.Equal(40, generation.RootElement.GetProperty("variety").GetInt32());
            Check.Equal(5, generation.RootElement.GetProperty("sampleRuns").GetArrayLength());
            Check.Equal("physical", generation.RootElement.GetProperty("entrance").GetProperty("mode").GetString());
            Check.Equal("data/enemy-catalog.json", generation.RootElement.GetProperty("enemyCatalog").GetString());
            Check.True(generation.RootElement.GetProperty("enemyEstimate").GetProperty("levelsSimulated").GetInt32() > 0, "planning estimate recorded");
        });

        runner.Case("projection: adds level, passage, rooms, entrance edge and six difficulty tiers", () =>
        {
            var biome = ExampleDefinition.Create();
            var files = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Files!;
            var profile = ProfileFor(biome);
            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }
            string cdb = BaseCdb().ToJsonString();
            string output = Projection.Apply(cdb, profile, Resource);
            Check.Equal(output, Projection.Apply(cdb), "default Apply with embedded resources matches explicit Apply");
            Check.Equal(output, Projection.Apply(output, profile, Resource), "projection is idempotent");

            var root = JsonNode.Parse(output)!.AsObject();
            var sheets = root["sheets"]!.AsArray();
            JsonObject Sheet(string name) => sheets.Single(s => s!["name"]!.GetValue<string>() == name)!.AsObject();
            var levels = Sheet("level")["lines"]!.AsArray();
            Check.SequenceEqual(["PrisonStart", "T_Courtyard", "Throne", biome.Id, biome.PassageId],
                levels.Select(l => l!["id"]!.GetValue<string>()), "level rows");
            Check.SequenceEqual([0, 4], Sheet("level")["separators"]!.AsArray().Select(s => s!.GetValue<int>()), "level separators shifted");
            var levelRow = levels.Single(l => l!["id"]!.GetValue<string>() == biome.Id)!.AsObject();
            Check.Equal(biome.DisplayName, levelRow["name"]!.GetValue<string>());
            Check.Equal(biome.Exit, levelRow["nextLevels"]![0]!["level"]!.GetValue<string>());
            Check.Equal(0, levelRow["nextLevels"]![0]!["gates"]!.GetValue<int>());
            Check.Equal(biome.LookBiome, levelRow["biome"]!.GetValue<string>());
            Check.False(levelRow.ContainsKey("__original_Index"), "projected level row has no metadata");
            var passage = levels.Single(l => l!["id"]!.GetValue<string>() == biome.PassageId)!.AsObject();
            Check.Equal(biome.EffectivePassageName, passage["name"]!.GetValue<string>());
            Check.Equal(biome.Id, passage["transitionTo"]!.GetValue<string>());
            Check.Equal(biome.Id, passage["nextLevels"]![0]!["level"]!.GetValue<string>());
            Check.Equal("PrisonStart", passage["biome"]!.GetValue<string>());
            var prison = levels.Single(l => l!["id"]!.GetValue<string>() == "PrisonStart")!.AsObject();
            var edges = prison["nextLevels"]!.AsArray();
            Check.Equal(2, edges.Count, "original exit kept + entrance edge added");
            Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == "T_Courtyard"), "original edge kept");
            var added = edges.Single(e => e!["level"]!.GetValue<string>() == biome.PassageId)!;
            Check.Equal(0, added["gates"]!.GetValue<int>());
            var throne = levels.Single(l => l!["id"]!.GetValue<string>() == "Throne")!.AsObject();
            Check.Equal(1, throne["nextLevels"]!.AsArray().Count, "unrelated levels untouched");

            var rooms = Sheet("room")["lines"]!.AsArray();
            Check.Equal(14, rooms.Count, "stock room + 8 authored + 5 procedural/hybrid variant rooms");
            Check.True(rooms.Any(r => r!["id"]!.GetValue<string>() == "StockRoom"), "stock room preserved");
            Check.True(rooms.Any(r => r!["id"]!.GetValue<string>() == "BF_ExampleBiome_Procedural__v2"), "procedural variant row projected");
            foreach (var roomRef in biome.Rooms)
            {
                var row = rooms.Single(r => r!["id"]!.GetValue<string>() == biome.RoomPrefix + roomRef.Name)!;
                Check.False(row["active"]!.GetValue<bool>(), "active false");
                Check.Equal(4, row["flags"]!.GetValue<int>());
                Check.Equal(4, row["flags"]!.GetValue<int>());
                Check.Equal("Combat", row["type"]!.GetValue<string>());
            }
            var difficulties = Sheet("difficulty")["lines"]!.AsArray();
            Check.Equal(6, difficulties.Count, "six parents");
            foreach (var parent in difficulties)
            {
                var settings = parent!["levelSettings"]!.AsArray();
                Check.Equal(3, settings.Count, parent["id"] + " tier added");
                var tier = settings.Single(s => s!["level"]!.GetValue<string>() == biome.Id)!;
                Check.Equal(0.4, tier["mobDensity"]!.GetValue<double>(), "donor fields copied");
                Check.Equal(2, tier["enemyHealth"]!.GetValue<int>());
                Check.True(settings.Any(s => s!["level"]!.GetValue<string>() == "PrisonStart"), "donor kept");
                Check.True(settings.Any(s => s!["level"]!.GetValue<string>() == "OtherLevel"), "other tier kept");
            }
        });

        runner.Case("passage: transition rooms are merchant-free and keep entrance/exit metadata", () =>
        {
            var biome = ExampleDefinition.Create();
            var files = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Files!;
            var profile = ProfileFor(biome);
            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }

            Check.SequenceEqual(["Collector_LR1", "Fountain_LR1"], Projection.PassRooms, "stock passage templates omit the merchant room");
            Check.SequenceEqual(["Collector_LR1", "Fountain_LR1"], Projection.PassageServices.Select(s => s.Template), "service template order");
            Check.SequenceEqual(["t-collector", "t-healing"], Projection.PassageServices.Select(s => s.Uid), "merchant service node removed");
            Check.False(Projection.PassRooms.Any(id => id.Contains("Shop", StringComparison.OrdinalIgnoreCase) || id.Contains("Merchant", StringComparison.OrdinalIgnoreCase)), "no shop/merchant stock room in passage");
            Check.False(Projection.PassageServices.Any(s => s.Uid.Contains("shop", StringComparison.OrdinalIgnoreCase)), "no shop node uid in passage");

            Check.True(EntrancePolicy.IsSupported(profile), "physical entrance remains supported");
            Check.Equal("PrisonStart", profile.Entrance);
            Check.Equal(profile.Passage, biome.Entrance!.Destination);
            Check.Equal("bf-entrance-T_BF_ExampleBiome", EntrancePolicy.Uid(profile));
            Check.Equal(0x8B2BE2, EntrancePolicy.ExitColor(profile));

            string output = Projection.Apply(BaseCdb().ToJsonString(), profile, Resource);
            Check.False(output.Contains("Shop_LR1", StringComparison.Ordinal), "projected CDB has no stock shop room reference");
            Check.False(output.Contains("t-shop", StringComparison.Ordinal), "projected CDB has no shop node uid");
            var root = JsonNode.Parse(output)!.AsObject();
            var levels = root["sheets"]![0]!["lines"]!.AsArray();
            var passage = levels.Single(l => l!["id"]!.GetValue<string>() == biome.PassageId)!.AsObject();
            Check.Equal(biome.EffectivePassageName, passage["name"]!.GetValue<string>());
            Check.Equal(biome.Id, passage["transitionTo"]!.GetValue<string>());
            Check.Equal(biome.Id, passage["nextLevels"]![0]!["level"]!.GetValue<string>());
            var biomeRow = levels.Single(l => l!["id"]!.GetValue<string>() == biome.Id)!.AsObject();
            Check.Equal("T_Courtyard", biomeRow["nextLevels"]![0]!["level"]!.GetValue<string>(), "exit destination preserved");
            var prison = levels.Single(l => l!["id"]!.GetValue<string>() == "PrisonStart")!.AsObject();
            var edges = prison["nextLevels"]!.AsArray();
            Check.Equal(1, edges.Count(e => e!["level"]!.GetValue<string>() == biome.PassageId && e["gates"]!.GetValue<int>() == 0), "entrance edge to passage preserved");
            Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == "T_Courtyard"), "vanilla exit edge preserved");
        });

        runner.Case("projection: physical entrance edge is added to alternative supported source levels", () =>
        {
            var biome = ExampleDefinition.Create();
            var files = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Files!;
            var profile = ProfileFor(biome) with { Entrance = "SewerShort" };
            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }
            var cdb = BaseCdb();
            var levels = cdb["sheets"]![0]!["lines"]!.AsArray();
            levels.Add(new JsonObject
            {
                ["id"] = "SewerShort", ["name"] = "Toxic Sewers", ["biome"] = "PrisonStart",
                ["nextLevels"] = new JsonArray(new JsonObject { ["gates"] = 5, ["level"] = "T_Courtyard" }),
            });
            string output = Projection.Apply(cdb.ToJsonString(), profile, Resource);
            var root = JsonNode.Parse(output)!.AsObject();
            var lines = root["sheets"]![0]!["lines"]!.AsArray();
            var source = lines.Single(l => l!["id"]!.GetValue<string>() == "SewerShort")!.AsObject();
            var edges = source["nextLevels"]!.AsArray();
            Check.Equal(2, edges.Count, "source existing exit kept and passage edge added");
            Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == "T_Courtyard" && e["gates"]!.GetValue<int>() == 5), "source vanilla gate/exit preserved");
            Check.True(edges.Any(e => e!["level"]!.GetValue<string>() == biome.PassageId && e["gates"]!.GetValue<int>() == 0), "source passage edge added");
            var prison = lines.Single(l => l!["id"]!.GetValue<string>() == "PrisonStart")!.AsObject();
            Check.False(prison["nextLevels"]!.AsArray().Any(e => e!["level"]!.GetValue<string>() == biome.PassageId), "unrequested source level not modified");
        });

        runner.Case("projection: conflicting or malformed inputs are refused", () =>
        {
            var biome = ExampleDefinition.Create();
            var files = BiomeCompiler.CreateFiles(biome, Fixtures.ExampleRoot).Files!;
            var profile = ProfileFor(biome);
            string Resource(string name)
            {
                if (name == "level.json") return Encoding.UTF8.GetString(files["mods/playable/level.json"]);
                if (name.StartsWith("room-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    return Encoding.UTF8.GetString(files["mods/playable/rooms/" + name[5..]]);
                throw new InvalidDataException("missing resource " + name);
            }
            string Cdb(JsonObject root) => root.ToJsonString();
            Check.Throws<InvalidDataException>(() => Projection.Apply("{}", profile, Resource), "CDB size");

            var dupSheets = BaseCdb();
            dupSheets["sheets"]!.AsArray().Add(dupSheets["sheets"]![0]!.DeepClone());
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(dupSheets), profile, Resource), "Duplicate CDB sheets");

            var missingBase = profile with { PassageBase = "T_Missing" };
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(BaseCdb()), missingBase, Resource), "Passage base row missing");
            var missingEntrance = profile with { Entrance = "MissingLevel" };
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(BaseCdb()), missingEntrance, Resource), "Entrance level row missing");
            var missingDonor = profile with { DifficultyDonor = "MissingDonor" };
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(BaseCdb()), missingDonor, Resource), "Difficulty donor row missing");

            var badActive = BaseCdb();
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(badActive), profile, name =>
                name == "room-" + biome.RoomPrefix + "Entrance.json" ? Resource(name).Replace("\"active\": false", "\"active\": true") : Resource(name)), "could turn up in other levels");

            var conflictingRoom = BaseCdb();
            conflictingRoom["sheets"]![1]!["lines"]!.AsArray().Add(new JsonObject
            {
                ["id"] = biome.RoomPrefix + "Entrance", ["type"] = "Other", ["active"] = false, ["flags"] = 4,
            });
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(conflictingRoom), profile, Resource), "Conflicting row");

            var edgeConflict = BaseCdb();
            var prison = edgeConflict["sheets"]![0]!["lines"]!.AsArray().Single(l => l!["id"]!.GetValue<string>() == "PrisonStart")!;
            prison["nextLevels"]!.AsArray().Add(new JsonObject { ["gates"] = 1, ["level"] = biome.PassageId });
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(edgeConflict), profile, Resource), "Conflicting entrance edge");

            var tierConflict = BaseCdb();
            var normal = tierConflict["sheets"]![2]!["lines"]!.AsArray().Single(l => l!["id"]!.GetValue<string>() == "Normal")!;
            normal["levelSettings"]!.AsArray().Add(new JsonObject { ["level"] = biome.Id, ["mobDensity"] = 99 });
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(tierConflict), profile, Resource), "Conflicting difficulty tier");

            var wrongParents = BaseCdb();
            wrongParents["sheets"]![2]!["lines"]![0]!["id"] = "WrongParent";
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(wrongParents), profile, Resource), "Difficulty parent order");

            var missingRoomResource = profile;
            Check.Throws<InvalidDataException>(() => Projection.Apply(Cdb(BaseCdb()), missingRoomResource, name =>
                name.StartsWith("room-", StringComparison.Ordinal) ? throw new InvalidDataException("missing resource " + name) : Resource(name)), "missing resource");
        });

        runner.Case("packaging: offline build is reproducible, manifest is complete and zip is deterministic", () =>
        {
            var biome = ExampleDefinition.Create();
            using var temp = new TempDir();
            string a = Path.Combine(temp.Path, "a"), b = Path.Combine(temp.Path, "b");
            var options = new BiomeBuildOptions { UseGameTools = false };
            var first = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, a, options);
            var second = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, b, options);
            Check.True(first.Success && second.Success, "offline builds succeed");
            Check.False(first.PaksBuilt, "no paks without tools");
            Check.Equal(first.ManifestSha256, second.ManifestSha256, "manifest hash");
            var hashesA = TreeHashes(a);
            var hashesB = TreeHashes(b);
            Check.Equal(hashesA.Count, hashesB.Count, "file count");
            foreach (var (path, hash) in hashesA) Check.Equal(hash, hashesB[path], "byte-identical " + path);

            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(a, "manifest.json")));
            Check.Equal("bf-build-manifest/1", manifest.RootElement.GetProperty("schema").GetString());
            Check.Equal("BF_ExampleBiome", manifest.RootElement.GetProperty("biome").GetString());
            var entries = manifest.RootElement.GetProperty("files").EnumerateArray().ToArray();
            Check.True(entries.Length > 50, "manifest lists generated files");
            var paths = entries.Select(e => e.GetProperty("path").GetString()!).ToArray();
            Check.SequenceEqual(paths.OrderBy(p => p, StringComparer.Ordinal), paths, "manifest sorted");
            Check.False(paths.Any(p => p == "manifest.json" || p.Contains("/bin/") || p.Contains("/obj/")), "manifest excludes itself and build intermediates");
            foreach (var entry in entries)
            {
                Check.Equal(entry.GetProperty("size").GetInt64(), new FileInfo(Path.Combine(a, entry.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar))).Length, "size " + entry.GetProperty("path").GetString());
            }
            var entry0 = entries[0];
            string file0 = Path.Combine(a, entry0.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            Check.Equal(entry0.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file0))).ToLowerInvariant(), "hash " + entry0.GetProperty("path").GetString());

            byte[] zipA = BiomePackager.ZipBuildDirectory(a);
            byte[] zipB = BiomePackager.ZipBuildDirectory(b);
            Check.Equal(DeterministicZip.Sha256(zipA), DeterministicZip.Sha256(zipB), "zip is byte-identical");
            using var archive = new ZipArchive(new MemoryStream(zipA), ZipArchiveMode.Read);
            var names = archive.Entries.Select(e => e.FullName).ToArray();
            Check.SequenceEqual(names.OrderBy(n => n, StringComparer.Ordinal), names, "zip entries sorted");
            Check.True(names.Contains("manifest.json") && names.Contains("layout/Entrance.txt"), "zip has manifest and layout");
            Check.False(names.Any(n => n.Contains("/bin/") || n.Contains("/obj/")), "zip has no bin/obj");
            var stamps = archive.Entries.Select(e => e.LastWriteTime).Distinct().ToArray();
            Check.Equal(1, stamps.Length, "all zip entries share one timestamp");
            Check.True(stamps[0].Year == 1980 && stamps[0].Month == 1 && stamps[0].Day == 1, "fixed 1980 zip date");
        });

        runner.Case("packaging: DCCMTool pak build is reproducible and paks open to their sources", () =>
        {
            string? mdkRoot = System.Environment.GetEnvironmentVariable("DCCM_MDK_ROOT");
            string? tool = string.IsNullOrWhiteSpace(mdkRoot) ? null : Path.Combine(mdkRoot, "tools", "DCCMTool.exe");
            if (tool is null || !File.Exists(tool)) throw new SkipTestException("DCCMTool not available (set DCCM_MDK_ROOT)");
            var biome = ExampleDefinition.Create();
            using var temp = new TempDir();
            string a = Path.Combine(temp.Path, "a"), b = Path.Combine(temp.Path, "b");
            var options = new BiomeBuildOptions { UseGameTools = true, MdkRoot = mdkRoot };
            var first = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, a, options);
            var second = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, b, options);
            Check.True(first.Success && second.Success && first.PaksBuilt && second.PaksBuilt, "pak builds succeed");
            Check.Equal(first.ManifestSha256, second.ManifestSha256, "manifest with paks");
            var hashesA = TreeHashes(a);
            var hashesB = TreeHashes(b);
            foreach (var (path, hash) in hashesA) Check.Equal(hash, hashesB[path], "byte-identical " + path);
            foreach (var pak in new[] { "mods/content/biome_rooms.pak", "mods/environment/biome_environment.pak" })
            {
                Check.True(hashesA.ContainsKey(pak), "pak exists: " + pak);
                byte[] bytes = File.ReadAllBytes(Path.Combine(a, pak.Replace('/', Path.DirectorySeparatorChar)));
                Check.True(bytes.Length > 1000, "pak not empty: " + pak);
            }
            string manifestA = File.ReadAllText(Path.Combine(a, "manifest.json"));
            Check.Contains(manifestA, "mods/content/biome_rooms.pak");
            Check.Contains(manifestA, "mods/environment/biome_environment.pak");
        });

        runner.Case("mods: compiled game modules build reproducibly against the real MDK proxy", () =>
        {
            if (System.Environment.GetEnvironmentVariable("BF_TEST_COMPILE_MODS") != "1")
                throw new SkipTestException("set BF_TEST_COMPILE_MODS=1 to compile the exported mod projects (needs the local game + MDK)");
            string? mdkRoot = System.Environment.GetEnvironmentVariable("DCCM_MDK_ROOT");
            if (string.IsNullOrWhiteSpace(mdkRoot) || !File.Exists(Path.Combine(mdkRoot, "tools", "DCCMTool.exe")) || !Directory.Exists(Path.Combine(mdkRoot, "build")))
                throw new SkipTestException("DCCM_MDK_ROOT with DCCMTool and MDK build props not available");
            var biome = ExampleDefinition.Create();
            using var temp = new TempDir();
            string a = Path.Combine(temp.Path, "a"), b = Path.Combine(temp.Path, "b");
            var options = new BiomeBuildOptions { UseGameTools = true, CompileMods = true, MdkRoot = mdkRoot };
            var first = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, a, options);
            var second = BiomeCompiler.Build(biome, Fixtures.ExampleRoot, b, options);
            Check.True(first.Success && first.ModsCompiled && second.Success && second.ModsCompiled, "compile builds succeed");
            Check.Equal(first.ManifestSha256, second.ManifestSha256, "manifest with compiled DLLs");
            foreach (var dll in new[] { "mods/environment/BF_ExampleBiomeEnv.dll", "mods/playable/BF_ExampleBiomePlayable.dll" })
            {
                Check.True(File.Exists(Path.Combine(a, dll.Replace('/', Path.DirectorySeparatorChar))), "dll present " + dll);
                Check.True(File.Exists(Path.Combine(b, dll.Replace('/', Path.DirectorySeparatorChar))), "dll present in second build " + dll);
                Check.SequenceEqual(File.ReadAllBytes(Path.Combine(a, dll.Replace('/', Path.DirectorySeparatorChar))),
                    File.ReadAllBytes(Path.Combine(b, dll.Replace('/', Path.DirectorySeparatorChar))), "dll byte-identical " + dll);
            }
            string playableDll = Path.Combine(a, "mods", "playable", "BF_ExampleBiomePlayable.dll");
            var resources = ManifestResourceNames(playableDll);
            foreach (string expected in new[] { "biome.json", "room-variants.json", "enemy-spawns.json", "reward-spawns.json", "way.json", "level.json" })
                Check.True(resources.Contains(expected), "compiled Playable DLL embeds resource " + expected);
            string csproj = File.ReadAllText(Path.Combine(a, "mods", "playable", "BF_ExampleBiomePlayable.csproj"));
            foreach (string expected in new[] { "room-variants.json", "enemy-spawns.json", "reward-spawns.json" })
                Check.Contains(csproj, $"<EmbeddedResource Include=\"{expected}\" LogicalName=\"{expected}\" />", "generated csproj embeds " + expected);
        });
    }

    public static BiomeProfile ProfileFor(Biome biome) => new(
        biome.Id, biome.PassageId, biome.DisplayName, biome.EffectivePassageName, biome.Exit,
        biome.RoomPrefix, biome.PicturesFolder, biome.EffectiveEntranceSource, biome.PassageBase, biome.DifficultyDonor, biome.LookBiome,
        biome.EntranceMode, biome.EntranceUid, biome.EntranceColor, (biome.Entrance?.Condition ?? EntranceCondition.Always).ToString());

    private static JsonObject BaseCdb()
    {
        JsonArray DonorSettings() =>
        [
            new JsonObject { ["level"] = "PrisonStart", ["mobDensity"] = 0.4, ["enemyHealth"] = 2 },
            new JsonObject { ["level"] = "OtherLevel", ["mobDensity"] = 1.0 },
        ];
        var difficulties = new JsonArray();
        foreach (var name in Projection.Parents)
            difficulties.Add(new JsonObject { ["id"] = name, ["levelSettings"] = DonorSettings() });
        var levels = new JsonArray(
            new JsonObject
            {
                ["id"] = "PrisonStart", ["name"] = "Prison Start", ["biome"] = "PrisonStart",
                ["nextLevels"] = new JsonArray(new JsonObject { ["gates"] = 0, ["level"] = "T_Courtyard" }),
            },
            new JsonObject { ["id"] = "T_Courtyard", ["name"] = "Courtyard", ["biome"] = "PrisonStart", ["nextLevels"] = new JsonArray() },
            new JsonObject
            {
                ["id"] = "Throne", ["name"] = "Throne", ["biome"] = "Throne",
                ["nextLevels"] = new JsonArray(new JsonObject { ["gates"] = 5, ["level"] = "T_Astrolab" }),
            });
        return new JsonObject
        {
            ["sheets"] = new JsonArray(
                new JsonObject { ["name"] = "level", ["separators"] = new JsonArray(0, 3), ["lines"] = levels },
                new JsonObject
                {
                    ["name"] = "room", ["separators"] = new JsonArray(0, 1),
                    ["lines"] = new JsonArray(new JsonObject { ["id"] = "StockRoom", ["type"] = "Combat", ["active"] = false, ["flags"] = 4 }),
                },
                new JsonObject { ["name"] = "difficulty", ["separators"] = new JsonArray(0, 6), ["lines"] = difficulties }),
        };
    }

    private static string[] ManifestResourceNames(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        return [.. reader.ManifestResources.Select(h => reader.GetString(reader.GetManifestResource(h).Name))];
    }

    private static SortedDictionary<string, string> TreeHashes(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            result[relative] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        }
        return result;
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bf-test-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}
