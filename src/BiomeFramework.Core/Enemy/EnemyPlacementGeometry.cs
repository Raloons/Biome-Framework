namespace BiomeFramework;

internal readonly record struct GridCell(int Column, int Row);

internal sealed record ResolvedEnemyType(
    string Mob,
    bool Active,
    bool Dlc,
    int MinPfSize,
    double PfCost,
    int MaxPerRoom,
    int MaxPerPlatform,
    int GenTags,
    EnemySurface Surface,
    bool EliteCapable,
    bool External,
    bool NativeWired,
    string? Provider);

internal static class EnemyTypeResolver
{
    public static ResolvedEnemyType? Resolve(string? mob, EnemyCatalogFile? catalog)
    {
        if (string.IsNullOrWhiteSpace(mob)) return null;
        if (catalog is not null && catalog.Enemies.TryGetValue(mob, out var entry) && entry is not null)
        {
            return new ResolvedEnemyType(mob, entry.Active, entry.Dlc, entry.MinPfSize, entry.PfCost,
                entry.MaxPerRoom, entry.MaxPerPlatform, entry.GenTags, EnemySurface.Any, true, false, true, null);
        }
        if (EnemyExtensionRegistry.TryResolve(mob, out var registered))
        {
            var d = registered.Descriptor;
            return new ResolvedEnemyType(mob, d.Active, d.Dlc, d.MinPfSize, d.PfCost, d.MaxPerRoom,
                d.MaxPerPlatform, d.GenTags, d.Surface, d.EliteCapable, true, d.NativeWired, registered.Provider);
        }
        return null;
    }
}

internal static class EnemyPlacementGeometry
{
    public static bool InExcluded(int column, int row, IReadOnlyList<ExcludedEnemySpawnRegion> excluded)
    {
        for (int i = 0; i < excluded.Count; i++)
        {
            var region = excluded[i];
            if (column >= region.X && column < region.X + region.Width &&
                row >= region.Y && row < region.Y + region.Height) return true;
        }
        return false;
    }

    public static List<GridCell> GroundedCells(ResolvedRoom room, IReadOnlyList<ExcludedEnemySpawnRegion> excluded)
    {
        var cells = new List<GridCell>();
        for (int y = 0; y < room.Height - 1; y++)
        {
            for (int x = 2; x < room.Width - 2; x++)
            {
                if (room.At(x, y) != 0) continue;
                int below = room.At(x, y + 1);
                if (below is not (1 or 2)) continue;
                if (InExcluded(x, y, excluded)) continue;
                cells.Add(new GridCell(x, y));
            }
        }
        return cells;
    }

    public static List<GridCell> FlyingCells(ResolvedRoom room, IReadOnlyList<ExcludedEnemySpawnRegion> excluded)
    {
        var cells = new List<GridCell>();
        for (int y = 1; y < room.Height - 1; y++)
        {
            for (int x = 2; x < room.Width - 2; x++)
            {
                if (room.At(x, y) != 0 || room.At(x, y - 1) != 0) continue;
                if (room.At(x, y + 1) is 1 or 2) continue;
                if (InExcluded(x, y, excluded)) continue;
                cells.Add(new GridCell(x, y));
            }
        }
        return cells;
    }

    public static List<GridCell> Cells(ResolvedRoom room, EnemySurface surface, IReadOnlyList<ExcludedEnemySpawnRegion> excluded)
    {
        if (surface == EnemySurface.Grounded) return GroundedCells(room, excluded);
        if (surface == EnemySurface.Flying) return FlyingCells(room, excluded);
        var grounded = GroundedCells(room, excluded);
        var flying = FlyingCells(room, excluded);
        var seen = new HashSet<GridCell>(grounded);
        foreach (var cell in flying) if (seen.Add(cell)) grounded.Add(cell);
        grounded.Sort(static (a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Column.CompareTo(b.Column));
        return grounded;
    }

    public static bool ValidateExplicitCell(ResolvedRoom room, int column, int row, EnemySurface surface, out string? error)
    {
        error = null;
        if (column < 0 || column >= room.Width || row < 0 || row >= room.Height)
        {
            error = $"cell ({column},{row}) is outside room '{room.Name}' ({room.Width} x {room.Height} cells)";
            return false;
        }
        if (room.At(column, row) != 0)
        {
            error = $"cell ({column},{row}) in room '{room.Name}' is not air";
            return false;
        }
        if (surface == EnemySurface.Grounded)
        {
            if (row + 1 >= room.Height || room.At(column, row + 1) is not (1 or 2))
            {
                error = $"cell ({column},{row}) in room '{room.Name}' has no ground support below";
                return false;
            }
        }
        return true;
    }
}
