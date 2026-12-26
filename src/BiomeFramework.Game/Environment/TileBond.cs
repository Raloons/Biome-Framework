namespace BiomeFramework.Environment;

// The 47 ways the neighbours of a cell of stone can lie, as a mask: 1 above, 2 right, 4 below, 8 left, then the corners from
// the upper right on, clockwise. A corner counts only when both sides beside it are stone as well. The compiler's atlas says the same.
public static class TileBond
{
    public const int Columns = 64, Rows = 24;

    public static int Canonical(int mask)
    {
        if ((mask & 3) != 3) mask &= ~16;
        if ((mask & 6) != 6) mask &= ~32;
        if ((mask & 12) != 12) mask &= ~64;
        if ((mask & 9) != 9) mask &= ~128;
        return mask;
    }
}
