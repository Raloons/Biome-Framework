using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Game;

namespace BiomeFramework.Tests;

public static class AtmosphereAudioTests
{
    private static Biome GameBiome(TestProject p)
    {
        var biome = p.MinimalBiome();
        biome.RoomPrefix = BiomeProfile.Current.RoomPrefix;
        biome.PicturesFolder = BiomeProfile.Current.Pictures;
        return biome;
    }

    private static Biome ProceduralBiome(TestProject p, Action<Biome> configure)
    {
        var biome = new Biome("TestBiome")
        {
            DisplayName = "Test Biome",
            FloorPattern = "assets/floor.png",
            Background = "assets/bg.png",
            EnemyCatalog = "data/enemies.json",
            RoomPrefix = BiomeProfile.Current.RoomPrefix,
            PicturesFolder = BiomeProfile.Current.Pictures,
        };
        biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = 3 });
        biome.AddPool("p", "Combat");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure(biome);
        return biome;
    }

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

    private static byte[] OggBytes => [.. "OggS"u8, 0, 2, 0, 0, 0, 0, 0, 0, 7, 6, 5, 4];

    private static void WriteOgg(TestProject p, string relative) => p.WriteBytes(relative, OggBytes);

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

    private static void PlaceHero(dc.pr.Level level, PlacedRoom room, int localX, int localY)
    {
        var hero = level.game!.hero!;
        hero.cx = room.Room.x + localX;
        hero.cy = room.Room.y + localY;
    }

    private static PlacedRoom Room(List<PlacedRoom> rooms, string id) => rooms.Single(r => r.Id == id);

    public static void Register(TestRunner runner)
    {
        runner.Case("atmosphere audio: loops start once, gate by hero room/zone, stop on leave and dispose, one-shots play on zone enter", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            p.WriteText("rooms/a.json", IndoorRoomJson());
            WriteOgg(p, "audio/wind.ogg");
            WriteOgg(p, "audio/chime.ogg");
            var biome = GameBiome(p);
            biome.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "amb",
                Rooms = ["A"],
                Intensity = 0.1,
                TransitionSeconds = 0,
                AmbientSounds =
                [
                    new AmbientSoundDefinition { Name = "wind", File = "audio/wind.ogg", Room = "A", Zone = AtmosphereZone.Outdoors, Loop = true, Volume = 0.4 },
                    new AmbientSoundDefinition { Name = "chime", File = "audio/chime.ogg", Room = "A", Zone = AtmosphereZone.Indoors, Loop = false, Volume = 0.7 },
                ],
            });
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(0, report.WarningCount, "no extension-only warning: " + report.Format());

            var (_, plan) = BuildPlan(p, biome, temp);
            var cuePlan = plan.Atmosphere!.Definitions[0].Audio;
            Check.True(cuePlan.AmbientNativePlayback, "plan ambientNativePlayback true");
            Check.SequenceEqual(["wind", "chime"], cuePlan.AmbientSounds.Select(c => c.Name), "cue order");
            Check.True(cuePlan.AmbientSounds.All(c => c.NativePlayback), "all cues nativePlayback true");
            string windPath = cuePlan.AmbientSounds[0].File;
            string chimePath = cuePlan.AmbientSounds[1].File;

            dc.hxd.Res.Class.Requested.Clear();
            var (level, rooms) = MakeLevel(plan);
            var room = Room(rooms, "BF_ExampleBiome_A");
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();
            Check.Equal(1, dc.hxd.Res.Class.Requested.Count(f => f == windPath), "loop sound loaded once at build");
            Check.Equal(1, dc.hxd.Res.Class.Requested.Count(f => f == chimePath), "one-shot sound loaded once at build");
            Check.Equal(0, level.lAudio.AmbientLoops.Count, "no loop before matching zone");
            Check.Equal(0, level.lAudio.Events.Count, "no event before matching zone");
            var (cx, cy) = Middle(room);

            // Outdoors: the loop starts, the indoor one-shot stays silent.
            PlaceHero(level, room, 1, 8);
            scene.Update(cx, cy, 320, 160, 1.0);
            Check.SequenceEqual([windPath], level.lAudio.AmbientLoops, "outdoor loop started");
            Check.Equal(0.4, level.lAudio.AmbientVolumes[0]);
            Check.Equal(0, level.lAudio.Events.Count, "indoor one-shot silent outdoors");
            int requests = dc.hxd.Res.Class.Requested.Count;

            // Steady frames neither reload sounds nor allocate nor restart active loops.
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++) scene.Update(cx, cy, 320, 160, 1.0 + i * 0.05);
            Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - bytes, "audio-gated atmosphere update allocates nothing");
            Check.Equal(1, level.lAudio.AmbientLoops.Count, "loop not restarted while active");
            Check.Equal(requests, dc.hxd.Res.Class.Requested.Count, "sounds not reloaded per frame");
            Check.Equal(0, level.lAudio.Events.Count, "one-shot not played outdoors");

            // Indoors: the loop stops cleanly and the one-shot plays exactly once.
            PlaceHero(level, room, 5, 3);
            scene.Update(cx, cy, 320, 160, 5.0);
            Check.True(level.lAudio.Channels[0].Stopped, "loop channel stopped on leaving zone");
            Check.Equal(1, level.lAudio.Channels[0].StopCalls, "stop called once");
            Check.SequenceEqual([chimePath], level.lAudio.Events, "indoor one-shot played");
            Check.Equal(0.7, level.lAudio.EventVolumes[0]);
            for (int i = 0; i < 5; i++) scene.Update(cx, cy, 320, 160, 5.1 + i * 0.1);
            Check.Equal(1, level.lAudio.Events.Count, "one-shot not retriggered while zone stays active");
            Check.Equal(1, level.lAudio.AmbientLoops.Count, "loop not restarted indoors");

            // Outside all rooms: one-shot resets; re-entering outdoors restarts the loop.
            level.game!.hero!.cx = 0;
            level.game.hero.cy = 0;
            scene.Update(cx, cy, 320, 160, 6.0);
            PlaceHero(level, room, 1, 8);
            scene.Update(cx, cy, 320, 160, 7.0);
            Check.Equal(2, level.lAudio.AmbientLoops.Count, "loop restarted on re-entering zone");
            Check.True(level.lAudio.Channels[0].Stopped, "old channel remains stopped");
            Check.Equal(1, level.lAudio.Events.Count, "one-shot does not fire on outdoor re-entry");

            // Indoors again: new one-shot plays, then dispose stops the active loop.
            PlaceHero(level, room, 5, 3);
            scene.Update(cx, cy, 320, 160, 8.0);
            Check.Equal(2, level.lAudio.Events.Count, "one-shot retriggers after leaving zone");
            Check.Equal(1, level.lAudio.Channels[0].StopCalls, "first channel stopped only once");
            Check.True(level.lAudio.Channels[1].Stopped, "second channel stopped on leaving zone");
            PlaceHero(level, room, 1, 8);
            scene.Update(cx, cy, 320, 160, 9.0);
            var active = level.lAudio.Channels[2];
            Check.False(active.Stopped, "active loop running before dispose");
            scene.Dispose();
            Check.True(active.Stopped && active.StopCalls == 1, "dispose stops active loop");
            int loops = level.lAudio.AmbientLoops.Count, events = level.lAudio.Events.Count;
            scene.Update(cx, cy, 320, 160, 10.0);
            Check.Equal(loops, level.lAudio.AmbientLoops.Count, "no loop after dispose");
            Check.Equal(events, level.lAudio.Events.Count, "no event after dispose");
        });

        runner.Case("atmosphere: generated logical rooms expand for atmosphere rooms and ambient cues; absolute-coordinate logical lights are rejected", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            WriteOgg(p, "audio/wind.ogg");
            var biome = ProceduralBiome(p, b => b.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "gen",
                Rooms = ["Combat"],
                Intensity = 0.1,
                TransitionSeconds = 0,
                AmbientSounds = [new AmbientSoundDefinition { Name = "wind", File = "audio/wind.ogg", Room = "Combat", Loop = true, Volume = 0.5 }],
            }));
            Fixtures.Clean(biome.Validate(p.Root));
            var (outDir, plan) = BuildPlan(p, biome, temp);

            string[] variants = ["BF_ExampleBiome_Combat", "BF_ExampleBiome_Combat__v1", "BF_ExampleBiome_Combat__v2"];
            var def = plan.Atmosphere!.Definitions[0];
            Check.SequenceEqual(variants, def.Rooms, "atmosphere rooms expand to every variant");
            var cue = def.Audio.AmbientSounds[0];
            Check.SequenceEqual(variants, cue.Rooms, "ambient cue expands to every variant");
            Check.Equal(variants[0], cue.Room, "legacy singular room remains primary variant id");
            Check.True(def.Audio.AmbientNativePlayback && cue.NativePlayback, "native playback flags true");

            using (var rawDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(outDir, "plan", "biome-plan.json"))))
            {
                var rawCue = rawDoc.RootElement.GetProperty("extensions").GetProperty("atmosphere")
                    .GetProperty("definitions")[0].GetProperty("audio").GetProperty("ambientSounds")[0];
                Check.SequenceEqual(variants, rawCue.GetProperty("rooms").EnumerateArray().Select(v => v.GetString()!), "plan cue rooms array");
                Check.Equal(variants[0], rawCue.GetProperty("room").GetString(), "plan cue room field");
                Check.True(rawCue.GetProperty("nativePlayback").GetBoolean(), "plan cue nativePlayback true");
            }
            using (var genDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(outDir, "generation.json"))))
            {
                var gen = genDoc.RootElement.GetProperty("extensions").GetProperty("atmosphere");
                Check.Equal(1, gen.GetProperty("ambientSounds").GetInt32());
                Check.True(gen.GetProperty("ambientNativePlayback").GetBoolean(), "generation ambientNativePlayback true");
            }

            // Runtime targets every variant, not only variant 0.
            var (level, rooms) = MakeLevel(plan);
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();
            var variant1 = Room(rooms, "BF_ExampleBiome_Combat__v1");
            var (cx, cy) = Middle(variant1);
            PlaceHero(level, variant1, variant1.Plan!.Width / 2, variant1.Plan.Height / 2);
            scene.Update(cx, cy, 320, 160, 1.0);
            Check.SequenceEqual([cue.File], level.lAudio.AmbientLoops, "loop plays in generated variant 1");
            scene.Dispose();

            // Absolute-coordinate lights on a generated logical room are rejected as ambiguous.
            using var bad = new TestProject();
            WriteOgg(bad, "audio/wind.ogg");
            var logicalLight = ProceduralBiome(bad, b => b.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "badlight",
                Rooms = ["Combat"],
                Intensity = 0.1,
                Lights = [new AtmosphereLight { Room = "Combat", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
                AmbientSounds = [new AmbientSoundDefinition { Name = "wind", File = "audio/wind.ogg", Room = "Combat" }],
            }));
            var badReport = logicalLight.Validate(bad.Root);
            Fixtures.HasError(badReport, AtmosphereCodes.InvalidLight, "generated logical room");
            Check.True(badReport.Issues.Any(i => i.Message.Contains("absolute pixel", StringComparison.OrdinalIgnoreCase) &&
                i.Message.Contains("ambiguous", StringComparison.OrdinalIgnoreCase) && i.Message.Contains("variant", StringComparison.OrdinalIgnoreCase)),
                "diagnostic explains ambiguous generated-room light geometry:\n" + badReport.Format());
            Check.False(badReport.Issues.Any(i => i.Code == AtmosphereCodes.UnknownRoom), "generated ambient cue room is valid");

            // Explicit generated variant names remain usable for pixel-positioned lights.
            using var variantProject = new TestProject();
            var variantLight = ProceduralBiome(variantProject, b => b.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "oklight",
                Rooms = ["Combat"],
                Intensity = 0.1,
                Lights = [new AtmosphereLight { Room = "Combat__v1", X = 100, Y = 100, Radius = 64, Color = "#FFE0A0" }],
            }));
            Fixtures.Clean(variantLight.Validate(variantProject.Root));
        });

        runner.Case("atmosphere audio: missing files log once, playback honors plan flags, and old cue payloads without rooms parse", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            WriteOgg(p, "audio/gone.ogg");
            var biome = GameBiome(p);
            biome.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "missing",
                Rooms = ["A"],
                Intensity = 0.1,
                AmbientSounds = [new AmbientSoundDefinition { Name = "gone", File = "audio/gone.ogg", Room = "A", Loop = true, Volume = 0.3 }],
            });
            var (outDir, plan) = BuildPlan(p, biome, temp);
            string staged = plan.Atmosphere!.Definitions[0].Audio.AmbientSounds[0].File;
            File.Delete(Path.Combine(outDir, "plan", staged.Replace('/', Path.DirectorySeparatorChar)));
            dc.hxd.Res.Class.Requested.Clear();

            var (level, rooms) = MakeLevel(plan);
            var room = Room(rooms, "BF_ExampleBiome_A");
            var (cx, cy) = Middle(room);
            BiomeFramework.Environment.EnvironmentMod.Told.Clear();
            var scene = new Scene(level, [.. rooms], plan);
            scene.Build();
            Check.Equal(1, BiomeFramework.Environment.EnvironmentMod.Told.Count(k => k == "ambient-missing"), "missing sound logged once");
            PlaceHero(level, room, 5, 8);
            for (int i = 0; i < 10; i++) scene.Update(cx, cy, 320, 160, 1.0 + i * 0.1);
            Check.Equal(0, level.lAudio.AmbientLoops.Count, "missing sound starts no loop");
            Check.Equal(1, BiomeFramework.Environment.EnvironmentMod.Told.Count(k => k == "ambient-missing"), "missing sound not logged again");
            Check.Equal(1, dc.hxd.Res.Class.Requested.Count(f => f == staged), "missing sound load attempted once");
            scene.Dispose();

            // Plan flag false: even a present sound is not loaded or played.
            using var p2 = new TestProject();
            using var temp2 = new TempDir();
            WriteOgg(p2, "audio/wind.ogg");
            var biome2 = GameBiome(p2);
            biome2.AddAtmosphere(new AtmosphereDefinition
            {
                Name = "gated",
                Rooms = ["A"],
                Intensity = 0.1,
                AmbientSounds = [new AmbientSoundDefinition { Name = "wind", File = "audio/wind.ogg", Room = "A", Loop = true, Volume = 0.5 }],
            });
            var (_, goodPlan) = BuildPlan(p2, biome2, temp2, "gated");
            var gatedPlan = goodPlan with
            {
                Atmosphere = goodPlan.Atmosphere! with
                {
                    Definitions =
                    [
                        goodPlan.Atmosphere.Definitions[0] with
                        {
                            Audio = goodPlan.Atmosphere.Definitions[0].Audio with { AmbientNativePlayback = false },
                        },
                    ],
                },
            };
            dc.hxd.Res.Class.Requested.Clear();
            var (gatedLevel, gatedRooms) = MakeLevel(gatedPlan);
            var gatedRoom = Room(gatedRooms, "BF_ExampleBiome_A");
            var gatedScene = new Scene(gatedLevel, [.. gatedRooms], gatedPlan);
            gatedScene.Build();
            PlaceHero(gatedLevel, gatedRoom, 5, 8);
            var (gx, gy) = Middle(gatedRoom);
            gatedScene.Update(gx, gy, 320, 160, 1.0);
            Check.Equal(0, gatedLevel.lAudio.AmbientLoops.Count, "flag false suppresses native playback");
            string soundPath = goodPlan.Atmosphere!.Definitions[0].Audio.AmbientSounds[0].File;
            Check.Equal(0, dc.hxd.Res.Class.Requested.Count(f => f == soundPath), "flag false does not load cue sound");
            gatedScene.Dispose();

            // Old plan payloads without the additive "rooms" array fall back to singular "room".
            using var rawDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(temp2.Path, "gated", "plan", "biome-plan.json")));
            var root = JsonNode.Parse(rawDoc.RootElement.GetRawText())!.AsObject();
            var rawCue = root["extensions"]!["atmosphere"]!["definitions"]![0]!["audio"]!["ambientSounds"]![0]!.AsObject();
            rawCue.Remove("rooms");
            using var legacy = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
            var legacyPlan = BiomePlan.Parse(legacy);
            var legacyCue = legacyPlan.Atmosphere!.Definitions[0].Audio.AmbientSounds[0];
            Check.SequenceEqual(["BF_ExampleBiome_A"], legacyCue.Rooms, "legacy cue falls back to room");

            void Bad(Action<JsonObject> mutate, string message)
            {
                var copy = JsonNode.Parse(root.ToJsonString())!.AsObject();
                mutate(copy["extensions"]!["atmosphere"]!["definitions"]![0]!["audio"]!["ambientSounds"]![0]!.AsObject());
                Check.Throws<InvalidDataException>(() => BiomePlan.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(copy.ToJsonString()))), message);
            }
            Bad(c => c["rooms"] = "BF_ExampleBiome_A", "rooms must be an array");
            Bad(c => c["rooms"] = new JsonArray("BF_Missing"), "not a plan room");
            Bad(c => c["rooms"] = new JsonArray("BF_ExampleBiome_A", "BF_ExampleBiome_A"), "lists");
        });
    }
}
