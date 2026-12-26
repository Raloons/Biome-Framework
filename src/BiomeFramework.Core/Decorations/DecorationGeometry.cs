namespace BiomeFramework;

internal readonly record struct DecorationSite(
    DecorationAnchors Kind,
    int CellX,
    int CellY,
    int WallSide,
    int VerticalSide,
    int PointX,
    int PointY);

internal sealed class DecorationPlacementGeometry
{
    public required int X { get; init; }
    public required int Y { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required int CellX { get; init; }
    public required int CellY { get; init; }
    public required int FootX0 { get; init; }
    public required int FootY0 { get; init; }
    public required int FootX1 { get; init; }
    public required int FootY1 { get; init; }
    public required bool Fits { get; init; }
    public required int GlowX { get; init; }
    public required int GlowY { get; init; }
    public required bool GlowFits { get; init; }
}

internal static class DecorationGeometry
{
    public const int Cell = 24;
    public const int PictureLimit = 64;

    public static readonly string[] Depths = ["back", "room", "over", "front"];

    public static readonly string[] BuiltInRegions =
    [
        "air", "door-east", "door-west", "door-zone", "indoors",
        "ladders", "open-air", "stairs", "stone", "thin-floor",
    ];

    private static readonly DecorationAnchors[] AnchorOrder =
    [
        DecorationAnchors.Floor,
        DecorationAnchors.Platform,
        DecorationAnchors.Ceiling,
        DecorationAnchors.Wall,
        DecorationAnchors.Corner,
        DecorationAnchors.Point,
    ];

    public static bool IsBuiltInRegion(string name) => BuiltInRegions.Contains(name, StringComparer.Ordinal);

    private static int CellAt(ResolvedRoom room, int x, int y) =>
        x < 0 || y < 0 || x >= room.Width || y >= room.Height ? -1 : room.Collision[y * room.Width + x];

    public static List<DecorationSite> EnumerateSites(ResolvedRoom room, DecorationAnchors anchors, int pointX, int pointY)
    {
        var sites = new List<DecorationSite>();
        int w = room.Width, h = room.Height;
        foreach (var kind in AnchorOrder)
        {
            if ((anchors & kind) == 0) continue;
            if (kind == DecorationAnchors.Point)
            {
                sites.Add(new DecorationSite(DecorationAnchors.Point, 0, 0, 0, 0, pointX, pointY));
                continue;
            }
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (CellAt(room, x, y) != 0) continue;
                    switch (kind)
                    {
                        case DecorationAnchors.Floor:
                            if (CellAt(room, x, y + 1) == 1) sites.Add(new DecorationSite(kind, x, y, 0, 0, 0, 0));
                            break;
                        case DecorationAnchors.Platform:
                            if (CellAt(room, x, y + 1) == 2) sites.Add(new DecorationSite(kind, x, y, 0, 0, 0, 0));
                            break;
                        case DecorationAnchors.Ceiling:
                            if (y > 0 && CellAt(room, x, y - 1) == 1) sites.Add(new DecorationSite(kind, x, y, 0, 0, 0, 0));
                            break;
                        case DecorationAnchors.Wall:
                            if (CellAt(room, x - 1, y) == 1) sites.Add(new DecorationSite(kind, x, y, -1, 0, 0, 0));
                            if (CellAt(room, x + 1, y) == 1) sites.Add(new DecorationSite(kind, x, y, 1, 0, 0, 0));
                            break;
                        case DecorationAnchors.Corner:
                            {
                                bool below = CellAt(room, x, y + 1) is 1 or 2;
                                bool above = y > 0 && CellAt(room, x, y - 1) == 1;
                                if (!below && !above) break;
                                int vertical = below ? 1 : -1;
                                if (CellAt(room, x - 1, y) == 1) sites.Add(new DecorationSite(kind, x, y, -1, vertical, 0, 0));
                                if (CellAt(room, x + 1, y) == 1) sites.Add(new DecorationSite(kind, x, y, 1, vertical, 0, 0));
                                break;
                            }
                    }
                }
            }
        }
        return sites;
    }

    public static DecorationPlacementGeometry ComputeForSite(
        ResolvedRoom room, DecorationSite site, int imageWidth, int imageHeight, double scale,
        DecorationLight? light, int glowWidth, int glowHeight)
    {
        double effW = imageWidth * scale, effH = imageHeight * scale;
        double px, py;
        switch (site.Kind)
        {
            case DecorationAnchors.Floor:
            case DecorationAnchors.Platform:
                px = site.CellX * (double)Cell + Cell / 2.0 - effW / 2.0;
                py = (site.CellY + 1) * (double)Cell - effH;
                break;
            case DecorationAnchors.Ceiling:
                px = site.CellX * (double)Cell + Cell / 2.0 - effW / 2.0;
                py = site.CellY * (double)Cell;
                break;
            case DecorationAnchors.Wall:
                px = site.WallSide < 0 ? site.CellX * (double)Cell : (site.CellX + 1) * (double)Cell - effW;
                py = site.CellY * (double)Cell + Cell / 2.0 - effH / 2.0;
                break;
            case DecorationAnchors.Corner:
                px = site.WallSide < 0 ? site.CellX * (double)Cell : (site.CellX + 1) * (double)Cell - effW;
                py = site.VerticalSide > 0 ? (site.CellY + 1) * (double)Cell - effH : site.CellY * (double)Cell;
                break;
            case DecorationAnchors.Point:
                px = site.PointX;
                py = site.PointY;
                break;
            default:
                throw new InvalidOperationException($"Unknown anchor kind {site.Kind}.");
        }
        return Compute(room, px, py, site, imageWidth, imageHeight, scale, light, glowWidth, glowHeight);
    }

    public static DecorationPlacementGeometry ComputeExplicit(
        ResolvedRoom room, int x, int y, int imageWidth, int imageHeight, double scale,
        DecorationLight? light, int glowWidth, int glowHeight) =>
        Compute(room, x, y, null, imageWidth, imageHeight, scale, light, glowWidth, glowHeight);

    private static DecorationPlacementGeometry Compute(
        ResolvedRoom room, double px, double py, DecorationSite? site, int imageWidth, int imageHeight, double scale,
        DecorationLight? light, int glowWidth, int glowHeight)
    {
        double effW = imageWidth * scale, effH = imageHeight * scale;
        int x = (int)Math.Round(px, MidpointRounding.AwayFromZero);
        int y = (int)Math.Round(py, MidpointRounding.AwayFromZero);
        double roomW = room.Width * (double)Cell, roomH = room.Height * (double)Cell;
        bool fits = x >= 0 && y >= 0 && x + effW <= roomW + 1e-6 && y + effH <= roomH + 1e-6;

        int fx0 = (int)Math.Floor(x / (double)Cell);
        int fy0 = (int)Math.Floor(y / (double)Cell);
        int fx1 = Math.Max(fx0, (int)Math.Floor((x + effW - 1e-6) / Cell));
        int fy1 = Math.Max(fy0, (int)Math.Floor((y + effH - 1e-6) / Cell));

        int cellX, cellY;
        if (site is { Kind: DecorationAnchors.Point } s)
        {
            cellX = (int)Math.Floor((x + effW / 2.0) / Cell);
            cellY = (int)Math.Floor((y + effH / 2.0) / Cell);
        }
        else if (site is { } anchored)
        {
            cellX = anchored.CellX;
            cellY = anchored.CellY;
        }
        else
        {
            cellX = (int)Math.Floor((x + effW / 2.0) / Cell);
            cellY = (int)Math.Floor((y + effH / 2.0) / Cell);
        }

        int gx = 0, gy = 0;
        bool glowFits = true;
        if (light is not null && glowWidth > 0 && glowHeight > 0)
        {
            gx = (int)Math.Round(x + effW / 2.0 - glowWidth / 2.0 + light.OffsetX, MidpointRounding.AwayFromZero);
            gy = (int)Math.Round(y + effH / 2.0 - glowHeight / 2.0 + light.OffsetY, MidpointRounding.AwayFromZero);
            glowFits = gx >= 0 && gy >= 0 && gx + glowWidth <= roomW + 1e-6 && gy + glowHeight <= roomH + 1e-6;
        }

        return new DecorationPlacementGeometry
        {
            X = x, Y = y, Width = effW, Height = effH,
            CellX = cellX, CellY = cellY,
            FootX0 = fx0, FootY0 = fy0, FootX1 = fx1, FootY1 = fy1,
            Fits = fits, GlowX = gx, GlowY = gy, GlowFits = glowFits,
        };
    }

    public static bool AnyRegionInFootprint(
        ResolvedRoom room, string regionName, DecorationPlacementGeometry geometry,
        IReadOnlyList<DecorationRegionDefinition> regions)
    {
        for (int y = geometry.FootY0; y <= geometry.FootY1; y++)
            for (int x = geometry.FootX0; x <= geometry.FootX1; x++)
                if (RegionContains(room, regionName, x, y, regions)) return true;
        return false;
    }

    public static bool RegionContains(
        ResolvedRoom room, string name, int x, int y, IReadOnlyList<DecorationRegionDefinition> regions)
    {
        if (x < 0 || y < 0 || x >= room.Width || y >= room.Height) return false;
        switch (name)
        {
            case "air": return room.Collision[y * room.Width + x] == 0;
            case "open-air": return room.Collision[y * room.Width + x] == 0 && room.Link[y * room.Width + x] == 0;
            case "door-west": return InDoorRect(room, x, y, west: true, margin: 0);
            case "door-east": return InDoorRect(room, x, y, west: false, margin: 0);
            case "door-zone": return InDoorRect(room, x, y, west: true, margin: 0) || InDoorRect(room, x, y, west: false, margin: 0);
            case "indoors":
                foreach (var box in room.Indoors)
                    if (x >= box.X0 && x <= box.X1 && y >= box.Y0 && y <= box.Y1) return true;
                return false;
            case "ladders": return room.Collision[y * room.Width + x] == 3;
            case "stairs": return room.Collision[y * room.Width + x] is 6 or 7;
            case "stone": return room.Collision[y * room.Width + x] == 1;
            case "thin-floor": return room.Collision[y * room.Width + x] == 2;
        }
        foreach (var region in regions)
        {
            if (region.Name != name || region.Room != room.Name) continue;
            if (x >= region.X && x < region.X + region.Width && y >= region.Y && y < region.Y + region.Height) return true;
        }
        return false;
    }

    private static bool InDoorRect(ResolvedRoom room, int x, int y, bool west, int margin)
    {
        if (west)
            return x >= -margin && x <= 7 + margin && y >= room.West - 5 - margin && y <= room.West + margin;
        return x >= room.Width - 8 - margin && x <= room.Width - 1 + margin &&
               y >= room.East - 5 - margin && y <= room.East + margin;
    }

    public static bool InDoorZone(ResolvedRoom room, DecorationPlacementGeometry geometry, int margin)
    {
        for (int y = geometry.FootY0; y <= geometry.FootY1; y++)
            for (int x = geometry.FootX0; x <= geometry.FootX1; x++)
                if (InDoorRect(room, x, y, west: true, margin) || InDoorRect(room, x, y, west: false, margin)) return true;
        return false;
    }

    public static bool OverlapsInteractiveMarker(ResolvedRoom room, DecorationPlacementGeometry geometry, int margin)
    {
        foreach (var marker in room.Markers)
        {
            if (marker.Type is not ("Examinable" or "MultiPressurePlate" or "Elevator" or "UnstablePF")) continue;
            int mx0 = marker.X - margin, mx1 = marker.X + marker.W - 1 + margin;
            int my0 = marker.Y - margin, my1 = marker.Y + marker.H - 1 + margin;
            if (geometry.FootX0 <= mx1 && geometry.FootX1 >= mx0 && geometry.FootY0 <= my1 && geometry.FootY1 >= my0)
                return true;
        }
        return false;
    }

    public static string? MarkerAt(ResolvedRoom room, int cellX, int cellY)
    {
        foreach (var marker in room.Markers)
            if (cellX >= marker.X && cellX < marker.X + marker.W && cellY >= marker.Y && cellY < marker.Y + marker.H)
                return marker.Type;
        return null;
    }

    /// <summary>
    /// Reachable standing cells from the west door using the existing walk model with breakable
    /// planks present (mirrors RoomRules' Examinable reachability check). Lifts cannot coexist with
    /// Examinable markers, so no pressure-plate lift calls are needed here.
    /// </summary>
    public static HashSet<(int X, int Y)> ReachableFromWestDoor(ResolvedRoom room)
    {
        var planks = room.Markers.Where(m => m.Type == "UnstablePF").ToList();
        var walk = RoomRules.RoomWalk.Build(room.Width, room.Height, room.Collision, planks: true, planks,
            Array.Empty<(int X, int FloorRow, int X0, int X1, int Top, int Bottom)>());
        return walk.Reach((4, room.West));
    }
}
