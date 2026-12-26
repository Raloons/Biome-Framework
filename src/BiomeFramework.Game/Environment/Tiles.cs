namespace BiomeFramework.Environment;

public static class Tiles
{
    public const int Size = 2048, Cell = 24, Stride = 26, SmallX = 1664, StairKinds = 8, StairHeight = 48;
    public const int EdgeOut = 7, EdgeWidth = Cell + 2 * EdgeOut, EdgeHeight = Cell + 4;
    private const int Stones = TileBond.Columns * TileBond.Rows * 3;

    // The 47 ways a cell of stone can end, in the compiler atlas's order.
    private static readonly int[] Masks = [.. Enumerable.Range(0, 256).Select(TileBond.Canonical).Distinct().Order()];
    public static readonly int Landing = Stones + Masks.Length, Ladder = Landing + 1, Stairs = Landing + 2, Count = Stairs + 2 * StairKinds;

    private static int Mod(int value, int period) => (value % period + period) % period;

    public static int Stone(int x, int y, Func<int, int, bool> solid) =>
        ((!solid(x, y - 1) ? 0 : !solid(x, y - 2) ? 1 : 2) * TileBond.Rows + Mod(y, TileBond.Rows)) * TileBond.Columns + Mod(x, TileBond.Columns);

    public static int Border(int x, int y, Func<int, int, bool> solid)
    {
        int around = (solid(x, y - 1) ? 1 : 0) | (solid(x + 1, y) ? 2 : 0) | (solid(x, y + 1) ? 4 : 0) | (solid(x - 1, y) ? 8 : 0) |
            (solid(x + 1, y - 1) ? 16 : 0) | (solid(x + 1, y + 1) ? 32 : 0) | (solid(x - 1, y + 1) ? 64 : 0) | (solid(x - 1, y - 1) ? 128 : 0);
        return Stones + Array.BinarySearch(Masks, TileBond.Canonical(around));
    }

    // A cell of stairs, 6 up to the right or 7 up to the left: the first step, the last, or one of six between.
    public static int Stair(int x, int y, int way, Func<int, int, int> at)
    {
        int d = way == 6 ? 1 : -1;
        return Stairs + (way == 6 ? 0 : StairKinds) + (at(x - d, y + 1) != way ? 0 : at(x + d, y - 1) != way ? StairKinds - 1 : 1 + Mod(x, StairKinds - 2));
    }

    // Stone, landings and ladders have their own edge repeated around them, so each starts one pixel in.
    public static Rect Place(int tile)
    {
        if (tile < 0 || tile >= Count) throw new ArgumentOutOfRangeException(nameof(tile));
        if (tile < Stones) return new(tile % TileBond.Columns * Stride + 1, tile / TileBond.Columns * Stride + 1, Cell, Cell);
        if (tile >= Stairs) return new(SmallX + (tile - Stairs) % StairKinds * Stride + 1, 341 + (tile - Stairs) / StairKinds * 50, Cell, StairHeight);
        if (tile >= Landing) return new(SmallX + (tile - Landing) * Stride + 1, 191, Cell, Cell);
        int edge = tile - Stones;
        return new(SmallX + edge % 9 * 40 + 1, edge / 9 * 30 + 1, EdgeWidth, EdgeHeight);
    }
}
