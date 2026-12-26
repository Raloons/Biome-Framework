using BiomeFramework.Rooms;

namespace BiomeFramework;

internal static class RoomTemplateValidator
{
    public static ResolvedRoom? Resolve(
        RoomTemplate template,
        string name,
        string id,
        string templatePath,
        Dictionary<string, BiomeText> texts,
        HashSet<string> usedTextIds,
        ValidationReport report,
        bool validateWalk = true,
        RoomVariantMetadata? metadata = null)
    {
        string path = "room:" + name;
        int w = template.Width, h = template.Height;
        if (w is < 16 or > 200 || h is < 16 or > 200)
        {
            report.Error(ValidationCodes.RoomSizeInvalid, path, $"Room '{name}' is {w} x {h}; rooms must be 16-200 cells wide and 16-200 cells high.");
            return null;
        }
        if (template.Rows is null || template.Rows.Length != h)
        {
            report.Error(ValidationCodes.RoomRowCount, path, $"Room '{name}' declares height {h} but has {template.Rows?.Length ?? 0} rows.");
            return null;
        }
        bool widthOk = true;
        for (int y = 0; y < h; y++)
        {
            if (template.Rows[y] is null || template.Rows[y].Length != w)
            {
                report.Error(ValidationCodes.RoomRowWidth, path, $"Room '{name}' row {y} has {template.Rows[y]?.Length ?? 0} cells; expected {w}.");
                widthOk = false;
            }
        }
        if (!widthOk) return null;

        var grid = new int[w * h];
        var link = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                char c = template.Rows[y][x];
                grid[y * w + x] = c switch
                {
                    '.' => 0,
                    '#' => 1,
                    '=' => 2,
                    'H' => 3,
                    '/' => 6,
                    '\\' => 7,
                    _ => 0,
                };
                if (c is '.' or '#' or '=' or 'H' or '/' or '\\') continue;
                report.Error(ValidationCodes.RoomInvalidSymbol, path, $"Room '{name}' cell ({x},{y}) has unknown symbol '{c}'; use '.', '#', '=', 'H', '/' or '\\'.");
            }
        }

        void CheckDoor(string label, int floor, bool westDoor)
        {
            if (floor < 5 || floor >= h)
            {
                report.Error(ValidationCodes.RoomDoorInvalid, path, $"Room '{name}': {label} floor row {floor} must be between 5 and {h - 1}.");
                return;
            }
            int floorStart = westDoor ? 0 : w - 8;
            int openStart = westDoor ? 0 : w - 5;
            int edgeX = westDoor ? 0 : w - 1;
            for (int x = floorStart; x < floorStart + 8; x++)
            {
                if (grid[floor * w + x] != 1)
                {
                    report.Error(ValidationCodes.RoomDoorInvalid, path, $"Room '{name}': {label} door floor at row {floor} must be 8 cells of stone (x={x} is not stone).");
                    break;
                }
            }
            bool blocked = false;
            for (int y = floor - 5; y < floor && !blocked; y++)
                for (int x = openStart; x < openStart + 5; x++)
                    if (grid[y * w + x] != 0)
                    {
                        report.Error(ValidationCodes.RoomDoorBlocked, path, $"Room '{name}': {label} door opening is blocked at x={x}, y={y}; the doorway must be air.");
                        blocked = true;
                        break;
                    }
            for (int y = floor; y < h; y++)
                if (grid[y * w + edgeX] != 1)
                {
                    report.Error(ValidationCodes.RoomFloorLeak, path, $"Room '{name}': {label} boundary below the door must be stone (x={edgeX}, y={y}).");
                    break;
                }
            for (int y = floor - 5; y < floor; y++)
                for (int x = openStart; x < openStart + 5; x++)
                    link[y * w + x] = 7;
        }
        CheckDoor("west", template.West, true);
        CheckDoor("east", template.East, false);

        for (int x = 0; x < w; x++)
            if (grid[(h - 1) * w + x] != 1)
            {
                report.Error(ValidationCodes.RoomFloorLeak, path, $"Room '{name}': the bottom row (y={h - 1}) must be solid stone across the room (x={x} is not stone).");
                break;
            }
        for (int y = 1; y < h; y++)
            for (int x = 0; x < w; x++)
                if (grid[y * w + x] == 1 && grid[(y - 1) * w + x] == 2)
                    report.Error(ValidationCodes.RoomThinFloorOnStone, path, $"Room '{name}': thin floor at ({x},{y - 1}) sits directly on stone at ({x},{y}); the game would change it on load.");

        var markers = RoomRules.Analyze(name, path, w, h, template.West, template.East, grid, link, template.Markers ?? [], texts, usedTextIds, template.AllowUnreachablePlatforms, report, validateWalk);

        var indoors = new List<(int X0, int Y0, int X1, int Y1)>();
        foreach (var box in template.Indoors ?? [])
        {
            if (box is null || box.Length != 4)
            {
                report.Error(ValidationCodes.RoomIndoorInvalid, path, $"Room '{name}': each indoors box must be [x0, y0, x1, y1].");
                continue;
            }
            int x0 = box[0], y0 = box[1], x1 = box[2], y1 = box[3];
            if (x0 < 0 || y0 < 0 || x1 < x0 || y1 < y0 || x1 >= w || y1 >= h)
            {
                report.Error(ValidationCodes.RoomIndoorInvalid, path, $"Room '{name}': indoors box [{x0},{y0},{x1},{y1}] is outside the room or inverted.");
                continue;
            }
            if ((x1 - x0 + 1) * 24 > 2048 || (y1 - y0 + 1) * 24 > 2048)
            {
                report.Error(ValidationCodes.RoomIndoorInvalid, path, $"Room '{name}': indoors box [{x0},{y0},{x1},{y1}] is larger than 2048 pixels in a direction; split it.");
                continue;
            }
            bool air = true;
            for (int y = y0; y <= y1 && air; y++)
                for (int x = x0; x <= x1; x++)
                    if (grid[y * w + x] != 0)
                    {
                        report.Error(ValidationCodes.RoomIndoorNotAir, path, $"Room '{name}': indoors box includes non-air cell ({x},{y}); a back wall must be drawn behind open air.");
                        air = false;
                        break;
                    }
            if (air) indoors.Add((x0, y0, x1, y1));
        }
        int[]? mass = null;
        if (template.Mass is not null)
        {
            var raw = template.Mass;
            if (raw.Length != 2 || raw[0] < 0 || raw[1] < raw[0] || raw[1] >= w)
            {
                report.Error(ValidationCodes.RoomMassInvalid, path, $"Room '{name}': mass must be [first, last] columns inside 0..{w - 1} with first <= last.");
            }
            else
            {
                mass = [raw[0], raw[1]];
                bool stoneOk = true;
                for (int x = raw[0]; x <= raw[1] && stoneOk; x++)
                {
                    if (grid[x] != 1 || grid[(h - 1) * w + x] != 1)
                    {
                        report.Error(ValidationCodes.RoomMassNeedsStone, path, $"Room '{name}': mass columns {raw[0]}..{raw[1]} need stone on the top and bottom rows (column {x} is not stone at both ends).");
                        stoneOk = false;
                    }
                }
            }
        }
        if (indoors.Count > 0 && mass is null)
            report.Warning(ValidationCodes.RoomIndoorWithoutMass, path, $"Room '{name}' has an indoor region without mass; the sky may show above and below the back wall.");

        return new ResolvedRoom
        {
            Name = name,
            Id = id,
            TemplatePath = templatePath,
            Width = w,
            Height = h,
            West = template.West,
            East = template.East,
            Collision = grid,
            Link = link,
            Mass = mass,
            Indoors = [.. indoors],
            Markers = [.. markers],
            VariantIndex = metadata?.VariantIndex ?? -1,
            GeneratedKind = metadata?.Kind ?? GeneratedRoomKind.None,
            LogicalRoomName = metadata?.LogicalName,
            GenerationSeed = metadata?.Seed ?? 0,
            CandidatePlacementRegions = metadata?.CandidatePlacementRegions ?? [],
        };
    }
}
