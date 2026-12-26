using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Environment;
using BiomeFramework.Imaging;

namespace BiomeFramework.Tests;

public static class DecorationTests
{
    private static char[][] Air(int w, int h) =>
        Enumerable.Range(0, h).Select(_ => new string('.', w).ToCharArray()).ToArray();

    private static void Fill(char[][] g, char ch, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                g[y][x] = ch;
    }

    private static string GridRoom(char[][] g, int west, int east, object[]? markers = null, bool allowUnreachable = false)
    {
        int h = g.Length, w = g[0].Length;
        var doc = new Dictionary<string, object?>
        {
            ["width"] = w,
            ["height"] = h,
            ["west"] = west,
            ["east"] = east,
            ["rows"] = g.Select(row => new string(row)).ToArray(),
        };
        if (markers is not null) doc["markers"] = markers;
        if (allowUnreachable) doc["allowUnreachablePlatforms"] = true;
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static object Marker(string type, int x, int y, int w = 1, int h = 1, Dictionary<string, string>? props = null) =>
        new Dictionary<string, object?>
        {
            ["type"] = type, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h,
            ["properties"] = props,
        };

    private static string FlatRoom(int width = 20, int height = 16, int floor = 8, object[]? markers = null)
    {
        var g = Air(width, height);
        Fill(g, '#', 0, floor, width - 1, height - 1);
        return GridRoom(g, floor, floor, markers);
    }

    private static string LiftRoom()
    {
        var g = Air(40, 44);
        Fill(g, '#', 0, 36, 39, 43);
        Fill(g, '#', 20, 16, 39, 35);
        Fill(g, '#', 12, 5, 25, 8);
        object[] markers = [Marker("Elevator", 16, 15, 4, 21), Marker("MultiPressurePlate", 20, 15), Marker("MultiPressurePlate", 15, 35)];
        return GridRoom(g, 36, 16, markers, allowUnreachable: true);
    }

    private static PngImage WritePattern(TestProject p, string relative, int width = 4, int height = 3)
    {
        var image = new PngImage(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte r = (byte)((30 + x * 47 + y * 13) % 256);
                byte g = (byte)((40 + y * 61 + x * 17) % 256);
                byte b = (byte)((50 + x * 23 + y * 37) % 256);
                byte a = (byte)(x == 0 && y == 0 ? 200 : 255);
                image.SetPixel(x, y, r, g, b, a);
            }
        p.WriteBytes(relative, image.Encode());
        return image;
    }

    private static DecorationDefinition Def(string file = "assets/pattern.png", params DecorationVariant[] extra)
    {
        var variants = new List<DecorationVariant> { new(file) };
        variants.AddRange(extra);
        return new DecorationDefinition { Variants = variants };
    }

    private static Biome BiomeFor(TestProject p, params string[] roomNames)
    {
        string[] names = roomNames.Length == 0 ? ["A", "B", "C"] : roomNames;
        var biome = p.BaseBiome();
        foreach (string room in names) biome.AddRoom(room, $"rooms/{room.ToLowerInvariant()}.json");
        biome.AddPool("p", names);
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        return biome;
    }

    private static ValidationReport Validate(TestProject p, Action<Biome> configure, params string[] roomNames)
    {
        var biome = BiomeFor(p, roomNames);
        configure(biome);
        return biome.Validate(p.Root);
    }

    private static CompileFilesResult Compile(TestProject p, Action<Biome> configure, params string[] roomNames)
    {
        var biome = BiomeFor(p, roomNames);
        configure(biome);
        return BiomeCompiler.CreateFiles(biome, p.Root);
    }

    private static JsonObject ParseObj(byte[] bytes) => JsonNode.Parse(bytes)!.AsObject();

    private static JsonNode? At(JsonNode? node, string key) =>
        node is JsonObject obj && obj.TryGetPropertyValue(key, out var value) ? value : null;

    private static JsonObject? PlanExt(CompileFilesResult compiled) =>
        At(At(ParseObj(compiled.Files!["plan/biome-plan.json"]!), "extensions"), "decorations") as JsonObject;

    private static List<JsonObject> ExtPictures(CompileFilesResult compiled, string room)
    {
        var pics = At(At(At(PlanExt(compiled), "rooms"), room), "pictures") as JsonArray;
        return pics is null ? [] : [.. pics.Select(p => p!.AsObject())];
    }

    private static List<JsonObject> ActualPictures(CompileFilesResult compiled, string roomId)
    {
        var plan = ParseObj(compiled.Files!["plan/biome-plan.json"]!);
        var pics = At(At(At(plan, "rooms"), roomId), "pictures") as JsonArray;
        return pics is null ? [] : [.. pics.Select(p => p!.AsObject())];
    }

    private static PngImage Baked(CompileFilesResult compiled, JsonObject entry) =>
        PngImage.Decode(compiled.Files!["plan/" + entry["file"]!.GetValue<string>()]);

    private static void SameFiles(IReadOnlyDictionary<string, byte[]> a, IReadOnlyDictionary<string, byte[]> b)
    {
        var ak = a.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var bk = b.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Check.SequenceEqual(ak, bk, "file names");
        foreach (string key in ak) Check.True(a[key].AsSpan().SequenceEqual(b[key]), "file bytes differ: " + key);
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("decorations: feature registers and unused biome output is unchanged", () =>
        {
            Check.True(BiomeFeatures.All.Any(f => f.Name == "decorations"), "decorations feature registered");
            using var p = new TestProject();
            var first = BiomeCompiler.CreateFiles(p.MinimalBiome(), p.Root);
            var second = BiomeCompiler.CreateFiles(p.MinimalBiome(), p.Root);
            Fixtures.Clean(first.Report);
            Check.True(first.Files is not null && second.Files is not null, "files built");
            SameFiles(first.Files!, second.Files!);
            var plan = ParseObj(first.Files!["plan/biome-plan.json"]!);
            var planText = plan.ToJsonString();
            Check.False(planText.Contains("\"extensions\""), "no plan extensions for unused decorations");
            Check.NotContains(planText, "decorations", "plan has no decoration metadata");
            Check.False(ParseObj(first.Files!["generation.json"]!).ToJsonString().Contains("\"extensions\""), "no generation extensions");
        });

        runner.Case("decorations: definitions validate names, variants, weights and transforms", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/pattern.png");
            p.WriteText("assets/notpng.png", "this is not a png");
            p.WriteText("assets/wrong.txt", "x");
            var over = new PngImage(2049, 1);
            over.Fill(1, 2, 3, 255);
            p.WriteBytes("assets/over.png", over.Encode());

            Fixtures.HasError(Validate(p, b => b.AddDecoration("bad name", Def()), "A"), DecorationCodes.DefinitionInvalid, "name");
            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", Def()); b.AddDecoration("art", Def()); }, "A"),
                DecorationCodes.DefinitionInvalid, "more than once");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition()), "A"),
                DecorationCodes.AssetInvalid, "at least one");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", Def("assets/missing.png")), "A"),
                DecorationCodes.AssetInvalid, "not found");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", Def("assets/../pattern.png")), "A"),
                DecorationCodes.AssetInvalid, "not allowed");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", Def("assets/wrong.txt")), "A"),
                DecorationCodes.AssetInvalid, ".png");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", Def("assets/notpng.png")), "A"),
                DecorationCodes.AssetInvalid, "readable PNG");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", Def("assets/over.png")), "A"),
                DecorationCodes.AssetInvalid, "limit is 2048");
            foreach (double badWeight in new[] { 0, -1, double.NaN, double.PositiveInfinity, 2_000_000 })
                Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
                {
                    Variants = [new("assets/pattern.png", badWeight)],
                }), "A"), DecorationCodes.AssetInvalid, "weight");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Rotation = double.NaN,
            }), "A"), DecorationCodes.TransformInvalid, "Rotation");
            foreach (double badScale in new[] { 0, -1, 17 })
                Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
                {
                    Variants = [new("assets/pattern.png")], Scale = badScale,
                }), "A"), DecorationCodes.TransformInvalid, "Scale");
            foreach (double badOpacity in new[] { 0, 1.5 })
                Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
                {
                    Variants = [new("assets/pattern.png")], Opacity = badOpacity,
                }), "A"), DecorationCodes.TransformInvalid, "Opacity");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Tint = "red",
            }), "A"), DecorationCodes.TransformInvalid, "Tint");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Depth = "sky",
            }), "A"), DecorationCodes.TransformInvalid, "Depth");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Kind = DecorationRenderKind.Animated,
            }), "A"), DecorationCodes.DefinitionInvalid, "AddMoving");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Light = new DecorationLight("assets/missing-glow.png"),
            }), "A"), DecorationCodes.AssetInvalid, "not found");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Light = new DecorationLight("assets/pattern.png", Pulse: 1),
            }), "A"), DecorationCodes.TransformInvalid, "Pulse");
            Fixtures.HasError(Validate(p, b => b.AddDecoration("art", new DecorationDefinition
            {
                Variants = [new("assets/pattern.png")], Light = new DecorationLight("assets/pattern.png", Depth: "sky"),
            }), "A"), DecorationCodes.TransformInvalid, "Depth");
        });

        runner.Case("decorations: weighted variants are deterministic and independent of unrelated layout changes", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/one.png");
            WritePattern(p, "assets/two.png");
            var def = new DecorationDefinition
            {
                Variants = [new("assets/one.png", 1), new("assets/two.png", 4)],
            };
            DecorationRule MakeRule() => new()
            {
                Name = "scatter", Decoration = "art", Anchors = DecorationAnchors.Floor,
                AvoidEntrances = false, MaxPerRoom = 20, Required = true,
            };
            Biome MakeBiome(double density)
            {
                var b = BiomeFor(p);
                b.MobDensity = density;
                b.AddDecoration("art", def);
                b.AddDecorationRule(MakeRule());
                return b;
            }

            var first = BiomeCompiler.CreateFiles(MakeBiome(0.5), p.Root);
            var second = BiomeCompiler.CreateFiles(MakeBiome(0.5), p.Root);
            Fixtures.Clean(first.Report);
            Fixtures.Clean(second.Report);
            Check.True(first.Files is not null && second.Files is not null, "files built");
            SameFiles(first.Files!, second.Files!);

            var pics = new List<JsonObject>();
            foreach (string room in new[] { "A", "B", "C" }) pics.AddRange(ExtPictures(first, room));
            Check.Equal(60, pics.Count, "twenty floor cells per room");
            int variant0 = pics.Count(x => x["variant"]!.GetValue<int>() == 0);
            int variant1 = pics.Count(x => x["variant"]!.GetValue<int>() == 1);
            Check.True(variant0 > 0 && variant1 > 0, $"both weighted variants used (got {variant0}/{variant1})");
            Check.True(variant1 > variant0, $"weight 4 variant selected more often (got {variant0}/{variant1})");

            // Changing an unrelated field (MobDensity) must not disturb the decoration plan.
            var other = BiomeCompiler.CreateFiles(MakeBiome(0.9), p.Root);
            Fixtures.Clean(other.Report);
            Check.True(other.Files!["plan/biome-plan.json"].AsSpan().SequenceEqual(first.Files!["plan/biome-plan.json"]),
                "plan is independent of unrelated density/layout data");
            var otherPics = new[] { "A", "B", "C" }.SelectMany(r => ExtPictures(other, r)).ToList();
            Check.SequenceEqual(
                pics.Select(x => x["variant"]!.GetValue<int>() + "@" + x["x"]!.GetValue<int>() + "," + x["y"]!.GetValue<int>()),
                otherPics.Select(x => x["variant"]!.GetValue<int>() + "@" + x["x"]!.GetValue<int>() + "," + x["y"]!.GetValue<int>()),
                "variant and position selection stable");
        });

        runner.Case("decorations: rotation, flip, tint, scale, opacity and light emit baked plan pictures", () =>
        {
            using var p = new TestProject();
            var source = WritePattern(p, "assets/pattern.png", 4, 3);
            var glow = new PngImage(2, 2);
            glow.Fill(250, 240, 30, 255);
            p.WriteBytes("assets/glow.png", glow.Encode());

            var compiled = Compile(p, b =>
            {
                b.AddDecoration("ident", new DecorationDefinition { Variants = [new("assets/pattern.png")] });
                b.AddDecoration("ident2", new DecorationDefinition { Variants = [new("assets/pattern.png")] });
                b.AddDecoration("flipx", new DecorationDefinition { Variants = [new("assets/pattern.png")], FlipX = true });
                b.AddDecoration("flipboth", new DecorationDefinition { Variants = [new("assets/pattern.png")], FlipX = true, FlipY = true });
                b.AddDecoration("rot90", new DecorationDefinition { Variants = [new("assets/pattern.png")], Rotation = 90 });
                b.AddDecoration("rot180", new DecorationDefinition { Variants = [new("assets/pattern.png")], Rotation = 180 });
                b.AddDecoration("rot270", new DecorationDefinition { Variants = [new("assets/pattern.png")], Rotation = -90 });
                b.AddDecoration("rot45", new DecorationDefinition { Variants = [new("assets/pattern.png")], Rotation = 45 });
                b.AddDecoration("tinted", new DecorationDefinition
                {
                    Variants = [new("assets/pattern.png")], Tint = "#804020", Opacity = 0.5, Scale = 2, Depth = "over",
                    Light = new DecorationLight("assets/glow.png", Alpha: 0.75, Pulse: 0.2, Radius: 80, OffsetX: 1, OffsetY: -1),
                });
                b.PlaceDecoration("A", "ident", 24, 24)
                    .PlaceDecoration("A", "ident2", 24, 100)
                    .PlaceDecoration("A", "flipx", 72, 24)
                    .PlaceDecoration("A", "flipboth", 120, 24)
                    .PlaceDecoration("A", "rot90", 170, 24)
                    .PlaceDecoration("A", "rot180", 220, 24)
                    .PlaceDecoration("A", "rot270", 260, 24)
                    .PlaceDecoration("A", "rot45", 300, 24)
                    .PlaceDecoration("A", "tinted", 280, 120);
            });
            Fixtures.Clean(compiled.Report);
            Check.True(compiled.Files is not null, "files built");

            var ident = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "ident");
            var ident2 = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "ident2");
            var flipx = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "flipx");
            var flipboth = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "flipboth");
            var rot90 = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "rot90");
            var rot180 = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "rot180");
            var rot270 = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "rot270");
            var rot45 = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "rot45");
            var tinted = ExtPictures(compiled, "A").Single(x => x["decoration"]!.GetValue<string>() == "tinted");

            // Content-addressed dedupe: identical identity transforms share one generated file.
            Check.Equal(ident["file"]!.GetValue<string>(), ident2["file"]!.GetValue<string>(), "identical assets deduplicated");
            // FlipX + FlipY is pixel-identical to a 180 degree rotation, so content addressing dedupes them.
            Check.Equal(flipboth["file"]!.GetValue<string>(), rot180["file"]!.GetValue<string>(), "rot180 dedupes with flipX+flipY");
            string[] distinct =
            [
                ident["file"]!.GetValue<string>(), flipx["file"]!.GetValue<string>(), flipboth["file"]!.GetValue<string>(),
                rot90["file"]!.GetValue<string>(), rot270["file"]!.GetValue<string>(),
                rot45["file"]!.GetValue<string>(), tinted["file"]!.GetValue<string>(),
            ];
            Check.Equal(distinct.Length, distinct.Distinct(StringComparer.Ordinal).Count(), "different transforms are distinct assets: " + string.Join(", ", distinct));
            Check.True(distinct.All(f => f.StartsWith("biomes/testbiome/dec-", StringComparison.Ordinal) && f.EndsWith(".png", StringComparison.Ordinal)),
                "deterministic generated asset naming");

            var identImg = Baked(compiled, ident);
            Check.Equal(4, identImg.Width, "identity width");
            Check.Equal(3, identImg.Height, "identity height");
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Check.Equal(source.GetPixel(x, y), identImg.GetPixel(x, y), $"identity pixel {x},{y}");

            var flipxImg = Baked(compiled, flipx);
            Check.Equal(4, flipxImg.Width, "flip width");
            Check.Equal(3, flipxImg.Height, "flip height");
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Check.Equal(source.GetPixel(3 - x, y), flipxImg.GetPixel(x, y), $"flipX pixel {x},{y}");

            var flipbothImg = Baked(compiled, flipboth);
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Check.Equal(source.GetPixel(3 - x, 2 - y), flipbothImg.GetPixel(x, y), $"flipXY pixel {x},{y}");

            var rot90Img = Baked(compiled, rot90);
            Check.Equal(3, rot90Img.Width, "rot90 width");
            Check.Equal(4, rot90Img.Height, "rot90 height");
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 3; x++)
                    Check.Equal(source.GetPixel(y, 2 - x), rot90Img.GetPixel(x, y), $"rot90 pixel {x},{y}");

            var rot180Img = Baked(compiled, rot180);
            Check.Equal(4, rot180Img.Width, "rot180 width");
            Check.Equal(3, rot180Img.Height, "rot180 height");
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Check.Equal(source.GetPixel(3 - x, 2 - y), rot180Img.GetPixel(x, y), $"rot180 pixel {x},{y}");

            var rot270Img = Baked(compiled, rot270);
            Check.Equal(3, rot270Img.Width, "rot270 width");
            Check.Equal(4, rot270Img.Height, "rot270 height");
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 3; x++)
                    Check.Equal(source.GetPixel(3 - y, x), rot270Img.GetPixel(x, y), $"rot270 pixel {x},{y}");

            var rot45Img = Baked(compiled, rot45);
            Check.Equal(5, rot45Img.Width, "rot45 width");
            Check.Equal(5, rot45Img.Height, "rot45 height");
            int opaque45 = 0;
            var sourceColours = new HashSet<(byte, byte, byte, byte)>();
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                {
                    var sp = source.GetPixel(x, y);
                    sourceColours.Add((sp.R, sp.G, sp.B, sp.A));
                }
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 5; x++)
                {
                    var px = rot45Img.GetPixel(x, y);
                    if (px.A == 0) continue;
                    opaque45++;
                    Check.True(sourceColours.Contains(px), "rot45 samples source pixels (nearest neighbour)");
                }
            Check.True(opaque45 is > 0 and <= 14, $"rot45 keeps source pixel count, got {opaque45}");
            Check.Equal((byte)0, rot45Img.GetPixel(0, 0).A, "rot45 corner is transparent");
            Check.Equal((byte)0, rot45Img.GetPixel(4, 4).A, "rot45 opposite corner is transparent");

            var tintedImg = Baked(compiled, tinted);
            Check.Equal(4, tintedImg.Width, "tinted width");
            Check.Equal(3, tintedImg.Height, "tinted height");
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                {
                    var sp = source.GetPixel(x, y);
                    var tp = tintedImg.GetPixel(x, y);
                    Check.Equal((byte)((sp.R * 0x80 + 127) / 255), tp.R, "tint R");
                    Check.Equal((byte)((sp.G * 0x40 + 127) / 255), tp.G, "tint G");
                    Check.Equal((byte)((sp.B * 0x20 + 127) / 255), tp.B, "tint B");
                    Check.Equal(sp.A, tp.A, "tint preserves alpha");
                }

            // Plan picture fields: scale maps to size, opacity maps to alpha, depth preserved.
            Check.Equal(2.0, tinted["size"]!.GetValue<double>(), "scale -> plan size");
            Check.Equal(0.5, tinted["alpha"]!.GetValue<double>(), "opacity -> plan alpha");
            Check.Equal("over", tinted["depth"]!.GetValue<string>(), "depth");
            Check.Equal(1.0, ident["alpha"]!.GetValue<double>(), "default alpha");

            // Light glow is emitted as a plan picture behind the decoration with alpha/pulse.
            var actual = ActualPictures(compiled, "BF_TestBiome_A");
            string tintedFile = "biomes/testbiome/" + tinted["file"]!.GetValue<string>().Split('/')[^1];
            int mainIndex = actual.FindIndex(p => p["file"]!.GetValue<string>() == tintedFile);
            Check.True(mainIndex > 0, "tinted main picture present");
            var glowPic = actual[mainIndex - 1];
            Check.Equal("biomes/testbiome/" + tinted["light"]!["file"]!.GetValue<string>().Split('/')[^1], glowPic["file"]!.GetValue<string>(), "glow precedes main");
            Check.Equal(0.75, glowPic["alpha"]!.GetValue<double>(), "glow alpha");
            Check.Equal(0.2, glowPic["pulse"]!.GetValue<double>(), "glow pulse");
            Check.Equal(1.0, glowPic["size"]!.GetValue<double>(), "glow size");
            var mainPic = actual[mainIndex];
            Check.Equal(4, mainPic["width"]!.GetValue<int>(), "main bitmap width");
            Check.Equal(3, mainPic["height"]!.GetValue<int>(), "main bitmap height");
            Check.Equal(2.0, mainPic["size"]!.GetValue<double>(), "main plan size");
            Check.Equal(0.5, mainPic["alpha"]!.GetValue<double>(), "main plan alpha");
            Check.Equal("over", mainPic["depth"]!.GetValue<string>(), "main depth");
            Check.Equal(80.0, tinted["light"]!["radius"]!.GetValue<double>(), "light radius metadata");
        });

        runner.Case("decorations: floor, platform, ceiling, wall and corner anchors compute exact placements", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/small.png", 8, 12);

            var floorG = Air(30, 20);
            Fill(floorG, '#', 0, 12, 29, 19);
            p.WriteText("rooms/floor.json", GridRoom(floorG, 12, 12));

            var platformG = Air(30, 20);
            Fill(platformG, '#', 0, 12, 29, 19);
            Fill(platformG, '=', 10, 9, 15, 9);
            p.WriteText("rooms/platform.json", GridRoom(platformG, 12, 12, allowUnreachable: true));

            var ceilingG = Air(30, 20);
            Fill(ceilingG, '#', 0, 0, 29, 2);
            Fill(ceilingG, '#', 0, 12, 29, 19);
            p.WriteText("rooms/ceiling.json", GridRoom(ceilingG, 12, 12));

            var wallG = Air(30, 20);
            Fill(wallG, '#', 0, 12, 29, 19);
            Fill(wallG, '#', 0, 0, 1, 5);
            Fill(wallG, '#', 28, 0, 29, 5);
            p.WriteText("rooms/wall.json", GridRoom(wallG, 12, 12));

            var cornerG = Air(30, 20);
            Fill(cornerG, '#', 0, 12, 29, 19);
            Fill(cornerG, '#', 20, 11, 21, 11);
            p.WriteText("rooms/corner.json", GridRoom(cornerG, 12, 12));

            var compiled = Compile(p, b =>
            {
                b.AddDecoration("small", new DecorationDefinition { Variants = [new("assets/small.png")] });
                b.AddDecorationRegion("floorSpot", "Floor", 14, 11, 1, 1);
                b.AddDecorationRegion("platformSpot", "Platform", 12, 8, 1, 1);
                b.AddDecorationRegion("ceilingSpot", "Ceiling", 14, 3, 1, 1);
                b.AddDecorationRegion("ceilingAuto", "Ceiling", 16, 3, 1, 1);
                b.AddDecorationRegion("wallSpot", "Wall", 2, 4, 1, 1);
                b.AddDecorationRegion("wallEast", "Wall", 27, 4, 1, 1);
                b.AddDecorationRegion("cornerSpot", "Corner", 19, 11, 1, 1);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "floorRule", Decoration = "small", Rooms = ["Floor"], Anchors = DecorationAnchors.Floor,
                    EligibleRegions = ["floorSpot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "platformRule", Decoration = "small", Rooms = ["Platform"], Anchors = DecorationAnchors.Platform,
                    EligibleRegions = ["platformSpot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "ceilingRule", Decoration = "small", Rooms = ["Ceiling"], Anchors = DecorationAnchors.Ceiling,
                    EligibleRegions = ["ceilingSpot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "ceilingAutoRule", Decoration = "small", Rooms = ["Ceiling"], Anchors = DecorationAnchors.Ceiling,
                    Orientation = DecorationAnchorOrientation.AutoFlip, EligibleRegions = ["ceilingAuto"], MaxPerRoom = 1,
                    AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "wallRule", Decoration = "small", Rooms = ["Wall"], Anchors = DecorationAnchors.Wall,
                    EligibleRegions = ["wallSpot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "wallAutoRule", Decoration = "small", Rooms = ["Wall"], Anchors = DecorationAnchors.Wall,
                    Orientation = DecorationAnchorOrientation.AutoFlip, EligibleRegions = ["wallEast"], MaxPerRoom = 1,
                    AvoidEntrances = false, Required = true,
                });
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "cornerRule", Decoration = "small", Rooms = ["Corner"], Anchors = DecorationAnchors.Corner,
                    EligibleRegions = ["cornerSpot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
            }, "Floor", "Platform", "Ceiling", "Wall", "Corner");
            Fixtures.Clean(compiled.Report);
            Check.True(compiled.Files is not null, "files built");

            void CheckAt(string room, string rule, int x, int y)
            {
                var entry = ExtPictures(compiled, room).Single(e => e["rule"]!.GetValue<string>() == rule);
                Check.Equal(x, entry["x"]!.GetValue<int>(), rule + " x");
                Check.Equal(y, entry["y"]!.GetValue<int>(), rule + " y");
                Check.Equal(8, entry["width"]!.GetValue<int>(), rule + " width");
                Check.Equal(12, entry["height"]!.GetValue<int>(), rule + " height");
                var img = Baked(compiled, entry);
                Check.Equal(8, img.Width, rule + " baked width");
                Check.Equal(12, img.Height, rule + " baked height");
            }

            CheckAt("Floor", "floorRule", 14 * 24 + 12 - 4, 12 * 24 - 12);       // (344, 276)
            CheckAt("Platform", "platformRule", 12 * 24 + 12 - 4, 9 * 24 - 12);  // (296, 204)
            CheckAt("Ceiling", "ceilingRule", 14 * 24 + 12 - 4, 3 * 24);          // (344, 72)
            CheckAt("Ceiling", "ceilingAutoRule", 16 * 24 + 12 - 4, 3 * 24);      // (392, 72)
            CheckAt("Wall", "wallRule", 2 * 24, 4 * 24 + 12 - 6);                 // (48, 102)
            CheckAt("Wall", "wallAutoRule", 28 * 24 - 8, 4 * 24 + 12 - 6);        // (664, 102)
            CheckAt("Corner", "cornerRule", 20 * 24 - 8, 12 * 24 - 12);           // (472, 276)

            var ceilingRule = ExtPictures(compiled, "Ceiling").Single(e => e["rule"]!.GetValue<string>() == "ceilingRule");
            var ceilingAuto = ExtPictures(compiled, "Ceiling").Single(e => e["rule"]!.GetValue<string>() == "ceilingAutoRule");
            Check.False(ceilingRule["flipY"]!.GetValue<bool>(), "as-authored ceiling keeps upright");
            Check.True(ceilingAuto["flipY"]!.GetValue<bool>(), "auto ceiling flips vertically");
            Check.False(ceilingAuto["flipX"]!.GetValue<bool>(), "auto ceiling does not flip horizontally");
            var wallRule = ExtPictures(compiled, "Wall").Single(e => e["rule"]!.GetValue<string>() == "wallRule");
            var wallAuto = ExtPictures(compiled, "Wall").Single(e => e["rule"]!.GetValue<string>() == "wallAutoRule");
            Check.False(wallRule["flipX"]!.GetValue<bool>(), "west wall stays canonical");
            Check.True(wallAuto["flipX"]!.GetValue<bool>(), "east wall auto-mirrors");

            var plainWall = Baked(compiled, wallRule);
            var mirroredWall = Baked(compiled, wallAuto);
            for (int y = 0; y < 12; y++)
                for (int x = 0; x < 8; x++)
                    Check.Equal(plainWall.GetPixel(7 - x, y), mirroredWall.GetPixel(x, y), $"auto wall mirror pixel {x},{y}");
        });

        runner.Case("decorations: rules avoid entrances and interactive markers and honour regions", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 8);
            var def = new DecorationDefinition { Variants = [new("assets/art.png")] };

            // AvoidEntrances default margin 1 on a 20 wide flat room leaves only columns 9 and 10.
            var avoided = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 10, AvoidEntrances = true, EntranceMargin = 1,
                });
            });
            Fixtures.Clean(avoided.Report);
            var avoidedPics = ExtPictures(avoided, "A");
            Check.Equal(2, avoidedPics.Count, "door zone excludes 18 of 20 floor cells");
            var allowedCols = avoidedPics.Select(e => (e["x"]!.GetValue<int>() - 8) / 24).OrderBy(c => c).ToArray();
            Check.SequenceEqual([9, 10], allowedCols, "only central columns 9 and 10 remain");

            // Disabling avoidance places on every floor cell, including next to both doors.
            var unconstrained = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "all", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 20, AvoidEntrances = false,
                });
            });
            Fixtures.Clean(unconstrained.Report);
            var allCols = ExtPictures(unconstrained, "A").Select(e => (e["x"]!.GetValue<int>() - 8) / 24).OrderBy(c => c).ToArray();
            Check.Equal(20, allCols.Length, "all floor cells used");
            Check.SequenceEqual(Enumerable.Range(0, 20), allCols, "all columns 0..19");

            // Interactive markers keep decorations out (default marker margin 0).
            p.WriteText("rooms/a.json", FlatRoom(markers: [Marker("Examinable", 9, 7, props: new Dictionary<string, string> { ["customId"] = "m.text" })]));
            var markerAvoided = Compile(p, b =>
            {
                b.AddText("m.text", "Marker notice", "A template Examinable marker used by the room.");
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 10, AvoidEntrances = true, EntranceMargin = 1, AvoidMarkers = true,
                });
            });
            Fixtures.Clean(markerAvoided.Report);
            var markerPics = ExtPictures(markerAvoided, "A");
            Check.Equal(1, markerPics.Count, "marker cell 9 excluded, only column 10 left");
            Check.Equal(10, (markerPics[0]["x"]!.GetValue<int>() - 8) / 24, "placed in column 10");

            // Marker margin 1 removes column 10 as well: optional rules warn, required rules error.
            var marginWarn = Validate(p, b =>
            {
                b.AddText("m.text", "Marker notice", "A template Examinable marker used by the room.");
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 10, AvoidEntrances = true, EntranceMargin = 1, AvoidMarkers = true, MarkerMargin = 1,
                });
            }, "A");
            Check.True(marginWarn.IsValid, marginWarn.Format());
            Fixtures.HasWarning(marginWarn, DecorationCodes.RuleUnsatisfied);
            var marginError = Validate(p, b =>
            {
                b.AddText("m.text", "Marker notice", "A template Examinable marker used by the room.");
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 10, AvoidEntrances = true, EntranceMargin = 1, AvoidMarkers = true, MarkerMargin = 1, Required = true,
                });
            }, "A");
            Fixtures.HasError(marginError, DecorationCodes.RuleUnsatisfied);

            // Custom excluded region acts as a keep-out zone; unknown regions and bad regions are errors.
            p.WriteText("rooms/a.json", FlatRoom());
            var excluded = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRegion("keep", "A", 9, 7, 2, 1);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    MaxPerRoom = 10, AvoidEntrances = true, EntranceMargin = 1, ExcludedRegions = ["keep"], Required = true,
                });
            }, "A");
            Fixtures.HasError(excluded, DecorationCodes.RuleUnsatisfied, "none could be placed");
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "doors", Decoration = "art", Rooms = ["A"], ExcludedRegions = ["no-such-region"],
                });
            }, "A"), DecorationCodes.RuleInvalid, "unknown region");
            Fixtures.HasError(Validate(p, b => b.AddDecorationRegion("oops", "A", 18, 0, 5, 5), "A"),
                DecorationCodes.RegionInvalid, "outside room");
            Fixtures.HasError(Validate(p, b => b.AddDecorationRegion("stairs", "A", 0, 0, 1, 1), "A"),
                DecorationCodes.RegionInvalid, "built-in");
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddObjectType(DecorationObjectType.MetadataOnly("dup"));
                b.AddObjectType(DecorationObjectType.MetadataOnly("dup"));
            }, "A"), DecorationCodes.ObjectTypeInvalid, "more than once");
        });

        runner.Case("decorations: explicit placements validate targets, bounds, glow and room capacity", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 12);
            var def = new DecorationDefinition { Variants = [new("assets/art.png")] };
            var bigGlow = new PngImage(24, 24);
            bigGlow.Fill(255, 255, 255, 255);
            p.WriteBytes("assets/glow.png", bigGlow.Encode());

            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", def); b.PlaceDecoration("NoSuch", "art", 0, 0); }, "A"),
                DecorationCodes.PlacementInvalid, "not defined");
            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", def); b.PlaceDecoration("A", "missing", 0, 0); }, "A"),
                DecorationCodes.PlacementInvalid, "not defined");
            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", def); b.PlaceDecoration("A", "art", -1, 0); }, "A"),
                DecorationCodes.PlacementInvalid, "does not fit");
            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", def); b.PlaceDecoration("A", "art", 473, 0); }, "A"),
                DecorationCodes.PlacementInvalid, "does not fit");
            Fixtures.HasError(Validate(p, b => { b.AddDecoration("art", def); b.PlaceDecoration("A", "art", 0, 373); }, "A"),
                DecorationCodes.PlacementInvalid, "does not fit");
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("big", new DecorationDefinition { Variants = [new("assets/art.png")], Scale = 2 });
                b.PlaceDecoration("A", "big", 470, 0);
            }, "A"), DecorationCodes.PlacementInvalid, "does not fit");
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("lit", new DecorationDefinition
                {
                    Variants = [new("assets/art.png")],
                    Light = new DecorationLight("assets/glow.png", OffsetX: -20),
                });
                b.PlaceDecoration("A", "lit", 0, 0);
            }, "A"), DecorationCodes.PlacementInvalid, "glow");

            var valid = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.PlaceDecoration("A", "art", 30, 40);
            });
            Fixtures.Clean(valid.Report);
            var entry = ExtPictures(valid, "A").Single();
            Check.True(entry["explicit"]!.GetValue<bool>(), "explicit marker");
            Check.Equal("explicit", entry["rule"]!.GetValue<string>(), "explicit rule name");
            Check.Equal(30, entry["x"]!.GetValue<int>(), "explicit x");
            Check.Equal(40, entry["y"]!.GetValue<int>(), "explicit y");
            Check.Equal(30, ActualPictures(valid, "BF_TestBiome_A").Single()["x"]!.GetValue<int>(), "plan picture x");

            // 64 existing pictures fill the room: explicit decoration overflows the shared cap.
            p.WritePng("assets/dot.png", 1, 1, (200, 10, 10, 255));
            var full = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddPicture("dot", "assets/dot.png");
                for (int i = 0; i < 64; i++) b.PlacePicture("A", "dot", 0, 0);
                b.PlaceDecoration("A", "art", 10, 10);
            }, "A");
            Fixtures.HasError(full, DecorationCodes.CapacityExceeded, "64");

            // 62 existing pictures leave 2 slots: optional max 5 is trimmed with a warning, min 3 errors.
            var trimmed = BiomeCompiler.CreateFiles(MakeCapacityBiome(p, def, 62, minPerRoom: 0, maxPerRoom: 5), p.Root);
            Check.True(trimmed.Report.IsValid, trimmed.Report.Format());
            Fixtures.HasWarning(trimmed.Report, DecorationCodes.CapacityLimited);
            Check.Equal(2, ExtPictures(trimmed, "A").Count, "only two decoration slots remain");
            Check.Equal(64, ActualPictures(trimmed, "BF_TestBiome_A").Count, "room plan picture cap is 64");

            var blocked = Validate(p, b =>
            {
                ConfigureCapacity(b, def, 62, minPerRoom: 3, maxPerRoom: 5);
            }, "A");
            Fixtures.HasError(blocked, DecorationCodes.CapacityExceeded, "picture slot");

            // A glow costs a second picture slot.
            p.WritePng("assets/tinyglow.png", 2, 2, (255, 255, 200, 255));
            var glowOverflow = Validate(p, b =>
            {
                b.AddDecoration("lit", new DecorationDefinition
                {
                    Variants = [new("assets/art.png")],
                    Light = new DecorationLight("assets/tinyglow.png"),
                });
                b.AddPicture("dot", "assets/dot.png");
                for (int i = 0; i < 63; i++) b.PlacePicture("A", "dot", 0, 0);
                b.PlaceDecoration("A", "lit", 10, 10);
            }, "A");
            Fixtures.HasError(glowOverflow, DecorationCodes.CapacityExceeded, "needs 2");
        });

        runner.Case("decorations: rules enforce counts, spacing, repeats, biome caps, points and room selection", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 8);
            var def = new DecorationDefinition { Variants = [new("assets/art.png")] };

            // SpacingCells keeps selected anchors apart.
            var spaced = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "spaced", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 4, SpacingCells = 3, Required = true,
                });
            });
            Fixtures.Clean(spaced.Report);
            var spacedCols = ExtPictures(spaced, "A").Select(e => (e["x"]!.GetValue<int>() - 8) / 24).OrderBy(c => c).ToArray();
            Check.Equal(4, spacedCols.Length, "four placements requested");
            for (int i = 1; i < spacedCols.Length; i++)
                Check.True(spacedCols[i] - spacedCols[i - 1] >= 3, $"spacing 3 kept between {spacedCols[i - 1]} and {spacedCols[i]}");

            // CountPerRoom exact and room selection/exclusion.
            var counted = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "counted", Decoration = "art", Rooms = ["A", "B"], Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, CountPerRoom = 2, MinPerRoom = 2, MaxPerRoom = 2, Required = true,
                });
            });
            Fixtures.Clean(counted.Report);
            Check.Equal(2, ExtPictures(counted, "A").Count, "A gets two");
            Check.Equal(2, ExtPictures(counted, "B").Count, "B gets two");
            Check.Equal(0, ExtPictures(counted, "C").Count, "C not selected");

            var excludedRooms = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "exclude", Decoration = "art", Rooms = ["A", "B", "C"], ExcludeRooms = ["B"],
                    Anchors = DecorationAnchors.Floor, AvoidEntrances = false, CountPerRoom = 1, MinPerRoom = 1, MaxPerRoom = 1, Required = true,
                });
            });
            Fixtures.Clean(excludedRooms.Report);
            Check.Equal(1, ExtPictures(excludedRooms, "A").Count, "A placed");
            Check.Equal(0, ExtPictures(excludedRooms, "B").Count, "B excluded");
            Check.Equal(1, ExtPictures(excludedRooms, "C").Count, "C placed");

            // Spacing can make the minimum unreachable.
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "spaced", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 8, MinPerRoom = 8, SpacingCells = 10,
                });
            }, "A"), DecorationCodes.RuleUnsatisfied, "requires at least 8");

            // Zero candidates: optional warns, required errors.
            var zeroOptional = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "none", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    EligibleRegions = ["stairs"], AvoidEntrances = false, MaxPerRoom = 1,
                });
            }, "A");
            Check.True(zeroOptional.IsValid, zeroOptional.Format());
            Fixtures.HasWarning(zeroOptional, DecorationCodes.RuleUnsatisfied);
            var zeroRequired = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "none", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    EligibleRegions = ["stairs"], AvoidEntrances = false, MaxPerRoom = 1, Required = true,
                });
            }, "A");
            Fixtures.HasError(zeroRequired, DecorationCodes.RuleUnsatisfied, "requires at least");

            // MaxPerBiome caps across rooms (rooms processed in name order) and MinPerBiome is checked.
            var capped = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "capped", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 5, MaxPerBiome = 3,
                });
            });
            Fixtures.Clean(capped.Report);
            Check.Equal(3, ExtPictures(capped, "A").Count, "A uses the three-decor biome budget");
            Check.Equal(0, ExtPictures(capped, "B").Count, "B gets none after quota");
            Check.Equal(0, ExtPictures(capped, "C").Count, "C gets none after quota");

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "capped", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 1, MaxPerBiome = 1, MinPerRoom = 1,
                });
            }), DecorationCodes.RuleUnsatisfied, "MaxPerBiome");

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "few", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 1, MinPerBiome = 4,
                });
            }), DecorationCodes.RuleUnsatisfied, "MinPerBiome");

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "repeat", Decoration = "art", Anchors = DecorationAnchors.Floor,
                    AvoidEntrances = false, MaxPerRoom = 2, Repeat = false,
                });
            }), DecorationCodes.RuleInvalid, "Repeat=false");

            var disabled = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "off", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor, MaxPerRoom = 0,
                });
            }, "A");
            Check.True(disabled.IsValid && disabled.WarningCount == 0, disabled.Format());

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule { Name = "badRoom", Decoration = "art", Rooms = ["NoSuch"] });
            }, "A"), DecorationCodes.RuleInvalid, "not defined");

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule { Name = "dup", Decoration = "art", Rooms = ["A"] });
                b.AddDecorationRule(new DecorationRule { Name = "dup", Decoration = "art", Rooms = ["A"] });
            }, "A"), DecorationCodes.RuleInvalid, "more than once");

            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "noAnchor", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.None,
                });
            }, "A"), DecorationCodes.RuleInvalid, "Anchors");

            // Point anchors use exact top-left pixels; out-of-bounds points warn/error via candidate availability.
            var pointed = Compile(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "point", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Point,
                    PointX = 100, PointY = 50, MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
            });
            Fixtures.Clean(pointed.Report);
            var pointEntry = ExtPictures(pointed, "A").Single();
            Check.Equal(100, pointEntry["x"]!.GetValue<int>(), "point x");
            Check.Equal(50, pointEntry["y"]!.GetValue<int>(), "point y");

            var pointOutOptional = Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "pointOut", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Point,
                    PointX = 476, PointY = 50, MaxPerRoom = 1, AvoidEntrances = false,
                });
            }, "A");
            Check.True(pointOutOptional.IsValid, pointOutOptional.Format());
            Fixtures.HasWarning(pointOutOptional, DecorationCodes.RuleUnsatisfied);
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddDecoration("art", def);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "pointOut", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Point,
                    PointX = 476, PointY = 50, MaxPerRoom = 1, AvoidEntrances = false, Required = true,
                });
            }, "A"), DecorationCodes.RuleUnsatisfied, "Point coordinates");
        });

        runner.Case("decorations: Examinable rules emit validated native markers and require matching text", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 12);
            var def = new DecorationDefinition { Variants = [new("assets/art.png")] };
            var biome = BiomeFor(p, "A");
            biome.AddText("test.notice", "Test Notice", "A notice placed by the decorations feature.");
            biome.AddObjectType(DecorationObjectType.Examinable("notice", "test.notice", xr: 0.25, yr: -0.5));
            biome.AddDecoration("art", def);
            biome.AddDecorationRegion("spot", "A", 10, 7, 1, 1);
            biome.AddDecorationRule(new DecorationRule
            {
                Name = "notices", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                EligibleRegions = ["spot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true, ObjectType = "notice",
            });
            var report = biome.Validate(p.Root);
            Fixtures.Clean(report);
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Fixtures.Clean(compiled.Report);
            Check.True(compiled.Files is not null, "files built");

            var room = compiled.Resolved!.RoomByName["A"];
            var marker = room.Markers.Single(m => m.Type == "Examinable");
            Check.Equal(10, marker.X, "marker x");
            Check.Equal(7, marker.Y, "marker y");
            Check.Equal(1, marker.W, "marker width");
            Check.Equal(1, marker.H, "marker height");
            Check.Equal("test.notice", marker.Properties["customId"], "marker customId");
            Check.Equal("0.25", marker.Properties["xr"], "marker xr");
            Check.Equal("-0.5", marker.Properties["yr"], "marker yr");

            var layout = ParseObj(compiled.Files!["layout/rooms.json"]!);
            var layoutMarker = At(At(At(layout, "rooms"), "BF_TestBiome_A"), "markers")!.AsArray()
                .Single(m => m!["type"]!.GetValue<string>() == "Examinable")!;
            Check.Equal(10, layoutMarker["x"]!.GetValue<int>(), "layout marker x");
            Check.Equal(7, layoutMarker["y"]!.GetValue<int>(), "layout marker y");
            Check.Equal("test.notice", layoutMarker["customId"]!.GetValue<string>(), "layout marker customId");
            var tmx = Encoding.UTF8.GetString(compiled.Files!["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]);
            Check.Contains(tmx, "Examinable", "tmx exports marker");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files!["layout/A.txt"]), "?", "layout shows marker");
            Check.Contains(Encoding.UTF8.GetString(compiled.Files!["mods/environment/texts.json"]), "Test Notice", "texts exported");

            var entry = ExtPictures(compiled, "A").Single();
            Check.Equal("notice", entry["objectType"]!.GetValue<string>(), "plan metadata object type");
            Check.Equal("examinable", entry["objectInteraction"]!.GetValue<string>(), "plan metadata interaction");
            Check.Equal(10, entry["marker"]!["x"]!.GetValue<int>(), "plan metadata marker x");
            Check.Equal(7, entry["marker"]!["y"]!.GetValue<int>(), "plan metadata marker y");
            Check.Equal("test.notice", entry["marker"]!["customId"]!.GetValue<string>(), "plan metadata marker customId");
            var generation = ParseObj(compiled.Files!["generation.json"]!);
            var decoGen = DecorationArtifactsForTest(generation);
            Check.Equal(1, decoGen["examinableMarkerCount"]!.GetValue<int>(), "generation marker count");
            var markerList = decoGen["examinableMarkers"]!.AsArray();
            Check.Equal(1, markerList.Count, "one marker listed");
            Check.Equal("A", markerList[0]!["room"]!.GetValue<string>(), "generation marker room");
            Check.Equal(10, markerList[0]!["x"]!.GetValue<int>(), "generation marker x");

            // Missing text on an Examinable object type is an error.
            var p2 = new TestProject();
            Fixtures.HasError(Validate(p2, b =>
            {
                b.AddDecoration("art", Def());
                b.AddObjectType(DecorationObjectType.Examinable("notice", "missing.text"));
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "notices", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    ObjectType = "notice",
                });
            }, "A"), DecorationCodes.ObjectTypeInvalid, "missing.text");

            // Unregistered object type on a rule is an error.
            Fixtures.HasError(Validate(p2, b =>
            {
                b.AddDecoration("art", Def());
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "notices", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                    ObjectType = "ghost",
                });
            }, "A"), DecorationCodes.ObjectTypeInvalid, "not registered");

            // Examinable requires exactly Floor anchors.
            Fixtures.HasError(Validate(p2, b =>
            {
                b.AddDecoration("art", Def());
                b.AddText("test.notice", "Test Notice", "Caption");
                b.AddObjectType(DecorationObjectType.Examinable("notice", "test.notice"));
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "notices", Decoration = "art", Rooms = ["A"],
                    Anchors = DecorationAnchors.Floor | DecorationAnchors.Platform, ObjectType = "notice",
                });
            }, "A"), DecorationCodes.ExaminableInvalid, "require exactly");
        });

        runner.Case("decorations: Examinable placement rejects unreachable, misaligned, duplicate and lift conflicts", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 12);
            var def = new DecorationDefinition { Variants = [new("assets/art.png")] };

            void NoticeSetup(Biome b)
            {
                b.AddText("test.notice", "Test Notice", "A notice placed by the decorations feature.");
                b.AddObjectType(DecorationObjectType.Examinable("notice", "test.notice"));
                b.AddDecoration("art", def);
            }

            // A valid explicit Examinable placement derives its marker cell from the bottom centre.
            var explicitOk = Compile(p, b =>
            {
                NoticeSetup(b);
                b.PlaceDecoration("A", "art", 248, 180, objectType: "notice");
            }, "A");
            Fixtures.Clean(explicitOk.Report);
            Check.True(explicitOk.Files is not null, "files built");
            var explicitMarker = explicitOk.Resolved!.RoomByName["A"].Markers.Single(m => m.Type == "Examinable");
            Check.Equal(10, explicitMarker.X, "explicit marker x");
            Check.Equal(7, explicitMarker.Y, "explicit marker y");
            Check.Equal("test.notice", explicitMarker.Properties["customId"], "explicit marker text");

            // Misaligned bottom edge (not on a 24px floor boundary).
            Fixtures.HasError(Validate(p, b =>
            {
                NoticeSetup(b);
                b.PlaceDecoration("A", "art", 248, 181, objectType: "notice");
            }, "A"), DecorationCodes.ExaminableInvalid, "boundary");

            // Duplicate Examinable marker cell is rejected.
            Fixtures.HasError(Validate(p, b =>
            {
                NoticeSetup(b);
                b.PlaceDecoration("A", "art", 248, 180, objectType: "notice")
                    .PlaceDecoration("A", "art", 248, 180, objectType: "notice");
            }, "A"), DecorationCodes.ExaminableInvalid, "already has a Examinable marker");

            // Unreachable ledge: procedural rule candidate is filtered, required rule errors.
            var ledge = Air(30, 24);
            Fill(ledge, '#', 0, 18, 29, 23);
            Fill(ledge, '#', 10, 6, 15, 7);
            p.WriteText("rooms/ledge.json", GridRoom(ledge, 18, 18, allowUnreachable: true));
            var unreachableRule = Validate(p, b =>
            {
                NoticeSetup(b);
                b.AddDecorationRegion("spot", "Ledge", 12, 5, 1, 1);
                b.AddDecorationRule(new DecorationRule
                {
                    Name = "notices", Decoration = "art", Rooms = ["Ledge"], Anchors = DecorationAnchors.Floor,
                    EligibleRegions = ["spot"], MaxPerRoom = 1, AvoidEntrances = false, Required = true, ObjectType = "notice",
                });
            }, "Ledge");
            Fixtures.HasError(unreachableRule, DecorationCodes.RuleUnsatisfied, "cannot be reached");

            // Explicit placement on the unreachable ledge is rejected by the Examinable validator.
            Fixtures.HasError(Validate(p, b =>
            {
                NoticeSetup(b);
                b.PlaceDecoration("Ledge", "art", 12 * 24 + 12 - 4, 6 * 24 - 12, objectType: "notice");
            }, "Ledge"), DecorationCodes.ExaminableInvalid, "cannot be reached");

            // Examinable cannot share a room with a lift.
            p.WriteText("rooms/lift.json", LiftRoom());
            Fixtures.HasError(Validate(p, b =>
            {
                NoticeSetup(b);
                b.PlaceDecoration("Lift", "art", 24 * 24 + 12 - 4, 16 * 24 - 12, objectType: "notice");
            }, "Lift"), DecorationCodes.ExaminableInvalid, "lift");
        });

        runner.Case("decorations: metadata-only object types are honest plan metadata extension points", () =>
        {
            using var p = new TestProject();
            WritePattern(p, "assets/art.png", 8, 8);
            var biome = BiomeFor(p, "A");
            biome.AddObjectType(DecorationObjectType.MetadataOnly("custom.altar", "Requires the ExampleRuntime mod"));
            biome.AddDecoration("art", new DecorationDefinition { Variants = [new("assets/art.png")] });
            biome.AddDecorationRule(new DecorationRule
            {
                Name = "altars", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                AvoidEntrances = false, MaxPerRoom = 1, Required = true, ObjectType = "custom.altar",
            });
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Fixtures.HasWarning(report, DecorationCodes.MetadataOnlyObject);
            Check.True(report.Issues.Any(i => i.Code == DecorationCodes.MetadataOnlyObject && i.Message.Contains("not native-playable", StringComparison.OrdinalIgnoreCase)),
                "warning clearly states metadata-only limitation");

            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            Check.False(compiled.Resolved!.RoomByName["A"].Markers.Any(m => m.Type == "Examinable"), "no native marker emitted");

            var plan = ParseObj(compiled.Files!["plan/biome-plan.json"]!);
            var type = At(At(At(plan, "extensions"), "decorations"), "objectTypes")!["custom.altar"]!;
            Check.Equal("metadata", type["interaction"]!.GetValue<string>(), "plan interaction");
            Check.False(type["nativePlayable"]!.GetValue<bool>(), "not native-playable");
            Check.Equal("Requires the ExampleRuntime mod", type["note"]!.GetValue<string>(), "note preserved");
            Check.Contains(type["runtimeNote"]!.GetValue<string>(), "not native-playable", "runtime note");
            var entry = ExtPictures(compiled, "A").Single();
            Check.Equal("custom.altar", entry["objectType"]!.GetValue<string>(), "placement object type");
            Check.Equal("metadata", entry["objectInteraction"]!.GetValue<string>(), "placement interaction");
            Check.True(At(entry, "marker") is null, "no marker metadata on placement");

            var generation = DecorationArtifactsForTest(ParseObj(compiled.Files!["generation.json"]!));
            Check.Equal(0, generation["examinableMarkerCount"]!.GetValue<int>(), "no Examinable markers");
            Check.Contains(generation["metadataOnlyObjects"]!.ToJsonString(), "custom.altar", "metadata-only list");
            Check.True(generation["limitations"]!.AsArray().Count > 0, "limitations documented in generation extension");
            var tmx = Encoding.UTF8.GetString(compiled.Files!["game/rooms/tmx/Common/BF_TestBiome_A.tmx"]);
            Check.NotContains(tmx, "Examinable", "no Examinable marker in tmx");
        });

        runner.Case("decorations: generated plans parse and render through the existing Scene", () =>
        {
            using var p = new TestProject();
            p.WriteText("rooms/a.json", FlatRoom());
            p.WriteText("rooms/b.json", FlatRoom());
            p.WriteText("rooms/c.json", FlatRoom());
            WritePattern(p, "assets/art.png", 6, 8);
            var glow = new PngImage(4, 4);
            glow.Fill(255, 230, 120, 255);
            p.WriteBytes("assets/glow.png", glow.Encode());
            var biome = new Biome("BF_ExampleBiome")
            {
                DisplayName = "Example Biome",
                FloorPattern = "assets/floor.png",
                Background = "assets/bg.png",
                EnemyCatalog = "data/enemies.json",
            };
            biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/b.json").AddRoom("C", "rooms/c.json");
            biome.AddPool("p", "A", "B", "C").AddWay("p", "p");
            biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.AddDecoration("emblem", new DecorationDefinition
            {
                Variants = [new("assets/art.png")], Rotation = 90, FlipX = true, Tint = "#c08040",
                Opacity = 0.7, Scale = 1.5, Depth = "over",
                Light = new DecorationLight("assets/glow.png", Alpha: 0.75, Pulse: 0.2, Radius: 60),
            });
            biome.AddDecorationRule(new DecorationRule
            {
                Name = "emblems", Decoration = "emblem", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
                AvoidEntrances = false, MaxPerRoom = 1, Required = true,
            });
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Fixtures.Clean(compiled.Report);
            Check.True(compiled.Files is not null, "files built");
            using var stream = new MemoryStream(compiled.Files!["plan/biome-plan.json"]);
            var plan = BiomePlan.Parse(stream);
            var room = plan.Rooms["BF_ExampleBiome_A"];
            Check.Equal(2, room.Pictures.Length, "glow + main decoration pictures parsed");
            var ext = ExtPictures(compiled, "A");
            Check.Equal(1, ext.Count, "one extension entry");
            var entry = ext[0];
            var mainPicture = room.Pictures.Single(pic => pic.File == entry["file"]!.GetValue<string>());
            Check.True(mainPicture.File.StartsWith("biomes/examplebiome/dec-", StringComparison.Ordinal), "generated picture file");
            Check.Equal(1.5, mainPicture.Size, "plan size");
            Check.Equal(0.7, mainPicture.Alpha, "plan alpha");
            Check.Equal("over", mainPicture.Depth, "plan depth");
            Check.Equal(entry["width"]!.GetValue<int>(), mainPicture.Width, "plan width matches baked asset");
            Check.Equal(entry["height"]!.GetValue<int>(), mainPicture.Height, "plan height matches baked asset");
            Check.Equal(8, mainPicture.Width, "rotated bitmap width");
            Check.Equal(6, mainPicture.Height, "rotated bitmap height");
            Check.True(compiled.Files!.ContainsKey("plan/" + mainPicture.File), "baked asset file present");
            var image = PngImage.Decode(compiled.Files!["plan/" + mainPicture.File]);
            Check.Equal(mainPicture.Width, image.Width, "baked png width");
            Check.Equal(mainPicture.Height, image.Height, "baked png height");
            var glowPicture = room.Pictures.Single(pic => pic.File == entry["light"]!["file"]!.GetValue<string>());
            Check.Equal(0.75, glowPicture.Alpha, "glow plan alpha");
            Check.Equal(0.2, glowPicture.Pulse, "glow plan pulse");
            Check.True(Array.IndexOf(room.Pictures, glowPicture) < Array.IndexOf(room.Pictures, mainPicture), "glow drawn before main");

            // Render the built plan through the existing Scene implementation (test doubles).
            string outDir = Path.Combine(p.Root, "out");
            var built = BiomeCompiler.Build(biome, p.Root, outDir, new BiomeBuildOptions { UseGameTools = false });
            Check.True(built.Success, built.Report.Format());
            string previousRoot = dc.hxd.Loader.Root;
            try
            {
                dc.hxd.Loader.Root = Path.Combine(outDir, "plan");
                var scenePlan = BiomePlan.Parse(File.OpenRead(Path.Combine(outDir, "plan", "biome-plan.json")));
                var roomPlan = scenePlan.Rooms["BF_ExampleBiome_A"];
                var level = new dc.pr.Level();
                var placed = new dc.level.Room { x = 20, y = 20, wid = roomPlan.Width, hei = roomPlan.Height, tplName = "BF_ExampleBiome_A" };
                for (int i = 0; i < roomPlan.Collision.Length; i++)
                {
                    int flag = roomPlan.Collision[i] switch { 1 => 3, 2 => 11, 3 => 16, 6 => 512, 7 => 1536, _ => 0 };
                    if (flag != 0)
                        level.map.collisions.Values[(placed.x + i % roomPlan.Width) + (placed.y + i / roomPlan.Width) * level.map.wid] = flag;
                }
                foreach (int cell in roomPlan.Loose)
                    level.map.collisions.Values[(placed.x + cell % roomPlan.Width) + (placed.y + cell / roomPlan.Width) * level.map.wid] = 3;

                using var scene = new Scene(level, [new PlacedRoom("BF_ExampleBiome_A", placed, roomPlan)], scenePlan);
                scene.Build();
                double viewX = (placed.x + roomPlan.Width / 2.0) * 24, viewY = (placed.y + roomPlan.West) * 24 - 60;
                scene.Update(viewX, viewY, 640, 400, 0.25);

                static IEnumerable<dc.h2d.Object> All(dc.h2d.Object node) => node.Children.SelectMany(c => All(c).Prepend(c));
                var bitmaps = level.scroller.Children.SelectMany(All).OfType<dc.h2d.Bitmap>().ToList();
                var mainBitmap = bitmaps.Single(b => b.tile.File == mainPicture.File);
                Check.Equal(placed.x * 24.0 + mainPicture.X, mainBitmap.Parent!.x + mainBitmap.x, "scene main x");
                Check.Equal(placed.y * 24.0 + mainPicture.Y, mainBitmap.Parent.y + mainBitmap.y, "scene main y");
                Check.Equal(1.5, mainBitmap.scaleX, "scene main scale");
                Check.Equal(0.7, mainBitmap.alpha, "scene main alpha");
                Check.Equal(mainPicture.Width, mainBitmap.tile.width, "scene main bitmap width");
                Check.Equal(mainPicture.Height, mainBitmap.tile.height, "scene main bitmap height");
                var glowBitmap = bitmaps.Single(b => b.tile.File == glowPicture.File);
                Check.Equal(placed.x * 24.0 + glowPicture.X, glowBitmap.Parent!.x + glowBitmap.x, "scene glow x");
                Check.Equal(placed.y * 24.0 + glowPicture.Y, glowBitmap.Parent.y + glowBitmap.y, "scene glow y");
                Check.True(glowBitmap.alpha > 0 && glowBitmap.alpha <= 1, "scene glow alpha in range");
                Check.Equal(4, glowBitmap.tile.width, "scene glow bitmap width");
                scene.Dispose();
            }
            finally
            {
                dc.hxd.Loader.Root = previousRoot;
            }
        });
    }

    private static Biome MakeCapacityBiome(TestProject p, DecorationDefinition def, int existing, int minPerRoom, int maxPerRoom)
    {
        var biome = BiomeFor(p, "A");
        ConfigureCapacity(biome, def, existing, minPerRoom, maxPerRoom);
        return biome;
    }

    private static void ConfigureCapacity(Biome b, DecorationDefinition def, int existing, int minPerRoom, int maxPerRoom)
    {
        b.AddDecoration("art", def);
        b.AddPicture("dot", "assets/dot.png");
        for (int i = 0; i < existing; i++) b.PlacePicture("A", "dot", 0, 0);
        b.AddDecorationRule(new DecorationRule
        {
            Name = "fill", Decoration = "art", Rooms = ["A"], Anchors = DecorationAnchors.Floor,
            AvoidEntrances = false, MaxPerRoom = maxPerRoom, MinPerRoom = minPerRoom,
        });
    }

    private static JsonObject DecorationArtifactsForTest(JsonObject generation)
    {
        var ext = generation["extensions"]!.AsObject();
        return ext["decorations"]!.AsObject();
    }
}
