using BiomeFramework.Rooms;

namespace BiomeFramework;

internal static class RoomGrid
{
    public const int Air = 0;
    public const int Stone = 1;
    public const int ThinFloor = 2;
    public const int Ladder = 3;
    public const int StairRight = 6;
    public const int StairLeft = 7;

    public static bool TryParse(RoomTemplate template, out int w, out int h, out int[] grid, out string error)
    {
        w = template.Width;
        h = template.Height;
        grid = [];
        error = "";
        if (w is < 16 or > 200 || h is < 16 or > 200)
        {
            error = $"room is {w} x {h}; rooms must be 16-200 cells wide and high";
            return false;
        }
        if (template.Rows is null || template.Rows.Length != h)
        {
            error = $"declares height {h} but has {template.Rows?.Length ?? 0} rows";
            return false;
        }
        grid = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            string? row = template.Rows[y];
            if (row is null || row.Length != w)
            {
                error = $"row {y} has {row?.Length ?? 0} cells; expected {w}";
                return false;
            }
            for (int x = 0; x < w; x++)
            {
                int value = row[x] switch
                {
                    '.' => Air,
                    '#' => Stone,
                    '=' => ThinFloor,
                    'H' => Ladder,
                    '/' => StairRight,
                    '\\' => StairLeft,
                    _ => -1,
                };
                if (value < 0)
                {
                    error = $"cell ({x},{y}) has unknown symbol '{row[x]}'; use '.', '#', '=', 'H', '/' or '\\'";
                    return false;
                }
                grid[y * w + x] = value;
            }
        }
        return true;
    }

    public static bool TryParse(RoomTemplate template, out int w, out int h, out int[] grid)
    {
        if (TryParse(template, out w, out h, out grid, out _)) return true;
        w = h = 0;
        grid = [];
        return false;
    }

    public static string[] ToRows(int[] grid, int w, int h)
    {
        var rows = new string[h];
        var chars = new char[w];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                chars[x] = grid[y * w + x] switch
                {
                    Air => '.',
                    Stone => '#',
                    ThinFloor => '=',
                    Ladder => 'H',
                    StairRight => '/',
                    StairLeft => '\\',
                    _ => '.',
                };
            }
            rows[y] = new string(chars);
        }
        return rows;
    }

    public static RoomTemplate ToTemplate(
        int[] grid, int w, int h, int west, int east,
        RoomMarker[]? markers = null, int[]? mass = null, int[][]? indoors = null, bool allowUnreachablePlatforms = false)
    {
        return new RoomTemplate
        {
            Width = w,
            Height = h,
            West = west,
            East = east,
            Rows = ToRows(grid, w, h),
            Markers = markers is null ? [] : [.. markers],
            Mass = mass is null ? null : [.. mass],
            Indoors = indoors is null ? null : indoors.Select(b => b.ToArray()).ToArray(),
            AllowUnreachablePlatforms = allowUnreachablePlatforms,
        };
    }

    public static void Fill(int[] grid, int w, int h, int x0, int y0, int x1, int y1, int value)
    {
        int xa = Math.Max(0, x0), xb = Math.Min(w - 1, x1);
        int ya = Math.Max(0, y0), yb = Math.Min(h - 1, y1);
        for (int y = ya; y <= yb; y++)
            for (int x = xa; x <= xb; x++)
                grid[y * w + x] = value;
    }

    public static int At(int[] grid, int w, int x, int y) => grid[y * w + x];

    public static void Set(int[] grid, int w, int x, int y, int value) => grid[y * w + x] = value;
}

internal static class RoomRegionRules
{
    public static bool Valid(RoomRegion region, int width, int height) =>
        region.X >= 0 && region.Y >= 0 && region.Width >= 1 && region.Height >= 1 &&
        region.X + region.Width <= width && region.Y + region.Height <= height;

    public static bool ContainsAny(IReadOnlyList<RoomRegion> regions, int x, int y)
    {
        for (int i = 0; i < regions.Count; i++)
            if (regions[i].Contains(x, y)) return true;
        return false;
    }
}
