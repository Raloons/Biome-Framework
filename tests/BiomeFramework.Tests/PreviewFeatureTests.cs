using System.Text.Json;
using ExampleBiome;

namespace BiomeFramework.Tests;

/// <summary>
/// Offline preview coverage for feature-contributed plan pictures and objects (atmosphere lights
/// and tints, decorations, tile overlays, hazards and Examinable objects). Uses the existing
/// example fixture plus an isolated temporary biome; never launches the game.
/// </summary>
public static class PreviewFeatureTests
{
    private sealed record RunResult(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + "\n" + StdErr;
    }

    private static RunResult RunProject(Biome biome, string projectRoot, params string[] args)
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int code = BiomeCommandLine.Run(biome, args, projectRoot);
            return new RunResult(code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    private static Dictionary<string, byte[]> ReadTree(string root)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            result[Path.GetRelativePath(root, file).Replace('\\', '/')] = File.ReadAllBytes(file);
        return result;
    }

    private static JsonElement RoomSummary(JsonDocument summary, string name) =>
        summary.RootElement.GetProperty("rooms").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    public static void Register(TestRunner runner)
    {
        runner.Case("preview: feature-contributed plan pictures, lights, decorations, tiles and hazards are included coherently", () =>
        {
            using var temp = new TempDir();
            string firstDir = Path.Combine(temp.Path, "preview-a");
            string secondDir = Path.Combine(temp.Path, "preview-b");
            var first = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "preview", "--seed", "0", "--output", firstDir);
            Check.Equal(0, first.ExitCode, first.All);
            var second = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "preview", "--seed", "0", "--output", secondDir);
            Check.Equal(0, second.ExitCode, second.All);

            var treeA = ReadTree(firstDir);
            var treeB = ReadTree(secondDir);
            Check.SequenceEqual(treeA.Keys.OrderBy(k => k, StringComparer.Ordinal), treeB.Keys.OrderBy(k => k, StringComparer.Ordinal), "same preview files");
            foreach (var (relative, bytes) in treeA)
                Check.SequenceEqual(bytes, treeB[relative], "deterministic preview file " + relative);

            string html = File.ReadAllText(Path.Combine(firstDir, "index.html"));
            using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(firstDir, "summary.json")));
            var totals = summary.RootElement.GetProperty("featureTotals");
            Check.True(totals.GetProperty("lights").GetInt32() >= 2, "atmosphere lights counted");
            Check.True(totals.GetProperty("tints").GetInt32() >= 4, "atmosphere tints counted");
            Check.True(totals.GetProperty("decorations").GetInt32() >= 5, "decorations counted");
            Check.True(totals.GetProperty("tileOverlays").GetInt32() >= 3, "tile overlays counted");
            Check.True(totals.GetProperty("hazards").GetInt32() >= 4, "hazards counted");

            // Entrance: authored pictures preserved once, feature pictures appended with metadata.
            var entrance = RoomSummary(summary, "Entrance");
            var entrancePictures = entrance.GetProperty("pictures").EnumerateArray().ToArray();
            Check.Equal(4, entrancePictures.Length, "Entrance plan picture count");
            Check.Equal(1, entrancePictures.Count(p => p.GetProperty("name").GetString() == "glow"), "authored glow once");
            Check.Equal(1, entrancePictures.Count(p => p.GetProperty("name").GetString() == "lamp"), "authored lamp once");
            var atmoPic = entrancePictures.Single(p => p.GetProperty("source").GetString() == "atmosphere");
            Check.Contains(atmoPic.GetProperty("file").GetString()!, "atmo-glow-ffe0a0.png");
            Check.Equal(64, atmoPic.GetProperty("width").GetInt32());
            Check.Equal(64, atmoPic.GetProperty("height").GetInt32());
            Check.Equal("room", atmoPic.GetProperty("depth").GetString());
            Check.Equal(0.65, atmoPic.GetProperty("alpha").GetDouble());
            Check.Equal(0.12, atmoPic.GetProperty("pulse").GetDouble());
            var decoPic = entrancePictures.Single(p => p.GetProperty("source").GetString() == "decorations");
            Check.Contains(decoPic.GetProperty("file").GetString()!, "dec-");
            Check.Equal(0.75, decoPic.GetProperty("size").GetDouble());
            Check.Equal("room", decoPic.GetProperty("depth").GetString());

            var entranceLights = entrance.GetProperty("lights").EnumerateArray().ToArray();
            Check.Equal(1, entranceLights.Length, "Entrance light count");
            Check.Equal("conservatory_rain", entranceLights[0].GetProperty("name").GetString());
            Check.Equal(348, entranceLights[0].GetProperty("x").GetInt32());
            Check.Equal(444, entranceLights[0].GetProperty("y").GetInt32());
            Check.Equal(96, entranceLights[0].GetProperty("radius").GetInt32());
            Check.Equal("#FFE0A0", entranceLights[0].GetProperty("color").GetString());
            Check.Equal(0.65, entranceLights[0].GetProperty("alpha").GetDouble());
            Check.Equal(0.12, entranceLights[0].GetProperty("pulse").GetDouble());
            Check.Equal("room", entranceLights[0].GetProperty("depth").GetString());
            Check.Contains(entranceLights[0].GetProperty("picture").GetString()!, "atmo-glow-ffe0a0.png");

            var entranceMarkers = entrance.GetProperty("markers").EnumerateArray().ToArray();
            Check.Equal(2, entranceMarkers.Length, "Entrance marker count");
            var gardenMarker = entranceMarkers.Single(m => m.GetProperty("properties").GetProperty("customId").GetString() == "example.garden");
            Check.Equal("decorations", gardenMarker.GetProperty("source").GetString());
            Check.Contains(gardenMarker.GetProperty("detail").GetString()!, "plaque");
            var entranceDecorations = entrance.GetProperty("decorations").EnumerateArray().ToArray();
            Check.Equal(1, entranceDecorations.Length, "Entrance decoration count");
            Check.Equal("plaque", entranceDecorations[0].GetProperty("decoration").GetString());
            Check.Equal("example.garden", entranceDecorations[0].GetProperty("marker").GetProperty("customId").GetString());

            // Exit: tint + light.
            var exit = RoomSummary(summary, "Exit");
            var exitTints = exit.GetProperty("tints").EnumerateArray().ToArray();
            Check.Equal(1, exitTints.Length, "Exit tint count");
            Check.Equal("#24343C", exitTints[0].GetProperty("color").GetString());
            Check.Equal(0.12, exitTints[0].GetProperty("alpha").GetDouble());
            Check.Contains(exitTints[0].GetProperty("sprite").GetString()!, "atmo-conservatory_rain-tint.png");
            Check.Equal(1, exit.GetProperty("lights").GetArrayLength(), "Exit light count");

            // Hall: indoor wall + authored banner + tile overlay.
            var hall = RoomSummary(summary, "Hall");
            var hallPictures = hall.GetProperty("pictures").EnumerateArray().ToArray();
            Check.Equal(3, hallPictures.Length, "Hall plan picture count");
            Check.True(hallPictures.Any(p => p.GetProperty("source").GetString() == "indoor" && p.GetProperty("name").GetString() == "wall-hall-0.png"), "indoor wall picture");
            Check.True(hallPictures.Any(p => p.GetProperty("source").GetString() == "authored" && p.GetProperty("name").GetString() == "banner"), "authored banner picture");
            var tilePic = hallPictures.Single(p => p.GetProperty("source").GetString() == "tiles");
            Check.Contains(tilePic.GetProperty("file").GetString()!, "tile-hall-");
            Check.Equal("room", tilePic.GetProperty("depth").GetString());
            var hallOverlays = hall.GetProperty("tileOverlays").EnumerateArray().ToArray();
            Check.Equal(1, hallOverlays.Length, "Hall tile overlay count");
            Check.Equal(tilePic.GetProperty("file").GetString(), hallOverlays[0].GetProperty("file").GetString());
            Check.Equal("background", hallOverlays[0].GetProperty("layer").GetString());

            // Gallery: procedural hazard marker + decoration + foreground tile overlay + tint.
            var gallery = RoomSummary(summary, "Gallery");
            var galleryHazards = gallery.GetProperty("hazards").EnumerateArray().ToArray();
            Check.True(galleryHazards.Length >= 1 && galleryHazards.All(h => h.GetProperty("type").GetString() == "Spikes"), "Gallery hazard placements");
            var gallerySpikeMarkers = gallery.GetProperty("markers").EnumerateArray().Where(m => m.GetProperty("type").GetString() == "Spikes").ToArray();
            Check.True(gallerySpikeMarkers.Length >= 1, "Gallery Spikes markers");
            Check.True(gallerySpikeMarkers.All(m => m.GetProperty("source").GetString() == "hazards"), "Gallery Spikes marker source");
            Check.True(gallerySpikeMarkers.All(m => m.GetProperty("detail").GetString()!.Contains("Spikes", StringComparison.Ordinal)), "Gallery Spikes marker detail");
            Check.True(gallery.GetProperty("decorations").GetArrayLength() >= 1, "Gallery decorations");
            Check.True(gallery.GetProperty("tileOverlays").EnumerateArray().Any(o => o.GetProperty("layer").GetString() == "foreground" && o.GetProperty("depth").GetString() == "front"), "Gallery foreground tile overlay");
            Check.Equal(1, gallery.GetProperty("tints").GetArrayLength(), "Gallery tint");

            // Courtyard: explicit hazard + decorations + tile overlays + tint.
            var courtyard = RoomSummary(summary, "Courtyard");
            Check.True(courtyard.GetProperty("hazards").EnumerateArray().Any(h => h.GetProperty("type").GetString() == "Spikes" && h.GetProperty("source").GetString() == "explicit"), "Courtyard explicit Spikes");
            Check.True(courtyard.GetProperty("decorations").GetArrayLength() >= 1, "Courtyard decorations");
            Check.True(courtyard.GetProperty("tileOverlays").GetArrayLength() >= 1, "Courtyard tile overlays");
            Check.Equal(1, courtyard.GetProperty("tints").GetArrayLength(), "Courtyard tint");

            // Coherence: every summary picture/marker appears in SVG, TXT and HTML; feature sections present.
            foreach (var room in summary.RootElement.GetProperty("rooms").EnumerateArray())
            {
                string name = room.GetProperty("name").GetString()!;
                string svg = File.ReadAllText(Path.Combine(firstDir, "rooms", name + ".svg"));
                string txt = File.ReadAllText(Path.Combine(firstDir, "rooms", name + ".txt"));
                foreach (var picture in room.GetProperty("pictures").EnumerateArray())
                {
                    string file = picture.GetProperty("file").GetString()!;
                    string pname = picture.GetProperty("name").GetString()!;
                    Check.Contains(svg, file, $"{name} SVG picture file {file}");
                    Check.Contains(txt, file, $"{name} TXT picture file {file}");
                    Check.Contains(txt, pname, $"{name} TXT picture name {pname}");
                    Check.Contains(html, file, $"HTML picture file {file}");
                }
                foreach (var marker in room.GetProperty("markers").EnumerateArray())
                {
                    string type = marker.GetProperty("type").GetString()!;
                    Check.Contains(svg, type, $"{name} SVG marker {type}");
                    Check.Contains(txt, type, $"{name} TXT marker {type}");
                }
            }
            string entranceSvg = File.ReadAllText(Path.Combine(firstDir, "rooms", "Entrance.svg"));
            Check.Contains(entranceSvg, "atmo-glow-ffe0a0.png");
            Check.Contains(entranceSvg, "light conservatory_rain");
            Check.Contains(entranceSvg, "source decorations");
            string entranceTxt = File.ReadAllText(Path.Combine(firstDir, "rooms", "Entrance.txt"));
            Check.Contains(entranceTxt, "Lights:");
            Check.Contains(entranceTxt, "Decorations:");
            Check.Contains(entranceTxt, "example.garden");
            string hallTxt = File.ReadAllText(Path.Combine(firstDir, "rooms", "Hall.txt"));
            Check.Contains(hallTxt, "Tile overlays:");
            Check.Contains(hallTxt, "wall-hall-0.png");
            string galleryTxt = File.ReadAllText(Path.Combine(firstDir, "rooms", "Gallery.txt"));
            Check.Contains(galleryTxt, "Hazards:");
            Check.Contains(galleryTxt, "Tints:");
            Check.Contains(html, "Atmosphere lights");
            Check.Contains(html, "Atmosphere tints");
            Check.Contains(html, "<h4>Decorations</h4>");
            Check.Contains(html, "Tile overlays");
            Check.Contains(html, "<h4>Hazards</h4>");
            Check.Contains(html, "example.garden");
        });

        runner.Case("preview: inspect --room includes feature-contributed plan pictures, lights, decorations, tiles and hazards", () =>
        {
            var entrance = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "inspect", "--seed", "0", "--room", "Entrance");
            Check.Equal(0, entrance.ExitCode, entrance.All);
            Check.Contains(entrance.StdOut, "markers 2; pictures 4;");
            Check.Contains(entrance.StdOut, "atmo-glow-ffe0a0.png");
            Check.Contains(entrance.StdOut, "dec-");
            Check.Contains(entrance.StdOut, "source atmosphere");
            Check.Contains(entrance.StdOut, "source decorations");
            Check.Contains(entrance.StdOut, "Lights:");
            Check.Contains(entrance.StdOut, "light conservatory_rain");
            Check.Contains(entrance.StdOut, "Decorations:");
            Check.Contains(entrance.StdOut, "example.garden");
            Check.Contains(entrance.StdOut, "pictures 4  moving 1  drops 0", "room list picture count includes feature pictures");

            var hall = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "inspect", "--seed", "0", "--room", "Hall");
            Check.Equal(0, hall.ExitCode, hall.All);
            Check.Contains(hall.StdOut, "wall-hall-0.png");
            Check.Contains(hall.StdOut, "tile-hall-");
            Check.Contains(hall.StdOut, "Tile overlays:");

            var gallery = RunProject(ExampleDefinition.Create(), Fixtures.ExampleRoot, "inspect", "--seed", "0", "--room", "Gallery");
            Check.Equal(0, gallery.ExitCode, gallery.All);
            Check.Contains(gallery.StdOut, "Hazards:");
            Check.Contains(gallery.StdOut, "Spikes");
            Check.Contains(gallery.StdOut, "Tints:");
            Check.Contains(gallery.StdOut, "source: hazards");
        });

        runner.Case("preview: temporary biome with atmosphere, decoration, tile and hazard contributions stays coherent", () =>
        {
            using var p = new TestProject();
            using var temp = new TempDir();
            p.WritePng("assets/deco.png", 24, 24, (200, 120, 80, 255));
            p.WritePng("assets/tile.png", 24, 24, (90, 160, 90, 255));
            var biome = p.BaseBiome();
            biome.AddRoom("A", "rooms/a.json").AddPool("p", "A").AddWay("p");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddText("test.plaque", "Plaque", "A temporary plaque.");
            biome.AddPicture("beacon", "assets/deco.png");
            biome.PlacePicture("A", "beacon", 0, 0);
            biome.AddDecoration("plaque", new DecorationDefinition { Variants = [new("assets/deco.png")], Depth = "room" });
            biome.AddObjectType(DecorationObjectType.Examinable("plaque_type", "test.plaque"));
            biome.PlaceDecoration("A", "plaque", 120, 168, "plaque_type");
            biome.AddTile("moss", new TileDefinition { Texture = "assets/tile.png", Role = TileRole.Decorative, Collision = TileCollision.None });
            biome.PaintTile("A", "moss", 2, 2, 2, 1);
            biome.AddHazard("A", HazardType.Spikes, 9, 7, width: 2);
            biome.AddAtmosphere(new RainAtmosphere
            {
                Name = "rain", Rooms = ["A"], Intensity = 0.5,
                AmbientColor = "#112233", AmbientAlpha = 0.2,
                Lights = [new AtmosphereLight { Room = "A", X = 120, Y = 120, Radius = 64, Color = "#FFE0A0", Alpha = 0.7, Pulse = 0.1, Depth = "room" }],
            });
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, "temporary feature biome validates:\n" + report.Format());
            string previewDir = Path.Combine(temp.Path, "preview");
            var result = RunProject(biome, p.Root, "preview", "--seed", "0", "--output", previewDir);
            Check.Equal(0, result.ExitCode, result.All);
            using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(previewDir, "summary.json")));
            var room = RoomSummary(summary, "A");
            var pictures = room.GetProperty("pictures").EnumerateArray().ToArray();
            Check.Equal(4, pictures.Length, "authored + atmosphere + decoration + tile pictures");
            Check.Equal(1, pictures.Count(p => p.GetProperty("source").GetString() == "authored" && p.GetProperty("name").GetString() == "beacon"), "authored picture once");
            Check.Equal(1, pictures.Count(p => p.GetProperty("source").GetString() == "atmosphere"), "atmosphere picture");
            Check.Equal(1, pictures.Count(p => p.GetProperty("source").GetString() == "decorations"), "decoration picture");
            Check.Equal(1, pictures.Count(p => p.GetProperty("source").GetString() == "tiles"), "tile picture");
            Check.Equal(1, room.GetProperty("lights").GetArrayLength(), "light");
            Check.Equal(1, room.GetProperty("tints").GetArrayLength(), "tint");
            Check.Equal(1, room.GetProperty("decorations").GetArrayLength(), "decoration");
            Check.Equal(1, room.GetProperty("tileOverlays").GetArrayLength(), "tile overlay");
            Check.Equal(1, room.GetProperty("hazards").GetArrayLength(), "hazard");
            var markers = room.GetProperty("markers").EnumerateArray().ToArray();
            Check.True(markers.Any(m => m.GetProperty("type").GetString() == "Examinable" && m.GetProperty("source").GetString() == "decorations" && m.GetProperty("properties").GetProperty("customId").GetString() == "test.plaque"), "decoration Examinable marker");
            Check.True(markers.Any(m => m.GetProperty("type").GetString() == "Spikes" && m.GetProperty("source").GetString() == "hazards"), "hazard marker");
            string svg = File.ReadAllText(Path.Combine(previewDir, "rooms", "A.svg"));
            string txt = File.ReadAllText(Path.Combine(previewDir, "rooms", "A.txt"));
            string html = File.ReadAllText(Path.Combine(previewDir, "index.html"));
            foreach (string file in pictures.Select(p => p.GetProperty("file").GetString()!))
            {
                Check.Contains(svg, file, "SVG picture " + file);
                Check.Contains(txt, file, "TXT picture " + file);
                Check.Contains(html, file, "HTML picture " + file);
            }
            Check.Contains(svg, "light rain");
            Check.Contains(svg, "tint rain");
            Check.Contains(txt, "Lights:");
            Check.Contains(txt, "Tints:");
            Check.Contains(txt, "Decorations:");
            Check.Contains(txt, "Tile overlays:");
            Check.Contains(txt, "Hazards:");
            Check.Contains(html, "Atmosphere lights");
            Check.Contains(html, "Atmosphere tints");
            Check.Contains(html, "test.plaque");
        });
    }
}
