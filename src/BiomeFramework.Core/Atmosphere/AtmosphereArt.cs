using BiomeFramework.Imaging;

namespace BiomeFramework;

internal static class AtmosphereArt
{
    public static PngImage Particle(AtmosphereKind kind) => kind switch
    {
        AtmosphereKind.Rain => Rain(),
        AtmosphereKind.Snow => Snow(),
        AtmosphereKind.Dust => Dust(),
        AtmosphereKind.Fog => Puff(32, 16, 92, 210, 222, 230),
        AtmosphereKind.Mist => Puff(24, 12, 84, 205, 230, 235),
        _ => Dust(),
    };

    public static PngImage Tint(Rgb color)
    {
        int size = AtmosphereDefaults.TintSize;
        var image = new PngImage(size, size);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                image.SetPixel(x, y, color.R, color.G, color.B, 255);
        return image;
    }

    public static PngImage Glow(Rgb color)
    {
        int size = AtmosphereDefaults.GlowSize;
        var image = new PngImage(size, size);
        double half = size / 2.0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = (x + 0.5 - half) / half, dy = (y + 0.5 - half) / half;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance >= 1) continue;
                byte alpha = (byte)Math.Clamp(Math.Round(220 * Math.Pow(1 - distance, 1.8)), 0, 255);
                if (alpha > 0) image.SetPixel(x, y, color.R, color.G, color.B, alpha);
            }
        return image;
    }

    private static PngImage Rain()
    {
        var image = new PngImage(2, 8);
        for (int y = 0; y < 8; y++)
        {
            byte alpha = y switch { 0 => 70, 1 => 150, 7 => 170, _ => 225 };
            for (int x = 0; x < 2; x++) image.SetPixel(x, y, 190, 215, 245, alpha);
        }
        return image;
    }

    private static PngImage Snow()
    {
        var image = new PngImage(3, 3);
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
            {
                bool center = x == 1 && y == 1;
                bool edge = x == 1 || y == 1;
                image.SetPixel(x, y, 245, 250, 255, center ? (byte)255 : edge ? (byte)190 : (byte)95);
            }
        return image;
    }

    private static PngImage Dust()
    {
        var image = new PngImage(2, 2);
        image.SetPixel(0, 0, 222, 198, 150, 180);
        image.SetPixel(1, 0, 222, 198, 150, 210);
        image.SetPixel(0, 1, 222, 198, 150, 210);
        image.SetPixel(1, 1, 222, 198, 150, 170);
        return image;
    }

    private static PngImage Puff(int width, int height, int maxAlpha, byte r, byte g, byte b)
    {
        var image = new PngImage(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double dx = (x + 0.5 - width / 2.0) / (width / 2.0);
                double dy = (y + 0.5 - height / 2.0) / (height / 2.0);
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance >= 1) continue;
                byte alpha = (byte)Math.Clamp(Math.Round(maxAlpha * Math.Pow(1 - distance, 1.4)), 0, 255);
                if (alpha > 0) image.SetPixel(x, y, r, g, b, alpha);
            }
        return image;
    }
}
