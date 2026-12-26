using System.Text.Json;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

public static class ValidationTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("registry: duplicate ids, invalid identity and lifecycle", () =>
        {
            BiomeRegistry.Clear();
            using var p = new TestProject();
            Check.Throws<ArgumentException>(() => new Biome("ab"), "3-48");
            Check.Throws<ArgumentException>(() => new Biome("T_Thing"), "T_");
            Check.Throws<ArgumentException>(() => new Biome("bad id"), "Invalid biome id");
            var first = p.MinimalBiome();
            BiomeRegistry.Register(first);
            Check.True(BiomeRegistry.IsRegistered("TestBiome"), "registered");
            Check.True(ReferenceEquals(first, BiomeRegistry.Find("TestBiome")), "same instance");
            var duplicate = p.MinimalBiome();
            var ex = Check.Throws<BiomeValidationException>(() => BiomeRegistry.Register(duplicate));
            Fixtures.HasError(ex.Report, ValidationCodes.DuplicateBiomeId);
            Check.Equal(1, BiomeRegistry.All.Count, "first registration kept");
            var bad = p.BaseBiome();
            bad.ConnectFrom("PrisonStart");
            bad.ConnectTo("T_Courtyard");
            bad.DisplayName = "  padded  ";
            Check.False(BiomeRegistry.TryRegister(bad, out var report), "invalid identity rejected");
            Fixtures.HasError(report, ValidationCodes.InvalidDisplayName);
            BiomeRegistry.Clear();
            Check.Equal(0, BiomeRegistry.All.Count, "cleared");
        });

        runner.Case("identity: invalid names and fields produce useful errors", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> mutate)
            {
                var biome = p.MinimalBiome();
                mutate(biome);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.DisplayName = ""), ValidationCodes.InvalidDisplayName);
            Fixtures.HasError(V(b => b.DisplayName = new string('x', 65)), ValidationCodes.InvalidDisplayName);
            Fixtures.HasError(V(b => b.DisplayName = "bad\nname"), ValidationCodes.InvalidDisplayName);
            Fixtures.HasError(V(b => b.DisplayName = new string('x', 60)), ValidationCodes.InvalidPassageName, "automatic passage name");
            Fixtures.HasError(V(b => b.PassageName = new string('x', 65)), ValidationCodes.InvalidPassageName);
            Fixtures.HasError(V(b => b.PassageId = "NoPrefix"), ValidationCodes.InvalidPassageId);
            Fixtures.HasError(V(b => b.PassageId = "T_x"), ValidationCodes.InvalidPassageId);
            Fixtures.Clean(V(b => b.PassageId = "T_TestBiome"));
            Fixtures.HasError(V(b => b.RoomPrefix = "NoUnderscore"), ValidationCodes.InvalidRoomPrefix);
            Fixtures.HasError(V(b => b.RoomPrefix = "bad prefix_"), ValidationCodes.InvalidRoomPrefix);
            Fixtures.HasError(V(b => b.PicturesFolder = "../outside/"), ValidationCodes.InvalidPicturesFolder);
            Fixtures.HasError(V(b => b.PicturesFolder = "biomes/test"), ValidationCodes.InvalidPicturesFolder);
            Fixtures.HasError(V(b => b.PicturesFolder = "biomes//test/"), ValidationCodes.InvalidPicturesFolder);
            Fixtures.HasError(V(b => b.PicturesFolder = "C:/test/"), ValidationCodes.InvalidPicturesFolder);
            Fixtures.HasError(V(b => b.MusicLoop = "../secret.ogg"), ValidationCodes.InvalidMusicPath);
            Fixtures.HasError(V(b => b.MusicIntro = "C:\\music.ogg"), ValidationCodes.InvalidMusicPath);
            Fixtures.HasError(V(b => b.MusicLoop = "music/theme.mp3"), ValidationCodes.InvalidMusicPath);
            Fixtures.HasError(V(b => b.DoorColor = -1), ValidationCodes.InvalidColor);
            Fixtures.HasError(V(b => b.LoadingColor = 0x1000000), ValidationCodes.InvalidColor);
            Fixtures.HasError(V(b => b.ModVersion = "1.0"), ValidationCodes.InvalidModVersion);
            Fixtures.HasError(V(b => b.RoomIndexBase = -1), ValidationCodes.InvalidRoomIndexBase);
            Fixtures.HasError(V(b => b.RoomIndexBase = 1_000_000), ValidationCodes.InvalidRoomIndexBase);
            Fixtures.Clean(V(b => { }));
            Fixtures.Clean(V(b => b.PassageName = "Passage to the Test Biome"));
            Fixtures.Clean(V(b => b.SkyTop = "#000000"));
        });

        runner.Case("identity: stock collisions and connections are validated", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> mutate)
            {
                var biome = p.MinimalBiome();
                mutate(biome);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.ConnectTo("")), ValidationCodes.MissingExit);
            Fixtures.HasError(V(b => b.ConnectTo("Promenade")), ValidationCodes.UnknownExit);
            Fixtures.HasError(V(b => b.ConnectTo("T_TestBiome")), ValidationCodes.UnknownExit);
            Fixtures.HasError(V(b => b.ConnectFrom("")), ValidationCodes.MissingEntrance);
            Fixtures.HasError(V(b => b.ConnectFrom("T_Courtyard")), ValidationCodes.UnknownEntrance);
            Fixtures.HasError(V(b => b.ConnectFrom("NoSuchLevel")), ValidationCodes.UnknownEntrance);
            Fixtures.HasError(V(b => b.PassageBase = "T_Courtyard_2"), ValidationCodes.UnknownPassageBase);
            Fixtures.HasError(V(b => b.PassageBase = "PrisonStart"), ValidationCodes.UnknownPassageBase);
            Fixtures.HasError(V(b => b.DifficultyDonor = "T_Courtyard"), ValidationCodes.UnknownDifficultyDonor);
            Fixtures.HasError(V(b => b.LookBiome = "NoSuchLevel"), ValidationCodes.UnknownLookBiome);
            Fixtures.HasError(V(b => b.PassageId = "T_Courtyard"), ValidationCodes.StockIdCollision);
            Fixtures.Clean(V(b => b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard")));

            var stockId = new Biome("PrisonStart")
            {
                DisplayName = "Stock Collision",
                PassageId = "T_StockCollision",
                RoomPrefix = "BF_StockCollision_",
                PicturesFolder = "biomes/stock/",
                FloorPattern = "assets/floor.png",
                Background = "assets/bg.png",
            };
            stockId.ConnectFrom("PrisonStart").ConnectTo("PrisonStart");
            var report = stockId.Validate(p.Root);
            Fixtures.HasError(report, ValidationCodes.StockIdCollision);
            Fixtures.HasError(report, ValidationCodes.SelfTransition);
        });

        runner.Case("assets: missing files, unsafe paths, bad PNGs and invalid layers", () =>
        {
            using var p = new TestProject();
            p.WriteBytes("assets/bad.png", "not a png"u8.ToArray());
            p.WritePng("assets/tiny.png", 25, 24, (100, 100, 100, 255));
            p.WritePng("assets/clear.png", 24, 24, (100, 100, 100, 0));
            p.WritePng("assets/sky.png", 32, 32, (10, 20, 30, 255));
            p.WritePng("assets/sheet.png", 96, 16, (255, 200, 80, 255));
            p.WritePng("assets/pic.png", 24, 24, (255, 255, 255, 255));
            ValidationReport V(Action<Biome> mutate)
            {
                var biome = p.MinimalBiome();
                mutate(biome);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.FloorPattern = null), ValidationCodes.MissingFloorPattern);
            Fixtures.HasError(V(b => b.Background = null), ValidationCodes.MissingBackground);
            Fixtures.HasError(V(b => b.FloorPattern = "assets/nope.png"), ValidationCodes.MissingAsset);
            Fixtures.HasError(V(b => b.Background = "assets/nope.png"), ValidationCodes.MissingAsset);
            Fixtures.HasError(V(b => b.FloorPattern = "../outside.png"), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.FloorPattern = "C:\\outside.png"), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.Background = "assets/../../outside.png"), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.FloorPattern = "assets\\..\\outside.png"), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.FloorPattern = "assets/floor.jpg"), ValidationCodes.UnsupportedAssetType);
            Fixtures.HasError(V(b => b.FloorPattern = "assets/bad.png"), ValidationCodes.InvalidPng, "not a PNG");
            Fixtures.HasError(V(b => b.FloorPattern = "assets/tiny.png"), ValidationCodes.InvalidFloorPattern, "multiple of 24");
            Fixtures.HasError(V(b => b.FloorPattern = "assets/clear.png"), ValidationCodes.InvalidFloorPattern, "opaque");
            Fixtures.HasError(V(b => b.SkyTop = "blue"), ValidationCodes.InvalidSkyColor);
            Fixtures.HasError(V(b => b.Sky = "assets/nope.png"), ValidationCodes.MissingAsset);
            Fixtures.Clean(V(b => b.Sky = "assets/sky.png"));
            Fixtures.HasError(V(b => b.AddBackgroundLayer("../layer.png", .1, .1, 10, .5)), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/nope.png", .1, .1, 10, .5)), ValidationCodes.MissingAsset);
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/bg.png", 1.0, .1, 10, .5)), ValidationCodes.InvalidLayer, "rateX");
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/bg.png", .1, -.1, 10, .5)), ValidationCodes.InvalidLayer, "rateY");
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/bg.png", .1, .1, 65, .5)), ValidationCodes.InvalidLayer, "ground");
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/bg.png", .1, .1, 10, 1.5)), ValidationCodes.InvalidLayer, "at");
            Fixtures.HasError(V(b => b.AddBackgroundLayer("assets/bg.png", .1, .1, 10, .5, double.NaN)), ValidationCodes.InvalidLayer, "drift");
            Fixtures.HasError(V(b => { for (int i = 0; i < 16; i++) b.AddBackgroundLayer("assets/bg.png", .1, .1, 10, .5); }), ValidationCodes.InvalidLayer, "16");
            Fixtures.Clean(V(b => b.AddBackgroundLayer("assets/bg.png", .2, .05, 40, .9)));
        });

        runner.Case("assets: sprite definitions and placements are validated", () =>
        {
            using var p = new TestProject();
            p.WritePng("assets/pic.png", 24, 24, (255, 255, 255, 255));
            p.WritePng("assets/sheet.png", 96, 16, (255, 200, 80, 255));
            p.WritePng("assets/mote.png", 2, 2, (250, 230, 180, 255));
            ValidationReport V(Action<Biome> mutate)
            {
                var biome = p.MinimalBiome();
                mutate(biome);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/nope.png")), ValidationCodes.MissingAsset);
            Fixtures.HasError(V(b => b.AddPicture("bad name", "assets/pic.png")), ValidationCodes.InvalidSpriteDefinition);
            Fixtures.HasError(V(b => b.AddPicture("dup", "assets/pic.png").AddDrop("dup", "assets/mote.png")), ValidationCodes.DuplicateAssetName);
            Fixtures.HasError(V(b => b.AddPicture("pic", "../outside.png")), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.AddMoving("m", "assets/sheet.png", 12, 16, 1, 8, 10)), ValidationCodes.InvalidSpriteDefinition, "steps");
            Fixtures.HasError(V(b => b.AddMoving("m", "assets/sheet.png", 12, 16, 8, 0, 10)), ValidationCodes.InvalidSpriteDefinition, "across");
            Fixtures.HasError(V(b => b.AddMoving("m", "assets/sheet.png", 12, 16, 8, 8, 0)), ValidationCodes.InvalidSpriteDefinition, "perSecond");
            Fixtures.HasError(V(b => b.AddMoving("m", "assets/sheet.png", 24, 16, 8, 8, 10)), ValidationCodes.InvalidSpriteDefinition, "too small");
            Fixtures.HasError(V(b => b.AddDrop("mote", "assets/nope.png")), ValidationCodes.MissingAsset);
            Fixtures.Clean(V(b => b.AddPicture("pic", "assets/pic.png").AddMoving("m", "assets/sheet.png", 12, 16, 8, 8, 10).AddDrop("mote", "assets/mote.png")));

            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("NoRoom", "pic", 0, 0)), ValidationCodes.MissingPlacementTarget, "room");
            Fixtures.HasError(V(b => b.PlacePicture("A", "nope", 0, 0)), ValidationCodes.MissingPlacementTarget, "picture");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", -1, 0)), ValidationCodes.PlacementOutOfBounds);
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", 0, 0, depth: "sky")), ValidationCodes.InvalidPlacement, "Depth");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", 0, 0, rate: 2)), ValidationCodes.InvalidPlacement, "rate");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", 0, 0, size: 0)), ValidationCodes.InvalidPlacement, "size");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", 0, 0, alpha: 0)), ValidationCodes.InvalidPlacement, "alpha");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePicture("A", "pic", 0, 0, pulse: 1)), ValidationCodes.InvalidPlacement, "pulse");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePictureOnFloor("A", "pic", 3, 2)), ValidationCodes.InvalidPlacement, "stone");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePictureOnFloor("A", "pic", 99, 8)), ValidationCodes.InvalidPlacement, "outside");
            Fixtures.HasError(V(b => b.AddPicture("pic", "assets/pic.png").PlacePictureOnFloor("A", "pic", 3, 8, offsetX: 500)), ValidationCodes.PlacementOutOfBounds, "does not fit");
            Fixtures.HasError(V(b => b.AddMoving("m", "assets/sheet.png", 12, 16, 8, 8, 10).PlaceMoving("A", "m", 470, 0)), ValidationCodes.PlacementOutOfBounds);
            Fixtures.HasError(V(b => b.AddDrop("mote", "assets/mote.png").PlaceDrop("A", "mote", 10, 10, 100, 10, 0, 2)), ValidationCodes.InvalidPlacement, "count");
            Fixtures.HasError(V(b => b.AddDrop("mote", "assets/mote.png").PlaceDrop("A", "mote", 10, 10, 100, 10, 5, 0.1)), ValidationCodes.InvalidPlacement, "seconds");
            Fixtures.HasError(V(b => b.AddDrop("mote", "assets/mote.png").PlaceDrop("A", "mote", 10, 10, 100, 10, 5, 2)), ValidationCodes.PlacementOutOfBounds);
            Fixtures.Clean(V(b => b
                .AddPicture("lamp", "assets/pic.png")
                .PlacePicture("A", "lamp", 10, 10, depth: "front", rate: .8, size: 1.5, alpha: .7, pulse: .1)
                .PlacePictureOnFloor("A", "lamp", 3, 8)
                .AddMoving("m", "assets/sheet.png", 12, 16, 8, 8, 10)
                .PlaceMoving("A", "m", 20, 20)
                .AddDrop("mote", "assets/mote.png")
                .PlaceDrop("A", "mote", 20 * 12, 10, 100, 100, 5, 2)));
            Fixtures.HasError(V(b =>
            {
                b.AddPicture("pic", "assets/pic.png");
                for (int i = 0; i < 65; i++) b.PlacePicture("A", "pic", 0, 0);
            }), ValidationCodes.TooManyDecorations);
        });

        runner.Case("rooms: missing files, JSON errors and unsafe paths", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<TestProject> edit, Func<TestProject, Biome> make)
            {
                var biome = make(p);
                edit(p);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(_ => File.Delete(Path.Combine(p.Root, "rooms/a.json")), t => t.MinimalBiome()), ValidationCodes.RoomFileMissing);
            var p2 = new TestProject();
            p2.WriteText("rooms/a.json", "{ not json");
            Fixtures.HasError(p2.MinimalBiome().Validate(p2.Root), ValidationCodes.RoomFileInvalid);
            p2.Dispose();
            var p3 = new TestProject();
            p3.WriteText("rooms/a.json", Fixtures.RoomJson().Replace("\"west\": 8,", "\"west\": 8, \"bogus\": 1,"));
            Fixtures.HasError(p3.MinimalBiome().Validate(p3.Root), ValidationCodes.RoomFileInvalid, "bogus");
            p3.Dispose();

            Biome BiomeWithPath(string roomPath)
            {
                var b = p.BaseBiome();
                b.AddRoom("A", roomPath);
                b.AddPool("p", "A");
                b.AddWay("p");
                b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
                b.AddEnemy("Zombie");
                return b;
            }
            Fixtures.HasError(BiomeWithPath("../outside.json").Validate(p.Root), ValidationCodes.RoomUnsafePath);
            Fixtures.HasError(BiomeWithPath("C:\\outside.json").Validate(p.Root), ValidationCodes.RoomUnsafePath);

            var empty = p.BaseBiome();
            empty.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            Fixtures.HasError(empty.Validate(p.Root), ValidationCodes.MissingRooms);

            Fixtures.HasError(p.BaseBiome().Validate(p.Root), ValidationCodes.MissingRooms);
            Check.Throws<ArgumentException>(() => p.MinimalBiome().AddRoom("A", "rooms/a.json"), "already defined");
            Check.Throws<ArgumentException>(() => p.MinimalBiome().AddRoom("1bad", "rooms/a.json"), "Invalid room name");
            Check.Throws<ArgumentException>(() => p.BaseBiome().AddPool("bad name", "A"), "Invalid pool name");
            Check.Throws<ArgumentException>(() => p.MinimalBiome().AddPool("p", "A"), "already defined");
        });

        runner.Case("rooms: geometry, doors, markers, indoors and mass are validated", () =>
        {
            using var p = new TestProject();
            void WriteA(string json) => p.WriteText("rooms/a.json", json);
            ValidationReport V(string? roomJson = null, object[]? markers = null, bool addText = false)
            {
                if (roomJson is not null) WriteA(roomJson);
                var biome = p.BaseBiome();
                biome.AddRoom("A", "rooms/a.json");
                biome.AddPool("p", "A");
                biome.AddWay("p");
                biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
                biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
                if (addText) biome.AddText("test.notice", "Notice", "A small test notice.");
                return biome.Validate(p.Root);
            }
            // restore a valid room first
            WriteA(Fixtures.RoomJson());
            Fixtures.Clean(V());

            Fixtures.HasError(V(Fixtures.RoomJson(width: 15, height: 16, west: 8, east: 8, rows: Fixtures.SimpleRoomRows(15, 16, 8))), ValidationCodes.RoomSizeInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(width: 20, height: 15, west: 8, east: 8, rows: Fixtures.SimpleRoomRows(20, 15, 8))), ValidationCodes.RoomSizeInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(rows: Fixtures.SimpleRoomRows(20, 16, 8).Take(15).ToArray())), ValidationCodes.RoomRowCount);
            var badWidth = Fixtures.SimpleRoomRows(20, 16, 8);
            badWidth[3] = new string('.', 19);
            Fixtures.HasError(V(Fixtures.RoomJson(rows: badWidth)), ValidationCodes.RoomRowWidth);
            var badSymbol = Fixtures.SimpleRoomRows(20, 16, 8);
            badSymbol[2] = badSymbol[2][..10] + "X" + badSymbol[2][11..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: badSymbol)), ValidationCodes.RoomInvalidSymbol, "unknown symbol");
            var stair = Fixtures.SimpleRoomRows(20, 16, 8);
            stair[2] = stair[2][..10] + "/" + stair[2][11..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: stair)), ValidationCodes.RoomStairInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(west: 4)), ValidationCodes.RoomDoorInvalid, "floor row 4");
            Fixtures.HasError(V(Fixtures.RoomJson(east: 16)), ValidationCodes.RoomDoorInvalid, "floor row 16");
            var doorFloor = Fixtures.SimpleRoomRows(20, 16, 8);
            doorFloor[8] = "." + doorFloor[8][1..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: doorFloor)), ValidationCodes.RoomDoorInvalid, "8 cells of stone");
            var eastFloor = Fixtures.SimpleRoomRows(20, 16, 8);
            eastFloor[8] = eastFloor[8][..19] + ".";
            Fixtures.HasError(V(Fixtures.RoomJson(rows: eastFloor)), ValidationCodes.RoomDoorInvalid, "east");
            var blocked = Fixtures.SimpleRoomRows(20, 16, 8);
            blocked[7] = "#" + blocked[7][1..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: blocked)), ValidationCodes.RoomDoorBlocked);
            var sideLeak = Fixtures.SimpleRoomRows(20, 16, 8);
            sideLeak[12] = "." + sideLeak[12][1..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: sideLeak)), ValidationCodes.RoomFloorLeak, "boundary");
            var bottomHole = Fixtures.SimpleRoomRows(20, 16, 8);
            bottomHole[15] = bottomHole[15][..10] + "." + bottomHole[15][11..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: bottomHole)), ValidationCodes.RoomFloorLeak, "bottom row");
            var thinOnStone = Fixtures.SimpleRoomRows(20, 16, 8);
            thinOnStone[7] = thinOnStone[7][..10] + "=" + thinOnStone[7][11..];
            Fixtures.HasError(V(Fixtures.RoomJson(rows: thinOnStone)), ValidationCodes.RoomThinFloorOnStone);
            var thinAir = Fixtures.SimpleRoomRows(20, 16, 8);
            thinAir[4] = thinAir[4][..10] + "====" + thinAir[4][14..];
            Fixtures.Clean(V(Fixtures.RoomJson(rows: thinAir)));

            object Marker(string type, int x, int y, Dictionary<string, string>? props = null, int w = 1, int h = 1) =>
                new Dictionary<string, object?> { ["type"] = type, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["properties"] = props };
            WriteA(Fixtures.RoomJson());
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("BossSpot", 10, 7)]), addText: false), ValidationCodes.RoomMarkerUnsupported);
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7, new() { ["customId"] = "test.notice" })]), addText: false), ValidationCodes.RoomMarkerTextMissing);
            Fixtures.Clean(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7, new() { ["customId"] = "test.notice" })]), addText: true));
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 20, 7, new() { ["customId"] = "test.notice" })]), addText: true), ValidationCodes.RoomMarkerBounds);
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 8, new() { ["customId"] = "test.notice" })]), addText: true), ValidationCodes.RoomMarkerInStone);
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 2, new() { ["customId"] = "test.notice" })]), addText: true), ValidationCodes.RoomMarkerNeedsFloor);
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7)]), addText: true), ValidationCodes.RoomMarkerInvalid, "customId");
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7, new() { ["customId"] = "test.notice", ["extra"] = "1" })]), addText: true), ValidationCodes.RoomMarkerInvalid, "unknown property");
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7, new() { ["customId"] = "test.notice", ["xr"] = "wide" })]), addText: true), ValidationCodes.RoomMarkerInvalid, "xr/yr");
            Fixtures.HasError(V(Fixtures.RoomJson(markers: [Marker("Examinable", 10, 7, new() { ["customId"] = "test.notice" }, 2, 1)]), addText: true), ValidationCodes.RoomMarkerInvalid, "1 x 1");

            Fixtures.HasError(V(Fixtures.RoomJson(indoors: [[-1, 0, 5, 5]])), ValidationCodes.RoomIndoorInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(indoors: [[0, 0, 99, 5]])), ValidationCodes.RoomIndoorInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(indoors: [[0, 8, 5, 10]])), ValidationCodes.RoomIndoorNotAir);
            var wideRoom = Fixtures.SimpleRoomRows(100, 16, 8);
            Fixtures.HasError(V(Fixtures.RoomJson(width: 100, height: 16, west: 8, east: 8, rows: wideRoom, indoors: [[0, 0, 90, 5]])), ValidationCodes.RoomIndoorInvalid, "2048");
            Fixtures.HasWarning(V(Fixtures.RoomJson(indoors: [[0, 0, 5, 5]])), ValidationCodes.RoomIndoorWithoutMass);
            Fixtures.HasError(V(Fixtures.RoomJson(mass: [5, 2])), ValidationCodes.RoomMassInvalid);
            Fixtures.HasError(V(Fixtures.RoomJson(mass: [0, 19])), ValidationCodes.RoomMassNeedsStone);
            var full = new string[16].ToList();
            for (int i = 0; i < 8; i++) full[i] = new string('#', 20);
            for (int i = 8; i < 16; i++) full[i] = new string('#', 20);
            // carve a valid indoor hall: air rows 3..7, stone above and below
            for (int i = 3; i < 8; i++) full[i] = new string('.', 20);
            Fixtures.Clean(V(Fixtures.RoomJson(rows: [.. full], mass: [0, 19], indoors: [[0, 3, 19, 7]])));

            // more than 200 rooms
            var many = p.BaseBiome();
            for (int i = 0; i < 201; i++) many.AddRoom("R" + i, "rooms/a.json");
            many.AddPool("p", "R0");
            many.AddWay("p");
            many.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            many.AddEnemy("Zombie");
            Fixtures.HasError(many.Validate(p.Root), ValidationCodes.RoomTooLarge);
        });

        runner.Case("graph: pools, ways, broken links and pool capacities", () =>
        {
            using var p = new TestProject();
            Biome Basic()
            {
                var b = p.BaseBiome();
                b.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddRoom("C", "rooms/c.json");
                b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
                b.AddEnemy("Zombie");
                return b;
            }
            var none = Basic();
            var r = none.Validate(p.Root);
            Fixtures.HasError(r, ValidationCodes.NoPools);
            Fixtures.HasError(r, ValidationCodes.NoWays);

            Fixtures.HasError(Basic().AddPool("empty").AddWay("empty").Validate(p.Root), ValidationCodes.EmptyPool);
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C", "Nope").AddWay("p").Validate(p.Root), ValidationCodes.UnknownPoolRoom);
            Fixtures.HasError(Basic().AddPool("p", "A", "B").AddWay("p").Validate(p.Root), ValidationCodes.RoomNotInAnyPool, "C");
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C").AddPool("q", "A").AddWay("p", "q").Validate(p.Root), ValidationCodes.RoomInMultiplePools, "A");
            Fixtures.HasError(Basic().AddPool("p", "A", "A", "B", "C").AddWay("p").Validate(p.Root), ValidationCodes.DuplicatePoolRoom);
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C").AddWay("missing").Validate(p.Root), ValidationCodes.WayUnknownPool);
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C").AddWay().Validate(p.Root), ValidationCodes.WayEmpty);
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C").AddWay("p", "p", "p", "p").Validate(p.Root), ValidationCodes.PoolTooSmall);
            Fixtures.HasError(Basic().AddPool("p", "A", "B", "C").AddWay("p", "p").AddWay("p", "p").Validate(p.Root), ValidationCodes.DuplicateWay);

            var warning = Basic().AddRoom("D", "rooms/a.json").AddPool("p", "A", "B", "C").AddPool("unused", "D").AddWay("p").Validate(p.Root);
            Fixtures.HasWarning(warning, ValidationCodes.PoolUnused);
            var valid = Basic().AddPool("p", "A", "B", "C").AddWay("p", "p").Validate(p.Root);
            Fixtures.Clean(valid);
        });

        runner.Case("enemies and texts: stock references, limits and warnings", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> mutate)
            {
                var biome = p.MinimalBiome();
                mutate(biome);
                return biome.Validate(p.Root);
            }
            Fixtures.HasError(V(b => b.AddEnemy("CustomEnemy")), ValidationCodes.EnemyNotInCatalog, "not present");
            Fixtures.HasError(V(b => b.AddEnemy("NotAMob")), ValidationCodes.EnemyNotInCatalog);
            Fixtures.HasError(V(b => b.AddEnemy("InactiveMob")), ValidationCodes.EnemyInactive);
            Fixtures.HasError(V(b => b.AddEnemy("DlcMob")), ValidationCodes.EnemyDlc);
            Fixtures.HasError(V(b => b.AddEnemy("GiantMob")), ValidationCodes.EnemyNeverSpawns);
            Fixtures.HasError(V(b => b.AddEnemy("  ")), ValidationCodes.UnsupportedEnemy);
            Fixtures.HasError(V(b => b.EnemyCatalog = null), ValidationCodes.EnemyCatalogMissing);
            Fixtures.HasError(V(b => b.EnemyCatalog = "data/missing.json"), ValidationCodes.EnemyCatalogMissing, "not found");
            Fixtures.HasError(V(b => b.EnemyCatalog = "../outside.json"), ValidationCodes.UnsafeAssetPath);
            Fixtures.HasError(V(b => b.AddEnemy("Zombie")), ValidationCodes.DuplicateEnemy);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", quantityFactor: 0)), ValidationCodes.InvalidEnemyQuantity);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", quantityFactor: double.NaN)), ValidationCodes.InvalidEnemyQuantity);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", quantityFactor: 101)), ValidationCodes.InvalidEnemyQuantity);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", minDifficulty: -1)), ValidationCodes.InvalidEnemyDifficulty);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", minDifficulty: 6)), ValidationCodes.InvalidEnemyDifficulty);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", minDifficulty: 3, maxDifficulty: 2)), ValidationCodes.InvalidEnemyDifficulty);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", maxDifficulty: 6)), ValidationCodes.InvalidEnemyDifficulty);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", minCombatRoomsBefore: -1)), ValidationCodes.InvalidEnemyCombatRooms);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", minCombatRoomsBefore: 4, maxCombatRoomsBefore: 2)), ValidationCodes.InvalidEnemyCombatRooms);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", maxCombatRoomsBefore: 65)), ValidationCodes.InvalidEnemyCombatRooms);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", packSize: [0, 1])), ValidationCodes.InvalidEnemyPackSize);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", packSize: [3, 2])), ValidationCodes.InvalidEnemyPackSize);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", packSize: [1, 21])), ValidationCodes.InvalidEnemyPackSize);
            Fixtures.HasError(V(b => b.AddEnemy("Archer", packSize: [1])), ValidationCodes.InvalidEnemyPackSize);
            Fixtures.HasError(V(b => b.MobDensity = 0), ValidationCodes.InvalidMobDensity);
            Fixtures.HasError(V(b => b.MobDensity = 11), ValidationCodes.InvalidMobDensity);
            Fixtures.HasError(V(b => b.MobDensity = double.NaN), ValidationCodes.InvalidMobDensity);
            var noEnemies = p.BaseBiome();
            noEnemies.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p").ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            Fixtures.HasWarning(noEnemies.Validate(p.Root), ValidationCodes.NoEnemies);
            Fixtures.Clean(V(b => b.AddEnemy("Archer", quantityFactor: 1, minCombatRoomsBefore: 0, minDifficulty: 1, maxDifficulty: 3, maxCombatRoomsBefore: 5, packSize: [1, 1])));

            Fixtures.HasWarning(V(b => b.AddText("unused.text", "Notice", "Text")), ValidationCodes.TextWithoutMarker);
            Fixtures.HasError(V(b => b.AddText("1bad", "Title", "Caption")), ValidationCodes.InvalidTextId);
            Fixtures.HasError(V(b => b.AddText("test.notice", "", "Caption")), ValidationCodes.InvalidTextTitle);
            Fixtures.HasError(V(b => b.AddText("test.notice", new string('t', 65), "Caption")), ValidationCodes.InvalidTextTitle);
            Fixtures.HasError(V(b => b.AddText("test.notice", "Title", "")), ValidationCodes.InvalidTextCaption);
            Fixtures.HasError(V(b => b.AddText("test.notice", "Title", new string('c', 421))), ValidationCodes.InvalidTextCaption);
            Fixtures.HasError(V(b => b.AddText("test.notice", "Title", "Bad\tcontrol")), ValidationCodes.InvalidTextCaption);
            Fixtures.HasError(V(b => b.AddText("test.notice", "Title", "One").AddText("test.notice", "Two", "Text")), ValidationCodes.DuplicateTextId);
            var textOnly = V(b => b.AddText("test.notice", "Title", "Line one\nLine two"));
            Check.True(textOnly.IsValid, "multi-line caption is valid");
            Fixtures.HasWarning(textOnly, ValidationCodes.TextWithoutMarker);
        });
    }
}
