namespace BiomeFramework.Imaging;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb FromHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#' || !uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint value))
            throw new FormatException($"'{hex}' is not a #RRGGBB colour");
        return new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static Rgb Blend(Rgb from, Rgb to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        static byte Lerp(byte a, byte b, double k) => (byte)Math.Round(a + (b - a) * k);
        return new(Lerp(from.R, to.R, t), Lerp(from.G, to.G, t), Lerp(from.B, to.B, t));
    }

    public Rgb Lighten(double t) => Blend(this, new Rgb(255, 255, 255), t);
    public Rgb Darken(double t) => Blend(this, new Rgb(0, 0, 0), t);
}

public sealed class ArtPalette
{
    public Rgb Average { get; }
    public Rgb Light { get; }
    public Rgb Stone { get; }
    public Rgb Dark { get; }
    public Rgb WallBase { get; }
    public Rgb WallLine { get; }

    private ArtPalette(Rgb average)
    {
        Average = average;
        Light = average.Lighten(0.55);
        Stone = average.Darken(0.06);
        Dark = average.Darken(0.48);
        WallBase = average.Darken(0.32);
        WallLine = average.Darken(0.42);
    }

    public static ArtPalette From(PngImage pattern)
    {
        long r = 0, g = 0, b = 0, n = 0;
        for (int y = 0; y < pattern.Height; y++)
            for (int x = 0; x < pattern.Width; x++)
            {
                var p = pattern.GetPixel(x, y);
                if (p.A == 0) continue;
                r += p.R; g += p.G; b += p.B; n++;
            }
        if (n == 0) return new ArtPalette(new Rgb(104, 108, 114));
        return new ArtPalette(new Rgb((byte)(r / n), (byte)(g / n), (byte)(b / n)));
    }
}

/// <summary>
/// Layout constants shared with the drawing module (src/BiomeFramework.Game/Environment/Tiles.cs).
/// Changing any of these breaks the atlas contract; a test pins them.
/// </summary>
public static class AtlasLayout
{
    public const int Size = 2048;
    public const int Cell = 24;
    public const int Stride = 26;
    public const int Columns = 64;
    public const int Rows = 24;
    public const int SheetCount = 3;
    public const int Stones = Columns * Rows * SheetCount;
    public const int SmallX = 1664;
    public const int StairKinds = 8;
    public const int StairHeight = 48;
    public const int EdgeOut = 7;
    public const int EdgeWidth = Cell + 2 * EdgeOut;
    public const int EdgeHeight = Cell + 4;
    public const int BorderX = 1665;
    public const int BorderY = 1;
    public const int BorderStepX = 40;
    public const int BorderStepY = 30;
    public const int LandingX = 1664;
    public const int LandingY = 190;
    public const int StairsX = 1664;
    public const int StairsY = 340;
    public const int StairsStepY = 50;
    public const int Landing = Stones + 47;
    public const int Ladder = Landing + 1;
    public const int Stairs = Landing + 2;
    public const int Count = Stairs + 2 * StairKinds;

    public static int CanonicalMask(int mask)
    {
        if ((mask & 3) != 3) mask &= ~16;
        if ((mask & 6) != 6) mask &= ~32;
        if ((mask & 12) != 12) mask &= ~64;
        if ((mask & 9) != 9) mask &= ~128;
        return mask;
    }

    public static int[] Masks { get; } = [.. Enumerable.Range(0, 256).Select(CanonicalMask).Distinct().Order()];

    public static (int X, int Y, int W, int H) Place(int tile)
    {
        if (tile < 0 || tile >= Count) throw new ArgumentOutOfRangeException(nameof(tile));
        if (tile < Stones)
            return (tile % Columns * Stride + 1, tile / Columns * Stride + 1, Cell, Cell);
        if (tile >= Stairs)
            return (SmallX + (tile - Stairs) % StairKinds * Stride + 1, StairsY + 1 + (tile - Stairs) / StairKinds * StairsStepY, Cell, StairHeight);
        if (tile >= Landing)
            return (SmallX + (tile - Landing) * Stride + 1, LandingY + 1, Cell, Cell);
        int edge = tile - Stones;
        return (SmallX + edge % 9 * BorderStepX + 1, edge / 9 * BorderStepY + 1, EdgeWidth, EdgeHeight);
    }
}

public static class AtlasBuilder
{
    public static PngImage Build(PngImage floorPattern)
    {
        if (floorPattern.Width % AtlasLayout.Cell != 0 || floorPattern.Height % AtlasLayout.Cell != 0 ||
            floorPattern.Width < AtlasLayout.Cell || floorPattern.Height < AtlasLayout.Cell)
            throw new ArgumentException("Floor pattern dimensions must be positive multiples of 24 pixels.", nameof(floorPattern));

        var palette = ArtPalette.From(floorPattern);
        var atlas = new PngImage(AtlasLayout.Size, AtlasLayout.Size);

        for (int depth = 0; depth < AtlasLayout.SheetCount; depth++)
        {
            double factor = depth switch { 0 => 1.0, 1 => 0.86, _ => 0.72 };
            for (int cy = 0; cy < AtlasLayout.Rows; cy++)
            {
                for (int cx = 0; cx < AtlasLayout.Columns; cx++)
                {
                    var tile = new PngImage(AtlasLayout.Cell, AtlasLayout.Cell);
                    for (int py = 0; py < AtlasLayout.Cell; py++)
                    {
                        for (int px = 0; px < AtlasLayout.Cell; px++)
                        {
                            int sx = (cx * AtlasLayout.Cell + px) % floorPattern.Width;
                            int sy = (cy * AtlasLayout.Cell + py) % floorPattern.Height;
                            var p = floorPattern.GetPixel(sx, sy);
                            tile.SetPixel(px, py, Shade(p.R, factor), Shade(p.G, factor), Shade(p.B, factor), 255);
                        }
                    }
                    var padded = Pad(tile);
                    atlas.CopyFrom(padded, cx * AtlasLayout.Stride, (cy + depth * AtlasLayout.Rows) * AtlasLayout.Stride);
                }
            }
        }

        for (int i = 0; i < AtlasLayout.Masks.Length; i++)
        {
            var border = Border(AtlasLayout.Masks[i], palette);
            int x = AtlasLayout.BorderX + i % 9 * AtlasLayout.BorderStepX;
            int y = AtlasLayout.BorderY + i / 9 * AtlasLayout.BorderStepY;
            atlas.CopyFrom(border, x, y);
        }

        atlas.CopyFrom(Pad(Landing(palette)), AtlasLayout.LandingX, AtlasLayout.LandingY);
        atlas.CopyFrom(Pad(Ladder(palette)), AtlasLayout.LandingX + AtlasLayout.Stride, AtlasLayout.LandingY);

        for (int i = 0; i < AtlasLayout.StairKinds * 2; i++)
        {
            bool left = i >= AtlasLayout.StairKinds;
            int kind = i % AtlasLayout.StairKinds;
            var stair = Stair(palette, left);
            atlas.CopyFrom(Pad(stair), AtlasLayout.StairsX + i % 8 * AtlasLayout.Stride, AtlasLayout.StairsY + i / 8 * AtlasLayout.StairsStepY);
        }
        return atlas;
    }

    private static byte Shade(byte value, double factor) => (byte)Math.Clamp(Math.Round(value * factor), 0, 255);

    private static PngImage Pad(PngImage tile)
    {
        var padded = new PngImage(tile.Width + 2, tile.Height + 2);
        for (int y = 0; y < padded.Height; y++)
            for (int x = 0; x < padded.Width; x++)
            {
                int sx = Math.Clamp(x - 1, 0, tile.Width - 1);
                int sy = Math.Clamp(y - 1, 0, tile.Height - 1);
                var p = tile.GetPixel(sx, sy);
                padded.SetPixel(x, y, p.R, p.G, p.B, p.A);
            }
        return padded;
    }

    private static PngImage Border(int mask, ArtPalette palette)
    {
        const int outX = AtlasLayout.EdgeOut;
        const int cell = AtlasLayout.Cell;
        int n = mask & 1, e = mask & 2, s = mask & 4, w = mask & 8;
        var image = new PngImage(AtlasLayout.EdgeWidth, AtlasLayout.EdgeHeight);
        void Rect(int x0, int x1, int y0, int y1, Rgb colour)
        {
            for (int y = Math.Max(0, y0); y < Math.Min(image.Height, y1); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(image.Width, x1); x++)
                    image.SetPixel(x, y, colour.R, colour.G, colour.B, 255);
        }
        if (n == 0) Rect(outX - (w != 0 ? 0 : 3), outX + cell + (e != 0 ? 0 : 3), 0, 3, palette.Light);
        if (s == 0) Rect(outX, outX + cell, cell - 2, cell + 1, palette.Dark);
        int sideTop = n != 0 ? 0 : 3;
        if (w == 0) Rect(outX - 1, outX + 2, sideTop, cell, palette.Dark);
        if (e == 0) Rect(outX + cell - 2, outX + cell + 1, sideTop, cell, palette.Dark);
        return image;
    }

    private static PngImage Landing(ArtPalette palette)
    {
        var image = new PngImage(AtlasLayout.Cell, AtlasLayout.Cell);
        for (int y = 0; y < AtlasLayout.Cell; y++)
            for (int x = 0; x < AtlasLayout.Cell; x++)
            {
                if (y < 3) image.SetPixel(x, y, palette.Light.R, palette.Light.G, palette.Light.B, 255);
                else if (y < 7) image.SetPixel(x, y, palette.Stone.R, palette.Stone.G, palette.Stone.B, 255);
                else if (y == 7) image.SetPixel(x, y, palette.Dark.R, palette.Dark.G, palette.Dark.B, 255);
            }
        return image;
    }

    private static PngImage Ladder(ArtPalette palette)
    {
        var image = new PngImage(AtlasLayout.Cell, AtlasLayout.Cell);
        for (int y = 0; y < AtlasLayout.Cell; y++)
        {
            for (int x = 5; x < 8; x++) image.SetPixel(x, y, palette.Stone.R, palette.Stone.G, palette.Stone.B, 255);
            for (int x = 16; x < 19; x++) image.SetPixel(x, y, palette.Stone.R, palette.Stone.G, palette.Stone.B, 255);
        }
        foreach (int y0 in new[] { 2, 10, 18 })
            for (int y = y0; y < y0 + 3; y++)
                for (int x = 8; x < 16; x++)
                    image.SetPixel(x, y, palette.Light.R, palette.Light.G, palette.Light.B, 255);
        return image;
    }

    private static PngImage Stair(ArtPalette palette, bool left)
    {
        int w = AtlasLayout.Cell, h = AtlasLayout.StairHeight;
        var image = new PngImage(w, h);
        for (int x = 0; x < w; x++)
        {
            int top = AtlasLayout.Cell - 6 * (x / 6) - 3;
            for (int y = top; y < h - x; y++) image.SetPixel(x, y, palette.Stone.R, palette.Stone.G, palette.Stone.B, 255);
            for (int y = top; y < Math.Min(h, top + 3); y++) image.SetPixel(x, y, palette.Light.R, palette.Light.G, palette.Light.B, 255);
            if (x % 6 == 0)
                for (int y = top + 3; y < Math.Min(h, top + 9); y++) image.SetPixel(x, y, palette.Dark.R, palette.Dark.G, palette.Dark.B, 255);
        }
        if (!left) return image;
        var mirrored = new PngImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var p = image.GetPixel(x, y);
                mirrored.SetPixel(w - 1 - x, y, p.R, p.G, p.B, p.A);
            }
        return mirrored;
    }
}

public static class ProceduralArt
{
    public const int DefaultSkyWidth = 480;
    public const int DefaultSkyHeight = 270;

    public static PngImage Sky(Rgb top, Rgb bottom, int width = DefaultSkyWidth, int height = DefaultSkyHeight)
    {
        var image = new PngImage(width, height);
        for (int y = 0; y < height; y++)
        {
            double t = height == 1 ? 0 : (double)y / (height - 1);
            var c = Rgb.Blend(top, bottom, t);
            for (int x = 0; x < width; x++) image.SetPixel(x, y, c.R, c.G, c.B, 255);
        }
        return image;
    }

    public static PngImage Wall(int width, int height, ArtPalette palette)
    {
        var image = new PngImage(width, height);
        var dark = palette.Dark;
        var line = palette.WallLine;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool mortar = y % 48 == 0 || (x + (y / 48 % 2) * 48) % 96 == 0;
                if (mortar) image.SetPixel(x, y, line.R, line.G, line.B, 255);
                else image.SetPixel(x, y, palette.WallBase.R, palette.WallBase.G, palette.WallBase.B, 255);
            }
        }
        return image;
    }
}
