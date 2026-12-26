using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Game;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

public static class AtmosphereTests
{
    private static string IndoorRoomJson()
    {
        const int width = 20, height = 16;
        var rows = new List<string>();
        for (int y = 0; y < height; y++)
            rows.Add(y == 0 || y >= 8 ? new string('#', width) : new string('.', width));
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["width"] = width, ["height"] = height, ["west"] = 8, ["east"] = 8,
            ["rows"] = rows, ["mass"] = new[] { 2, 8 }, ["indoors"] = new[] { new[] { 2, 1, 8, 6 } },
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static (string OutDir, BiomePlan Plan) BuildPlan(TestProject p, Biome biome, TempDir temp, string name = "build")
    {
        var report = biome.Validate(p.Root);
        Check.True(report.IsValid, "validation failed:\n" + report.Format());
        string outDir = Path.Combine(temp.Path, name);
        var result = BiomeCompiler.Build(biome, p.Root, outDir, new BiomeBuildOptions { UseGameTools = false });
        Check.True(result.Success, "offline build failed:\n" + result.Report.Format());
        dc.hxd.Loader.Root = Path.Combine(outDir, "plan");
        using var stream = File.OpenRead(Path.Combine(outDir, "plan", "biome-plan.json"));
        return (outDir, BiomePlan.Parse(stream));
    }

    private static (dc.pr.Level Level, List<PlacedRoom> Rooms) MakeLevel(BiomePlan plan)
    {
        var level = new dc.pr.Level();
        var rooms = new List<PlacedRoom>();
        int x = 20, y = 100;
        foreach (var (id, roomPlan) in plan.Rooms)
        {
            var room = new dc.level.Room { x = x, y = y, wid = roomPlan.Width, hei = roomPlan.Height, tplName = id };
            for (int i = 0; i < roomPlan.Collision.Length; i++)
                if (roomPlan.Collision[i] != 0)
                    level.map.collisions.Values[room.x + i % roomPlan.Width + (room.y + i / roomPlan.Width) * level.map.wid] = roomPlan.Collision[i] switch
                    {
                        1 => 3, 2 => 11, 6 => 512, 7 => 1536, _ => 16,
                    };
            foreach (int i in roomPlan.Loose)
                level.map.collisions.Values[room.x + i % roomPlan.Width + (room.y + i / roomPlan.Width) * level.map.wid] = 3;
            rooms.Add(new PlacedRoom(id, room, roomPlan));
            x += roomPlan.Width + 4;
        }
        return (level, rooms);
    }

    private static (double X, double Y) Middle(PlacedRoom room) =>
        (room.Room.x * 24 + room.Plan!.Width * 12.0, room.Room.y * 24 + room.Plan!.Height * 12.0);

    private static void Collect(dc.h2d.Object node, string suffix, List<dc.h2d.Bitmap> output)
    {
        if (!node.visible) return;
        foreach (var child in node.Children)
        {
            if (child is dc.h2d.Bitmap bitmap && bitmap.visible && bitmap.tile.File.EndsWith(suffix, StringComparison.Ordinal))
                output.Add(bitmap);
            Collect(child, suffix, output);
        }
    }

    private static List<dc.h2d.Bitmap> VisibleBitmaps(dc.pr.Level level, string suffix)
    {
        var output = new List<dc.h2d.Bitmap>();
        foreach (var root in level.scroller.Children) Collect(root, suffix, output);
        return output;
    }

    private static Biome GameBiome(TestProject p)
    {
        var biome = p.MinimalBiome();
        // Match the test assembly's embedded BiomeProfile so BiomePlan.Parse accepts the plan.
        biome.RoomPrefix = BiomeProfile.Current.RoomPrefix;
        biome.PicturesFolder = BiomeProfile.Current.Pictures;
        return biome;
    }

    private static void WriteOgg(TestProject p, string relative)
    {
        byte[] bytes = [.. "OggS"u8, 0, 2, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4];
        p.WriteBytes(relative, bytes);
    }

    private static byte[] OggBytes => [.. "OggS"u8, 0, 2, 0, 0, 0, 0, 0, 0, 9, 8, 7, 6];

    private static ValidationReport ValidateAtmosphere(TestProject p, Action<Biome> add, Action<TestProject>? setup = null)
    {
        setup?.Invoke(p);
        var biome = GameBiome(p);
        add(biome);
        return biome.Validate(p.Root);
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("atmosphere: rain, snow, dust, fog and mist validate, compile deterministically and emit plan metadata", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = GameBiome(p);
            biome.AddAtmosphere(new RainAtmosphere
            {
                Name = "rain", Rooms = ["A"], Intensity = 0.5, Wind = 0.3, Speed = 1.2,
                AmbientColor = "#112233", AmbientAlpha = 0.25,
                Lights = [new AtmosphereLight { Room = "A", X = 100, Y = 100, Radius = 128, Color = "#FFE0A0", Alpha = 0.8, Pulse = 0.15, Depth = "room" }],
            });
            biome.AddAtmosphere(new SnowAtmosphere { Name = "snow", Rooms = ["B"], Intensity = 0.5, Wind = -0.4 });
            biome.AddAtmosphere(new DustAtmosphere { Name = "dust", Rooms = ["A", "B"], Zone = AtmosphereZone.Outdoors, Intensity = 0.5 });
            biome.AddAtmosphere(new FogAtmosphere { Name = "fog", Rooms = ["C"], Zone = AtmosphereZone.Outdoors, Intensity = 0.5 });
            biome.AddAtmosphere(new MistAtmosphere { Name = "mist", Rooms = ["A"], Intensity = 0.5, HeightStart = 0.4, HeightEnd = 1, HeightFade = 0.2 });
            Fixtures.Clean(biome.Validate(p.Root));

            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid && first.Files is not null, "first build valid");
            Check.SequenceEqual(first.Files!.Keys.Order(StringComparer.Ordinal), second.Files!.Keys.Order(StringComparer.Ordinal), "same file set");
            foreach (var (file, bytes) in first.Files)
                Check.SequenceEqual(bytes, second.Files[file], "deterministic " + file);

            using var planDoc = JsonDocument.Parse(first.Files["plan/biome-plan.json"]);
            var atmosphere = planDoc.RootElement.GetProperty("extensions").GetProperty("atmosphere");
            Check.Equal("bf-atmosphere/1", atmosphere.GetProperty("schema").GetString());
            Check.Equal("scene", atmosphere.GetProperty("runtime").GetString());
            Check.Equal(5, atmosphere.GetProperty("definitions").GetArrayLength());
            var defs = atmosphere.GetProperty("definitions").EnumerateArray().ToArray();
            Check.SequenceEqual(["rain", "snow", "dust", "fog", "mist"], defs.Select(d => d.GetProperty("name").GetString()!), "definition order");
            Check.SequenceEqual(["Rain", "Snow", "Dust", "Fog", "Mist"], defs.Select(d => d.GetProperty("kind").GetString()!), "kinds");
            Check.Equal(32, defs[0].GetProperty("particleCount").GetInt32(), "rain particle count");
            Check.Equal(27, defs[1].GetProperty("particleCount").GetInt32(), "snow particle count");
            Check.Equal(18, defs[2].GetProperty("particleCount").GetInt32(), "dust particle count");
            Check.Equal(6, defs[3].GetProperty("particleCount").GetInt32(), "fog particle count");
            Check.Equal(9, defs[4].GetProperty("particleCount").GetInt32(), "mist particle count");
            Check.Equal("biomes/examplebiome/atmo-rain.png", defs[0].GetProperty("sprite").GetString());
            Check.Equal("biomes/examplebiome/atmo-rain-tint.png", defs[0].GetProperty("ambientSprite").GetString());
            Check.Equal(0.22, defs[3].GetProperty("opacity").GetDouble(), "fog opacity");
            Check.Equal(3.0, defs[3].GetProperty("scale").GetDouble(), "fog scale");
            Check.Equal("BF_ExampleBiome_A", defs[0].GetProperty("rooms")[0].GetString());
            Check.Equal(0, atmosphere.GetProperty("rooms").GetProperty("BF_ExampleBiome_A").GetProperty("indoors").GetArrayLength());

            foreach (string file in new[]
                     {
                         "plan/biomes/examplebiome/atmo-rain.png", "plan/biomes/examplebiome/atmo-snow.png", "plan/biomes/examplebiome/atmo-dust.png",
                         "plan/biomes/examplebiome/atmo-fog.png", "plan/biomes/examplebiome/atmo-mist.png", "plan/biomes/examplebiome/atmo-rain-tint.png",
                         "plan/biomes/examplebiome/atmo-glow-ffe0a0.png",
                     })
                Check.True(first.Files.ContainsKey(file), "missing asset " + file);
            var rainSprite = PngImage.Decode(first.Files["plan/biomes/examplebiome/atmo-rain.png"]);
            Check.Equal(2, rainSprite.Width, "rain sprite width");
            Check.Equal(8, rainSprite.Height, "rain sprite height");
            var fogSprite = PngImage.Decode(first.Files["plan/biomes/examplebiome/atmo-fog.png"]);
            Check.Equal(32, fogSprite.Width, "fog sprite width");
            Check.Equal(16, fogSprite.Height, "fog sprite height");

            using var planDoc2 = JsonDocument.Parse(first.Files["plan/biome-plan.json"]);
            var roomA = planDoc2.RootElement.GetProperty("rooms").GetProperty("BF_ExampleBiome_A");
            var glow = roomA.GetProperty("pictures").EnumerateArray().Single(p => p.GetProperty("file").GetString()!.EndsWith("atmo-glow-ffe0a0.png", StringComparison.Ordinal));
            Check.Equal(68, glow.GetProperty("x").GetInt32(), "glow x");
            Check.Equal(68, glow.GetProperty("y").GetInt32(), "glow y");
            Check.Equal(64, glow.GetProperty("width").GetInt32(), "glow width");
            Check.Equal(4.0, glow.GetProperty("size").GetDouble(), "glow size");
            Check.Equal(0.8, glow.GetProperty("alpha").GetDouble(), "glow alpha");
            Check.Equal(0.15, glow.GetProperty("pulse").GetDouble(), "glow pulse");
            Check.Equal("room", glow.GetProperty("depth").GetString());

            using var generationDoc = JsonDocument.Parse(first.Files["generation.json"]);
            var gen = generationDoc.RootElement.GetProperty("extensions").GetProperty("atmosphere");
            Check.Equal(5, gen.GetProperty("definitions").GetArrayLength());
            Check.Equal(92, gen.GetProperty("totalParticles").GetInt32());
            Check.Equal(1, gen.GetProperty("lights").GetInt32());
            Check.False(gen.GetProperty("ambientNativePlayback").GetBoolean(), "ambient not natively played");

            // The plan parser understands the extension and its raw payload stays valid.
            using var stream = new MemoryStream(first.Files["plan/biome-plan.json"]);
            var parsed = BiomePlan.Parse(stream);
            Check.True(parsed.Atmosphere is not null && parsed.Atmosphere.Definitions.Length == 5, "parsed atmosphere extension");
            Check.Equal("Rain", parsed.Atmosphere!.Definitions[0].Kind);
            Check.Equal(0.25, parsed.Atmosphere.Definitions[0].AmbientAlpha);
        });

        runner.Case("atmosphere: custom sprites, music staging and ambient sound extension cues are packaged honestly", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            p.WritePng("assets/particles.png", 4, 4, (200, 120, 40, 255));
            p.WriteBytes("audio/intro.ogg", OggBytes);
            p.WriteBytes("assets/loop.ogg", OggBytes);
            p.WriteBytes("audio/wind.ogg", OggBytes);
            var biome = GameBiome(p);
            biome.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "custom", Kind = AtmosphereKind.Rain, Rooms = ["A"], Intensity = 0.1, Sprite = "assets/particles.png",
                MusicIntro = "audio/intro.ogg", MusicLoop = "assets/loop.ogg",
                AmbientSounds = [new AmbientSoundDefinition { Name = "wind", File = "audio/wind.ogg", Room = "A", Volume = 0.4, Loop = true }],
            });
            Check.Equal("music/testbiome/intro-intro.ogg", biome.MusicIntro, "music intro staged path");
            Check.Equal("music/testbiome/loop-loop.ogg", biome.MusicLoop, "music loop staged path");
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(0, report.WarningCount, "no ambient extension-only warning: " + report.Format());

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, "compiled");
            var files = compiled.Files!;
            Check.SequenceEqual(File.ReadAllBytes(Path.Combine(p.Root, "assets/particles.png")), files["plan/biomes/examplebiome/atmo-custom.png"], "custom sprite copied");
            Check.SequenceEqual(OggBytes, files["plan/music/testbiome/intro-intro.ogg"], "intro packaged");
            Check.SequenceEqual(OggBytes, files["plan/music/testbiome/loop-loop.ogg"], "loop packaged");
            Check.SequenceEqual(OggBytes, files["plan/music/testbiome/ambient-custom-wind.ogg"], "ambient packaged");
            using var level = JsonDocument.Parse(files["mods/playable/level.json"]);
            Check.Equal("music/testbiome/intro-intro.ogg", level.RootElement.GetProperty("props").GetProperty("musicIntro").GetString());
            Check.Equal("music/testbiome/loop-loop.ogg", level.RootElement.GetProperty("props").GetProperty("musicLoop").GetString());

            using var plan = JsonDocument.Parse(files["plan/biome-plan.json"]);
            var def = plan.RootElement.GetProperty("extensions").GetProperty("atmosphere").GetProperty("definitions")[0];
            Check.Equal(4, def.GetProperty("spriteWidth").GetInt32());
            Check.Equal(4, def.GetProperty("spriteHeight").GetInt32());
            Check.Equal(13, def.GetProperty("particleCount").GetInt32(), "rain count at intensity 0.1");
            var audio = def.GetProperty("audio");
            Check.True(audio.GetProperty("musicPackaged").GetBoolean(), "musicPackaged");
            Check.True(audio.GetProperty("ambientNativePlayback").GetBoolean(), "ambientNativePlayback true");
            Check.True(audio.GetProperty("ambientExtensionPoint").GetBoolean(), "ambientExtensionPoint true");
            var cue = audio.GetProperty("ambientSounds")[0];
            Check.Equal("music/testbiome/ambient-custom-wind.ogg", cue.GetProperty("file").GetString());
            Check.Equal("audio/wind.ogg", cue.GetProperty("source").GetString());
            Check.Equal("BF_ExampleBiome_A", cue.GetProperty("room").GetString());
            Check.SequenceEqual(new[] { "BF_ExampleBiome_A" }, cue.GetProperty("rooms").EnumerateArray().Select(v => v.GetString()!), "cue rooms");
            Check.True(cue.GetProperty("nativePlayback").GetBoolean(), "cue nativePlayback true");
            Check.Equal(0.4, cue.GetProperty("volume").GetDouble());
        });

        runner.Case("atmosphere: validation rejects invalid definitions, rooms, sprites, lights, audio and limits", () =>
        {
            using var p = new TestProject();
            ValidationReport V(Action<Biome> add, Action<TestProject>? setup = null) => ValidateAtmosphere(p, add, setup);

            foreach (var bad in new[]
                     {
                         new AtmosphereDefinition { Name = "bad", Kind = (AtmosphereKind)99 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, Intensity = 0 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, Intensity = 1.1 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, Wind = 1.5 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, Speed = 0 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, HeightStart = 0.8, HeightEnd = 0.2 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, HeightFade = 0.6 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, TransitionSeconds = 11 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, Zone = (AtmosphereZone)9 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, AmbientColor = "#112233" },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, AmbientAlpha = 0.4 },
                         new AtmosphereDefinition { Name = "bad", Kind = AtmosphereKind.Rain, AmbientColor = "nothex", AmbientAlpha = 0.4 },
                         new AtmosphereDefinition { Name = "bad name!", Kind = AtmosphereKind.Rain },
                     })
            {
                var r = V(b => b.AddAtmosphere(bad));
                Check.True(r.Issues.Any(i => i.Code == AtmosphereCodes.InvalidDefinition && i.Severity == IssueSeverity.Error), "invalid definition rejected:\n" + r.Format());
            }
            Fixtures.HasError(V(b => { b.AddAtmosphere(new AtmosphereDefinition { Name = "same" }); b.AddAtmosphere(new AtmosphereDefinition { Name = "same" }); }), AtmosphereCodes.Conflict);
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Rooms = ["Missing"] })), AtmosphereCodes.UnknownRoom, "Missing");
            Fixtures.HasError(V(b =>
            {
                for (int i = 0; i < 9; i++) b.AddAtmosphere(new RainAtmosphere { Name = "r" + i, Intensity = 0.05 });
            }), AtmosphereCodes.LimitExceeded);
            Fixtures.HasError(V(b =>
            {
                for (int i = 0; i < 30; i++) b.AddAtmosphere(new RainAtmosphere { Name = "r" + i, Intensity = 1 });
            }), AtmosphereCodes.LimitExceeded, "particles");

            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "s", Sprite = "assets/missing.png" })), AtmosphereCodes.InvalidSprite);
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "s", Sprite = "assets/bg.jpg" }), t => t.WriteText("assets/bg.jpg", "x")), AtmosphereCodes.InvalidSprite, ".png");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "s", Sprite = "../outside.png" })), AtmosphereCodes.InvalidSprite);
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "s", Sprite = "assets/big.png" }), t => t.WritePng("assets/big.png", 257, 1, (1, 2, 3, 255))), AtmosphereCodes.InvalidSprite, "257");

            AtmosphereLight Light(Action<AtmosphereLight>? _ = null) => new() { Room = "A", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" };
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "Nope", X = 1, Y = 1 }] })), AtmosphereCodes.InvalidLight, "Nope");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 9999, Y = 1 }] })), AtmosphereCodes.InvalidLight, "inside room");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 10, Y = 10, Radius = 4 }] })), AtmosphereCodes.InvalidLight, "Radius");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 10, Y = 10, Color = "red" }] })), AtmosphereCodes.InvalidLight, "Color");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 10, Y = 10, Alpha = 0 }] })), AtmosphereCodes.InvalidLight, "Alpha");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 10, Y = 10, Pulse = 1 }] })), AtmosphereCodes.InvalidLight, "Pulse");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "l", Lights = [new AtmosphereLight { Room = "A", X = 10, Y = 10, Depth = "top" }] })), AtmosphereCodes.InvalidLight, "Depth");

            Fixtures.HasError(V(b =>
            {
                var def = new RainAtmosphere { Name = "music", MusicIntro = "audio/missing.ogg" };
                b.AddAtmosphere(def);
            }), AtmosphereCodes.InvalidAudio, "missing.ogg");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "music", MusicLoop = "audio/theme.mp3" }), t => t.WriteText("audio/theme.mp3", "OggS")), AtmosphereCodes.InvalidAudio, ".ogg");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere { Name = "music", MusicLoop = "audio/fake.ogg" }), t => t.WriteBytes("audio/fake.ogg", [1, 2, 3, 4, 5])), AtmosphereCodes.InvalidAudio, "OggS");
            Fixtures.HasError(V(b =>
            {
                b.AddAtmosphere(new RainAtmosphere { Name = "m1", MusicLoop = "audio/a.ogg" });
                b.AddAtmosphere(new RainAtmosphere { Name = "m2", MusicLoop = "audio/b.ogg" });
            }, t => { WriteOgg(t, "audio/a.ogg"); WriteOgg(t, "audio/b.ogg"); }), AtmosphereCodes.Conflict, "conflicts");
            Fixtures.HasError(V(b =>
            {
                var def = new RainAtmosphere { Name = "music", MusicLoop = "audio/a.ogg" };
                b.AddAtmosphere(def);
                b.MusicLoop = "music/default/prisonstart_loop.ogg";
            }, t => WriteOgg(t, "audio/a.ogg")), AtmosphereCodes.Conflict, "MusicLoop");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere
            {
                Name = "amb", AmbientSounds = [new AmbientSoundDefinition { Name = "a", File = "audio/missing.ogg" }],
            })), AtmosphereCodes.InvalidAudio, "missing.ogg");
            Fixtures.HasError(V(b => b.AddAtmosphere(new RainAtmosphere
            {
                Name = "amb", AmbientSounds = [new AmbientSoundDefinition { Name = "a", File = "audio/w.ogg" }, new AmbientSoundDefinition { Name = "a", File = "audio/w.ogg" }],
            }), t => WriteOgg(t, "audio/w.ogg")), AtmosphereCodes.Conflict, "more than once");

            // Two lights plus 63 placed pictures exceed the 64-picture plan limit for room A.
            Fixtures.HasError(V(b =>
            {
                b.AddPicture("p", "assets/floor.png");
                for (int i = 0; i < 63; i++) b.PlacePicture("A", "p", 0, 0);
                b.AddAtmosphere(new RainAtmosphere
                {
                    Name = "crowded",
                    Lights = [Light(), new AtmosphereLight { Room = "A", X = 200, Y = 100, Radius = 32 }],
                });
            }), AtmosphereCodes.LimitExceeded, "64");
        });

        runner.Case("atmosphere: indoor/outdoor zones, height bands and crossfades filter weather", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            p.WriteText("rooms/a.json", IndoorRoomJson());
            var biome = GameBiome(p);
            biome.AddAtmosphere(new RainAtmosphere { Name = "indoor", Rooms = ["A"], Zone = AtmosphereZone.Indoors, Intensity = 0.3, TransitionSeconds = 0 });
            biome.AddAtmosphere(new RainAtmosphere { Name = "outdoor", Rooms = ["A"], Zone = AtmosphereZone.Outdoors, Intensity = 0.3, TransitionSeconds = 0, HeightStart = 0.5, HeightEnd = 1, HeightFade = 0 });
            Fixtures.Clean(biome.Validate(p.Root));
            var (_, plan) = BuildPlan(p, biome, temp);
            Check.Equal(1, plan.Atmosphere!.Rooms["BF_ExampleBiome_A"].Indoors.Length, "indoors box in extension");
            var (level, rooms) = MakeLevel(plan);
            var room = rooms.Single(r => r.Id == "BF_ExampleBiome_A");
            double left = room.Room.x * 24, top = room.Room.y * 24;
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();

            // Inside the indoors box (cells x 2..8, y 1..6): only the Indoors layer shows.
            double indoorX = left + 5 * 24, indoorY = top + 3 * 24;
            scene.Update(indoorX, indoorY, 320, 160, 1.0);
            Check.True(VisibleBitmaps(level, "/atmo-indoor.png").Count > 0, "indoor rain visible in indoor zone");
            Check.Equal(0, VisibleBitmaps(level, "/atmo-outdoor.png").Count, "outdoor layer hidden indoors");

            // Outside the box in the lower half of the room: only the Outdoors layer shows.
            double outdoorX = left + 1 * 24, outdoorY = top + 8 * 24;
            scene.Update(outdoorX, outdoorY, 320, 160, 2.0);
            Check.Equal(0, VisibleBitmaps(level, "/atmo-indoor.png").Count, "indoor rain hidden outdoors");
            Check.True(VisibleBitmaps(level, "/atmo-outdoor.png").Count > 0, "outdoor rain visible in lower half");

            // Upper half is outside the Outdoors layer's height band [0.5, 1] with no fade.
            double upperX = left + 1 * 24, upperY = top + 3 * 24;
            scene.Update(upperX, upperY, 320, 160, 3.0);
            Check.Equal(0, VisibleBitmaps(level, "/atmo-outdoor.png").Count, "height band hides outdoor rain above 0.5");
            scene.Dispose();

            // Crossfade: entering the outdoor zone fades in over TransitionSeconds and leaving fades out.
            var fadeBiome = GameBiome(p);
            fadeBiome.AddAtmosphere(new RainAtmosphere { Name = "fade", Rooms = ["A"], Zone = AtmosphereZone.Outdoors, Intensity = 0.3, TransitionSeconds = 2.0 });
            var (_, fadePlan) = BuildPlan(p, fadeBiome, temp, "fade");
            var (fadeLevel, fadeRooms) = MakeLevel(fadePlan);
            var fadeScene = new Scene(fadeLevel, [.. fadeRooms], fadePlan);
            fadeScene.Build();
            var fadeRoom = fadeRooms.Single(r => r.Id == "BF_ExampleBiome_A");
            double fleft = fadeRoom.Room.x * 24, ftop = fadeRoom.Room.y * 24;
            fadeScene.Update(fleft + 5 * 24, ftop + 3 * 24, 320, 160, 0);
            Check.Equal(0, VisibleBitmaps(fadeLevel, "/atmo-fade.png").Count, "starts hidden indoors");
            fadeScene.Update(fleft + 1 * 24, ftop + 8 * 24, 320, 160, 1.0);
            double alpha1 = MaxAlpha(VisibleBitmaps(fadeLevel, "/atmo-fade.png"));
            fadeScene.Update(fleft + 1 * 24, ftop + 8 * 24, 320, 160, 2.0);
            double alpha2 = MaxAlpha(VisibleBitmaps(fadeLevel, "/atmo-fade.png"));
            fadeScene.Update(fleft + 1 * 24, ftop + 8 * 24, 320, 160, 4.0);
            double alpha3 = MaxAlpha(VisibleBitmaps(fadeLevel, "/atmo-fade.png"));
            Check.True(alpha1 > 0 && alpha1 < alpha2 && alpha2 < alpha3, $"crossfade increases ({alpha1}, {alpha2}, {alpha3})");
            fadeScene.Update(fleft + 5 * 24, ftop + 3 * 24, 320, 160, 5.0);
            double left1 = MaxAlpha(VisibleBitmaps(fadeLevel, "/atmo-fade.png"));
            fadeScene.Update(fleft + 5 * 24, ftop + 3 * 24, 320, 160, 6.0);
            double left2 = MaxAlpha(VisibleBitmaps(fadeLevel, "/atmo-fade.png"));
            Check.True(left1 > 0 && left2 < left1, $"crossfade fades out ({left1} -> {left2})");
            fadeScene.Update(fleft + 5 * 24, ftop + 3 * 24, 320, 160, 10.0);
            Check.Equal(0, VisibleBitmaps(fadeLevel, "/atmo-fade.png").Count, "fully hidden after fade out");
            fadeScene.Dispose();

            // Height fade gives a partial weight just outside the band.
            var softBiome = GameBiome(p);
            softBiome.AddAtmosphere(new RainAtmosphere { Name = "soft", Rooms = ["A"], Zone = AtmosphereZone.Outdoors, Intensity = 0.8, TransitionSeconds = 0, HeightStart = 0.5, HeightEnd = 1, HeightFade = 0.2 });
            var (_, softPlan) = BuildPlan(p, softBiome, temp, "soft");
            var (softLevel, softRooms) = MakeLevel(softPlan);
            var softScene = new Scene(softLevel, [.. softRooms], softPlan);
            softScene.Build();
            var softRoom = softRooms.Single(r => r.Id == "BF_ExampleBiome_A");
            double sleft = softRoom.Room.x * 24, stop = softRoom.Room.y * 24;
            softScene.Update(sleft + 1 * 24, stop + 8 * 24, 320, 160, 1);
            double inBand = MaxAlpha(VisibleBitmaps(softLevel, "/atmo-soft.png"));
            softScene.Update(sleft + 1 * 24, stop + 0.5 * 16 * 24 - 0.1 * 16 * 24, 320, 160, 2);
            double halfFade = MaxAlpha(VisibleBitmaps(softLevel, "/atmo-soft.png"));
            Check.True(halfFade > 0 && halfFade < inBand, $"height fade partial ({inBand} vs {halfFade})");
            softScene.Dispose();
        });

        runner.Case("atmosphere: wind moves particles, tint covers the view and glow lights pulse via plan pictures", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = GameBiome(p);
            biome.AddAtmosphere(new RainAtmosphere { Name = "east", Rooms = ["A"], Intensity = 0.4, Wind = 1, Speed = 1, TransitionSeconds = 0 });
            biome.AddAtmosphere(new RainAtmosphere { Name = "west", Rooms = ["A"], Intensity = 0.4, Wind = -1, Speed = 1, TransitionSeconds = 0 });
            biome.AddAtmosphere(new RainAtmosphere
            {
                Name = "tint", Rooms = ["A"], Intensity = 0.1, TransitionSeconds = 0, AmbientColor = "#3366CC", AmbientAlpha = 0.5,
                Lights = [new AtmosphereLight { Room = "A", X = 240, Y = 192, Radius = 64, Color = "#FFE0A0", Alpha = 0.8, Pulse = 0.2, Depth = "room" }],
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var (_, plan) = BuildPlan(p, biome, temp);
            var (level, rooms) = MakeLevel(plan);
            var room = rooms.Single(r => r.Id == "BF_ExampleBiome_A");
            var (cx, cy) = Middle(room);
            const double W = 1600, H = 700;
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();

            scene.Update(cx, cy, W, H, 10.0);
            var eastBefore = VisibleBitmaps(level, "/atmo-east.png").Select(b => (Bitmap: b, X: b.x)).ToArray();
            var westBefore = VisibleBitmaps(level, "/atmo-west.png").Select(b => (Bitmap: b, X: b.x)).ToArray();
            Check.True(eastBefore.Length > 4 && westBefore.Length > 4, "particles visible");
            scene.Update(cx, cy, W, H, 10.5);
            int eastRight = 0, eastLeft = 0, westRight = 0, westLeft = 0;
            foreach (var (bitmap, x) in eastBefore)
            {
                if (!bitmap.visible) continue;
                if (bitmap.x > x) eastRight++;
                else if (bitmap.x < x) eastLeft++;
            }
            foreach (var (bitmap, x) in westBefore)
            {
                if (!bitmap.visible) continue;
                if (bitmap.x > x) westRight++;
                else if (bitmap.x < x) westLeft++;
            }
            Check.True(eastRight > eastLeft && eastRight > eastBefore.Length / 2, $"positive wind moves right ({eastRight} right, {eastLeft} left)");
            Check.True(westLeft > westRight && westLeft > westBefore.Length / 2, $"negative wind moves left ({westLeft} left, {westRight} right)");

            var tint = VisibleBitmaps(level, "/atmo-tint-tint.png").Single();
            Check.True(Math.Abs(tint.alpha - 0.5) < 0.01, $"tint alpha {tint.alpha}");
            Check.True(tint.scaleX * 8 >= W && tint.scaleY * 8 >= H, "tint covers view");

            var light = VisibleBitmaps(level, "/atmo-glow-ffe0a0.png").Single();
            var alphas = new HashSet<double>();
            for (int i = 0; i < 60; i++)
            {
                scene.Update(cx, cy, W, H, 11 + i / 20.0);
                alphas.Add(light.alpha);
            }
            Check.True(alphas.Count > 8, "pulsing light changes alpha");
            Check.True(alphas.All(a => a is > 0 and <= 1), "pulse stays bounded");
            scene.Dispose();
        });

        runner.Case("atmosphere: moving background layers coexist with weather and keep parallax placement", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            p.WritePng("assets/layer-mid.png", 64, 64, (30, 80, 120, 255));
            var biome = GameBiome(p);
            biome.AddBackgroundLayer("assets/layer-mid.png", rateX: 0.2, rateY: 0.05, ground: 48, at: 0.9, drift: 0);
            biome.AddAtmosphere(new SnowAtmosphere { Name = "snow-layer", Rooms = ["A"], Intensity = 0.4, TransitionSeconds = 0 });
            Fixtures.Clean(biome.Validate(p.Root));
            var (_, plan) = BuildPlan(p, biome, temp);
            Check.Equal(2, plan.Layers.Length, "background layer + added layer");
            Check.Equal(0.2, plan.Layers[1].RateX, "layer rateX preserved in plan");
            var (level, rooms) = MakeLevel(plan);
            var room = rooms.Single(r => r.Id == "BF_ExampleBiome_A");
            var (cx, cy) = Middle(room);
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();
            scene.Update(cx, cy, 640, 361, 5);
            var before = VisibleBitmaps(level, "/bg-1-layer-mid.png");
            Check.True(before.Count > 0, "background layer visible");
            double leftBefore = before.Min(b => b.x);
            Check.True(VisibleBitmaps(level, "/atmo-snow-layer.png").Count > 0, "weather draws alongside layers");
            scene.Update(cx + 10, cy, 640, 361, 5);
            double leftAfter = VisibleBitmaps(level, "/bg-1-layer-mid.png").Min(b => b.x);
            Check.True(Math.Abs((leftAfter - leftBefore) - (10 - 10 * 0.2)) < 0.26, $"layer parallax shift {leftAfter - leftBefore}");
            scene.Dispose();
        });

        runner.Case("atmosphere: updates allocate nothing, unchanged frames write nothing and dispose is complete", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = GameBiome(p);
            biome.AddAtmosphere(new RainAtmosphere
            {
                Name = "perf", Rooms = ["A"], Intensity = 0.6, AmbientColor = "#203040", AmbientAlpha = 0.3,
            });
            Fixtures.Clean(biome.Validate(p.Root));
            var (_, plan) = BuildPlan(p, biome, temp);
            var (level, rooms) = MakeLevel(plan);
            var room = rooms.Single(r => r.Id == "BF_ExampleBiome_A");
            var (cx, cy) = Middle(room);
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();
            for (int i = 0; i < 30; i++) scene.Update(cx + i, cy, 640, 361, i * 0.1);
            scene.Update(cx, cy, 640, 361, 40.0);
            int writes = dc.h2d.Object.Writes;
            scene.Update(cx, cy, 640, 361, 40.0);
            Check.Equal(writes, dc.h2d.Object.Writes, "same camera/time writes nothing");
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) scene.Update(cx + (i % 20) * 2, cy, 640, 361, 41 + i * 0.1);
            Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - bytes, "atmosphere update allocates nothing");
            Check.True(scene.AtmosphereVisible > 0, "atmosphere sprites visible");

            var roots = level.scroller.Children.ToArray();
            scene.Dispose();
            scene.Dispose();
            Check.Equal(0, level.scroller.Children.Count, "all roots removed");
            Check.True(roots.All(r => r.Removed), "roots marked removed");
            int frames = scene.Frames;
            scene.Update(cx, cy, 640, 361, 99);
            Check.Equal(frames, scene.Frames, "update after dispose is a no-op");
            Check.Equal(0, scene.AtmosphereVisible, "no visible atmosphere after dispose");

            // A missing atmosphere sprite fails before native layers hide and cleans up roots.
            var brokenPlan = plan with
            {
                Atmosphere = plan.Atmosphere! with
                {
                    Definitions = [plan.Atmosphere.Definitions[0] with { Sprite = BiomeProfile.Current.Pictures + "missing-sprite.png" }],
                },
            };
            var (level2, rooms2) = MakeLevel(brokenPlan);
            var scene2 = new Scene(level2, [.. rooms2], brokenPlan);
            Check.Throws<InvalidDataException>(() => scene2.Build(), "is missing");
            Check.True(level2.lDisp.groupBackWalls.Node.visible, "native display untouched on failed build");
            scene2.Dispose();
            Check.Equal(0, level2.scroller.Children.Count, "partial roots removed after failed build");
        });

        runner.Case("atmosphere: plan extension parsing is additive, ignores unknown keys and rejects malformed payloads", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            var biome = GameBiome(p);
            biome.AddAtmosphere(new RainAtmosphere { Name = "parse", Rooms = ["A"], AmbientColor = "#102030", AmbientAlpha = 0.2 });
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Files is not null, "compiled");
            string planJson = Encoding.UTF8.GetString(compiled.Files!["plan/biome-plan.json"]);
            BiomePlan Read(string json) => BiomePlan.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)));

            var plain = Read(planJson);
            Check.True(plain.Atmosphere is not null, "atmosphere parsed");
            var root = JsonNode.Parse(planJson)!.AsObject();
            // Unknown extension keys are preserved as opaque JSON and do not disturb atmosphere parsing.
            root["extensions"]!["gameplay"] = new JsonObject { ["schema"] = "bf-gameplay/1" };
            root["extensions"]!["encounters"] = new JsonObject { ["schema"] = "bf-encounters/1" };
            root["extensions"]!["future"] = new JsonObject { ["anything"] = 1 };
            var withUnknown = Read(root.ToJsonString());
            Check.True(withUnknown.Atmosphere is not null, "atmosphere parsed alongside unknown extensions");
            Check.True(withUnknown.Extensions!.ContainsKey("gameplay") && withUnknown.Extensions.ContainsKey("future"), "unknown keys preserved");

            // Remove extensions entirely: parses as the old plan format did.
            var without = JsonNode.Parse(planJson)!.AsObject();
            without.Remove("extensions");
            var noExtensions = Read(without.ToJsonString());
            Check.True(noExtensions.Atmosphere is null && noExtensions.Extensions is null, "plan without extensions still parses");

            void Bad(string label, Action<JsonObject> mutate, string message)
            {
                var copy = JsonNode.Parse(planJson)!.AsObject();
                mutate(copy);
                Check.Throws<InvalidDataException>(() => Read(copy.ToJsonString()), message);
            }
            JsonObject Atmo(JsonObject copy) => copy["extensions"]!.AsObject()["atmosphere"]!.AsObject();
            JsonObject Def(JsonObject copy) => Atmo(copy)["definitions"]!.AsArray()[0]!.AsObject();
            Bad("schema", c => Atmo(c)["schema"] = "bf-atmosphere/0", "schema");
            Bad("kind", c => Def(c)["kind"] = "Hail", "kind");
            Bad("zone", c => Def(c)["zone"] = "Under", "zone");
            Bad("definitions empty", c => Atmo(c)["definitions"] = new JsonArray(), "1..8");
            Bad("particleCount", c => Def(c)["particleCount"] = 999, "particleCount");
            Bad("sprite path", c => Def(c)["sprite"] = "biomes/other/x.png", "pictures folder");
            Bad("sprite dims", c => Def(c)["spriteWidth"] = 0, "spriteWidth");
            Bad("ambient without sprite", c => Def(c)["ambientSprite"] = null, "ambientSprite");
            Bad("height order", c => { Def(c)["heightStart"] = 0.9; Def(c)["heightEnd"] = 0.1; }, "heightEnd");
            Bad("room unknown", c => Def(c)["rooms"] = new JsonArray("BF_Missing"), "not a plan room");
            Bad("indoor box", c => Atmo(c)["rooms"]!.AsObject()["BF_ExampleBiome_A"]!.AsObject()["indoors"] = new JsonArray(new JsonArray(0, 0, 99, 1)), "outside the room");
            Bad("light radius", c => Def(c)["lights"] = new JsonArray(new JsonObject
            {
                ["room"] = "BF_ExampleBiome_A", ["x"] = 10, ["y"] = 10, ["radius"] = 4, ["color"] = "#FFE0A0",
                ["alpha"] = 1, ["pulse"] = 0, ["depth"] = "room", ["picture"] = "biomes/examplebiome/atmo-parse.png",
            }), "radius");
            Bad("audio path", c => Def(c)["audio"]!.AsObject()["musicLoop"] = "../escape.ogg", "safe relative");
            Bad("audio type", c => Def(c)["audio"]!.AsObject()["ambientNativePlayback"] = "yes", "boolean");
            Bad("extensions not object", c => c["extensions"]!.AsObject()["atmosphere"] = new JsonArray(), "must be an object");
        });
    }

    private static double MaxAlpha(List<dc.h2d.Bitmap> bitmaps) => bitmaps.Count == 0 ? 0 : bitmaps.Max(b => b.alpha);
}
