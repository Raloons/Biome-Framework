using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

public static class TilesTests
{
    private static void WriteColor(TestProject p, string relative, int size, byte r, byte g, byte b, byte a = 255)
    {
        var image = new PngImage(size, size);
        image.Fill(r, g, b, a);
        p.WriteBytes(relative, image.Encode());
    }

    private static void WriteQuadrants(TestProject p, string relative,
        (byte R, byte G, byte B, byte A) topLeft, (byte R, byte G, byte B, byte A) topRight,
        (byte R, byte G, byte B, byte A) bottomLeft, (byte R, byte G, byte B, byte A) bottomRight)
    {
        var image = new PngImage(48, 48);
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 48; x++)
            {
                var c = y < 24 ? (x < 24 ? topLeft : topRight) : (x < 24 ? bottomLeft : bottomRight);
                image.SetPixel(x, y, c.R, c.G, c.B, c.A);
            }
        }
        p.WriteBytes(relative, image.Encode());
    }

    private static Biome CustomBiome(TestProject p, string id = "ExampleBiome")
    {
        var biome = new Biome(id)
        {
            DisplayName = "Tile Test",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
        };
        biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddRoom("C", "rooms/c.json");
        biome.AddPool("p", "A", "B", "C");
        biome.AddWay("p", "p");
        biome.ConnectFrom("PrisonStart");
        biome.ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie");
        return biome;
    }

    private static Biome SingleRoomBiome(TestProject p, string id = "ExampleBiome")
    {
        var biome = new Biome(id)
        {
            DisplayName = "Tile Roles",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
        };
        biome.AddRoom("A", "rooms/a.json");
        biome.AddPool("p", "A");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart");
        biome.ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static string PlatformRoomJson()
    {
        var rows = Fixtures.SimpleRoomRows(20, 16, 8);
        var line = rows[5].ToCharArray();
        for (int x = 8; x <= 11; x++) line[x] = '=';
        rows[5] = new string(line);
        return Fixtures.RoomJson(rows: rows);
    }

    private static string StairsRoomJson()
    {
        var g = Enumerable.Range(0, 24).Select(_ => new string('.', 36).ToCharArray()).ToArray();
        void Fill(int x0, int y0, int x1, int y1, char c)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) g[y][x] = c;
        }
        Fill(0, 18, 9, 23, '#');
        for (int i = 0; i < 6; i++)
        {
            int x = 10 + i, y = 17 - i;
            g[y][x] = '/';
            Fill(x, y + 1, x, 23, '#');
        }
        Fill(16, 12, 35, 23, '#');
        return Fixtures.RoomJson(36, 24, 18, 12, g.Select(r => new string(r)).ToArray());
    }

    private static string LadderRoomJson()
    {
        var g = Enumerable.Range(0, 20).Select(_ => new string('.', 24).ToCharArray()).ToArray();
        void Fill(int x0, int y0, int x1, int y1, char c)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) g[y][x] = c;
        }
        Fill(0, 16, 23, 19, '#');
        Fill(10, 12, 13, 15, '#');
        g[12][14] = '=';
        for (int y = 13; y <= 15; y++) g[y][14] = 'H';
        return Fixtures.RoomJson(24, 20, 16, 16, g.Select(r => new string(r)).ToArray());
    }

    private static string WideRoomJson()
    {
        var rows = new List<string>();
        for (int y = 0; y < 16; y++) rows.Add(new string(y < 8 ? '.' : '#', 130));
        return Fixtures.RoomJson(130, 16, 8, 8, rows.ToArray());
    }

    private static JsonObject Plan(CompileFilesResult compiled) =>
        JsonNode.Parse(compiled.Files!["plan/biome-plan.json"])!.AsObject();

    private static JsonObject Room(JsonObject plan, string roomId) =>
        plan["rooms"]![roomId]!.AsObject();

    private static JsonObject Picture(JsonObject plan, string roomId, int index) =>
        Room(plan, roomId)["pictures"]![index]!.AsObject();

    private static PngImage Asset(CompileFilesResult compiled, string planFilePath)
    {
        Check.True(compiled.Files!.TryGetValue("plan/" + planFilePath, out var bytes), $"missing plan asset {planFilePath}");
        return PngImage.Decode(bytes!);
    }

    private static void PixelIs(PngImage image, int x, int y, (byte R, byte G, byte B) color, string what)
    {
        var pixel = image.GetPixel(x, y);
        Check.Equal((color.R, color.G, color.B, (byte)255), (pixel.R, pixel.G, pixel.B, pixel.A), what);
    }

    private static void AssertSameFiles(IReadOnlyDictionary<string, byte[]> first, IReadOnlyDictionary<string, byte[]> second)
    {
        Check.SequenceEqual(first.Keys.OrderBy(k => k, StringComparer.Ordinal), second.Keys.OrderBy(k => k, StringComparer.Ordinal), "same output file set");
        foreach (string key in first.Keys)
            Check.True(first[key].AsSpan().SequenceEqual(second[key]), $"file differs between builds: {key}");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("tiles: feature registers validation and artifact hooks", () =>
        {
            var feature = BiomeFeatures.All.SingleOrDefault(f => f.Name == "tiles");
            Check.True(feature is not null, "tiles feature is registered");
            Check.True(feature is IBiomeValidationFeature, "tiles feature validates");
            Check.True(feature is IBiomeArtifactFeature, "tiles feature emits artifacts");
            Check.True(BiomeFeatures.Validators.Any(v => v.Name == "tiles"), "tiles validator is listed");
            Check.True(BiomeFeatures.ArtifactWriters.Any(a => a.Name == "tiles"), "tiles artifact writer is listed");

            var biome = new Biome("TestBiome");
            Check.False(biome.HasCustomTiles, "fresh biome has no custom tiles");
            Check.Throws<ArgumentException>(() => biome.AddTile("1bad", new TileDefinition { Texture = "assets/floor.png" }), "Invalid tile name");
            Check.Throws<ArgumentException>(() => biome.AddMaterial("bad-name", new TerrainMaterial { Textures = ["assets/floor.png"] }), "Invalid material name");
            biome.AddTile("stone", new TileDefinition { Texture = "assets/floor.png" });
            Check.True(biome.HasCustomTiles, "tile makes the biome custom");
            Check.Throws<ArgumentException>(() => biome.AddTile("stone", new TileDefinition { Texture = "assets/floor.png" }), "already defined");
            biome.AddMaterial("rock", new TerrainMaterial { Textures = ["assets/floor.png"] });
            Check.Throws<ArgumentException>(() => biome.AddTile("rock", new TileDefinition { Texture = "assets/floor.png" }), "already defined");
            Check.Throws<ArgumentException>(() => biome.PaintTile("A", "stone", 0, 0, 0, 1), "at least 1");
            Check.Throws<ArgumentException>(() => biome.UseMaterialForRole((TileRole)99, "rock"), "Unknown tile role");
        });

        runner.Case("tiles: definitions validate asset paths, PNG dimensions, roles and auto-edge requirements", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/tile.png", 24, 90, 90, 100);
            WriteColor(p, "assets/tile48.png", 48, 90, 90, 100);
            WriteColor(p, "assets/tile2.png", 24, 95, 95, 105);
            WriteColor(p, "assets/tile48b.png", 48, 95, 95, 105);
            WriteColor(p, "assets/wrong.png", 25, 90, 90, 100);
            p.WriteText("assets/notpng.txt", "x");
            p.WriteText("assets/bad.png", "not a png");

            void CheckTile(Action<Biome> configure, string code, string? contains = null)
            {
                var biome = p.MinimalBiome();
                configure(biome);
                Fixtures.HasError(biome.Validate(p.Root), code, contains);
            }

            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/missing.png" }), TileValidationCodes.InvalidTexture, "not found");
            CheckTile(b => b.AddTile("t", new TileDefinition()), TileValidationCodes.InvalidTexture, "empty");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/notpng.txt" }), TileValidationCodes.InvalidTexture, ".png");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "../outside.png" }), TileValidationCodes.InvalidTexture, "not allowed");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/bad.png" }), TileValidationCodes.InvalidTexture, "not a readable PNG");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/wrong.png" }), TileValidationCodes.InvalidTexture, "24 x 24");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/tile.png", Size = 48 }), TileValidationCodes.InvalidTexture, "48 x 48");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/tile48.png", Size = 32 }), TileValidationCodes.InvalidDefinition, "24 or 48");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/tile.png", Role = TileRole.Platform, Collision = TileCollision.Solid }), TileValidationCodes.InvalidDefinition, "OneWay");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/tile.png", Role = TileRole.Background, Collision = TileCollision.None, Layer = TileLayer.Terrain }), TileValidationCodes.InvalidDefinition, "not supported on layer");
            CheckTile(b => b.AddTile("t", new TileDefinition { Texture = "assets/tile.png", AutoSelectEdges = true }), TileValidationCodes.InvalidDefinition, "AutoSelectEdges");
            CheckTile(b => b.AddMaterial("m", new TerrainMaterial()), TileValidationCodes.InvalidDefinition, "at least one texture");
            CheckTile(b => b.AddMaterial("m", new TerrainMaterial { Textures = ["assets/tile.png", "assets/missing.png"] }), TileValidationCodes.InvalidTexture, "not found");
            CheckTile(b => b.AddMaterial("m", new TerrainMaterial { Textures = ["assets/tile.png"], AutoSelectEdges = true }), TileValidationCodes.InvalidDefinition, "AutoSelectEdges");

            var valid = p.MinimalBiome();
            valid.AddTile("stone", new TileDefinition { Texture = "assets/tile48.png", Variants = ["assets/tile48b.png"], Size = 48, Role = TileRole.Wall, Collision = TileCollision.Solid });
            valid.AddMaterial("edge", new TerrainMaterial { Textures = ["assets/tile.png", "assets/tile2.png"], Size = 24, AutoSelectEdges = true, Role = TileRole.Solid, Collision = TileCollision.Solid });
            valid.AddTile("wide", new TileDefinition { Texture = "assets/tile48.png", Size = 48, Role = TileRole.Solid, Collision = TileCollision.Solid });
            Fixtures.Clean(valid.Validate(p.Root));
        });

        runner.Case("tiles: assignments validate targets, rooms, bounds, roles and collision geometry", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/tile.png", 24, 90, 90, 100);

            void CheckAssign(Action<Biome> configure, string code, string? contains = null)
            {
                var biome = p.MinimalBiome();
                biome.AddTile("solid", new TileDefinition { Texture = "assets/tile.png", Role = TileRole.Solid, Collision = TileCollision.Solid });
                biome.AddTile("plat", new TileDefinition { Texture = "assets/tile.png", Role = TileRole.Platform, Collision = TileCollision.OneWay });
                biome.AddMaterial("wood", new TerrainMaterial { Textures = ["assets/tile.png"], Role = TileRole.Platform, Collision = TileCollision.OneWay });
                biome.AddMaterial("deco", new TerrainMaterial { Textures = ["assets/tile.png"], Role = TileRole.Decorative, Collision = TileCollision.None });
                configure(biome);
                Fixtures.HasError(biome.Validate(p.Root), code, contains);
            }

            CheckAssign(b => b.PaintTile("A", "ghost", 8, 8), TileValidationCodes.UnknownTarget, "ghost");
            CheckAssign(b => b.PaintTile("Nope", "solid", 8, 8), TileValidationCodes.UnknownRoom, "Nope");
            CheckAssign(b => b.PaintTile("A", "solid", 19, 8, 2, 1), TileValidationCodes.InvalidAssignment, "outside room");
            CheckAssign(b => b.PaintTile("A", "solid", -1, 8, 1, 1), TileValidationCodes.InvalidAssignment, "outside room");
            CheckAssign(b => b.PaintTile("A", "solid", 2, 2), TileValidationCodes.CollisionMismatch, "air");
            CheckAssign(b => b.PaintMaterial("A", "wood", 8, 8), TileValidationCodes.CollisionMismatch, "solid stone");
            CheckAssign(b => b.PaintTile("A", "plat", 8, 8), TileValidationCodes.CollisionMismatch, "solid stone");
            CheckAssign(b => b.FillRoomMaterial("A", "deco"), TileValidationCodes.InvalidAssignment, "cannot be filled");
            CheckAssign(b => b.UseMaterialForRole(TileRole.Solid, "wood"), TileValidationCodes.InvalidAssignment, "roles must match");
            CheckAssign(b => b.UseMaterialForRole(TileRole.Solid, "ghost"), TileValidationCodes.UnknownTarget, "ghost");
            CheckAssign(b => b.UseMaterialForRole(TileRole.Decorative, "deco"), TileValidationCodes.InvalidAssignment, "cannot be mapped");
        });

        runner.Case("tiles: painted background, terrain and foreground tiles become plan pictures at their own depths without changing collision", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/back.png", 24, 10, 20, 30);
            WriteColor(p, "assets/moss.png", 24, 20, 140, 40);
            WriteColor(p, "assets/glow.png", 24, 220, 40, 20);
            var baseline = BiomeCompiler.CreateFiles(CustomBiome(p), p.Root);
            Check.True(baseline.Report.IsValid, baseline.Report.Format());

            var biome = CustomBiome(p);
            biome.AddTile("back", new TileDefinition { Texture = "assets/back.png", Role = TileRole.Background, Collision = TileCollision.None });
            biome.AddTile("moss", new TileDefinition { Texture = "assets/moss.png", Role = TileRole.Decorative, Collision = TileCollision.None });
            biome.AddTile("glow", new TileDefinition { Texture = "assets/glow.png", Role = TileRole.Foreground, Collision = TileCollision.None });
            biome.PaintTile("A", "back", 2, 2, 3, 2);
            biome.PaintTile("A", "moss", 5, 3, 2, 1);
            biome.PaintTile("A", "glow", 10, 1, 2, 2);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());

            var plan = Plan(compiled);
            var room = Room(plan, "BF_ExampleBiome_A");
            var pictures = room["pictures"]!.AsArray().Select(n => n!.AsObject()).ToArray();
            Check.Equal(3, pictures.Length, "three layer overlay pictures");
            Check.Equal("room", pictures[0]["depth"]!.GetValue<string>(), "background depth");
            Check.Equal(48, pictures[0]["x"]!.GetValue<int>(), "background x");
            Check.Equal(48, pictures[0]["y"]!.GetValue<int>(), "background y");
            Check.Equal(72, pictures[0]["width"]!.GetValue<int>(), "background width");
            Check.Equal(48, pictures[0]["height"]!.GetValue<int>(), "background height");
            Check.Equal("over", pictures[1]["depth"]!.GetValue<string>(), "terrain depth");
            Check.Equal(120, pictures[1]["x"]!.GetValue<int>(), "terrain x");
            Check.Equal(72, pictures[1]["y"]!.GetValue<int>(), "terrain y");
            Check.Equal(48, pictures[1]["width"]!.GetValue<int>(), "terrain width");
            Check.Equal(24, pictures[1]["height"]!.GetValue<int>(), "terrain height");
            Check.Equal("front", pictures[2]["depth"]!.GetValue<string>(), "foreground depth");
            Check.Equal(240, pictures[2]["x"]!.GetValue<int>(), "foreground x");
            Check.Equal(24, pictures[2]["y"]!.GetValue<int>(), "foreground y");
            Check.Equal(48, pictures[2]["width"]!.GetValue<int>(), "foreground width");
            Check.Equal(48, pictures[2]["height"]!.GetValue<int>(), "foreground height");

            PixelIs(Asset(compiled, pictures[0]["file"]!.GetValue<string>()), 0, 0, (10, 20, 30), "background pixel");
            PixelIs(Asset(compiled, pictures[1]["file"]!.GetValue<string>()), 0, 0, (20, 140, 40), "terrain pixel");
            PixelIs(Asset(compiled, pictures[2]["file"]!.GetValue<string>()), 0, 0, (220, 40, 20), "foreground pixel");
            Check.False(pictures[0]["file"]!.GetValue<string>() == pictures[1]["file"]!.GetValue<string>(), "depth assets are unique");

            var baseRoom = Room(Plan(baseline), "BF_ExampleBiome_A");
            Check.Equal(baseRoom["collisionSha256"]!.GetValue<string>(), room["collisionSha256"]!.GetValue<string>(), "collision digest unchanged");
            Check.SequenceEqual(baseRoom["collision"]!.AsArray().Select(n => n!.GetValue<int>()),
                room["collision"]!.AsArray().Select(n => n!.GetValue<int>()), "collision cells unchanged");

            var ext = plan["extensions"]!["tiles"]!.AsObject();
            Check.Equal("bf-tiles/1", ext["schema"]!.GetValue<string>());
            Check.Equal("background", ext["tiles"]!["back"]!["role"]!.GetValue<string>());
            Check.Equal("background", ext["tiles"]!["back"]!["layer"]!.GetValue<string>());
            Check.Equal("terrain", ext["tiles"]!["moss"]!["layer"]!.GetValue<string>());
            Check.Equal("none", ext["tiles"]!["moss"]!["collision"]!.GetValue<string>());
            Check.Equal("foreground", ext["tiles"]!["glow"]!["layer"]!.GetValue<string>());
            var overlays = ext["rooms"]!["A"]!["overlays"]!.AsArray();
            Check.Equal(3, overlays.Count, "metadata overlay count");
            Check.Equal("background", overlays[0]!["layer"]!.GetValue<string>());
            Check.Equal("room", overlays[0]!["depth"]!.GetValue<string>());
            Check.Equal("terrain", overlays[1]!["layer"]!.GetValue<string>());
            Check.Equal("over", overlays[1]!["depth"]!.GetValue<string>());
            Check.Equal("foreground", overlays[2]!["layer"]!.GetValue<string>());
            Check.Equal("front", overlays[2]!["depth"]!.GetValue<string>());
            Check.Equal(6, ext["rooms"]!["A"]!["paintedCells"]!["back"]!.GetValue<int>());
            Check.Equal(2, ext["rooms"]!["A"]!["paintedCells"]!["moss"]!.GetValue<int>());
            Check.Equal(4, ext["rooms"]!["A"]!["paintedCells"]!["glow"]!.GetValue<int>());
            var generation = JsonNode.Parse(compiled.Files!["generation.json"])!.AsObject();
            Check.Equal("bf-tiles/1", generation["extensions"]!["tiles"]!["schema"]!.GetValue<string>());

            using var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]);
            var parsed = BiomePlan.Parse(stream);
            Check.Equal(3, parsed.Rooms["BF_ExampleBiome_A"].Pictures.Length, "plan parser accepts overlay pictures");
        });

        runner.Case("tiles: two materials with the same collision and different artwork produce distinct overlays and keep one-way collision", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/wood.png", 24, 120, 80, 40);
            WriteColor(p, "assets/metal.png", 24, 150, 160, 170);
            void WritePlatformRooms()
            {
                foreach (string room in new[] { "a", "b", "c" }) p.WriteText($"rooms/{room}.json", PlatformRoomJson());
            }
            WritePlatformRooms();
            var baseline = BiomeCompiler.CreateFiles(CustomBiome(p), p.Root);
            Check.True(baseline.Report.IsValid, baseline.Report.Format());

            var biome = CustomBiome(p);
            biome.AddMaterial("wood", new TerrainMaterial { Textures = ["assets/wood.png"], Collision = TileCollision.OneWay, Role = TileRole.Platform });
            biome.AddMaterial("metal", new TerrainMaterial { Textures = ["assets/metal.png"], Collision = TileCollision.OneWay, Role = TileRole.Platform });
            biome.PaintMaterial("A", "wood", 8, 5, 4, 1);
            biome.PaintMaterial("B", "metal", 8, 5, 4, 1);
            biome.PaintMaterial("C", "wood", 8, 5, 2, 1);
            biome.PaintMaterial("C", "metal", 10, 5, 2, 1);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());

            var plan = Plan(compiled);
            string FileOf(string roomName) => Picture(plan, "BF_ExampleBiome_" + roomName, 0)["file"]!.GetValue<string>();
            string fileA = FileOf("A"), fileB = FileOf("B"), fileC = FileOf("C");
            Check.False(fileA == fileB, "wood and metal overlays are distinct files");
            Check.False(fileA == fileC || fileB == fileC, "per-room overlay files are distinct");
            Check.False(compiled.Files!["plan/" + fileA].AsSpan().SequenceEqual(compiled.Files!["plan/" + fileB]), "overlay bytes differ by artwork");
            Check.Equal("over", Picture(plan, "BF_ExampleBiome_A", 0)["depth"]!.GetValue<string>(), "platform overlay depth");

            var imageA = Asset(compiled, fileA);
            var imageB = Asset(compiled, fileB);
            var imageC = Asset(compiled, fileC);
            PixelIs(imageA, 12, 12, (120, 80, 40), "wood pixel");
            PixelIs(imageB, 12, 12, (150, 160, 170), "metal pixel");
            PixelIs(imageC, 12, 12, (120, 80, 40), "wood region in mixed room");
            PixelIs(imageC, 2 * 24 + 12, 12, (150, 160, 170), "metal region in mixed room");

            var baseRoom = Room(Plan(baseline), "BF_ExampleBiome_A");
            foreach (string roomName in new[] { "A", "B", "C" })
            {
                var room = Room(plan, "BF_ExampleBiome_" + roomName);
                Check.Equal(baseRoom["collisionSha256"]!.GetValue<string>(), room["collisionSha256"]!.GetValue<string>(), $"collision digest {roomName}");
                Check.SequenceEqual(baseRoom["collision"]!.AsArray().Select(n => n!.GetValue<int>()),
                    room["collision"]!.AsArray().Select(n => n!.GetValue<int>()), $"collision cells {roomName}");
                Check.Equal(2, room["collision"]![5 * 20 + 8]!.GetValue<int>(), "one-way cell stays collision 2");
            }

            var ext = plan["extensions"]!["tiles"]!.AsObject();
            Check.Equal("oneway", ext["materials"]!["wood"]!["collision"]!.GetValue<string>());
            Check.Equal("platform", ext["materials"]!["metal"]!["role"]!.GetValue<string>());
            Check.Equal("assets/wood.png", ext["materials"]!["wood"]!["textures"]![0]!.GetValue<string>());
            Check.Equal(4, ext["rooms"]!["A"]!["paintedCells"]!["wood"]!.GetValue<int>());
            Check.Equal(4, ext["rooms"]!["B"]!["paintedCells"]!["metal"]!.GetValue<int>());
            Check.Equal(2, ext["rooms"]!["C"]!["paintedCells"]!["wood"]!.GetValue<int>());
            Check.Equal(2, ext["rooms"]!["C"]!["paintedCells"]!["metal"]!.GetValue<int>());
        });

        runner.Case("tiles: stairs, ladders and one-way overlays keep room collision", () =>
        {
            using var stairsProject = new TestProject();
            WriteColor(stairsProject, "assets/stairs.png", 24, 180, 140, 60);
            stairsProject.WriteText("rooms/a.json", StairsRoomJson());
            var stairsBiome = SingleRoomBiome(stairsProject);
            stairsBiome.AddTile("stairs", new TileDefinition { Texture = "assets/stairs.png", Role = TileRole.Stairs, Collision = TileCollision.Solid });
            stairsBiome.PaintTile("A", "stairs", 10, 17);
            stairsBiome.PaintTile("A", "stairs", 15, 12);
            var stairsCompiled = BiomeCompiler.CreateFiles(stairsBiome, stairsProject.Root);
            Check.True(stairsCompiled.Report.IsValid, stairsCompiled.Report.Format());
            var stairsPlan = Plan(stairsCompiled);
            var stairsRoom = Room(stairsPlan, "BF_ExampleBiome_A");
            Check.Equal(6, stairsRoom["collision"]![17 * 36 + 10]!.GetValue<int>(), "stair cell stays 6");
            Check.Equal(6, stairsRoom["collision"]![12 * 36 + 15]!.GetValue<int>(), "upper stair cell stays 6");
            var stairsPicture = Picture(stairsPlan, "BF_ExampleBiome_A", 0);
            Check.Equal("over", stairsPicture["depth"]!.GetValue<string>(), "stairs overlay depth");
            var stairsImage = Asset(stairsCompiled, stairsPicture["file"]!.GetValue<string>());
            int stairsLeft = stairsPicture["x"]!.GetValue<int>() / 24, stairsTop = stairsPicture["y"]!.GetValue<int>() / 24;
            PixelIs(stairsImage, (10 - stairsLeft) * 24 + 12, (17 - stairsTop) * 24 + 12, (180, 140, 60), "stairs pixel");

            using var ladderProject = new TestProject();
            WriteColor(ladderProject, "assets/ladder.png", 24, 200, 200, 220);
            WriteColor(ladderProject, "assets/plank.png", 24, 120, 200, 120);
            ladderProject.WriteText("rooms/a.json", LadderRoomJson());
            var ladderBiome = SingleRoomBiome(ladderProject);
            ladderBiome.AddTile("ladder", new TileDefinition { Texture = "assets/ladder.png", Role = TileRole.Ladder, Collision = TileCollision.None });
            ladderBiome.AddTile("plank", new TileDefinition { Texture = "assets/plank.png", Role = TileRole.Platform, Collision = TileCollision.OneWay });
            ladderBiome.PaintTile("A", "ladder", 14, 13, 1, 3);
            ladderBiome.PaintTile("A", "plank", 14, 12);
            var ladderCompiled = BiomeCompiler.CreateFiles(ladderBiome, ladderProject.Root);
            Check.True(ladderCompiled.Report.IsValid, ladderCompiled.Report.Format());
            var ladderPlan = Plan(ladderCompiled);
            var ladderRoom = Room(ladderPlan, "BF_ExampleBiome_A");
            Check.Equal(2, ladderRoom["collision"]![12 * 24 + 14]!.GetValue<int>(), "one-way landing stays collision 2");
            for (int y = 13; y <= 15; y++)
                Check.Equal(3, ladderRoom["collision"]![y * 24 + 14]!.GetValue<int>(), $"ladder cell at row {y} stays 3");
            var ladderPicture = Picture(ladderPlan, "BF_ExampleBiome_A", 0);
            Check.Equal("over", ladderPicture["depth"]!.GetValue<string>(), "ladder/plank overlay depth");
            Check.Equal(24, ladderPicture["width"]!.GetValue<int>(), "one-cell wide overlay");
            Check.Equal(96, ladderPicture["height"]!.GetValue<int>(), "four-cell high overlay");
            var ladderImage = Asset(ladderCompiled, ladderPicture["file"]!.GetValue<string>());
            PixelIs(ladderImage, 12, 12, (120, 200, 120), "one-way platform overlay pixel");
            PixelIs(ladderImage, 12, 24 + 12, (200, 200, 220), "ladder top overlay pixel");
            PixelIs(ladderImage, 12, 72 + 12, (200, 200, 220), "ladder bottom overlay pixel");
        });

        runner.Case("tiles: wall and ceiling roles paint solid stone and 48px textures tile across 2x2 cells", () =>
        {
            using var p = new TestProject();
            WriteQuadrants(p, "assets/quad.png",
                (255, 0, 0, 255), (0, 255, 0, 255), (0, 0, 255, 255), (255, 255, 0, 255));
            WriteColor(p, "assets/wall.png", 24, 75, 85, 95);
            WriteColor(p, "assets/ceiling.png", 24, 105, 95, 85);
            var biome = CustomBiome(p);
            biome.AddTile("quad", new TileDefinition { Texture = "assets/quad.png", Size = 48, Role = TileRole.Solid, Collision = TileCollision.Solid });
            biome.AddTile("wall", new TileDefinition { Texture = "assets/wall.png", Role = TileRole.Wall, Collision = TileCollision.Solid });
            biome.AddTile("ceiling", new TileDefinition { Texture = "assets/ceiling.png", Role = TileRole.Ceiling, Collision = TileCollision.Solid });
            biome.PaintTile("A", "quad", 12, 8, 2, 2);
            biome.PaintTile("B", "wall", 2, 9);
            biome.PaintTile("B", "ceiling", 5, 8);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Plan(compiled);
            var quadPicture = Picture(plan, "BF_ExampleBiome_A", 0);
            Check.Equal(48, quadPicture["width"]!.GetValue<int>(), "48px tile covers two cells");
            Check.Equal(48, quadPicture["height"]!.GetValue<int>(), "48px tile covers two cells vertically");
            var quad = Asset(compiled, quadPicture["file"]!.GetValue<string>());
            PixelIs(quad, 12, 12, (255, 0, 0), "top-left quadrant");
            PixelIs(quad, 24 + 12, 12, (0, 255, 0), "top-right quadrant");
            PixelIs(quad, 12, 24 + 12, (0, 0, 255), "bottom-left quadrant");
            PixelIs(quad, 24 + 12, 24 + 12, (255, 255, 0), "bottom-right quadrant");

            var bPictures = Room(plan, "BF_ExampleBiome_B")["pictures"]!.AsArray().Select(n => n!.AsObject()).ToArray();
            Check.Equal(1, bPictures.Length, "wall and ceiling on terrain layer compose into one room overlay");
            var wallCeiling = Asset(compiled, bPictures[0]["file"]!.GetValue<string>());
            var picture = bPictures[0];
            int left = picture["x"]!.GetValue<int>() / 24, top = picture["y"]!.GetValue<int>() / 24;
            PixelIs(wallCeiling, (2 - left) * 24 + 12, (9 - top) * 24 + 12, (75, 85, 95), "wall pixel");
            PixelIs(wallCeiling, (5 - left) * 24 + 12, (8 - top) * 24 + 12, (105, 95, 85), "ceiling pixel");
            Check.Equal(1, Room(plan, "BF_ExampleBiome_B")["collision"]![9 * 20 + 2]!.GetValue<int>(), "wall cell stays solid");
        });

        runner.Case("tiles: overlapping paints follow RenderDepth and 24px variants are deterministic", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/red.png", 24, 255, 0, 0);
            WriteColor(p, "assets/blue.png", 24, 0, 0, 255);
            WriteColor(p, "assets/v1.png", 24, 210, 10, 10);
            WriteColor(p, "assets/v2.png", 24, 10, 210, 10);
            WriteColor(p, "assets/v3.png", 24, 10, 10, 210);
            var biome = CustomBiome(p);
            biome.AddTile("red", new TileDefinition { Texture = "assets/red.png", RenderDepth = 5 });
            biome.AddTile("blue", new TileDefinition { Texture = "assets/blue.png", RenderDepth = 1 });
            biome.PaintTile("B", "red", 8, 8);
            biome.PaintTile("B", "blue", 8, 8);
            biome.AddTile("var", new TileDefinition { Texture = "assets/v1.png", Variants = ["assets/v2.png", "assets/v3.png"] });
            biome.PaintTile("A", "var", 0, 8, 20, 8);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Plan(compiled);
            var overlapPicture = Picture(plan, "BF_ExampleBiome_B", 0);
            PixelIs(Asset(compiled, overlapPicture["file"]!.GetValue<string>()), 12, 12, (255, 0, 0), "higher RenderDepth paints last");

            var variantPicture = Picture(plan, "BF_ExampleBiome_A", 0);
            var variantImage = Asset(compiled, variantPicture["file"]!.GetValue<string>());
            var colors = new HashSet<(byte, byte, byte)>();
            for (int cy = 0; cy < 8; cy++)
                for (int cx = 0; cx < 20; cx++)
                {
                    var pixel = variantImage.GetPixel(cx * 24 + 12, cy * 24 + 12);
                    colors.Add((pixel.R, pixel.G, pixel.B));
                }
            Check.True(colors.Count >= 2, "multiple deterministic variants are used across a region");
            AssertSameFiles(compiled.Files!, BiomeCompiler.CreateFiles(biome, p.Root).Files!);
        });

        runner.Case("tiles: AutoSelectEdges chooses variants from painted neighbours deterministically", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/v1.png", 24, 210, 10, 10);
            WriteColor(p, "assets/v2.png", 24, 10, 210, 10);
            WriteColor(p, "assets/v3.png", 24, 10, 10, 210);
            WriteColor(p, "assets/v4.png", 24, 210, 210, 10);

            Biome Make(bool autoEdges)
            {
                var biome = CustomBiome(p);
                biome.AddTile("var", new TileDefinition
                {
                    Texture = "assets/v1.png",
                    Variants = ["assets/v2.png", "assets/v3.png", "assets/v4.png"],
                    AutoSelectEdges = autoEdges,
                });
                biome.PaintTile("A", "var", 0, 8, 20, 8);
                return biome;
            }

            var plain = BiomeCompiler.CreateFiles(Make(false), p.Root);
            Check.True(plain.Report.IsValid, plain.Report.Format());
            var edge = BiomeCompiler.CreateFiles(Make(true), p.Root);
            Check.True(edge.Report.IsValid, edge.Report.Format());
            var plainPicture = Picture(Plan(plain), "BF_ExampleBiome_A", 0);
            var edgePicture = Picture(Plan(edge), "BF_ExampleBiome_A", 0);
            string plainFile = plainPicture["file"]!.GetValue<string>();
            string edgeFile = edgePicture["file"]!.GetValue<string>();
            Check.False(plain.Files!["plan/" + plainFile].AsSpan().SequenceEqual(edge.Files!["plan/" + edgeFile]), "edge mode changes variant selection");
            AssertSameFiles(edge.Files!, BiomeCompiler.CreateFiles(Make(true), p.Root).Files!);

            var edgeImage = Asset(edge, edgeFile);
            var colors = new HashSet<(byte, byte, byte)>();
            for (int cy = 0; cy < 8; cy++)
                for (int cx = 0; cx < 20; cx++)
                {
                    var pixel = edgeImage.GetPixel(cx * 24 + 12, cy * 24 + 12);
                    colors.Add((pixel.R, pixel.G, pixel.B));
                }
            Check.True(colors.Count >= 2, "neighbour-aware edge selection varies variants");
        });

        runner.Case("tiles: role material mappings and fills cover resolved rooms and explicit paint overrides them", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/stone.png", 24, 90, 90, 100);
            WriteColor(p, "assets/plank.png", 24, 130, 80, 50);
            WriteColor(p, "assets/marble.png", 24, 200, 200, 210);
            WriteColor(p, "assets/gold.png", 24, 220, 190, 40);
            foreach (string room in new[] { "a", "b", "c" }) p.WriteText($"rooms/{room}.json", PlatformRoomJson());
            var biome = CustomBiome(p);
            biome.AddMaterial("stone", new TerrainMaterial { Textures = ["assets/stone.png"], Role = TileRole.Solid, Collision = TileCollision.Solid });
            biome.AddMaterial("plank", new TerrainMaterial { Textures = ["assets/plank.png"], Role = TileRole.Platform, Collision = TileCollision.OneWay });
            biome.AddMaterial("marble", new TerrainMaterial { Textures = ["assets/marble.png"], Role = TileRole.Solid, Collision = TileCollision.Solid });
            biome.AddTile("gold", new TileDefinition { Texture = "assets/gold.png", Role = TileRole.Solid, Collision = TileCollision.Solid, RenderDepth = 5 });
            biome.UseMaterialForRole(TileRole.Solid, "stone");
            biome.UseMaterialForRole(TileRole.Platform, "plank");
            biome.FillRoomMaterial("A", "marble");
            biome.PaintTile("A", "gold", 8, 8, 1, 1);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Plan(compiled);

            var pictureA = Picture(plan, "BF_ExampleBiome_A", 0);
            var pictureB = Picture(plan, "BF_ExampleBiome_B", 0);
            Check.Equal("over", pictureA["depth"]!.GetValue<string>(), "role-mapped overlay depth");
            var imageA = Asset(compiled, pictureA["file"]!.GetValue<string>());
            var imageB = Asset(compiled, pictureB["file"]!.GetValue<string>());
            int leftA = pictureA["x"]!.GetValue<int>() / 24, topA = pictureA["y"]!.GetValue<int>() / 24;
            int leftB = pictureB["x"]!.GetValue<int>() / 24, topB = pictureB["y"]!.GetValue<int>() / 24;
            PixelIs(imageA, (8 - leftA) * 24 + 12, (8 - topA) * 24 + 12, (220, 190, 40), "explicit paint wins");
            PixelIs(imageA, (0 - leftA) * 24 + 12, (15 - topA) * 24 + 12, (200, 200, 210), "room fill overrides role mapping");
            PixelIs(imageA, (8 - leftA) * 24 + 12, (5 - topA) * 24 + 12, (130, 80, 50), "platform role material");
            PixelIs(imageB, (0 - leftB) * 24 + 12, (15 - topB) * 24 + 12, (90, 90, 100), "role mapping in another room");
            PixelIs(imageB, (8 - leftB) * 24 + 12, (5 - topB) * 24 + 12, (130, 80, 50), "platform role material in another room");

            var ext = plan["extensions"]!["tiles"]!.AsObject();
            Check.Equal("stone", ext["roleMaterials"]!["solid"]!.GetValue<string>());
            Check.Equal("plank", ext["roleMaterials"]!["platform"]!.GetValue<string>());
            Check.Equal(1, ext["rooms"]!["A"]!["paintedCells"]!["gold"]!.GetValue<int>());
            Check.Equal(160, ext["rooms"]!["A"]!["paintedCells"]!["marble"]!.GetValue<int>());
            Check.Equal(4, ext["rooms"]!["A"]!["paintedCells"]!["plank"]!.GetValue<int>());
            Check.Equal(160, ext["rooms"]!["B"]!["paintedCells"]!["stone"]!.GetValue<int>());

            var bytes = JsonSerializer.Serialize(ext);
            Check.Contains(bytes, "fillMaterial", "metadata records fill directive");
            Check.Contains(bytes, "paintTile", "metadata records paint directive");
        });

        runner.Case("tiles: large overlays split under the 2048px plan limit and the 64-picture cap is validated", () =>
        {
            using var p = new TestProject();
            WriteColor(p, "assets/stone.png", 24, 100, 110, 120);
            p.WriteText("rooms/a.json", WideRoomJson());
            var biome = CustomBiome(p);
            biome.AddTile("stone", new TileDefinition { Texture = "assets/stone.png" });
            biome.PaintTile("A", "stone", 0, 8, 130, 1);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var plan = Plan(compiled);
            var room = Room(plan, "BF_ExampleBiome_A");
            var pictures = room["pictures"]!.AsArray().Select(n => n!.AsObject()).ToArray();
            Check.Equal(3, pictures.Length, "130 cells split into three chunks");
            int[] expectedX = [0, 1536, 3072];
            int[] expectedW = [1536, 1536, 48];
            for (int i = 0; i < pictures.Length; i++)
            {
                Check.Equal(expectedX[i], pictures[i]["x"]!.GetValue<int>(), $"chunk {i} x");
                Check.Equal(192, pictures[i]["y"]!.GetValue<int>(), $"chunk {i} y");
                Check.Equal(expectedW[i], pictures[i]["width"]!.GetValue<int>(), $"chunk {i} width");
                Check.Equal(24, pictures[i]["height"]!.GetValue<int>(), $"chunk {i} height");
                Check.True(pictures[i]["width"]!.GetValue<int>() <= 2048 && pictures[i]["height"]!.GetValue<int>() <= 2048, "chunk within 2048px plan limit");
                var chunk = Asset(compiled, pictures[i]["file"]!.GetValue<string>());
                Check.Equal(expectedW[i], chunk.Width, $"chunk {i} png width");
                Check.Equal(24, chunk.Height, $"chunk {i} png height");
                PixelIs(chunk, 12, 12, (100, 110, 120), $"chunk {i} pixel");
            }
            for (int x = 0; x < 130; x++) Check.Equal(1, room["collision"]![8 * 130 + x]!.GetValue<int>(), $"floor cell {x} remains solid");
            using var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]);
            BiomePlan.Parse(stream);

            void CheckCap(int pictureCount, bool expectError)
            {
                using var capProject = new TestProject();
                WriteColor(capProject, "assets/stone.png", 24, 100, 110, 120);
                var capBiome = CustomBiome(capProject);
                capBiome.AddPicture("p", "assets/floor.png");
                for (int i = 0; i < pictureCount; i++) capBiome.PlacePicture("A", "p", 0, 0);
                capBiome.AddTile("stone", new TileDefinition { Texture = "assets/stone.png" });
                capBiome.PaintTile("A", "stone", 8, 8);
                var result = BiomeCompiler.CreateFiles(capBiome, capProject.Root);
                if (expectError)
                {
                    Check.False(result.Report.IsValid, "over-cap room is rejected");
                    Fixtures.HasError(result.Report, TileValidationCodes.TooManyPictures, "64");
                }
                else
                {
                    Check.True(result.Report.IsValid, result.Report.Format());
                    Check.Equal(64, Room(Plan(result), "BF_ExampleBiome_A")["pictures"]!.AsArray().Count, "64 pictures accepted");
                }
            }
            CheckCap(64, expectError: true);
            CheckCap(63, expectError: false);
        });

        runner.Case("tiles: no custom tiles leaves plan, generation and files unchanged", () =>
        {
            using var p = new TestProject();
            var first = BiomeCompiler.CreateFiles(CustomBiome(p), p.Root);
            var second = BiomeCompiler.CreateFiles(CustomBiome(p), p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            AssertSameFiles(first.Files!, second.Files!);
            var plan = Plan(first);
            Check.True(plan["extensions"] is null, "no plan extensions when unused");
            var generation = JsonNode.Parse(first.Files!["generation.json"])!.AsObject();
            Check.True(generation["extensions"] is null, "no generation extensions when unused");
            Check.False(first.Files!.Keys.Any(k => k.StartsWith("plan/", StringComparison.Ordinal) && k.Contains("/tile-", StringComparison.Ordinal)), "no tile overlay assets when unused");
            Check.Equal(0, Room(plan, "BF_ExampleBiome_A")["pictures"]!.AsArray().Count, "no extra plan pictures when unused");
            var report = CustomBiome(p).Validate(p.Root);
            Check.False(report.Issues.Any(i => i.Code.StartsWith("BF51", StringComparison.Ordinal)), "tiles feature stays silent when unused");
        });
    }
}
