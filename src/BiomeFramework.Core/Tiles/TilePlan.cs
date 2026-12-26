using BiomeFramework.Imaging;

namespace BiomeFramework.TileSupport;

internal sealed class CellPaint
{
    public required TileVisual Visual { get; init; }
    public required int Tier { get; init; }
    public required int Order { get; init; }
    public int TextureIndex { get; set; }
}

internal sealed class OverlayCell
{
    public required int X { get; init; }
    public required int Y { get; init; }
    public required List<CellPaint> Paints { get; init; }
}

internal sealed class OverlayChunk
{
    public required int Index { get; init; }
    public required TileLayer Layer { get; init; }
    public required int CellX0 { get; init; }
    public required int CellY0 { get; init; }
    public required int CellX1 { get; init; }
    public required int CellY1 { get; init; }
    public required List<OverlayCell> Cells { get; init; }
    public string FileName { get; set; } = "";
    public int PixelWidth => (CellX1 - CellX0 + 1) * TileRules.Cell;
    public int PixelHeight => (CellY1 - CellY0 + 1) * TileRules.Cell;
}

internal sealed class RoomTilePlan
{
    public required string RoomName { get; init; }
    public required string RoomId { get; init; }
    public required List<OverlayChunk> Overlays { get; init; }
    public required SortedDictionary<string, int> PaintedCells { get; init; }
}

internal sealed class TilePlan
{
    public required List<RoomTilePlan> Rooms { get; init; }
    public int OverlayCount => Rooms.Sum(r => r.Overlays.Count);
}

internal static class TilePlanner
{
    private static readonly TileLayer[] LayerOrder = [TileLayer.Background, TileLayer.Terrain, TileLayer.Foreground];

    public static bool AppliesToRoom(
        TileAssignment assignment, string roomName, IReadOnlyDictionary<string, string[]>? roomAliases)
    {
        if (string.Equals(assignment.Room, roomName, StringComparison.Ordinal)) return true;
        return roomAliases is not null && roomAliases.TryGetValue(assignment.Room, out var variants) &&
               variants.Contains(roomName, StringComparer.Ordinal);
    }

    public static TilePlan Build(
        IReadOnlyList<ResolvedRoom> rooms,
        IReadOnlyList<NamedTile> tiles,
        IReadOnlyList<NamedMaterial> materials,
        IReadOnlyList<TileAssignment> assignments,
        IReadOnlyList<RoleMaterialBinding> roleMaterials,
        IReadOnlyDictionary<string, string[]>? roomAliases = null)
    {
        var tileMap = new Dictionary<string, TileVisual>(StringComparer.Ordinal);
        foreach (var tile in tiles) tileMap[tile.Name] = TileRules.ToVisual(tile);
        var materialMap = new Dictionary<string, TileVisual>(StringComparer.Ordinal);
        foreach (var material in materials) materialMap[material.Name] = TileRules.ToVisual(material);

        var roomPlans = new List<RoomTilePlan>();
        foreach (var room in rooms)
        {
            var cells = new Dictionary<int, Dictionary<TileLayer, List<CellPaint>>>();
            int nextOrder = 0;

            void AddPaint(int x, int y, TileLayer layer, CellPaint paint)
            {
                int index = y * room.Width + x;
                if (!cells.TryGetValue(index, out var byLayer)) cells[index] = byLayer = [];
                if (!byLayer.TryGetValue(layer, out var list)) byLayer[layer] = list = [];
                list.Add(paint);
            }

            for (int i = 0; i < roleMaterials.Count; i++)
            {
                var binding = roleMaterials[i];
                if (!materialMap.TryGetValue(binding.MaterialName, out var visual)) continue;
                if (!TileRules.IsFillableRole(binding.Role) || visual.Role != binding.Role) continue;
                for (int y = 0; y < room.Height; y++)
                    for (int x = 0; x < room.Width; x++)
                        if (TileRules.CellMatchesRole(room, x, y, visual.Role))
                            AddPaint(x, y, visual.Layer, new CellPaint { Visual = visual, Tier = 0, Order = nextOrder++ });
            }

            for (int i = 0; i < assignments.Count; i++)
            {
                var assignment = assignments[i];
                if (!assignment.Fill || !assignment.IsMaterial || !AppliesToRoom(assignment, room.Name, roomAliases)) continue;
                if (!materialMap.TryGetValue(assignment.Target, out var visual)) continue;
                if (!TileRules.IsFillableRole(visual.Role)) continue;
                for (int y = 0; y < room.Height; y++)
                    for (int x = 0; x < room.Width; x++)
                        if (TileRules.CellMatchesRole(room, x, y, visual.Role))
                            AddPaint(x, y, visual.Layer, new CellPaint { Visual = visual, Tier = 1, Order = nextOrder++ });
            }

            for (int i = 0; i < assignments.Count; i++)
            {
                var assignment = assignments[i];
                if (assignment.Fill || !AppliesToRoom(assignment, room.Name, roomAliases)) continue;
                TileVisual? visual = assignment.IsMaterial
                    ? (materialMap.TryGetValue(assignment.Target, out var materialVisual) ? materialVisual : null)
                    : (tileMap.TryGetValue(assignment.Target, out var tileVisual) ? tileVisual : null);
                if (visual is null) continue;
                for (int y = assignment.Y; y < assignment.Y + assignment.Height; y++)
                {
                    if ((uint)y >= (uint)room.Height) continue;
                    for (int x = assignment.X; x < assignment.X + assignment.Width; x++)
                    {
                        if ((uint)x >= (uint)room.Width) continue;
                        AddPaint(x, y, visual.Layer, new CellPaint { Visual = visual, Tier = 2, Order = nextOrder++ });
                    }
                }
            }

            var occupancy = new HashSet<(int X, int Y, TileLayer Layer, TileRole Role)>();
            foreach (var (index, byLayer) in cells)
            {
                int cx = index % room.Width, cy = index / room.Width;
                foreach (var (layer, paints) in byLayer)
                {
                    paints.Sort((a, b) =>
                    {
                        int c = a.Tier.CompareTo(b.Tier);
                        if (c != 0) return c;
                        c = a.Visual.RenderDepth.CompareTo(b.Visual.RenderDepth);
                        if (c != 0) return c;
                        return a.Order.CompareTo(b.Order);
                    });
                    foreach (var paint in paints)
                        occupancy.Add((cx, cy, layer, paint.Visual.Role));
                }
            }

            foreach (var (index, byLayer) in cells)
            {
                int x = index % room.Width, y = index / room.Width;
                foreach (var (layer, paints) in byLayer)
                {
                    foreach (var paint in paints)
                    {
                        int count = paint.Visual.Textures.Length;
                        if (count <= 1)
                        {
                            paint.TextureIndex = 0;
                        }
                        else if (paint.Visual.AutoSelectEdges)
                        {
                            int mask = 0;
                            bool Has(int dx, int dy) => occupancy.Contains((x + dx, y + dy, layer, paint.Visual.Role));
                            if (Has(0, -1)) mask |= 1;
                            if (Has(1, 0)) mask |= 2;
                            if (Has(0, 1)) mask |= 4;
                            if (Has(-1, 0)) mask |= 8;
                            if (Has(1, -1)) mask |= 16;
                            if (Has(1, 1)) mask |= 32;
                            if (Has(-1, 1)) mask |= 64;
                            if (Has(-1, -1)) mask |= 128;
                            int canonical = AtlasLayout.CanonicalMask(mask);
                            paint.TextureIndex = (int)(TileRules.StableHash($"{paint.Visual.Name}|{canonical}") % (uint)count);
                        }
                        else
                        {
                            paint.TextureIndex = (int)(TileRules.StableHash($"{room.Name}|{paint.Visual.Name}|{x}|{y}") % (uint)count);
                        }
                    }
                }
            }

            var coverage = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            foreach (var (index, byLayer) in cells)
                foreach (var (_, paints) in byLayer)
                    foreach (var paint in paints)
                    {
                        if (!coverage.TryGetValue(paint.Visual.Name, out var set))
                            coverage[paint.Visual.Name] = set = [];
                        set.Add(index);
                    }
            var paintedCells = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var (name, set) in coverage) paintedCells[name] = set.Count;

            var overlays = new List<OverlayChunk>();
            foreach (var layer in LayerOrder)
            {
                int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                foreach (var (index, byLayer) in cells)
                {
                    if (!byLayer.TryGetValue(layer, out var paints) || paints.Count == 0) continue;
                    int x = index % room.Width, y = index / room.Width;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                if (maxX < 0) continue;

                int chunkIndex = 0;
                for (int windowY = minY; windowY <= maxY; windowY += TileRules.MaxChunkCells)
                {
                    for (int windowX = minX; windowX <= maxX; windowX += TileRules.MaxChunkCells)
                    {
                        int limitX = Math.Min(windowX + TileRules.MaxChunkCells - 1, maxX);
                        int limitY = Math.Min(windowY + TileRules.MaxChunkCells - 1, maxY);
                        var chunkCells = new List<OverlayCell>();
                        int actualX0 = int.MaxValue, actualY0 = int.MaxValue, actualX1 = -1, actualY1 = -1;
                        for (int y = windowY; y <= limitY; y++)
                        {
                            for (int x = windowX; x <= limitX; x++)
                            {
                                int index = y * room.Width + x;
                                if (!cells.TryGetValue(index, out var byLayer)) continue;
                                if (!byLayer.TryGetValue(layer, out var paints) || paints.Count == 0) continue;
                                chunkCells.Add(new OverlayCell { X = x, Y = y, Paints = paints });
                                if (x < actualX0) actualX0 = x;
                                if (x > actualX1) actualX1 = x;
                                if (y < actualY0) actualY0 = y;
                                if (y > actualY1) actualY1 = y;
                            }
                        }
                        if (chunkCells.Count == 0) continue;
                        int overlayIndex = chunkIndex++;
                        overlays.Add(new OverlayChunk
                        {
                            Index = overlayIndex,
                            Layer = layer,
                            CellX0 = actualX0,
                            CellY0 = actualY0,
                            CellX1 = actualX1,
                            CellY1 = actualY1,
                            Cells = chunkCells,
                            FileName = TileRules.FileName(room.Name, room.Id, layer, overlayIndex),
                        });
                    }
                }
            }

            roomPlans.Add(new RoomTilePlan
            {
                RoomName = room.Name,
                RoomId = room.Id,
                Overlays = overlays,
                PaintedCells = paintedCells,
            });
        }

        return new TilePlan { Rooms = roomPlans };
    }
}
