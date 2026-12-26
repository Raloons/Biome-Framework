using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using BiomeFramework.Building;
using BiomeFramework.Rooms;

namespace BiomeFramework;

public static partial class BiomeCommandLine
{
    private static readonly JsonSerializerOptions RoomJsonWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static int ExportRoom(Biome biome, string projectRoot, IReadOnlyList<string> positionals, string? formatOption, string? outputOption)
    {
        if (positionals.Count != 1)
        {
            Console.Error.WriteLine("export-room needs exactly one room name. Example: export-room Hall --format tmx --output Hall.tmx");
            return 2;
        }
        string roomName = positionals[0];
        string format = (formatOption ?? "tmx").ToLowerInvariant();
        if (format is not ("tmx" or "json"))
        {
            Console.Error.WriteLine($"Unsupported export format '{formatOption}'. Use --format tmx or --format json.");
            return 2;
        }

        var compiled = BiomeCompiler.CreateFiles(biome, projectRoot);
        if (!compiled.Report.IsValid || compiled.Resolved is null)
        {
            Console.Error.WriteLine(compiled.Report.Format());
            Console.Error.WriteLine("Export needs a valid project.");
            return 1;
        }
        var resolved = compiled.Resolved;
        if (!resolved.RoomByName.TryGetValue(roomName, out var resolvedRoom))
        {
            Console.Error.WriteLine($"Unknown room '{roomName}'. Available rooms: {string.Join(", ", resolved.Rooms.Select(x => x.Name))}.");
            return 1;
        }
        var reference = biome.Rooms.FirstOrDefault(x => x.Name == roomName);
        if (reference is null)
        {
            if (biome.IsGeneratedRoom(roomName) || resolvedRoom.GeneratedKind != GeneratedRoomKind.None)
                Console.Error.WriteLine($"Export failed: room '{roomName}' is generated from a procedural/hybrid definition and has no authored template; export-room supports authored rooms only.");
            else
                Console.Error.WriteLine($"Unknown room '{roomName}'.");
            return 1;
        }
        string rootFull = Path.GetFullPath(projectRoot);
        if (!PathRules.TryResolveFile(rootFull, reference.TemplatePath, out string relativePath, out string templatePath, out string pathError))
        {
            Console.Error.WriteLine($"Export failed: room template path '{reference.TemplatePath}' is not allowed: {pathError}.");
            return 1;
        }
        if (!File.Exists(templatePath))
        {
            Console.Error.WriteLine($"Export failed: room template file '{relativePath}' was not found under the project root.");
            return 1;
        }
        string source;
        try { source = File.ReadAllText(templatePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Export failed: could not read '{relativePath}': {ex.Message}");
            return 1;
        }
        if (!RoomTemplateLoader.TryParse(source, out var template, out string parseError) || template is null)
        {
            Console.Error.WriteLine($"Export failed: {parseError}.");
            return 1;
        }

        string content = format == "tmx" ? RoomTmxCodec.Write(resolvedRoom, template) : RoomTmxCodec.RoomJson(template);
        if (outputOption is null)
        {
            Console.Out.Write(content);
            return 0;
        }
        string outputPath = Path.GetFullPath(outputOption);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(outputPath, content, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Export failed: could not write '{outputPath}': {ex.Message}");
            return 1;
        }
        Console.WriteLine($"Exported room {roomName} ({format}) to {outputPath} ({resolvedRoom.Width}x{resolvedRoom.Height}, {template.Markers?.Length ?? 0} marker(s)).");
        return 0;
    }

    private static int ImportRoom(string projectRoot, IReadOnlyList<string> positionals, string? nameOption, string? outputOption)
    {
        if (positionals.Count != 1)
        {
            Console.Error.WriteLine("import-room needs exactly one TMX file. Example: import-room Hall.tmx --name Hall --output rooms/Hall.json");
            return 2;
        }
        if (string.IsNullOrWhiteSpace(nameOption) || !PathRules.IsIdentifier(nameOption, 1, 32))
        {
            Console.Error.WriteLine("import-room requires --name <RoomName>: 1-32 letters, digits or '_', starting with a letter.");
            return 2;
        }
        string tmxPath = Path.GetFullPath(positionals[0]);
        if (!File.Exists(tmxPath))
        {
            Console.Error.WriteLine($"Import failed: TMX file '{tmxPath}' was not found.");
            return 1;
        }
        string text;
        try { text = File.ReadAllText(tmxPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Import failed: could not read '{tmxPath}': {ex.Message}");
            return 1;
        }
        if (!RoomTmxCodec.TryRead(text, out var template, out string json, out string error) || template is null)
        {
            Console.Error.WriteLine("Import failed: " + error);
            return 1;
        }

        string outputPath = outputOption is null
            ? Path.Combine(Path.GetFullPath(projectRoot), "rooms", nameOption + ".json")
            : Path.GetFullPath(outputOption);
        if (outputOption is null && File.Exists(outputPath))
        {
            Console.Error.WriteLine($"Import failed: default output '{outputPath}' already exists; pass --output <file> to choose a path (an explicit --output overwrites).");
            return 1;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(outputPath, json, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Import failed: could not write '{outputPath}': {ex.Message}");
            return 1;
        }
        Console.WriteLine($"Imported room {nameOption} from {tmxPath} to {outputPath} ({template.Width}x{template.Height}, doors W{template.West}/E{template.East}, {template.Markers?.Length ?? 0} marker(s)).");
        return 0;
    }

    private static string RoomAscii(ResolvedRoom room)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < room.Height; y++)
        {
            sb.Append(y.ToString(CultureInfo.InvariantCulture).PadLeft(2)).Append(' ');
            for (int x = 0; x < room.Width; x++)
            {
                char c = room.Collision[y * room.Width + x] switch
                {
                    1 => '#', 2 => '=', 3 => 'H', 6 => '/', 7 => '\\', _ => '.',
                };
                foreach (var marker in room.Markers)
                {
                    if (marker.Type == "InvisibleSlopes") continue;
                    if (x >= marker.X && x < marker.X + marker.W && y >= marker.Y && y < marker.Y + marker.H)
                    {
                        c = marker.Type switch
                        {
                            "Examinable" => '?', "Elevator" => '|', "MultiPressurePlate" => '_', "UnstablePF" => '~', _ => c,
                        };
                        break;
                    }
                }
                if (room.Link[y * room.Width + x] != 0) c = ':';
                sb.Append(c);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Tiled 1.4 TMX writer/reader for authored rooms. Export reuses <see cref="TmxWriter"/> for the
    /// col/lnk layers and marker objectgroup and adds map properties so west/east/indoors/mass/
    /// allowUnreachablePlatforms survive export -> import losslessly.
    /// </summary>
    private static class RoomTmxCodec
    {
        private const int CellSize = 24;
        private static readonly HashSet<string> MarkerTypes = new(SdkDiscovery.RoomMarkers.Select(m => m.Type), StringComparer.Ordinal);

        public static string Write(ResolvedRoom resolved, RoomTemplate template)
        {
            var markers = (template.Markers ?? []).Select(m => new MarkerForExport(
                m.Type,
                m.X,
                m.Y,
                m.W,
                m.H,
                (m.Properties ?? new Dictionary<string, string>(StringComparer.Ordinal))
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => (p.Key, p.Value))
                    .ToArray())).ToArray();
            string tmx = TmxWriter.Write(new RoomDefinitionForExport(resolved.Width, resolved.Height, resolved.Collision, resolved.Link, markers));

            // Insert map properties directly after the opening <map ...> tag. Tiled 1.4 stores JSON
            // payloads (indoors/mass) as string properties; west/east use int and the flag uses bool.
            var properties = new StringBuilder();
            properties.Append("  <properties>\n");
            AppendProperty(properties, "west", "int", template.West.ToString(CultureInfo.InvariantCulture));
            AppendProperty(properties, "east", "int", template.East.ToString(CultureInfo.InvariantCulture));
            if (template.Indoors is { Length: > 0 })
                AppendProperty(properties, "indoors", null, JsonSerializer.Serialize(template.Indoors));
            if (template.Mass is { Length: > 0 })
                AppendProperty(properties, "mass", null, JsonSerializer.Serialize(template.Mass));
            AppendProperty(properties, "allowUnreachablePlatforms", "bool", template.AllowUnreachablePlatforms ? "true" : "false");
            properties.Append("  </properties>\n");

            int mapStart = tmx.IndexOf("<map ", StringComparison.Ordinal);
            if (mapStart < 0) return tmx;
            int lineEnd = tmx.IndexOf('\n', mapStart);
            if (lineEnd < 0) return tmx;
            return tmx[..(lineEnd + 1)] + properties + tmx[(lineEnd + 1)..];
        }

        private static void AppendProperty(StringBuilder sb, string name, string? type, string value)
        {
            sb.Append("    <property name=").Append(Quote(name));
            if (type is not null) sb.Append(" type=").Append(Quote(type));
            sb.Append(" value=").Append(Quote(value)).Append(" />\n");
        }

        private static string Quote(string value)
        {
            string escaped = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
            return "\"" + escaped + "\"";
        }

        public static string RoomJson(RoomTemplate template)
        {
            var doc = new Dictionary<string, object?>
            {
                ["width"] = template.Width,
                ["height"] = template.Height,
                ["west"] = template.West,
                ["east"] = template.East,
                ["rows"] = template.Rows,
            };
            var markers = (template.Markers ?? []).Select(m =>
            {
                var marker = new Dictionary<string, object?>
                {
                    ["type"] = m.Type,
                    ["x"] = m.X,
                    ["y"] = m.Y,
                    ["w"] = m.W,
                    ["h"] = m.H,
                };
                if (m.Properties is { Count: > 0 })
                    marker["properties"] = m.Properties.OrderBy(p => p.Key, StringComparer.Ordinal)
                        .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                return marker;
            }).ToArray();
            if (markers.Length > 0) doc["markers"] = markers;
            if (template.Indoors is { Length: > 0 }) doc["indoors"] = template.Indoors;
            if (template.Mass is { Length: > 0 }) doc["mass"] = template.Mass;
            if (template.AllowUnreachablePlatforms) doc["allowUnreachablePlatforms"] = true;
            return JsonSerializer.Serialize(doc, RoomJsonWriteOptions).Replace("\r\n", "\n") + "\n";
        }

        public static bool TryRead(string tmx, out RoomTemplate? template, out string json, out string error)
        {
            var result = ReadCore(tmx);
            template = result.Template;
            json = result.Json;
            error = result.Error;
            return result.Success;
        }

        private sealed record TmxReadResult(bool Success, RoomTemplate? Template, string Json, string Error);

        private static TmxReadResult ReadCore(string tmx)
        {
            RoomTemplate? template = null;
            string json = "";
            TmxReadResult Bad(string message) => new(false, null, "", message);

            XDocument document;
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var stringReader = new StringReader(tmx);
                using var reader = XmlReader.Create(stringReader, settings);
                document = XDocument.Load(reader);
            }
            catch (XmlException ex)
            {
                return Bad($"TMX is not valid XML: {ex.Message}");
            }

            var root = document.Root;
            if (root is null || root.Name.LocalName != "map")
                return Bad("TMX root element must be <map>.");

            string? orientation = (string?)root.Attribute("orientation");
            if (!string.IsNullOrEmpty(orientation) && orientation != "orthogonal")
                return Bad($"Unsupported TMX orientation '{orientation}'; only orthogonal maps are supported.");

            if (!TryParseIntAttribute(root, "width", out int width) || width <= 0)
                return Bad("TMX map needs a positive integer 'width' attribute.");
            if (!TryParseIntAttribute(root, "height", out int height) || height <= 0)
                return Bad("TMX map needs a positive integer 'height' attribute.");
            if (root.Attribute("tilewidth") is not null && (!TryParseIntAttribute(root, "tilewidth", out int tileWidth) || tileWidth != CellSize))
                return Bad($"Unsupported TMX tilewidth '{root.Attribute("tilewidth")?.Value}'; rooms use 24 px cells.");
            if (root.Attribute("tileheight") is not null && (!TryParseIntAttribute(root, "tileheight", out int tileHeight) || tileHeight != CellSize))
                return Bad($"Unsupported TMX tileheight '{root.Attribute("tileheight")?.Value}'; rooms use 24 px cells.");
            if (string.Equals((string?)root.Attribute("infinite"), "1", StringComparison.Ordinal))
                return Bad("Infinite/chunked TMX maps are not supported; use a fixed-size room map.");

            var layers = root.Elements("layer").ToList();
            var colLayer = layers.FirstOrDefault(l => string.Equals((string?)l.Attribute("name"), "col", StringComparison.OrdinalIgnoreCase));
            var lnkLayer = layers.FirstOrDefault(l => string.Equals((string?)l.Attribute("name"), "lnk", StringComparison.OrdinalIgnoreCase));
            if (colLayer is null) return Bad("TMX is missing the required 'col' tile layer.");
            if (lnkLayer is null) return Bad("TMX is missing the required 'lnk' tile layer.");

            if (!DecodeLayer(colLayer, width, height, out uint[] colGids, out string colError)) return Bad(colError);
            if (!DecodeLayer(lnkLayer, width, height, out uint[] lnkGids, out string lnkError)) return Bad(lnkError);

            var rows = new string[height];
            for (int y = 0; y < height; y++)
            {
                var row = new char[width];
                for (int x = 0; x < width; x++)
                {
                    uint gid = colGids[y * width + x];
                    char? symbol = gid switch
                    {
                        0 => '.', 1 => '#', 2 => '=', 3 => 'H', 6 => '/', 7 => '\\', _ => null,
                    };
                    if (symbol is null)
                        return Bad($"col layer has unsupported tile gid {gid} at ({x},{y}); supported gids are 0 (air), 1 (stone), 2 (thin floor), 3 (ladder), 6 (stair up-right) and 7 (stair up-left).");
                    row[x] = symbol.Value;
                }
                rows[y] = new string(row);
            }

            var linkCells = new bool[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    uint gid = lnkGids[y * width + x];
                    if (gid == 0) continue;
                    if (gid != 7)
                        return Bad($"lnk layer has unsupported tile gid {gid} at ({x},{y}); only gid 0 (none) and 7 (door zone) are supported.");
                    linkCells[y * width + x] = true;
                }

            int? westProperty = null, eastProperty = null;
            int[]? mass = null;
            int[][]? indoors = null;
            bool allowUnreachable = false;
            foreach (var property in root.Element("properties")?.Elements("property") ?? [])
            {
                string name = (string?)property.Attribute("name") ?? "";
                string value = (string?)property.Attribute("value") ?? property.Value ?? "";
                switch (name)
                {
                    case "west":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int west))
                            return Bad($"Map property 'west' is not an integer: '{value}'.");
                        westProperty = west;
                        break;
                    case "east":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int east))
                            return Bad($"Map property 'east' is not an integer: '{value}'.");
                        eastProperty = east;
                        break;
                    case "allowUnreachablePlatforms":
                        if (!bool.TryParse(value, out allowUnreachable))
                            return Bad($"Map property 'allowUnreachablePlatforms' must be 'true' or 'false' (got '{value}').");
                        break;
                    case "mass":
                    {
                        if (!TryParseIntArray(value, out int[]? parsed, out string massError))
                            return Bad($"Map property 'mass' must be a JSON integer array like [first,last]: {massError}");
                        if (parsed is { Length: > 0 } && parsed.Length != 2)
                            return Bad("Map property 'mass' must contain exactly two integers: [first,last].");
                        mass = parsed is { Length: 2 } ? parsed : null;
                        break;
                    }
                    case "indoors":
                    {
                        if (!TryParseBoxes(value, out int[][]? parsed, out string indoorsError))
                            return Bad($"Map property 'indoors' must be a JSON array of [x0,y0,x1,y1] integer boxes: {indoorsError}");
                        indoors = parsed is { Length: > 0 } ? parsed : null;
                        break;
                    }
                }
            }

            // ---- west/east doors: properties win, otherwise derive from lnk --------
            int westRow, eastRow;
            if (westProperty is { } westValue) westRow = westValue;
            else if (TryDeriveDoor(linkCells, width, height, westDoor: true, out int derivedWest)) westRow = derivedWest;
            else return Bad("Cannot determine the west door floor row: the lnk layer has no door cells in columns 0..4 and the map has no 'west' property. Add a map property 'west' or export the room from a valid project.");

            if (eastProperty is { } eastValue) eastRow = eastValue;
            else if (TryDeriveDoor(linkCells, width, height, westDoor: false, out int derivedEast)) eastRow = derivedEast;
            else return Bad("Cannot determine the east door floor row: the lnk layer has no door cells in the last five columns and the map has no 'east' property. Add a map property 'east' or export the room from a valid project.");

            if (westRow < 5 || westRow >= height)
                return Bad($"West door floor row {westRow} is out of range; it must be between 5 and {height - 1} for a {height}-cell-high room.");
            if (eastRow < 5 || eastRow >= height)
                return Bad($"East door floor row {eastRow} is out of range; it must be between 5 and {height - 1} for a {height}-cell-high room.");

            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    bool expectedWest = x < 5 && y >= westRow - 5 && y < westRow;
                    bool expectedEast = x >= width - 5 && y >= eastRow - 5 && y < eastRow;
                    bool expected = expectedWest || expectedEast;
                    if (linkCells[y * width + x] != expected)
                        return Bad($"lnk layer does not match the door zones for west={westRow}, east={eastRow} at ({x},{y}): expected gid {(expected ? 7 : 0)}, found gid {(linkCells[y * width + x] ? 7 : 0)}. Door zones are 5x5 blocks of gid 7 above each door floor row at the west and east edges.");
                }

            var groups = root.Elements("objectgroup").ToList();
            var markerGroups = groups.Where(g => string.Equals((string?)g.Attribute("name"), "markers", StringComparison.OrdinalIgnoreCase)).ToList();
            if (markerGroups.Count == 0 && groups.Count == 1) markerGroups = groups;
            var markers = new List<RoomMarker>();
            foreach (var group in markerGroups)
            {
                foreach (var element in group.Elements("object"))
                {
                    string type = ((string?)element.Attribute("type") ?? "").Trim();
                    if (type.Length == 0) type = ((string?)element.Attribute("class") ?? "").Trim();
                    if (type.Length == 0) type = ((string?)element.Attribute("name") ?? "").Trim();
                    if (type.Length == 0)
                        return Bad("A marker object has no type/name; marker objects need type=\"Examinable\" etc.");
                    if (!MarkerTypes.Contains(type))
                        return Bad($"Unsupported marker object type '{type}'; supported room markers are {string.Join(", ", SdkDiscovery.RoomMarkers.Select(m => m.Type))}.");
                    if (!TryParseDoubleAttribute(element, "x", 0, out double px) || !TryParseDoubleAttribute(element, "y", 0, out double py))
                        return Bad($"Marker '{type}' has a non-numeric x/y position.");
                    if (px < 0 || py < 0)
                        return Bad($"Marker '{type}' at pixel ({px},{py}) is outside the map (negative position).");
                    if (!TryParseDoubleAttribute(element, "width", 0, out double pw) || !TryParseDoubleAttribute(element, "height", 0, out double ph) || pw < 0 || ph < 0)
                        return Bad($"Marker '{type}' has an invalid width/height.");
                    if (!TryParseDoubleAttribute(element, "rotation", 0, out double rotation) || rotation != 0)
                        return Bad($"Marker '{type}' has rotation {rotation.ToString("0.##", CultureInfo.InvariantCulture)}; rotated markers are not supported.");
                    if (!TryCellCoord(px, out int mx) || !TryCellCoord(py, out int my))
                        return Bad($"Marker '{type}' at pixel ({px},{py}) is not aligned to the 24 px cell grid.");
                    // Tiled point objects omit width/height (or leave them 0); treat them as 1x1 cells.
                    int mw = pw == 0 ? 1 : TryCellSpan(pw, out int cellsW) ? cellsW : -1;
                    int mh = ph == 0 ? 1 : TryCellSpan(ph, out int cellsH) ? cellsH : -1;
                    if (mw < 1 || mh < 1)
                        return Bad($"Marker '{type}' at pixel ({px},{py}) width/height ({pw}x{ph}) must be positive multiples of the 24 px cell size.");
                    if (mx + mw > width || my + mh > height)
                        return Bad($"Marker '{type}' at ({mx},{my}) size {mw}x{mh} is outside the {width}x{height} map.");

                    var properties = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var property in element.Element("properties")?.Elements("property") ?? [])
                    {
                        string key = (string?)property.Attribute("name") ?? "";
                        if (key.Length == 0) return Bad($"Marker '{type}' at ({mx},{my}) has a property without a name.");
                        string value = (string?)property.Attribute("value") ?? property.Value ?? "";
                        properties[key] = value;
                    }
                    markers.Add(new RoomMarker
                    {
                        Type = type,
                        X = mx,
                        Y = my,
                        W = mw,
                        H = mh,
                        Properties = properties.Count == 0 ? null : properties,
                    });
                }
            }

            template = new RoomTemplate
            {
                Width = width,
                Height = height,
                West = westRow,
                East = eastRow,
                Rows = rows,
                Markers = [.. markers],
                Mass = mass,
                Indoors = indoors,
                AllowUnreachablePlatforms = allowUnreachable,
            };
            json = RoomJson(template);
            if (!RoomTemplateLoader.TryParse(json, out _, out string roundtripError))
                return Bad("Imported room JSON failed to parse: " + roundtripError);
            return new TmxReadResult(true, template, json, "");
        }

        private static bool DecodeLayer(XElement layer, int width, int height, out uint[] gids, out string error)
        {
            gids = [];
            error = "";
            string name = (string?)layer.Attribute("name") ?? "?";
            int layerWidth = TryParseIntAttribute(layer, "width", out int lw) ? lw : width;
            int layerHeight = TryParseIntAttribute(layer, "height", out int lh) ? lh : height;
            if (layerWidth != width || layerHeight != height)
            {
                error = $"Layer '{name}' is {layerWidth}x{layerHeight} but the map is {width}x{height}.";
                return false;
            }
            var data = layer.Element("data");
            if (data is null)
            {
                error = $"Layer '{name}' has no <data> element.";
                return false;
            }
            if (data.Element("chunk") is not null)
            {
                error = $"Layer '{name}' uses chunked/infinite data, which is not supported.";
                return false;
            }
            string encoding = ((string?)data.Attribute("encoding") ?? "").Trim().ToLowerInvariant();
            string compression = ((string?)data.Attribute("compression") ?? "").Trim().ToLowerInvariant();
            int count = width * height;
            uint[] values = new uint[count];

            if (encoding == "base64")
            {
                if (compression is not ("" or "zlib"))
                {
                    error = $"Layer '{name}' uses unsupported TMX compression '{compression}'; supported encodings are base64 with zlib (or uncompressed base64) and plain XML tile layers.";
                    return false;
                }
                byte[] compressed;
                try { compressed = Convert.FromBase64String(data.Value.Trim()); }
                catch (FormatException ex)
                {
                    error = $"Layer '{name}' has invalid base64 data: {ex.Message}";
                    return false;
                }
                byte[] raw;
                if (compression == "zlib")
                {
                    try
                    {
                        using var input = new MemoryStream(compressed);
                        using var z = new ZLibStream(input, CompressionMode.Decompress);
                        using var output = new MemoryStream();
                        z.CopyTo(output);
                        raw = output.ToArray();
                    }
                    catch (InvalidDataException ex)
                    {
                        error = $"Layer '{name}' has invalid zlib-compressed data: {ex.Message}";
                        return false;
                    }
                }
                else raw = compressed;
                if (raw.Length != count * 4)
                {
                    error = $"Layer '{name}' decoded to {raw.Length} bytes but a {width}x{height} layer needs {count * 4} bytes ({count} uint32 tile ids).";
                    return false;
                }
                for (int i = 0; i < count; i++)
                {
                    uint gid = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4));
                    if ((gid & ~0x1FFFFFFFu) != 0)
                    {
                        error = $"Layer '{name}' uses flipped/transformed tile flags at ({i % width},{i / width}), which are not supported for collision/link layers.";
                        return false;
                    }
                    values[i] = gid;
                }
            }
            else if (encoding.Length == 0)
            {
                var tiles = data.Elements("tile").ToList();
                if (tiles.Count != count)
                {
                    error = $"Layer '{name}' has {tiles.Count} XML <tile> elements but a {width}x{height} layer needs {count}.";
                    return false;
                }
                for (int i = 0; i < count; i++)
                {
                    string gidText = (string?)tiles[i].Attribute("gid") ?? "0";
                    if (!uint.TryParse(gidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint gid))
                    {
                        error = $"Layer '{name}' has an invalid tile gid '{gidText}' at ({i % width},{i / width}).";
                        return false;
                    }
                    if ((gid & ~0x1FFFFFFFu) != 0)
                    {
                        error = $"Layer '{name}' uses flipped/transformed tile flags at ({i % width},{i / width}), which are not supported for collision/link layers.";
                        return false;
                    }
                    values[i] = gid;
                }
            }
            else
            {
                error = $"Layer '{name}' uses unsupported TMX encoding '{encoding}'; supported encodings are base64 with zlib (or uncompressed base64) and plain XML tile layers.";
                return false;
            }

            gids = values;
            return true;
        }

        private static bool TryDeriveDoor(bool[] linkCells, int width, int height, bool westDoor, out int floorRow)
        {
            floorRow = -1;
            int startX = westDoor ? 0 : width - 5;
            int maxY = -1;
            for (int y = 0; y < height; y++)
                for (int x = startX; x < startX + 5; x++)
                    if (linkCells[y * width + x]) maxY = y;
            if (maxY < 0) return false;
            // The bottom of a 5x5 door block is the cell directly above the floor row.
            floorRow = maxY + 1;
            return floorRow >= 5 && floorRow < height;
        }

        private static bool TryParseIntAttribute(XElement element, string name, out int value)
        {
            value = 0;
            string? text = (string?)element.Attribute(name);
            return text is not null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseDoubleAttribute(XElement element, string name, double fallback, out double value)
        {
            string? text = (string?)element.Attribute(name);
            if (text is null)
            {
                value = fallback;
                return true;
            }
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }

        private static bool TryCellCoord(double pixels, out int cell)
        {
            double cells = pixels / CellSize;
            double rounded = Math.Round(cells);
            cell = (int)rounded;
            return rounded >= 0 && Math.Abs(cells - rounded) < 1e-4;
        }

        private static bool TryCellSpan(double pixels, out int cells)
        {
            double value = pixels / CellSize;
            double rounded = Math.Round(value);
            cells = (int)rounded;
            return rounded >= 1 && Math.Abs(value - rounded) < 1e-4;
        }

        private static bool TryParseIntArray(string json, out int[]? values, out string error)
        {
            values = null;
            error = "";
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    error = "expected a JSON array.";
                    return false;
                }
                var list = new List<int>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int number))
                    {
                        error = "array elements must be integers.";
                        return false;
                    }
                    list.Add(number);
                }
                values = [.. list];
                return true;
            }
            catch (JsonException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool TryParseBoxes(string json, out int[][]? boxes, out string error)
        {
            boxes = null;
            error = "";
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    error = "expected a JSON array of [x0,y0,x1,y1] arrays.";
                    return false;
                }
                var list = new List<int[]>();
                foreach (var box in doc.RootElement.EnumerateArray())
                {
                    if (box.ValueKind != JsonValueKind.Array)
                    {
                        error = "each indoors box must be an integer array [x0,y0,x1,y1].";
                        return false;
                    }
                    var values = new List<int>();
                    foreach (var item in box.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int number))
                        {
                            error = "indoors box values must be integers.";
                            return false;
                        }
                        values.Add(number);
                    }
                    if (values.Count != 4)
                    {
                        error = "each indoors box must contain exactly four integers [x0,y0,x1,y1].";
                        return false;
                    }
                    list.Add([.. values]);
                }
                boxes = [.. list];
                return true;
            }
            catch (JsonException ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
