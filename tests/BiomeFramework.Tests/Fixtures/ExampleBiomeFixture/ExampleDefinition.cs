using BiomeFramework;
using BiomeFramework.Routing;

namespace ExampleBiome;

/// <summary>
/// The standalone example biome: a compact conservatory with three classic combat rooms, two vertical
/// traversal rooms (stairs+ladder, moving lift), a breakable plank bridge, one physical entrance
/// configuration, an Examinable notice pair, original placeholder artwork and a planning enemy catalog.
/// </summary>
public static class ExampleDefinition
{
    public const string NoticeId = "example.notice";
    public const string UpperNoticeId = "example.upper";
    public const string GardenPlaqueId = "example.garden";

    public static Biome Create()
    {
        var biome = new Biome("BF_ExampleBiome")
        {
            DisplayName = "Example Biome",
            PassageName = "Passage to Example Biome",
            RoomPrefix = "BF_ExampleBiome_",
            PicturesFolder = "biomes/examplebiome/",
            FloorPattern = "assets/floor.png",
            Background = "assets/background-far.png",
            SkyTop = "#27343c",
            SkyBottom = "#7b6a58",
            MobDensity = 0.6,
            ModVersion = "0.2.0",
            EnemyCatalog = "data/enemy-catalog.json",
        };

        // Physical entrance: shared late-route adapter (default source PrisonStart); Destination is the passage id.
        biome.Entrance = new BiomeEntrance
        {
            SourceLevel = "PrisonStart",
            Destination = "T_BF_ExampleBiome",
            ExitColor = 0x8B2BE2,
        };
        biome.ConnectTo("T_Courtyard");

        // Rooms, pools and ways. Any combat room can follow any other; one way visits two of them and one only one.
        biome.AddRoom("Entrance", "rooms/entrance.json");
        biome.AddRoom("Courtyard", "rooms/combat-a.json");
        biome.AddRoom("Hall", "rooms/combat-b.json");
        biome.AddRoom("Gallery", "rooms/combat-c.json");
        biome.AddRoom("Bridge", "rooms/combat-d.json");
        biome.AddRoom("Climb", "rooms/climb.json");
        biome.AddRoom("Lift", "rooms/lift.json");
        biome.AddRoom("Exit", "rooms/exit.json");

        // Procedural and hybrid rooms: real generated geometry, deterministic per-run variant libraries.
        biome.AddProceduralRoom("Procedural", new RoomGeneration
        {
            Variants = 3,
            MinWidth = 40, MaxWidth = 48,
            MinHeight = 24, MaxHeight = 28,
            MinDoorFloorRow = 14, MaxDoorFloorRow = 18,
            MaxDoorElevationDelta = 4,
            CeilingMode = CeilingMode.OpenAir,
            MinPlatforms = 1, MaxPlatforms = 2,
            MinPlatformLength = 4, MaxPlatformLength = 7,
            MinPlatformElevation = 3, MaxPlatformElevation = 4,
            MinGaps = 0, MaxGaps = 1,
            MinGapWidth = 1, MaxGapWidth = 2,
            SolidDensity = 0.25, GeometryDensity = 0.35,
            AllowStairs = true, AllowLadders = false, AllowVerticalRoutes = true,
            RequireReachableExit = true,
            Salt = "example-procedural",
        });
        biome.AddHybridRoom("Hybrid", "rooms/hybrid.json", new HybridRoomGeneration
        {
            Variants = 2,
            Variation = 0.6,
            MinFeatures = 1, MaxFeatures = 2,
            MinPlatformLength = 4, MaxPlatformLength = 6,
            AllowPlatforms = true, AllowFloorBumps = true,
            Procedural = [new RoomRegion(6, 8, 36, 9)],
            ProtectedLandmarks = [new RoomRegion(22, 16, 4, 2)],
            CandidateObjectPlacement = [new RoomRegion(10, 12, 4, 2)],
            Salt = "example-hybrid",
        });

        biome.AddPool("start", "Entrance");
        biome.AddPool("combat", "Courtyard", "Hall", "Gallery", "Bridge", "Climb", "Lift");
        biome.AddPool("generated", "Procedural", "Hybrid");
        biome.AddPool("end", "Exit");
        biome.AddWay("start", "combat", "combat", "end");
        biome.AddWay("start", "combat", "end");
        biome.AddWay("start", "generated", "end");

        // Advanced route: 25% optional gallery detour; both generated rooms get variants per run.
        biome.AddRoute("generated_wing", route => route
            .Entrance("Entrance")
            .Room("Procedural")
            .OptionalBranch("gallery_detour", 0.25, branch => branch.Room("Gallery", RouteNodeRole.Treasure))
            .Room("Hybrid")
            .Exit("Exit"));

        // Ordinary stock enemies, checked against the explicitly supplied planning catalog.
        biome.AddEnemy("Zombie", quantityFactor: 1, minCombatRoomsBefore: 1);
        biome.AddEnemy("Archer", quantityFactor: 1, minCombatRoomsBefore: 0, minDifficulty: 0, maxDifficulty: 2);

        // Planning-only per-room enemy pool (the native level row keeps the stock AddEnemy rules).
        biome.AddRoomEnemyPool(new RoomEnemyPoolRule("courtyard-archers",
        [
            new EnemyPoolEntry("Archer", Weight: 1, MinDifficulty: 0, MaxDifficulty: 2,
                Surface: EnemySurface.Flying, Companions: [new EnemyCompanion("Zombie", 0, 1)]),
        ], Rooms: ["Courtyard"], MinDifficulty: 0, MaxDifficulty: 2, MinPopulation: 1, MaxPopulation: 1));

        // Readable notices (Entrance floor, Climb tower top, garden plaque on the Courtyard floor).
        biome.AddText(NoticeId, "Conservatory Notice",
            "The glass has long since gone, but the lamps still burn along the old garden walk. Someone keeps them lit.");
        biome.AddText(UpperNoticeId, "Upper Landing",
            "From up here the whole conservatory is visible: stairs, a bridge of old planks and a lift that still answers its plates.");
        biome.AddText(GardenPlaqueId, "Garden Plaque",
            "The beds are gone, but the ferns still push up through the old stone every spring.");

        // Sprite definitions (original placeholder artwork in assets/).
        biome.AddPicture("lamp", "assets/lamp.png");
        biome.AddPicture("glow", "assets/glow.png");
        biome.AddPicture("banner", "assets/banner.png");
        biome.AddMoving("flame", "assets/flame.png", frameWidth: 12, frameHeight: 16, steps: 8, across: 8, perSecond: 10);
        biome.AddDrop("mote", "assets/mote.png");

        // Parallax layers behind the hero: mid, then near (the far layer is Background).
        biome.AddBackgroundLayer("assets/background-mid.png", rateX: 0.12, rateY: 0.035, ground: 300, at: 0.86);
        biome.AddBackgroundLayer("assets/background-near.png", rateX: 0.18, rateY: 0.05, ground: 300, at: 0.92);

        // Decorations. The lamp is 24 x 72 px and stands on floor rows 20 / 28.
        biome
            .PlacePicture("Entrance", "glow", 284, 356, alpha: 0.8, pulse: 0.12)
            .PlacePictureOnFloor("Entrance", "lamp", column: 14, floorRow: 20)
            .PlaceMoving("Entrance", "flame", 342, 412)
            .PlacePicture("Exit", "glow", 764, 356, alpha: 0.8, pulse: 0.12)
            .PlacePictureOnFloor("Exit", "lamp", column: 34, floorRow: 20)
            .PlaceMoving("Exit", "flame", 822, 412)
            .PlacePicture("Hall", "banner", 480, 216)
            .PlacePictureOnFloor("Lift", "banner", column: 38, floorRow: 20)
            .PlacePicture("Climb", "glow", 164, 644, alpha: 0.8, pulse: 0.12)
            .PlacePictureOnFloor("Climb", "lamp", column: 9, floorRow: 32)
            .PlaceMoving("Climb", "flame", 222, 700)
            .PlaceDrop("Courtyard", "mote", centerX: 28 * 24, y: 4 * 24, wide: 32 * 24, fall: 12 * 24, count: 14, seconds: 8)
            .PlaceDrop("Hall", "mote", centerX: 28 * 24, y: 9 * 24, wide: 44 * 24, fall: 10 * 24, count: 16, seconds: 9)
            .PlaceDrop("Gallery", "mote", centerX: 40 * 24, y: 4 * 24, wide: 30 * 24, fall: 12 * 24, count: 12, seconds: 10)
            .PlaceDrop("Bridge", "mote", centerX: 26 * 24, y: 4 * 24, wide: 24 * 24, fall: 12 * 24, count: 11, seconds: 9.5);

        // ---- custom terrain materials and tiles (visual overlays; native collision is unchanged) ----
        biome.AddMaterial("woodPlatform", new TerrainMaterial
        {
            Textures = ["assets/tile_wood.png"],
            Collision = TileCollision.OneWay,
            Role = TileRole.Platform,
            Size = 48,
        });
        biome.AddTile("gardenStone", new TileDefinition
        {
            Texture = "assets/tile_stone.png",
            Variants = ["assets/tile_stone_alt.png"],
            AutoSelectEdges = true,
            Collision = TileCollision.Solid,
            Role = TileRole.Solid,
            Size = 48,
        });
        biome.AddTile("backBrick", new TileDefinition
        {
            Texture = "assets/tile_back.png",
            Collision = TileCollision.None,
            Role = TileRole.Background,
            Size = 48,
        });
        biome.AddTile("vine", new TileDefinition
        {
            Texture = "assets/tile_vine.png",
            Collision = TileCollision.None,
            Role = TileRole.Foreground,
            Size = 48,
        });
        biome
            .PaintMaterial("Courtyard", "woodPlatform", 12, 16, 9, 1)
            .PaintMaterial("Courtyard", "woodPlatform", 30, 16, 9, 1)
            .PaintTile("Courtyard", "gardenStone", 0, 20, 56, 1)
            .PaintTile("Hall", "backBrick", 0, 9, 4, 4)
            .PaintTile("Gallery", "vine", 2, 14, 2, 4);

        // ---- native hazards: explicit on Courtyard/Exit, procedural rule on Gallery ----
        biome.AddHazard("Courtyard", HazardType.Spikes, x: 13, y: 19, width: 4);
        biome.AddHazard("Exit", HazardType.LightningWall, x: 30, y: 19);
        biome.AddHazardRule(new HazardRule
        {
            Room = "Gallery",
            Type = HazardType.Spikes,
            Surfaces = HazardSurface.Floor,
            MinCount = 1,
            MaxCount = 2,
            MinSpacing = 2,
            MinWidth = 2,
            MaxWidth = 3,
            Mandatory = true,
            Bounds = new HazardRegion(10, 18, 40, 4),
        });

        // ---- reusable decorations, glow lights, weighted variants and an interactive notice ----
        biome.AddDecoration("lantern", new DecorationDefinition
        {
            Variants = [new DecorationVariant("assets/lamp.png")],
            Depth = "room",
            Tint = "#FFE8C0",
            Light = new DecorationLight("assets/glow.png", Alpha: 0.55, Pulse: 0.12, Radius: 96, OffsetY: -40, Depth: "room"),
        });
        biome.AddDecoration("fern", new DecorationDefinition
        {
            Variants =
            [
                new DecorationVariant("assets/fern.png", 3),
                new DecorationVariant("assets/fern_gold.png", 1),
            ],
            Depth = "room",
        });
        biome.AddObjectType(DecorationObjectType.Examinable("garden_plaque", GardenPlaqueId));
        biome.AddDecoration("plaque", new DecorationDefinition
        {
            Variants = [new DecorationVariant("assets/banner.png")],
            Scale = 0.75,
            Depth = "room",
        });
        biome
            .AddDecorationRule(new DecorationRule
            {
                Name = "courtyard_lanterns",
                Decoration = "lantern",
                Rooms = ["Courtyard"],
                Anchors = DecorationAnchors.Floor | DecorationAnchors.Platform,
                MaxPerRoom = 2,
                SpacingCells = 3,
            })
            .AddDecorationRule(new DecorationRule
            {
                Name = "gallery_ferns",
                Decoration = "fern",
                Rooms = ["Gallery"],
                Anchors = DecorationAnchors.Floor | DecorationAnchors.Platform,
                MaxPerRoom = 2,
                SpacingCells = 3,
            })
            .AddDecorationRule(new DecorationRule
            {
                Name = "entrance_plaque",
                Decoration = "plaque",
                Rooms = ["Entrance"],
                Anchors = DecorationAnchors.Floor,
                ObjectType = "garden_plaque",
                MaxPerRoom = 1,
                EntranceMargin = 1,
                MarkerMargin = 1,
            });

        // ---- atmosphere: outdoor rain, ambient tint and two local warm lights ----
        biome.AddAtmosphere(new RainAtmosphere
        {
            Name = "conservatory_rain",
            Rooms = ["Courtyard", "Gallery", "Bridge", "Exit"],
            Zone = AtmosphereZone.Outdoors,
            Intensity = 0.45,
            Wind = 0.35,
            Speed = 1.1,
            HeightStart = 0.0,
            HeightEnd = 1.0,
            HeightFade = 0.12,
            TransitionSeconds = 1.2,
            AmbientColor = "#24343C",
            AmbientAlpha = 0.12,
            Lights =
            [
                new AtmosphereLight { Room = "Entrance", X = 348, Y = 444, Radius = 96, Color = "#FFE0A0", Alpha = 0.65, Pulse = 0.12, Depth = "room" },
                new AtmosphereLight { Room = "Exit", X = 828, Y = 444, Radius = 96, Color = "#FFE0A0", Alpha = 0.65, Pulse = 0.12, Depth = "room" },
            ],
        });

        // ---- rewards with sensible defaults plus one explicit chest room placement ----
        biome.ConfigureRewards(options =>
        {
            options.AddReward(RewardKind.Chest, "Hall");
            options.AddRule(RewardKind.Food, minCount: 1, maxCount: 2, rooms: ["Exit"]);
        });

        return biome;
    }
}
