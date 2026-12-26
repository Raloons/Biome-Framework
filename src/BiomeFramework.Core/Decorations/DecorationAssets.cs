using System.Security.Cryptography;
using BiomeFramework.Imaging;

namespace BiomeFramework;

internal sealed class LoadedDecorationPng
{
    public required string SourcePath { get; init; }
    public required byte[] Bytes { get; init; }
    public required PngImage Image { get; init; }
}

internal sealed record BakedDecorationAsset(string FileName, byte[] Bytes, int Width, int Height);

internal sealed class DecorationLoadedDefinition
{
    public required DecorationDefinition Definition { get; init; }
    public required List<LoadedDecorationPng> Variants { get; init; }
    public required double RotationNormalized { get; init; }
    public required Rgb? Tint { get; init; }
    public BakedDecorationAsset? GlowAsset { get; init; }
    public Dictionary<string, BakedDecorationAsset> Baked { get; } = new(StringComparer.Ordinal);
}

internal static class DecorationAssetBaker
{
    public static double NormalizeRotation(double degrees)
    {
        double value = degrees % 360.0;
        if (value < 0) value += 360.0;
        if (value >= 360.0 || Math.Abs(value) < 1e-9) return 0;
        if (Math.Abs(value - 90) < 1e-9) return 90;
        if (Math.Abs(value - 180) < 1e-9) return 180;
        if (Math.Abs(value - 270) < 1e-9) return 270;
        return value;
    }

    public static (int Width, int Height) OutputSize(int width, int height, double normalizedDegrees)
    {
        double r = NormalizeRotation(normalizedDegrees);
        if (r == 0 || r == 180) return (width, height);
        if (r == 90 || r == 270) return (height, width);
        double radians = r * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(radians));
        double sin = Math.Abs(Math.Sin(radians));
        int w = (int)Math.Ceiling(width * cos + height * sin - 1e-7);
        int h = (int)Math.Ceiling(width * sin + height * cos - 1e-7);
        return (Math.Max(1, w), Math.Max(1, h));
    }

    public static PngImage Transform(PngImage source, double normalizedDegrees, bool flipX, bool flipY, Rgb? tint)
    {
        int w = source.Width, h = source.Height;
        var flipped = new PngImage(w, h);
        for (int y = 0; y < h; y++)
        {
            int sy = flipY ? h - 1 - y : y;
            for (int x = 0; x < w; x++)
            {
                int sx = flipX ? w - 1 - x : x;
                var p = source.GetPixel(sx, sy);
                if (tint is Rgb t)
                    flipped.SetPixel(x, y, Multiply(p.R, t.R), Multiply(p.G, t.G), Multiply(p.B, t.B), p.A);
                else
                    flipped.SetPixel(x, y, p.R, p.G, p.B, p.A);
            }
        }

        double r = NormalizeRotation(normalizedDegrees);
        if (r == 0) return flipped;

        var (ow, oh) = OutputSize(w, h, r);
        var output = new PngImage(ow, oh);
        if (r == 90)
        {
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    var p = flipped.GetPixel(y, h - 1 - x);
                    output.SetPixel(x, y, p.R, p.G, p.B, p.A);
                }
            return output;
        }
        if (r == 180)
        {
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    var p = flipped.GetPixel(w - 1 - x, h - 1 - y);
                    output.SetPixel(x, y, p.R, p.G, p.B, p.A);
                }
            return output;
        }
        if (r == 270)
        {
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    var p = flipped.GetPixel(w - 1 - y, x);
                    output.SetPixel(x, y, p.R, p.G, p.B, p.A);
                }
            return output;
        }

        double radians = r * Math.PI / 180.0;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        double scx = w / 2.0, scy = h / 2.0, dcx = ow / 2.0, dcy = oh / 2.0;
        for (int y = 0; y < oh; y++)
        {
            for (int x = 0; x < ow; x++)
            {
                double dx = x + 0.5 - dcx, dy = y + 0.5 - dcy;
                double sx = dx * cos + dy * sin + scx;
                double sy = -dx * sin + dy * cos + scy;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                if (ix < 0 || iy < 0 || ix >= w || iy >= h) continue;
                var p = flipped.GetPixel(ix, iy);
                output.SetPixel(x, y, p.R, p.G, p.B, p.A);
            }
        }
        return output;
    }

    public static BakedDecorationAsset Bake(
        LoadedDecorationPng source, double normalizedDegrees, bool flipX, bool flipY, Rgb? tint)
    {
        byte[] bytes;
        int width, height;
        if (NormalizeRotation(normalizedDegrees) == 0 && !flipX && !flipY && tint is null)
        {
            bytes = source.Bytes;
            width = source.Image.Width;
            height = source.Image.Height;
        }
        else
        {
            var image = Transform(source.Image, normalizedDegrees, flipX, flipY, tint);
            bytes = image.Encode();
            width = image.Width;
            height = image.Height;
        }
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new BakedDecorationAsset("dec-" + hash[..16] + ".png", bytes, width, height);
    }

    private static byte Multiply(byte channel, byte tint) => (byte)((channel * tint + 127) / 255);
}
