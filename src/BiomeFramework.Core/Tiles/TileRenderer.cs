using BiomeFramework.Imaging;

namespace BiomeFramework.TileSupport;

internal static class TileRenderer
{
    public static byte[] Render(OverlayChunk chunk, IReadOnlyDictionary<string, PngImage[]> textures)
    {
        var image = new PngImage(chunk.PixelWidth, chunk.PixelHeight);
        int cell = TileRules.Cell;
        foreach (var overlayCell in chunk.Cells)
        {
            int destX = (overlayCell.X - chunk.CellX0) * cell;
            int destY = (overlayCell.Y - chunk.CellY0) * cell;
            foreach (var paint in overlayCell.Paints)
            {
                if (!textures.TryGetValue(TileRules.Key(paint.Visual), out var images) ||
                    paint.TextureIndex < 0 || paint.TextureIndex >= images.Length)
                    throw new InvalidOperationException($"Tile texture for '{paint.Visual.Name}' is not available.");
                var texture = images[paint.TextureIndex];
                int sourceX = paint.Visual.Size == 48 ? (overlayCell.X & 1) * cell : 0;
                int sourceY = paint.Visual.Size == 48 ? (overlayCell.Y & 1) * cell : 0;
                for (int y = 0; y < cell; y++)
                {
                    for (int x = 0; x < cell; x++)
                    {
                        var pixel = texture.GetPixel(sourceX + x, sourceY + y);
                        if (pixel.A == 0) continue;
                        image.BlendPixel(destX + x, destY + y, pixel.R, pixel.G, pixel.B, pixel.A);
                    }
                }
            }
        }
        return image.Encode();
    }
}
