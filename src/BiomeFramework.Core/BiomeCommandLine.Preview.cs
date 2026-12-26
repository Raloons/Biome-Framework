using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Game;
using BiomeFramework.Selection;

namespace BiomeFramework;

public static partial class BiomeCommandLine
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions PreviewJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record PreviewPicture(
        string Name, string File, int X, int Y, int Width, int Height,
        double Rate, double Size, string Depth, double Alpha, double Pulse,
        string Source, string? Detail = null);

    private sealed record PreviewMarker(
        string Type, int X, int Y, int W, int H,
        IReadOnlyDictionary<string, string> Properties,
        string? Source = null, string? Detail = null);

    private sealed record PreviewLight(
        string Name, string Kind, int X, int Y, int Radius, string Color,
        double Alpha, double Pulse, string Depth, string Picture);

    private sealed record PreviewTint(
        string Name, string Kind, string? Color, double Alpha, string? Sprite);

    private sealed class PreviewRoom
    {
        public required ResolvedRoom Room { get; init; }
        public required IReadOnlyList<PreviewPicture> Pictures { get; init; }
        public required IReadOnlyList<PreviewMarker> Markers { get; init; }
        public required IReadOnlyList<PreviewLight> Lights { get; init; }
        public required IReadOnlyList<PreviewTint> Tints { get; init; }
        public required IReadOnlyList<JsonObject> Decorations { get; init; }
        public required IReadOnlyList<JsonObject> TileOverlays { get; init; }
        public required IReadOnlyList<JsonObject> Hazards { get; init; }
        public required IReadOnlyList<JsonObject> HazardRules { get; init; }
    }

    private sealed class PreviewModel
    {
        public required IReadOnlyList<PreviewRoom> Rooms { get; init; }
        public required IReadOnlyDictionary<string, PreviewRoom> ByName { get; init; }
    }

    /// <summary>
    /// Offline static preview: validates the project first, then writes a self-contained HTML report,
    /// SVG room/route maps, ASCII room maps and a JSON summary under the preview folder. No GUI or
    /// game process is launched.
    /// </summary>
    private static int Preview(Biome biome, string projectRoot, string previewDir, int? seed, int seedCount)
    {
        var compiled = BiomeCompiler.CreateFiles(biome, projectRoot);
        PrintReport(compiled.Report);
        if (!compiled.Report.IsValid || compiled.Resolved is null || compiled.Files is null)
        {
            Console.Error.WriteLine("Preview needs a valid project.");
            return 1;
        }
        var r = compiled.Resolved;
        var preview = BuildPreviewModel(biome, r, compiled.Files);
        var seeds = seed is { } single ? new List<int> { single } : Enumerable.Range(0, Math.Max(1, seedCount)).ToList();
        var selections = seeds.Select(s => (Seed: s, Plan: biome.Select(s))).ToList();

        try
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            string graphSvg = RenderGraphSvg(biome, selections);
            files["graph.svg"] = graphSvg;
            foreach (var room in preview.Rooms)
            {
                files[$"rooms/{room.Room.Name}.svg"] = RenderRoomSvg(room);
                files[$"rooms/{room.Room.Name}.txt"] = RenderRoomText(room);
            }
            files["summary.json"] = RenderPreviewSummary(biome, r, preview, selections);
            files["index.html"] = RenderPreviewHtml(biome, r, compiled.Files, preview, selections, graphSvg, files);

            string fullDir = Path.GetFullPath(previewDir);
            Directory.CreateDirectory(fullDir);
            foreach (var (relative, content) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                string path = Path.Combine(fullDir, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(false));
            }
            Console.WriteLine();
            Console.WriteLine($"Preview for {biome.Id} — {biome.DisplayName}");
            Console.WriteLine($"  rooms: {r.Rooms.Count}; ways: {biome.BuildWayTable().Ways.Length}; variety: {r.Variety:N0}; seeds: {string.Join(", ", seeds)}");
            Console.WriteLine($"  output: {fullDir}");
            Console.WriteLine($"  files: {string.Join(", ", files.Keys.OrderBy(k => k, StringComparer.Ordinal))}");
            Console.WriteLine("  note: offline static HTML/SVG/ASCII report; no GUI or game launch; enemy numbers are planning estimates only.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Preview failed: could not write preview output: {ex.Message}");
            return 1;
        }
    }

    private static PreviewModel BuildPreviewModel(Biome biome, ResolvedBiome resolved, IReadOnlyDictionary<string, byte[]> files)
    {
        var planRoot = TryParseJsonObject(files, "plan/biome-plan.json");
        var planRooms = planRoot?["rooms"] as JsonObject;
        var extensions = planRoot?["extensions"] as JsonObject;
        var layoutRoot = TryParseJsonObject(files, "layout/rooms.json");
        var layoutRooms = layoutRoot?["rooms"] as JsonObject;

        var atmosphereExt = extensions?["atmosphere"] as JsonObject;
        var decorationsExt = extensions?["decorations"] as JsonObject;
        var tilesExt = extensions?["tiles"] as JsonObject;
        var hazardsExt = extensions?["hazards"] as JsonObject;

        var lightsByRoomId = new Dictionary<string, List<PreviewLight>>(StringComparer.Ordinal);
        var tintsByRoomId = new Dictionary<string, List<PreviewTint>>(StringComparer.Ordinal);
        var atmosphereFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        if (atmosphereExt?["definitions"] is JsonArray atmosphereDefs)
        {
            foreach (var defNode in atmosphereDefs.OfType<JsonObject>())
            {
                string name = JsonString(defNode["name"]) ?? "";
                string kind = JsonString(defNode["kind"]) ?? "";
                string? ambientColor = JsonString(defNode["ambientColor"]);
                double ambientAlpha = JsonDouble(defNode["ambientAlpha"]);
                string? ambientSprite = JsonString(defNode["ambientSprite"]);
                if (ambientColor is not null || ambientAlpha > 0)
                {
                    var tint = new PreviewTint(name, kind, ambientColor, ambientAlpha, ambientSprite);
                    if (defNode["rooms"] is JsonArray roomIds)
                    {
                        foreach (var roomIdNode in roomIds)
                        {
                            string? roomId = JsonString(roomIdNode);
                            if (roomId is { Length: > 0 }) AddToList(tintsByRoomId, roomId, tint);
                        }
                    }
                }
                if (defNode["lights"] is JsonArray lights)
                {
                    foreach (var lightNode in lights.OfType<JsonObject>())
                    {
                        string roomId = JsonString(lightNode["room"]) ?? "";
                        if (roomId.Length == 0) continue;
                        string picture = JsonString(lightNode["picture"]) ?? "";
                        var light = new PreviewLight(
                            name, kind,
                            JsonInt(lightNode["x"]), JsonInt(lightNode["y"]), JsonInt(lightNode["radius"]),
                            JsonString(lightNode["color"]) ?? "",
                            JsonDouble(lightNode["alpha"]), JsonDouble(lightNode["pulse"]),
                            JsonString(lightNode["depth"]) ?? "room", picture);
                        AddToList(lightsByRoomId, roomId, light);
                        if (picture.Length > 0) atmosphereFiles[picture] = $"light {name} ({kind})";
                    }
                }
            }
        }

        var decorationEntriesByRoomName = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        var decorationFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var decorationMarkers = new List<(string RoomName, JsonObject Marker, string Detail)>();
        if (decorationsExt?["rooms"] is JsonObject decorationRooms)
        {
            foreach (var (roomName, roomNode) in decorationRooms)
            {
                if (roomNode is not JsonObject roomObj || roomObj["pictures"] is not JsonArray pictures) continue;
                foreach (var pictureNode in pictures.OfType<JsonObject>())
                {
                    var entry = (JsonObject)pictureNode.DeepClone();
                    AddToList(decorationEntriesByRoomName, roomName, entry);
                    string? file = JsonString(entry["file"]);
                    string decoration = JsonString(entry["decoration"]) ?? "?";
                    string rule = JsonString(entry["rule"]) ?? "";
                    bool explicitPlacement = JsonBool(entry["explicit"]);
                    string detail = $"decoration {decoration}" +
                        (rule.Length > 0 ? $" (rule {rule}{(explicitPlacement ? ", explicit" : "")})" : explicitPlacement ? " (explicit)" : "");
                    if (file is not null) decorationFiles[file] = detail;
                    if (entry["light"] is JsonObject lightObj && JsonString(lightObj["file"]) is { } glowFile)
                        decorationFiles[glowFile] = $"glow for {detail}";
                    if (entry["marker"] is JsonObject markerObj)
                        decorationMarkers.Add((roomName, markerObj, detail));
                }
            }
        }

        var tileEntriesByRoomName = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        var tileFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        if (tilesExt?["rooms"] is JsonObject tileRooms)
        {
            foreach (var (roomName, roomNode) in tileRooms)
            {
                if (roomNode is not JsonObject roomObj || roomObj["overlays"] is not JsonArray overlays) continue;
                foreach (var overlayNode in overlays.OfType<JsonObject>())
                {
                    var entry = (JsonObject)overlayNode.DeepClone();
                    AddToList(tileEntriesByRoomName, roomName, entry);
                    string? file = JsonString(entry["file"]);
                    string layer = JsonString(entry["layer"]) ?? "";
                    int cells = JsonInt(entry["cells"]);
                    if (file is not null) tileFiles[file] = $"tile overlay {layer} ({cells} cell{(cells == 1 ? "" : "s")})";
                }
            }
        }

        var hazardEntriesByRoomName = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        var hazardRulesByRoomName = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        if (hazardsExt?["rooms"] is JsonObject hazardRooms)
        {
            foreach (var (roomName, roomNode) in hazardRooms)
            {
                if (roomNode is not JsonObject roomObj) continue;
                if (roomObj["placements"] is JsonArray placements)
                {
                    foreach (var placementNode in placements.OfType<JsonObject>())
                        AddToList(hazardEntriesByRoomName, roomName, (JsonObject)placementNode.DeepClone());
                }
                if (roomObj["rules"] is JsonArray rules)
                {
                    foreach (var ruleNode in rules.OfType<JsonObject>())
                        AddToList(hazardRulesByRoomName, roomName, (JsonObject)ruleNode.DeepClone());
                }
            }
        }

        var previewRooms = new List<PreviewRoom>();
        var byName = new Dictionary<string, PreviewRoom>(StringComparer.Ordinal);
        foreach (var room in resolved.Rooms)
        {
            var pictures = new List<PreviewPicture>();
            if (planRooms?[room.Id] is JsonObject planRoom && planRoom["pictures"] is JsonArray planPictures)
            {
                foreach (var pictureNode in planPictures.OfType<JsonObject>())
                {
                    string file = JsonString(pictureNode["file"]) ?? "";
                    int x = JsonInt(pictureNode["x"]), y = JsonInt(pictureNode["y"]);
                    int width = JsonInt(pictureNode["width"]), height = JsonInt(pictureNode["height"]);
                    double rate = JsonDouble(pictureNode["rate"], 1);
                    double size = JsonDouble(pictureNode["size"], 1);
                    string depth = JsonString(pictureNode["depth"]) ?? "room";
                    double alpha = JsonDouble(pictureNode["alpha"], 1);
                    double pulse = JsonDouble(pictureNode["pulse"]);
                    string name, source;
                    string? detail = null;
                    if (TryMatchAuthoredPicture(biome, room, file, x, y, width, height, out string authoredName))
                    {
                        name = authoredName;
                        source = "authored";
                    }
                    else if (TryMatchIndoorWall(biome, room, file, out int indoorIndex))
                    {
                        name = Path.GetFileName(file);
                        source = "indoor";
                        detail = $"indoor wall {indoorIndex}";
                    }
                    else if (atmosphereFiles.TryGetValue(file, out var atmosphereDetail))
                    {
                        name = Path.GetFileName(file);
                        source = "atmosphere";
                        detail = atmosphereDetail;
                    }
                    else if (decorationFiles.TryGetValue(file, out var decorationDetail))
                    {
                        name = Path.GetFileName(file);
                        source = "decorations";
                        detail = decorationDetail;
                    }
                    else if (tileFiles.TryGetValue(file, out var tileDetail))
                    {
                        name = Path.GetFileName(file);
                        source = "tiles";
                        detail = tileDetail;
                    }
                    else
                    {
                        name = Path.GetFileName(file);
                        source = "plan";
                    }
                    pictures.Add(new PreviewPicture(name, file, x, y, width, height, rate, size, depth, alpha, pulse, source, detail));
                }
            }
            else
            {
                foreach (var p in room.Pictures)
                {
                    if (p.Picture is null) continue;
                    pictures.Add(new PreviewPicture(p.Picture.Name, biome.PicturesFolder + p.Picture.File,
                        p.X, p.Y, p.Picture.Image.Width, p.Picture.Image.Height,
                        p.Rate, p.Size, p.Depth, p.Alpha, p.Pulse, "authored"));
                }
            }

            var markers = new List<PreviewMarker>();
            var markerKeys = new HashSet<string>(StringComparer.Ordinal);
            void AddMarker(PreviewMarker marker)
            {
                if (markerKeys.Add(MarkerKey(marker))) markers.Add(marker);
            }
            foreach (var marker in room.Markers)
            {
                AddMarker(new PreviewMarker(marker.Type, marker.X, marker.Y, marker.W, marker.H,
                    new Dictionary<string, string>(marker.Properties, StringComparer.Ordinal)));
            }
            if (layoutRooms?[room.Id] is JsonObject layoutRoom && layoutRoom["markers"] is JsonArray layoutMarkers)
            {
                foreach (var markerNode in layoutMarkers.OfType<JsonObject>())
                {
                    string type = JsonString(markerNode["type"]) ?? "";
                    int x = JsonInt(markerNode["x"]), y = JsonInt(markerNode["y"]);
                    int w = JsonInt(markerNode["w"], 1), h = JsonInt(markerNode["h"], 1);
                    var properties = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var (key, value) in markerNode)
                    {
                        if (key is "type" or "x" or "y" or "w" or "h") continue;
                        properties[key] = JsonScalarText(value);
                    }
                    AddMarker(new PreviewMarker(type, x, y, w, h, properties, "layout"));
                }
            }

            var hazards = GetList(hazardEntriesByRoomName, room.Name);
            var hazardInfos = new List<(string MarkerType, int X, int Y, int W, int H, string Detail)>();
            foreach (var hazard in hazards)
            {
                string markerType = JsonString(hazard["marker"]) ?? JsonString(hazard["type"]) ?? "";
                int hx = JsonInt(hazard["x"]), hy = JsonInt(hazard["y"]);
                int hw = JsonInt(hazard["w"], 1), hh = JsonInt(hazard["h"], 1);
                string type = JsonString(hazard["type"]) ?? markerType;
                string surface = JsonString(hazard["surface"]) ?? "";
                string source = JsonString(hazard["source"]) ?? "";
                int? ruleIndex = hazard["ruleIndex"] is JsonValue ruleValue && ruleValue.TryGetValue<int>(out int ri) ? ri : null;
                string detail = $"hazard {type} surface {surface} source {source}" + (ruleIndex is int index ? $" (rule {index})" : "");
                hazardInfos.Add((markerType, hx, hy, hw, hh, detail));
            }
            for (int i = 0; i < markers.Count; i++)
            {
                var marker = markers[i];
                var hit = hazardInfos.FirstOrDefault(h => h.MarkerType == marker.Type && h.X == marker.X && h.Y == marker.Y && h.W == marker.W && h.H == marker.H);
                if (hit.Detail is not null) markers[i] = marker with { Source = "hazards", Detail = hit.Detail };
            }
            foreach (var hazard in hazardInfos)
            {
                var marker = new PreviewMarker(hazard.MarkerType, hazard.X, hazard.Y, hazard.W, hazard.H,
                    new Dictionary<string, string>(StringComparer.Ordinal), "hazards", hazard.Detail);
                if (markerKeys.Contains(MarkerKey(marker))) continue;
                int existing = markers.FindIndex(m => m.Type == hazard.MarkerType && m.X == hazard.X && m.Y == hazard.Y && m.W == hazard.W && m.H == hazard.H);
                if (existing >= 0) markers[existing] = markers[existing] with { Source = "hazards", Detail = hazard.Detail };
                else AddMarker(marker);
            }
            foreach (var (markerRoomName, markerObj, detail) in decorationMarkers)
            {
                if (!string.Equals(markerRoomName, room.Name, StringComparison.Ordinal)) continue;
                string type = JsonString(markerObj["type"]) ?? "Examinable";
                int mx = JsonInt(markerObj["x"]), my = JsonInt(markerObj["y"]);
                var properties = new Dictionary<string, string>(StringComparer.Ordinal);
                if (JsonString(markerObj["customId"]) is { } customId) properties["customId"] = customId;
                if (JsonString(markerObj["xr"]) is { } xr) properties["xr"] = xr;
                if (JsonString(markerObj["yr"]) is { } yr) properties["yr"] = yr;
                int existing = markers.FindIndex(m => m.Type == type && m.X == mx && m.Y == my &&
                    (!properties.TryGetValue("customId", out var wantedId) ||
                     (m.Properties.TryGetValue("customId", out var actualId) && actualId == wantedId)));
                if (existing >= 0)
                {
                    markers[existing] = markers[existing] with { Source = "decorations", Detail = detail };
                }
                else
                {
                    existing = markers.FindIndex(m => m.Type == type && m.X == mx && m.Y == my);
                    if (existing >= 0) markers[existing] = markers[existing] with { Source = "decorations", Detail = detail };
                    else AddMarker(new PreviewMarker(type, mx, my, 1, 1, properties, "decorations", detail));
                }
            }

            var previewRoom = new PreviewRoom
            {
                Room = room,
                Pictures = pictures,
                Markers = markers,
                Lights = GetList(lightsByRoomId, room.Id),
                Tints = GetList(tintsByRoomId, room.Id),
                Decorations = GetList(decorationEntriesByRoomName, room.Name),
                TileOverlays = GetList(tileEntriesByRoomName, room.Name),
                Hazards = hazards,
                HazardRules = GetList(hazardRulesByRoomName, room.Name),
            };
            previewRooms.Add(previewRoom);
            byName[room.Name] = previewRoom;
        }
        return new PreviewModel { Rooms = previewRooms, ByName = byName };
    }

    private static JsonObject? TryParseJsonObject(IReadOnlyDictionary<string, byte[]> files, string path)
    {
        if (!files.TryGetValue(path, out byte[]? bytes)) return null;
        try { return JsonNode.Parse(bytes) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? JsonString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;

    private static int JsonInt(JsonNode? node, int fallback = 0)
    {
        if (node is not JsonValue value) return fallback;
        if (value.TryGetValue<int>(out int i)) return i;
        if (value.TryGetValue<long>(out long l)) return (int)l;
        if (value.TryGetValue<double>(out double d)) return (int)Math.Round(d);
        return fallback;
    }

    private static double JsonDouble(JsonNode? node, double fallback = 0)
    {
        if (node is not JsonValue value) return fallback;
        if (value.TryGetValue<double>(out double d)) return d;
        if (value.TryGetValue<int>(out int i)) return i;
        if (value.TryGetValue<long>(out long l)) return l;
        return fallback;
    }

    private static bool JsonBool(JsonNode? node, bool fallback = false) =>
        node is JsonValue value && value.TryGetValue<bool>(out bool b) ? b : fallback;

    private static string JsonScalarText(JsonNode? node)
    {
        if (node is null) return "";
        if (node is JsonValue value && value.TryGetValue<string>(out string? text)) return text ?? "";
        return node.ToJsonString();
    }

    private static void AddToList<T>(Dictionary<string, List<T>> map, string key, T item)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(item);
    }

    private static IReadOnlyList<T> GetList<T>(Dictionary<string, List<T>> map, string key) =>
        map.TryGetValue(key, out var list) ? list : Array.Empty<T>();

    private static string MarkerKey(PreviewMarker marker) =>
        $"{marker.Type}|{marker.X}|{marker.Y}|{marker.W}|{marker.H}|" +
        string.Join(";", marker.Properties.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

    private static bool TryMatchAuthoredPicture(Biome biome, ResolvedRoom room, string file, int x, int y, int width, int height, out string name)
    {
        foreach (var p in room.Pictures)
        {
            if (p.Picture is null) continue;
            if (!string.Equals(file, biome.PicturesFolder + p.Picture.File, StringComparison.Ordinal)) continue;
            if (p.X == x && p.Y == y && p.Picture.Image.Width == width && p.Picture.Image.Height == height)
            {
                name = p.Picture.Name;
                return true;
            }
        }
        foreach (var p in room.Pictures)
        {
            if (p.Picture is null) continue;
            if (string.Equals(file, biome.PicturesFolder + p.Picture.File, StringComparison.Ordinal))
            {
                name = p.Picture.Name;
                return true;
            }
        }
        name = "";
        return false;
    }

    private static bool TryMatchIndoorWall(Biome biome, ResolvedRoom room, string file, out int index)
    {
        for (int i = 0; i < room.Indoors.Length; i++)
        {
            if (string.Equals(file, biome.PicturesFolder + $"wall-{room.Name.ToLowerInvariant()}-{i}.png", StringComparison.Ordinal))
            {
                index = i;
                return true;
            }
        }
        index = -1;
        return false;
    }

    private static string Fmt(double value) => value.ToString("0.##", Inv);

    private static string DescribeMarker(PreviewMarker marker)
    {
        string props = marker.Properties.Count == 0 ? "" : "  properties: " + string.Join(", ", marker.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        string source = marker.Source is null ? "" : "  source: " + marker.Source + (marker.Detail is null ? "" : $" ({marker.Detail})");
        return $"{marker.Type} at ({marker.X},{marker.Y}) size {marker.W}x{marker.H}{props}{source}";
    }

    private static string DescribePicture(PreviewPicture p)
    {
        string source = p.Source == "authored" ? "" : $" source {p.Source}";
        string detail = p.Detail is null ? "" : $" detail {p.Detail}";
        return $"{p.Name} at ({p.X},{p.Y}) {p.Width}x{p.Height}px depth {p.Depth} rate {Fmt(p.Rate)} size {Fmt(p.Size)} alpha {Fmt(p.Alpha)} pulse {Fmt(p.Pulse)} file {p.File}{source}{detail}";
    }

    private static string DescribeLight(PreviewLight light) =>
        $"light {light.Name} ({light.Kind}) at ({light.X},{light.Y}) radius {light.Radius} color {light.Color} alpha {Fmt(light.Alpha)} pulse {Fmt(light.Pulse)} depth {light.Depth} picture {light.Picture}";

    private static string DescribeTint(PreviewTint tint) =>
        $"tint {tint.Name} ({tint.Kind}) color {tint.Color ?? "(none)"} alpha {Fmt(tint.Alpha)} sprite {tint.Sprite ?? "(none)"}";

    private static string DescribeDecoration(JsonObject d)
    {
        string name = JsonString(d["decoration"]) ?? "?";
        string rule = JsonString(d["rule"]) ?? "";
        bool explicitPlacement = JsonBool(d["explicit"]);
        string file = JsonString(d["file"]) ?? "";
        int x = JsonInt(d["x"]), y = JsonInt(d["y"]), width = JsonInt(d["width"]), height = JsonInt(d["height"]);
        string depth = JsonString(d["depth"]) ?? "room";
        double size = JsonDouble(d["size"], 1), alpha = JsonDouble(d["alpha"], 1);
        string text = $"decoration {name} rule {rule}{(explicitPlacement ? " (explicit)" : "")} file {file} at ({x},{y}) {width}x{height}px size {Fmt(size)} depth {depth} alpha {Fmt(alpha)}";
        if (d["objectType"] is { } objectType) text += $" object {JsonScalarText(objectType)}";
        if (d["marker"] is JsonObject marker)
            text += $" marker {JsonString(marker["type"]) ?? "Examinable"} at ({JsonInt(marker["x"])},{JsonInt(marker["y"])}) customId {JsonString(marker["customId"]) ?? "?"}";
        if (d["light"] is JsonObject light)
            text += $" light {JsonString(light["file"]) ?? "?"} alpha {Fmt(JsonDouble(light["alpha"]))} pulse {Fmt(JsonDouble(light["pulse"]))} radius {JsonInt(light["radius"])}";
        return text;
    }

    private static string DescribeTileOverlay(JsonObject o) =>
        $"tile overlay {JsonString(o["file"]) ?? "?"} layer {JsonString(o["layer"]) ?? "?"} depth {JsonString(o["depth"]) ?? "?"} at ({JsonInt(o["x"])},{JsonInt(o["y"])}) {JsonInt(o["width"])}x{JsonInt(o["height"])}px cells {JsonInt(o["cells"])}";

    private static string DescribeHazard(JsonObject h)
    {
        string type = JsonString(h["type"]) ?? "?";
        string marker = JsonString(h["marker"]) ?? type;
        string surface = JsonString(h["surface"]) ?? "";
        string source = JsonString(h["source"]) ?? "";
        int? ruleIndex = h["ruleIndex"] is JsonValue rv && rv.TryGetValue<int>(out int ri) ? ri : null;
        return $"hazard {type} marker {marker} at ({JsonInt(h["x"])},{JsonInt(h["y"])}) size {JsonInt(h["w"], 1)}x{JsonInt(h["h"], 1)} surface {surface} source {source}" + (ruleIndex is int index ? $" rule {index}" : "");
    }

    private static string RenderRoomFeatureText(PreviewRoom preview, string itemIndent = "  ", string headingIndent = "")
    {
        var sb = new StringBuilder();
        if (preview.Lights.Count > 0)
        {
            sb.Append(headingIndent).Append("Lights:\n");
            foreach (var light in preview.Lights) sb.Append(itemIndent).Append(DescribeLight(light)).Append('\n');
        }
        if (preview.Tints.Count > 0)
        {
            sb.Append(headingIndent).Append("Tints:\n");
            foreach (var tint in preview.Tints) sb.Append(itemIndent).Append(DescribeTint(tint)).Append('\n');
        }
        if (preview.Decorations.Count > 0)
        {
            sb.Append(headingIndent).Append("Decorations:\n");
            foreach (var d in preview.Decorations) sb.Append(itemIndent).Append(DescribeDecoration(d)).Append('\n');
        }
        if (preview.TileOverlays.Count > 0)
        {
            sb.Append(headingIndent).Append("Tile overlays:\n");
            foreach (var o in preview.TileOverlays) sb.Append(itemIndent).Append(DescribeTileOverlay(o)).Append('\n');
        }
        if (preview.Hazards.Count > 0)
        {
            sb.Append(headingIndent).Append("Hazards:\n");
            foreach (var h in preview.Hazards) sb.Append(itemIndent).Append(DescribeHazard(h)).Append('\n');
        }
        return sb.ToString();
    }

    private static string RenderGraphSvg(Biome biome, IReadOnlyList<(int Seed, SelectionPlan Plan)> selections)
    {
        string entrance = $"{biome.EntranceMode}: {biome.EffectiveEntranceSource}";
        var chains = selections.Select(s =>
        {
            var labels = new List<(string Text, string Sub, string Fill, string Stroke)>
            {
                (entrance.Length > 26 ? entrance[..26] + "…" : entrance, "entrance", "#14532d", "#4ade80"),
            };
            for (int i = 0; i < s.Plan.Rooms.Length; i++)
                labels.Add((s.Plan.Rooms[i], s.Plan.Way[i], "#1e3a5f", "#60a5fa"));
            labels.Add((biome.Exit, "exit", "#7c2d12", "#fb923c"));
            return (s.Seed, Labels: labels);
        }).ToList();

        int maxChars = chains.SelectMany(c => c.Labels).Select(l => l.Text.Length).DefaultIfEmpty(8).Max();
        double boxW = Math.Clamp(maxChars * 6.4 + 20, 120, 260);
        const double boxH = 40, gap = 26, rowGap = 18, left = 64, top = 16, right = 18;
        int maxNodes = chains.Select(c => c.Labels.Count).DefaultIfEmpty(1).Max();
        double width = Math.Max(320, left + maxNodes * boxW + (maxNodes - 1) * gap + right);
        double height = top + chains.Count * boxH + Math.Max(0, chains.Count - 1) * rowGap + top;

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {Num(width)} {Num(height)}\" width=\"{Num(width)}\" height=\"{Num(height)}\" role=\"img\" aria-label=\"sample run room graphs\">\n");
        sb.Append("  <defs><marker id=\"arrow\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\"><path d=\"M 0 0 L 10 5 L 0 10 z\" fill=\"#94a3b8\"/></marker></defs>\n");
        sb.Append($"  <rect x=\"0\" y=\"0\" width=\"{Num(width)}\" height=\"{Num(height)}\" fill=\"#0f172a\"/>\n");
        for (int row = 0; row < chains.Count; row++)
        {
            var (seed, labels) = chains[row];
            double y = top + row * (boxH + rowGap);
            sb.Append($"  <text x=\"10\" y=\"{Num(y + boxH / 2 + 4)}\" fill=\"#cbd5e1\" font-family=\"Consolas, monospace\" font-size=\"11\">seed {seed}</text>\n");
            for (int i = 0; i < labels.Count; i++)
            {
                double x = left + i * (boxW + gap);
                var (label, sub, fill, stroke) = labels[i];
                sb.Append($"  <rect x=\"{Num(x)}\" y=\"{Num(y)}\" width=\"{Num(boxW)}\" height=\"{Num(boxH)}\" rx=\"6\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1\"/>\n");
                sb.Append($"  <text x=\"{Num(x + boxW / 2)}\" y=\"{Num(y + boxH / 2 - 2)}\" text-anchor=\"middle\" fill=\"#f1f5f9\" font-family=\"Consolas, monospace\" font-size=\"9\">{HtmlEscape(label)}</text>\n");
                sb.Append($"  <text x=\"{Num(x + boxW / 2)}\" y=\"{Num(y + boxH / 2 + 11)}\" text-anchor=\"middle\" fill=\"#cbd5e1\" font-family=\"Consolas, monospace\" font-size=\"8\">{HtmlEscape(sub)}</text>\n");
                if (i + 1 < labels.Count)
                {
                    double x1 = x + boxW + 3, x2 = x + boxW + gap - 2;
                    sb.Append($"  <line x1=\"{Num(x1)}\" y1=\"{Num(y + boxH / 2)}\" x2=\"{Num(x2)}\" y2=\"{Num(y + boxH / 2)}\" stroke=\"#94a3b8\" stroke-width=\"1.4\" marker-end=\"url(#arrow)\"/>\n");
                }
            }
        }
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static (string Fill, string Stroke, string Opacity) PictureStyle(string source) => source switch
    {
        "atmosphere" => ("#f59e0b", "#fbbf24", "0.3"),
        "decorations" => ("#10b981", "#34d399", "0.3"),
        "tiles" => ("#f97316", "#fb923c", "0.25"),
        "indoor" => ("#1d4ed8", "#60a5fa", "0.16"),
        _ => ("#3b82f6", "#60a5fa", "0.35"),
    };

    private static string RenderRoomSvg(PreviewRoom preview)
    {
        var room = preview.Room;
        double cell = Math.Max(2.0, Math.Min(12.0, Math.Min(720.0 / room.Width, 480.0 / room.Height)));
        double pw = room.Width * cell, ph = room.Height * cell;
        const double pad = 14, titleH = 22, footerH = 20;
        double totalW = Math.Max(pw + pad * 2, 660);
        double totalH = ph + pad * 2 + titleH + footerH;
        int w = room.Width, h = room.Height;

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {Num(totalW)} {Num(totalH)}\" width=\"{Num(totalW)}\" height=\"{Num(totalH)}\" role=\"img\" aria-label=\"{HtmlEscape(room.Name)} room map\">\n");
        sb.Append($"  <rect x=\"0\" y=\"0\" width=\"{Num(totalW)}\" height=\"{Num(totalH)}\" fill=\"#0f172a\"/>\n");
        sb.Append($"  <text x=\"{Num(pad)}\" y=\"{Num(pad + 12)}\" fill=\"#e2e8f0\" font-family=\"Consolas, monospace\" font-size=\"11\">{HtmlEscape($"{room.Name} ({room.Id}) {room.Width}x{room.Height} doors W{room.West}/E{room.East}")}</text>\n");
        sb.Append($"  <g transform=\"translate({Num(pad)},{Num(pad + titleH)})\">\n");
        sb.Append($"    <rect x=\"0\" y=\"0\" width=\"{Num(pw)}\" height=\"{Num(ph)}\" fill=\"#111827\" stroke=\"#334155\"/>\n");

        foreach (var tint in preview.Tints)
        {
            string color = string.IsNullOrWhiteSpace(tint.Color) ? "#000000" : tint.Color;
            double opacity = Math.Clamp(tint.Alpha, 0, 1);
            sb.Append($"    <rect x=\"0\" y=\"0\" width=\"{Num(pw)}\" height=\"{Num(ph)}\" fill=\"{HtmlEscape(color)}\" fill-opacity=\"{Num(opacity)}\"><title>{HtmlEscape(DescribeTint(tint))}</title></rect>\n");
        }

        foreach (var (x0, y0, x1, y1) in room.Indoors)
            sb.Append($"    <rect x=\"{Num(x0 * cell)}\" y=\"{Num(y0 * cell)}\" width=\"{Num((x1 - x0 + 1) * cell)}\" height=\"{Num((y1 - y0 + 1) * cell)}\" fill=\"#1d4ed8\" fill-opacity=\"0.16\" stroke=\"#60a5fa\" stroke-dasharray=\"3 2\" stroke-width=\"0.8\"/>\n");
        if (room.Mass is { Length: >= 2 } mass)
        {
            int first = mass[0], last = Math.Min(mass[1], w - 1);
            if (last >= first)
                sb.Append($"    <rect x=\"{Num(first * cell)}\" y=\"0\" width=\"{Num((last - first + 1) * cell)}\" height=\"{Num(ph)}\" fill=\"#f59e0b\" fill-opacity=\"0.06\" stroke=\"#f59e0b\" stroke-opacity=\"0.4\" stroke-dasharray=\"4 3\" stroke-width=\"0.8\"/>\n");
        }

        for (int y = 0; y < h; y++)
        {
            int x = 0;
            while (x < w)
            {
                int value = room.Collision[y * w + x];
                int start = x;
                while (x < w && room.Collision[y * w + x] == value) x++;
                int run = x - start;
                switch (value)
                {
                    case 1:
                        sb.Append($"    <rect x=\"{Num(start * cell)}\" y=\"{Num(y * cell)}\" width=\"{Num(run * cell)}\" height=\"{Num(cell)}\" fill=\"#475569\"/>\n");
                        break;
                    case 2:
                        sb.Append($"    <rect x=\"{Num(start * cell)}\" y=\"{Num(y * cell)}\" width=\"{Num(run * cell)}\" height=\"{Num(Math.Max(1.0, cell * 0.25))}\" fill=\"#cbd5e1\"/>\n");
                        break;
                    case 3:
                        sb.Append($"    <rect x=\"{Num((start + 0.35) * cell)}\" y=\"{Num(y * cell)}\" width=\"{Num(Math.Max(1.0, run * cell * 0.3))}\" height=\"{Num(cell)}\" fill=\"#b45309\"/>\n");
                        break;
                    case 6:
                    case 7:
                        sb.Append($"    <rect x=\"{Num(start * cell)}\" y=\"{Num(y * cell)}\" width=\"{Num(run * cell)}\" height=\"{Num(cell)}\" fill=\"#854d0e\"/>\n");
                        break;
                }
            }
        }

        // Door zones (5x5 cells above each door floor row) match the compiled lnk layer.
        sb.Append($"    <rect x=\"0\" y=\"{Num((room.West - 5) * cell)}\" width=\"{Num(5 * cell)}\" height=\"{Num(5 * cell)}\" fill=\"#22c55e\" fill-opacity=\"0.16\" stroke=\"#22c55e\" stroke-width=\"0.8\"/>\n");
        sb.Append($"    <rect x=\"{Num((w - 5) * cell)}\" y=\"{Num((room.East - 5) * cell)}\" width=\"{Num(5 * cell)}\" height=\"{Num(5 * cell)}\" fill=\"#22c55e\" fill-opacity=\"0.16\" stroke=\"#22c55e\" stroke-width=\"0.8\"/>\n");

        foreach (var p in preview.Pictures)
        {
            double px = p.X / 24.0 * cell, py = p.Y / 24.0 * cell;
            double pwd = p.Width / 24.0 * cell, pht = p.Height / 24.0 * cell;
            var (fill, stroke, opacity) = PictureStyle(p.Source);
            sb.Append($"    <rect x=\"{Num(px)}\" y=\"{Num(py)}\" width=\"{Num(pwd)}\" height=\"{Num(pht)}\" fill=\"{fill}\" fill-opacity=\"{opacity}\" stroke=\"{stroke}\" stroke-width=\"0.8\"><title>{HtmlEscape($"picture {DescribePicture(p)}")}</title></rect>\n");
        }
        foreach (var light in preview.Lights)
        {
            double cx = light.X / 24.0 * cell, cy = light.Y / 24.0 * cell, radius = light.Radius / 24.0 * cell;
            string color = string.IsNullOrWhiteSpace(light.Color) ? "#fbbf24" : light.Color;
            sb.Append($"    <circle cx=\"{Num(cx)}\" cy=\"{Num(cy)}\" r=\"{Num(radius)}\" fill=\"{HtmlEscape(color)}\" fill-opacity=\"{Num(Math.Clamp(light.Alpha * 0.25, 0, 1))}\" stroke=\"{HtmlEscape(color)}\" stroke-opacity=\"0.8\" stroke-dasharray=\"2 2\" stroke-width=\"0.8\"><title>{HtmlEscape(DescribeLight(light))}</title></circle>\n");
        }
        foreach (var m in room.Moving)
        {
            double px = m.X / 24.0 * cell, py = m.Y / 24.0 * cell;
            double pwd = (m.Moving?.FrameWidth ?? 24) / 24.0 * cell, pht = (m.Moving?.FrameHeight ?? 24) / 24.0 * cell;
            sb.Append($"    <rect x=\"{Num(px)}\" y=\"{Num(py)}\" width=\"{Num(pwd)}\" height=\"{Num(pht)}\" fill=\"#a855f7\" fill-opacity=\"0.35\" stroke=\"#c084fc\" stroke-width=\"0.8\"><title>{HtmlEscape($"moving {m.Moving?.Name ?? "?"} at ({m.X},{m.Y}) frame {m.Moving?.FrameWidth ?? 0}x{m.Moving?.FrameHeight ?? 0}px depth {m.Depth}")}</title></rect>\n");
        }
        foreach (var d in room.Drops)
        {
            double px = (d.X - d.Wide / 2.0) / 24.0 * cell, py = d.Y / 24.0 * cell;
            double pwd = d.Wide / 24.0 * cell, pht = d.Fall / 24.0 * cell;
            sb.Append($"    <rect x=\"{Num(px)}\" y=\"{Num(py)}\" width=\"{Num(pwd)}\" height=\"{Num(pht)}\" fill=\"#22d3ee\" fill-opacity=\"0.12\" stroke=\"#22d3ee\" stroke-dasharray=\"2 2\" stroke-width=\"0.8\"><title>{HtmlEscape($"drop {d.Drop?.Name ?? "?"} centre x {d.X}, y {d.Y}, wide {d.Wide}px, fall {d.Fall}px, count {d.Count}, {d.Seconds:0.##}s")}</title></rect>\n");
        }
        foreach (var marker in preview.Markers)
        {
            string color = MarkerColor(marker.Type);
            string dash = marker.Type == "InvisibleSlopes" ? " stroke-dasharray=\"3 2\"" : "";
            sb.Append($"    <rect x=\"{Num(marker.X * cell)}\" y=\"{Num(marker.Y * cell)}\" width=\"{Num(marker.W * cell)}\" height=\"{Num(marker.H * cell)}\" fill=\"{color}\" fill-opacity=\"0.18\" stroke=\"{color}\" stroke-width=\"1.2\"{dash}><title>{HtmlEscape(DescribeMarker(marker))}</title></rect>\n");
            double lx = Math.Min(marker.X * cell + 2, Math.Max(pw - 58, 0));
            double ly = Math.Max(9, marker.Y * cell - 2);
            sb.Append($"    <text x=\"{Num(lx)}\" y=\"{Num(ly)}\" fill=\"{color}\" font-family=\"Consolas, monospace\" font-size=\"8\">{HtmlEscape(ShortMarkerLabel(marker.Type))}</text>\n");
        }
        sb.Append("  </g>\n");
        sb.Append($"  <text x=\"{Num(pad)}\" y=\"{Num(totalH - 6)}\" fill=\"#94a3b8\" font-family=\"Consolas, monospace\" font-size=\"8\">{HtmlEscape("legend: # stone  = thin floor  H ladder  / \\ stairs  green box door zone  ? Examinable  _ plate  | lift  ~ plank  blue picture  purple moving  cyan drop  amber light  green decoration  orange tile")}</text>\n");
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static string MarkerColor(string type) => type switch
    {
        "Examinable" => "#f59e0b",
        "Elevator" => "#38bdf8",
        "MultiPressurePlate" => "#f472b6",
        "UnstablePF" => "#a3e635",
        "InvisibleSlopes" => "#94a3b8",
        "Spikes" => "#ef4444",
        "LightningWall" => "#facc15",
        _ => "#e879f9",
    };

    private static string ShortMarkerLabel(string type) => type switch
    {
        "Examinable" => "Examinable",
        "Elevator" => "Elevator",
        "MultiPressurePlate" => "Plate",
        "UnstablePF" => "Plank",
        "InvisibleSlopes" => "Slopes",
        "Spikes" => "Spikes",
        "LightningWall" => "Lightning",
        _ => type,
    };

    private static string RenderRoomText(PreviewRoom preview)
    {
        var room = preview.Room;
        var sb = new StringBuilder();
        sb.Append($"Room {room.Name} ({room.Id}) — {room.Width}x{room.Height}, doors W{room.West}/E{room.East}, template {room.TemplatePath}\n");
        sb.Append("Legend: . air  # stone  = thin floor  H ladder  / and \\ stairs  : door zone  ? Examinable  _ pressure plate  | lift shaft  ~ plank\n");
        sb.Append(RoomAscii(room));
        sb.Append("Markers:\n");
        if (preview.Markers.Count == 0) sb.Append("  (none)\n");
        foreach (var marker in preview.Markers) sb.Append("  ").Append(DescribeMarker(marker)).Append('\n');
        sb.Append("Pictures:\n");
        if (preview.Pictures.Count == 0) sb.Append("  (none)\n");
        foreach (var p in preview.Pictures) sb.Append("  ").Append(DescribePicture(p)).Append('\n');
        sb.Append("Moving:\n");
        if (room.Moving.Count == 0) sb.Append("  (none)\n");
        foreach (var m in room.Moving)
            sb.Append($"  {m.Moving?.Name ?? "?"} at ({m.X},{m.Y}) frame {m.Moving?.FrameWidth ?? 0}x{m.Moving?.FrameHeight ?? 0}px depth {m.Depth}\n");
        sb.Append("Drops:\n");
        if (room.Drops.Count == 0) sb.Append("  (none)\n");
        foreach (var d in room.Drops)
            sb.Append($"  {d.Drop?.Name ?? "?"} centre x {d.X}, y {d.Y}, wide {d.Wide}px, fall {d.Fall}px, count {d.Count}, over {d.Seconds:0.##}s\n");
        sb.Append(RenderRoomFeatureText(preview));
        sb.Append(room.Indoors.Length == 0 ? "Indoors: none\n" : "Indoors: " + string.Join(" ", room.Indoors.Select(b => $"[{b.X0},{b.Y0},{b.X1},{b.Y1}]")) + "\n");
        sb.Append(room.Mass is null ? "Mass: none\n" : $"Mass: [{room.Mass[0]}, {room.Mass[1]}]\n");
        return sb.ToString();
    }

    private static string RenderPreviewSummary(Biome biome, ResolvedBiome r, PreviewModel preview, IReadOnlyList<(int Seed, SelectionPlan Plan)> selections)
    {
        var doc = new Dictionary<string, object?>
        {
            ["schema"] = "bf-preview/1",
            ["biome"] = biome.Id,
            ["displayName"] = biome.DisplayName,
            ["passage"] = biome.PassageId,
            ["entrance"] = new Dictionary<string, object?>
            {
                ["mode"] = biome.EntranceMode,
                ["source"] = biome.EffectiveEntranceSource,
                ["destination"] = biome.Entrance?.Destination ?? biome.PassageId,
            },
            ["exit"] = biome.Exit,
            ["variety"] = r.Variety,
            ["featureTotals"] = new Dictionary<string, object?>
            {
                ["lights"] = preview.Rooms.Sum(room => room.Lights.Count),
                ["tints"] = preview.Rooms.Sum(room => room.Tints.Count),
                ["decorations"] = preview.Rooms.Sum(room => room.Decorations.Count),
                ["tileOverlays"] = preview.Rooms.Sum(room => room.TileOverlays.Count),
                ["hazards"] = preview.Rooms.Sum(room => room.Hazards.Count),
            },
            ["seeds"] = selections.Select(s => s.Seed).ToArray(),
            ["sampleRuns"] = selections.Select(s => new Dictionary<string, object?>
            {
                ["seed"] = s.Seed,
                ["way"] = s.Plan.Way,
                ["rooms"] = s.Plan.Rooms,
            }).ToArray(),
            ["rooms"] = preview.Rooms.Select(room => new Dictionary<string, object?>
            {
                ["name"] = room.Room.Name,
                ["id"] = room.Room.Id,
                ["template"] = room.Room.TemplatePath,
                ["width"] = room.Room.Width,
                ["height"] = room.Room.Height,
                ["west"] = room.Room.West,
                ["east"] = room.Room.East,
                ["markers"] = room.Markers.Select(m =>
                {
                    var marker = new Dictionary<string, object?>
                    {
                        ["type"] = m.Type, ["x"] = m.X, ["y"] = m.Y, ["w"] = m.W, ["h"] = m.H,
                        ["properties"] = m.Properties,
                    };
                    if (m.Source is not null) marker["source"] = m.Source;
                    if (m.Detail is not null) marker["detail"] = m.Detail;
                    return marker;
                }).ToArray(),
                ["pictures"] = room.Pictures.Select(p =>
                {
                    var picture = new Dictionary<string, object?>
                    {
                        ["name"] = p.Name, ["file"] = p.File, ["x"] = p.X, ["y"] = p.Y,
                        ["width"] = p.Width, ["height"] = p.Height, ["depth"] = p.Depth,
                        ["rate"] = p.Rate, ["size"] = p.Size, ["alpha"] = p.Alpha, ["pulse"] = p.Pulse,
                        ["source"] = p.Source,
                    };
                    if (p.Detail is not null) picture["detail"] = p.Detail;
                    return picture;
                }).ToArray(),
                ["moving"] = room.Room.Moving.Select(m => new Dictionary<string, object?>
                {
                    ["name"] = m.Moving?.Name, ["x"] = m.X, ["y"] = m.Y, ["frameWidth"] = m.Moving?.FrameWidth ?? 0, ["frameHeight"] = m.Moving?.FrameHeight ?? 0, ["depth"] = m.Depth,
                }).ToArray(),
                ["drops"] = room.Room.Drops.Select(d => new Dictionary<string, object?>
                {
                    ["name"] = d.Drop?.Name, ["centerX"] = d.X, ["y"] = d.Y, ["wide"] = d.Wide, ["fall"] = d.Fall, ["count"] = d.Count, ["seconds"] = d.Seconds,
                }).ToArray(),
                ["lights"] = room.Lights.Select(l => new Dictionary<string, object?>
                {
                    ["name"] = l.Name, ["kind"] = l.Kind, ["x"] = l.X, ["y"] = l.Y, ["radius"] = l.Radius,
                    ["color"] = l.Color, ["alpha"] = l.Alpha, ["pulse"] = l.Pulse, ["depth"] = l.Depth, ["picture"] = l.Picture,
                }).ToArray(),
                ["tints"] = room.Tints.Select(t => new Dictionary<string, object?>
                {
                    ["name"] = t.Name, ["kind"] = t.Kind, ["color"] = t.Color, ["alpha"] = t.Alpha, ["sprite"] = t.Sprite,
                }).ToArray(),
                ["decorations"] = room.Decorations.Select(d => (object?)d).ToArray(),
                ["tileOverlays"] = room.TileOverlays.Select(o => (object?)o).ToArray(),
                ["hazards"] = room.Hazards.Select(h => (object?)h).ToArray(),
                ["hazardRules"] = room.HazardRules.Select(h => (object?)h).ToArray(),
            }).ToArray(),
        };
        if (biome.PhysicalEntrances.Count > 1)
            doc["entrances"] = biome.PhysicalEntrances.Select(e => new Dictionary<string, object?>
            {
                ["source"] = e.SourceLevel,
                ["destination"] = string.IsNullOrWhiteSpace(e.Destination) ? biome.PassageId : e.Destination,
                ["uid"] = biome.EntranceUidFor(e),
                ["color"] = e.ExitColor,
                ["condition"] = e.Condition.ToString(),
            }).ToArray();
        if (biome.HasCustomPassageServices)
            doc["passageServices"] = biome.ResolvePassageServices().Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Id, ["template"] = s.Template, ["uid"] = s.Uid,
            }).ToArray();
        return JsonSerializer.Serialize(doc, PreviewJsonOptions).Replace("\r\n", "\n") + "\n";
    }

    private static string RenderPreviewHtml(Biome biome, ResolvedBiome r, IReadOnlyDictionary<string, byte[]> compiledFiles, PreviewModel preview,
        IReadOnlyList<(int Seed, SelectionPlan Plan)> selections, string graphSvg, IReadOnlyDictionary<string, string> files)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append($"<title>{HtmlEscape(biome.DisplayName)} — offline preview</title>\n");
        sb.Append("""
<style>
body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: #0b1120; color: #e2e8f0; line-height: 1.45; }
main { max-width: 1080px; margin: 0 auto; padding: 24px 20px 60px; }
h1 { font-size: 24px; margin: 0 0 4px; }
h2 { font-size: 18px; margin: 34px 0 10px; border-bottom: 1px solid #334155; padding-bottom: 4px; }
h3 { font-size: 14px; margin: 18px 0 6px; color: #cbd5e1; }
h4 { font-size: 13px; margin: 14px 0 4px; color: #cbd5e1; }
p.muted, .muted { color: #94a3b8; }
.banner { background: #172554; border: 1px solid #3b82f6; border-radius: 6px; padding: 8px 12px; margin: 12px 0 18px; font-size: 13px; }
table { border-collapse: collapse; width: 100%; font-size: 13px; margin: 8px 0 12px; }
th, td { border: 1px solid #334155; padding: 4px 8px; text-align: left; vertical-align: top; }
th { background: #1e293b; color: #cbd5e1; }
code, pre, .mono { font-family: Consolas, "Courier New", monospace; }
pre { background: #111827; border: 1px solid #334155; border-radius: 6px; padding: 10px; overflow-x: auto; font-size: 12px; line-height: 1.25; }
pre.ascii { color: #cbd5e1; }
.card { background: #111827; border: 1px solid #334155; border-radius: 8px; padding: 14px; margin: 14px 0; }
.card h3 { margin-top: 0; font-size: 16px; color: #f1f5f9; }
.note { font-size: 12px; color: #94a3b8; }
.pill { display: inline-block; padding: 1px 7px; border-radius: 10px; background: #1e293b; border: 1px solid #475569; font-size: 12px; margin-right: 4px; }
</style>
""");
        sb.Append("</head>\n<body>\n<main>\n");
        sb.Append($"<h1>{HtmlEscape(biome.DisplayName)} <span class=\"muted\">({HtmlEscape(biome.Id)})</span></h1>\n");
        sb.Append($"<div class=\"banner\">Offline static preview report for <code>{HtmlEscape(biome.Id)}</code> — generated by <code>preview</code> from validated project data. This is not a game, does not launch Dead Cells, and does not prove native gameplay; enemy numbers are planning estimates only.</div>\n");

        sb.Append("<h2>Summary</h2>\n<table>\n");
        void Row(string key, string value) => sb.Append($"<tr><th>{HtmlEscape(key)}</th><td>{HtmlEscape(value)}</td></tr>\n");
        Row("Passage", $"{biome.PassageId} ({biome.EffectivePassageName})");
        Row("Entrance", biome.EntranceMode == "physical"
            ? $"physical via {biome.Entrance!.SourceLevel} adapter -> {biome.Entrance.Destination ?? biome.PassageId} (uid {biome.EntranceUid}, colour #{biome.EntranceColor:X6})"
            : $"logical (from {biome.EffectiveEntranceSource}; no physical door adapter)");
        if (biome.PhysicalEntrances.Count > 1)
            Row("Entrances", string.Join("; ", biome.PhysicalEntrances.Select(e =>
                $"{e.SourceLevel} -> {e.Destination ?? biome.PassageId} (uid {biome.EntranceUidFor(e)}, colour #{e.ExitColor:X6}, condition {e.Condition})")));
        Row("Passage services", biome.HasCustomPassageServices
            ? (biome.ResolvePassageServices().Count == 0
                ? "(direct entrance -> exit)"
                : string.Join(" -> ", biome.ResolvePassageServices().Select(s => $"{s.Template} [{s.Id}]")))
            : "default: " + string.Join(" -> ", PassageServiceCatalog.Defaults.Select(s => s.Template)));
        var wayTable = biome.BuildWayTable();
        Row("Exit", biome.Exit);
        Row("Rooms / ways / variety", $"{r.Rooms.Count} room(s), {wayTable.Ways.Length} way(s), {r.Variety:N0} run(s)");
        Row("Preview seeds", string.Join(", ", selections.Select(s => s.Seed)));
        Row("Pictures folder", biome.PicturesFolder);
        int stone = r.Rooms.Sum(room => room.Collision.Count(v => v == 1));
        int stairs = r.Rooms.Sum(room => room.Collision.Count(v => v is 6 or 7));
        int ladders = r.Rooms.Sum(room => room.Collision.Count(v => v == 3));
        Row("Geometry totals", $"{stone} stone cells, {stairs} stair cells, {ladders} ladder cells, {preview.Rooms.Sum(room => room.Markers.Count)} markers");
        Row("Placements", $"{preview.Rooms.Sum(room => room.Pictures.Count)} picture(s), {r.Rooms.Sum(room => room.Moving.Count)} moving sprite(s), {r.Rooms.Sum(room => room.Drops.Count)} drop emitter(s)");
        int featureLights = preview.Rooms.Sum(room => room.Lights.Count);
        int featureTints = preview.Rooms.Sum(room => room.Tints.Count);
        int featureDecorations = preview.Rooms.Sum(room => room.Decorations.Count);
        int featureTileOverlays = preview.Rooms.Sum(room => room.TileOverlays.Count);
        int featureHazards = preview.Rooms.Sum(room => room.Hazards.Count);
        if (featureLights + featureTints + featureDecorations + featureTileOverlays + featureHazards > 0)
            Row("Feature objects", $"{featureLights} atmosphere light(s), {featureTints} tint(s), {featureDecorations} decoration(s), {featureTileOverlays} tile overlay(s), {featureHazards} hazard(s)");
        sb.Append("</table>\n");

        sb.Append("<h2>Route structure and room connections</h2>\n");
        sb.Append("<p>Deterministic sample runs from pools/ways (same selection algorithm as the game modules):</p>\n");
        sb.Append(graphSvg);
        sb.Append("<table>\n<tr><th>Seed</th><th>Way</th><th>Rooms (run order)</th></tr>\n");
        foreach (var (seed, plan) in selections)
            sb.Append($"<tr><td>{seed}</td><td>{HtmlEscape(string.Join(" -> ", plan.Way))}</td><td>{HtmlEscape(string.Join(" -> ", plan.Rooms))}</td></tr>\n");
        sb.Append("</table>\n");
        sb.Append("<h3>Pools</h3>\n<ul>\n");
        foreach (var pool in wayTable.Pools)
            sb.Append($"<li><strong>{HtmlEscape(pool.Key)}</strong>: {HtmlEscape(string.Join(", ", pool.Value))}</li>\n");
        sb.Append("</ul>\n<h3>Ways</h3>\n<ul>\n");
        foreach (var way in wayTable.Ways)
            sb.Append($"<li>{HtmlEscape(string.Join(" -> ", way))}</li>\n");
        sb.Append("</ul>\n<h3>Enemies (planning estimate only)</h3>\n");
        sb.Append($"<p>Density {biome.MobDensity:0.##}; catalog <code>{HtmlEscape(biome.EnemyCatalog ?? "(none)")}</code>; planning-only, not native spawn distribution.</p>\n");
        if (r.EnemyEstimate is { } estimate)
            sb.Append($"<p>{estimate.LevelsSimulated} simulated levels: total {estimate.MinTotal}–{estimate.MaxTotal}, mean {estimate.MeanTotal:0.0}, max in one room {estimate.MaxInRoom}.</p>\n");
        if (biome.Enemies.Count > 0)
        {
            sb.Append("<table>\n<tr><th>Mob</th><th>Quantity factor</th><th>Min combat rooms</th><th>Difficulty</th><th>Planning mean per level</th></tr>\n");
            foreach (var enemy in biome.Enemies)
            {
                string mean = r.EnemyEstimate is { } e && e.MeanByKind.TryGetValue(enemy.Mob, out double value) ? value.ToString("0.0", Inv) : "—";
                sb.Append($"<tr><td>{HtmlEscape(enemy.Mob)}</td><td>{enemy.QuantityFactor:0.##}</td><td>{enemy.MinCombatRoomsBefore}</td><td>{enemy.MinDifficulty}..{(enemy.MaxDifficulty?.ToString(Inv) ?? "5")}</td><td>{mean}</td></tr>\n");
            }
            sb.Append("</table>\n");
        }
        else sb.Append("<p class=\"muted\">No enemy rules configured.</p>\n");

        sb.Append("<h2>Environment and assets</h2>\n");
        sb.Append($"<p>Sky {r.SkyImage.Width}x{r.SkyImage.Height} (<code>{HtmlEscape(biome.PicturesFolder + r.SkyFile)}</code>); floor pattern {r.FloorPattern.Width}x{r.FloorPattern.Height}; background layers {r.Layers.Count}; pictures {r.Pictures.Count}; moving {r.Moving.Count}; drops {r.Drops.Count}; atlas 2048x2048 in plan.</p>\n");
        sb.Append("<table>\n<tr><th>Layer</th><th>Source</th><th>Size</th><th>Rate X/Y</th><th>Ground</th><th>At</th><th>Drift</th></tr>\n");
        foreach (var layer in r.Layers)
            sb.Append($"<tr><td><code>{HtmlEscape(layer.File)}</code></td><td>{HtmlEscape(layer.SourcePath)}</td><td>{layer.Image.Width}x{layer.Image.Height}</td><td>{layer.RateX:0.###}/{layer.RateY:0.###}</td><td>{layer.Ground}</td><td>{layer.At:0.###}</td><td>{layer.Drift:0.###}</td></tr>\n");
        sb.Append("</table>\n");
        if (biome.Pictures.Count + biome.Moving.Count + biome.Drops.Count > 0)
        {
            sb.Append("<p>Declared sprites: ");
            foreach (var p in biome.Pictures) sb.Append($"<span class=\"pill\">picture {HtmlEscape(p.Name)} → {HtmlEscape(p.File)}</span>");
            foreach (var m in biome.Moving) sb.Append($"<span class=\"pill\">moving {HtmlEscape(m.Name)} → {HtmlEscape(m.File)}</span>");
            foreach (var d in biome.Drops) sb.Append($"<span class=\"pill\">drop {HtmlEscape(d.Name)} → {HtmlEscape(d.File)}</span>");
            sb.Append("</p>\n");
        }

        sb.Append("<h2>Plan and generation extensions</h2>\n");
        sb.Append("<p class=\"note\">Optional features registered through BiomeFeatures can attach JSON metadata under <code>extensions</code> in the generated plan/generation files. Values below are read from the actual in-memory build artifacts.</p>\n");
        sb.Append("<h3>Plan extensions (plan/biome-plan.json)</h3>\n");
        sb.Append(RenderExtensionsHtml(compiledFiles, "plan/biome-plan.json"));
        sb.Append("<h3>Generation extensions (generation.json)</h3>\n");
        sb.Append(RenderExtensionsHtml(compiledFiles, "generation.json"));
        var featureNames = SdkDiscovery.RegisteredFeatures.Select(f => f.Name).ToArray();
        sb.Append("<p class=\"note\">Registered SDK features at runtime: ");
        sb.Append(featureNames.Length == 0 ? "none" : HtmlEscape(string.Join(", ", featureNames)));
        sb.Append("</p>\n");

        sb.Append($"<h2>Rooms ({preview.Rooms.Count})</h2>\n");
        foreach (var previewRoom in preview.Rooms)
        {
            var room = previewRoom.Room;
            sb.Append("<div class=\"card\">\n");
            sb.Append($"<h3>{HtmlEscape(room.Name)} <span class=\"muted\">({HtmlEscape(room.Id)})</span></h3>\n");
            string featureCounts = (previewRoom.Lights.Count > 0 ? $"; lights {previewRoom.Lights.Count}" : "") +
                                   (previewRoom.Tints.Count > 0 ? $"; tints {previewRoom.Tints.Count}" : "") +
                                   (previewRoom.Decorations.Count > 0 ? $"; decorations {previewRoom.Decorations.Count}" : "") +
                                   (previewRoom.TileOverlays.Count > 0 ? $"; tile overlays {previewRoom.TileOverlays.Count}" : "") +
                                   (previewRoom.Hazards.Count > 0 ? $"; hazards {previewRoom.Hazards.Count}" : "");
            sb.Append($"<p class=\"muted\">{room.Width}x{room.Height} cells, doors W{room.West}/E{room.East}, template <code>{HtmlEscape(room.TemplatePath)}</code>; markers {previewRoom.Markers.Count}; pictures {previewRoom.Pictures.Count}; moving {room.Moving.Count}; drops {room.Drops.Count}{featureCounts}. Files: <a href=\"rooms/{HtmlEscape(room.Name)}.svg\">SVG</a> / <a href=\"rooms/{HtmlEscape(room.Name)}.txt\">TXT</a>.</p>\n");
            sb.Append(RenderRoomSvg(previewRoom));
            if (previewRoom.Markers.Count > 0)
            {
                sb.Append("<table>\n<tr><th>Marker</th><th>Cell</th><th>Size</th><th>Properties</th><th>Source</th></tr>\n");
                foreach (var marker in previewRoom.Markers)
                {
                    string props = string.Join(", ", marker.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
                    string source = marker.Source is null ? "" : marker.Source + (marker.Detail is null ? "" : ": " + marker.Detail);
                    sb.Append($"<tr><td>{HtmlEscape(marker.Type)}</td><td>({marker.X},{marker.Y})</td><td>{marker.W}x{marker.H}</td><td>{HtmlEscape(props)}</td><td>{HtmlEscape(source)}</td></tr>\n");
                }
                sb.Append("</table>\n");
            }
            if (previewRoom.Pictures.Count + room.Moving.Count + room.Drops.Count > 0)
            {
                sb.Append("<table>\n<tr><th>Placement</th><th>Asset</th><th>Position (px)</th><th>Detail</th></tr>\n");
                foreach (var p in previewRoom.Pictures)
                {
                    string detail = $"{p.Width}x{p.Height}px, depth {p.Depth}, rate {Fmt(p.Rate)}, size {Fmt(p.Size)}, alpha {Fmt(p.Alpha)}, pulse {Fmt(p.Pulse)}, file {p.File}, source {p.Source}" +
                                    (p.Detail is null ? "" : $", {p.Detail}");
                    sb.Append($"<tr><td>picture</td><td>{HtmlEscape(p.Name)}</td><td>({p.X},{p.Y})</td><td>{HtmlEscape(detail)}</td></tr>\n");
                }
                foreach (var m in room.Moving)
                    sb.Append($"<tr><td>moving</td><td>{HtmlEscape(m.Moving?.Name ?? "?")}</td><td>({m.X},{m.Y})</td><td>frame {m.Moving?.FrameWidth ?? 0}x{m.Moving?.FrameHeight ?? 0}px, depth {HtmlEscape(m.Depth)}</td></tr>\n");
                foreach (var d in room.Drops)
                    sb.Append($"<tr><td>drop</td><td>{HtmlEscape(d.Drop?.Name ?? "?")}</td><td>centre x {d.X}, y {d.Y}</td><td>wide {d.Wide}px, fall {d.Fall}px, count {d.Count}, {d.Seconds:0.##}s</td></tr>\n");
                sb.Append("</table>\n");
            }
            if (previewRoom.Lights.Count > 0)
            {
                sb.Append("<h4>Atmosphere lights</h4>\n<table>\n<tr><th>Name</th><th>Kind</th><th>Position (px)</th><th>Radius</th><th>Color</th><th>Alpha / pulse</th><th>Depth</th><th>Picture</th></tr>\n");
                foreach (var light in previewRoom.Lights)
                    sb.Append($"<tr><td>{HtmlEscape(light.Name)}</td><td>{HtmlEscape(light.Kind)}</td><td>({light.X},{light.Y})</td><td>{light.Radius}</td><td>{HtmlEscape(light.Color)}</td><td>{Fmt(light.Alpha)} / {Fmt(light.Pulse)}</td><td>{HtmlEscape(light.Depth)}</td><td><code>{HtmlEscape(light.Picture)}</code></td></tr>\n");
                sb.Append("</table>\n");
            }
            if (previewRoom.Tints.Count > 0)
            {
                sb.Append("<h4>Atmosphere tints</h4>\n<table>\n<tr><th>Name</th><th>Kind</th><th>Color</th><th>Alpha</th><th>Sprite</th></tr>\n");
                foreach (var tint in previewRoom.Tints)
                    sb.Append($"<tr><td>{HtmlEscape(tint.Name)}</td><td>{HtmlEscape(tint.Kind)}</td><td>{HtmlEscape(tint.Color ?? "(none)")}</td><td>{Fmt(tint.Alpha)}</td><td><code>{HtmlEscape(tint.Sprite ?? "(none)")}</code></td></tr>\n");
                sb.Append("</table>\n");
            }
            if (previewRoom.Decorations.Count > 0)
            {
                sb.Append("<h4>Decorations</h4>\n<table>\n<tr><th>Decoration</th><th>Rule</th><th>File</th><th>Position (px)</th><th>Detail</th></tr>\n");
                foreach (var d in previewRoom.Decorations)
                {
                    string name = JsonString(d["decoration"]) ?? "?";
                    string rule = JsonString(d["rule"]) ?? "";
                    if (JsonBool(d["explicit"])) rule += " (explicit)";
                    string file = JsonString(d["file"]) ?? "";
                    string position = $"({JsonInt(d["x"])},{JsonInt(d["y"])}) {JsonInt(d["width"])}x{JsonInt(d["height"])}";
                    sb.Append($"<tr><td>{HtmlEscape(name)}</td><td>{HtmlEscape(rule)}</td><td><code>{HtmlEscape(file)}</code></td><td>{HtmlEscape(position)}</td><td>{HtmlEscape(DescribeDecoration(d))}</td></tr>\n");
                }
                sb.Append("</table>\n");
            }
            if (previewRoom.TileOverlays.Count > 0)
            {
                sb.Append("<h4>Tile overlays</h4>\n<table>\n<tr><th>File</th><th>Layer</th><th>Depth</th><th>Position (px)</th><th>Size</th><th>Cells</th></tr>\n");
                foreach (var o in previewRoom.TileOverlays)
                    sb.Append($"<tr><td><code>{HtmlEscape(JsonString(o["file"]) ?? "?")}</code></td><td>{HtmlEscape(JsonString(o["layer"]) ?? "?")}</td><td>{HtmlEscape(JsonString(o["depth"]) ?? "?")}</td><td>({JsonInt(o["x"])},{JsonInt(o["y"])})</td><td>{JsonInt(o["width"])}x{JsonInt(o["height"])}</td><td>{JsonInt(o["cells"])}</td></tr>\n");
                sb.Append("</table>\n");
            }
            if (previewRoom.Hazards.Count > 0)
            {
                sb.Append("<h4>Hazards</h4>\n<table>\n<tr><th>Type</th><th>Marker</th><th>Cell</th><th>Size</th><th>Surface</th><th>Source</th><th>Rule</th></tr>\n");
                foreach (var h in previewRoom.Hazards)
                {
                    string rule = h["ruleIndex"] is JsonValue rv && rv.TryGetValue<int>(out int ri) ? ri.ToString(Inv) : "";
                    sb.Append($"<tr><td>{HtmlEscape(JsonString(h["type"]) ?? "?")}</td><td>{HtmlEscape(JsonString(h["marker"]) ?? "?")}</td><td>({JsonInt(h["x"])},{JsonInt(h["y"])})</td><td>{JsonInt(h["w"], 1)}x{JsonInt(h["h"], 1)}</td><td>{HtmlEscape(JsonString(h["surface"]) ?? "")}</td><td>{HtmlEscape(JsonString(h["source"]) ?? "")}</td><td>{HtmlEscape(rule)}</td></tr>\n");
                }
                sb.Append("</table>\n");
            }
            sb.Append("<pre class=\"ascii\">").Append(HtmlEscape(RoomAscii(room))).Append("</pre>\n");
            sb.Append("</div>\n");
        }

        sb.Append("<h2>Files in this preview</h2>\n<ul>\n");
        foreach (string name in files.Keys.OrderBy(k => k, StringComparer.Ordinal))
            sb.Append($"<li><code>{HtmlEscape(name)}</code></li>\n");
        sb.Append("</ul>\n");
        sb.Append("<p class=\"note\">Offline static report generated by Biome Framework preview. Verification class: offline only. Native gameplay is not tested or implied.</p>\n");
        sb.Append("</main>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static string RenderExtensionsHtml(IReadOnlyDictionary<string, byte[]> files, string path)
    {
        if (!files.TryGetValue(path, out byte[]? bytes))
            return "<p class=\"muted\">Extension data unavailable (file was not produced by this build).</p>\n";
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject;
            if (root?["extensions"] is not JsonObject extensions || extensions.Count == 0)
                return "<p class=\"muted\">None present in this build.</p>\n";
            var sb = new StringBuilder();
            foreach (var (key, value) in extensions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                sb.Append($"<h4>{HtmlEscape(key)}</h4>\n<pre>{HtmlEscape(value?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null")}</pre>\n");
            }
            return sb.ToString();
        }
        catch (JsonException ex)
        {
            return $"<p class=\"muted\">Could not parse extension data: {HtmlEscape(ex.Message)}</p>\n";
        }
    }

    private static string Num(double value) => value.ToString("0.###", Inv);

    private static string HtmlEscape(string? text) => (text ?? "")
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
}
