using System.Buffers.Binary;
using System.IO.Compression;

namespace BiomeFramework.Imaging;

public sealed class PngFormatException : Exception
{
    public PngFormatException(string message) : base(message) { }
}

public sealed class PngImage
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    private readonly byte[] rgba;

    public int Width { get; }
    public int Height { get; }

    public PngImage(int width, int height)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(width), "Image size must be between 1 and 4096 pixels.");
        if ((long)width * height > 16_000_000)
            throw new ArgumentOutOfRangeException(nameof(width), "Image is too large.");
        Width = width;
        Height = height;
        rgba = new byte[checked(width * height * 4)];
    }

    private PngImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        rgba = pixels;
    }

    public static PngImage FromFile(string path) => Decode(File.ReadAllBytes(path));

    public byte[] ToArray() => (byte[])rgba.Clone();

    public (byte R, byte G, byte B, byte A) GetPixel(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(x));
        int i = (y * Width + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }

    public void SetPixel(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(x));
        int i = (y * Width + x) * 4;
        rgba[i] = r; rgba[i + 1] = g; rgba[i + 2] = b; rgba[i + 3] = a;
    }

    public void BlendPixel(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        if (a == 255) { SetPixel(x, y, r, g, b, 255); return; }
        if (a == 0) return;
        var (dr, dg, db, da) = GetPixel(x, y);
        int sa = a, dstA = da;
        int outA = sa + dstA * (255 - sa) / 255;
        if (outA == 0) { SetPixel(x, y, 0, 0, 0, 0); return; }
        int Bl(int s, int d) => (s * sa * 255 + d * dstA * (255 - sa)) / (outA * 255);
        SetPixel(x, y, (byte)Bl(r, dr), (byte)Bl(g, dg), (byte)Bl(b, db), (byte)outA);
    }

    public void CopyFrom(PngImage source, int destinationX, int destinationY)
    {
        for (int y = 0; y < source.Height; y++)
        {
            int dy = destinationY + y;
            if ((uint)dy >= (uint)Height) continue;
            for (int x = 0; x < source.Width; x++)
            {
                int dx = destinationX + x;
                if ((uint)dx >= (uint)Width) continue;
                var p = source.GetPixel(x, y);
                SetPixel(dx, dy, p.R, p.G, p.B, p.A);
            }
        }
    }

    public void Fill(byte r, byte g, byte b, byte a = 255)
    {
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                SetPixel(x, y, r, g, b, a);
    }

    public static PngImage Decode(byte[] data)
    {
        if (data is null || data.Length < 8) throw new PngFormatException("not a PNG file (too short)");
        if (!data.AsSpan(0, 8).SequenceEqual(Signature)) throw new PngFormatException("not a PNG file (bad signature)");

        int offset = 8;
        int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        bool sawHeader = false, sawEnd = false;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var idat = new MemoryStream();

        while (offset + 12 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            if (length > int.MaxValue - 16 || offset + 12L + length > data.Length)
                throw new PngFormatException("truncated PNG chunk");
            string type = System.Text.Encoding.ASCII.GetString(data, offset + 4, 4);
            int dataStart = offset + 8;
            int dataLength = (int)length;
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataStart + dataLength, 4));
            uint computedCrc = Crc(data, offset + 4, dataLength + 4) ^ 0xFFFFFFFFu;
            if (storedCrc != computedCrc) throw new PngFormatException($"bad CRC in {type} chunk");
            offset = dataStart + dataLength + 4;

            switch (type)
            {
                case "IHDR":
                    if (sawHeader || dataLength != 13) throw new PngFormatException("bad IHDR chunk");
                    width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataStart, 4)));
                    height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataStart + 4, 4)));
                    bitDepth = data[dataStart + 8];
                    colorType = data[dataStart + 9];
                    int compression = data[dataStart + 10];
                    int filter = data[dataStart + 11];
                    interlace = data[dataStart + 12];
                    if (compression != 0 || filter != 0) throw new PngFormatException("unsupported PNG compression or filter method");
                    if (bitDepth != 8) throw new PngFormatException($"{bitDepth}-bit PNG is not supported; use 8-bit RGB/RGBA or palette PNG");
                    if (colorType is not (0 or 2 or 3 or 4 or 6)) throw new PngFormatException($"unsupported PNG colour type {colorType}");
                    if (interlace != 0) throw new PngFormatException("interlaced PNG is not supported");
                    if (width < 1 || height < 1 || width > 4096 || height > 4096) throw new PngFormatException($"PNG size {width} x {height} is outside 1..4096");
                    if ((long)width * height > 16_000_000) throw new PngFormatException("PNG is too large");
                    sawHeader = true;
                    break;
                case "PLTE":
                    if (dataLength % 3 != 0 || dataLength == 0) throw new PngFormatException("bad PLTE chunk");
                    palette = data.AsSpan(dataStart, dataLength).ToArray();
                    break;
                case "tRNS":
                    transparency = data.AsSpan(dataStart, dataLength).ToArray();
                    break;
                case "IDAT":
                    idat.Write(data, dataStart, dataLength);
                    break;
                case "IEND":
                    sawEnd = true;
                    break;
                default:
                    if (char.IsUpper(type[0])) throw new PngFormatException($"unsupported critical chunk {type}");
                    break;
            }
            if (sawEnd) break;
        }

        if (!sawHeader) throw new PngFormatException("PNG has no IHDR chunk");
        if (!sawEnd) throw new PngFormatException("PNG has no IEND chunk");
        if (idat.Length == 0) throw new PngFormatException("PNG has no image data");

        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (colorType == 3 && palette is null) throw new PngFormatException("palette PNG has no PLTE chunk");
        int rowLength = checked(width * channels);
        int expected = checked(height * (rowLength + 1));
        byte[] raw = new byte[expected];
        try
        {
            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            z.ReadExactly(raw);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
        {
            throw new PngFormatException("PNG image data is damaged");
        }

        byte[] previous = new byte[rowLength];
        byte[] current = new byte[rowLength];
        byte[] pixels = new byte[checked(width * height * 4)];
        int bpp = channels;
        for (int y = 0; y < height; y++)
        {
            int start = y * (rowLength + 1);
            byte filter = raw[start];
            if (filter > 4) throw new PngFormatException($"unknown PNG filter {filter}");
            for (int i = 0; i < rowLength; i++)
            {
                int value = raw[start + 1 + i];
                int left = i >= bpp ? current[i - bpp] : 0;
                int up = previous[i];
                int upLeft = i >= bpp ? previous[i - bpp] : 0;
                current[i] = filter switch
                {
                    0 => (byte)value,
                    1 => (byte)(value + left),
                    2 => (byte)(value + up),
                    3 => (byte)(value + ((left + up) >> 1)),
                    4 => (byte)(value + Paeth(left, up, upLeft)),
                    _ => 0,
                };
            }
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                switch (colorType)
                {
                    case 0:
                        {
                            byte g = current[x];
                            byte a = transparency is { Length: >= 2 } && ReadUInt16BigEndian(transparency, 0) == g ? (byte)0 : (byte)255;
                            pixels[o] = pixels[o + 1] = pixels[o + 2] = g; pixels[o + 3] = a;
                            break;
                        }
                    case 2:
                        {
                            int i = x * 3;
                            byte r = current[i], g = current[i + 1], b = current[i + 2];
                            byte a = 255;
                            if (transparency is { Length: >= 6 } && ReadUInt16BigEndian(transparency, 0) == r &&
                                ReadUInt16BigEndian(transparency, 2) == g && ReadUInt16BigEndian(transparency, 4) == b) a = 0;
                            pixels[o] = r; pixels[o + 1] = g; pixels[o + 2] = b; pixels[o + 3] = a;
                            break;
                        }
                    case 3:
                        {
                            int index = current[x];
                            if (index * 3 + 2 >= palette!.Length) throw new PngFormatException("PNG palette index out of range");
                            pixels[o] = palette[index * 3]; pixels[o + 1] = palette[index * 3 + 1]; pixels[o + 2] = palette[index * 3 + 2];
                            pixels[o + 3] = transparency is not null && index < transparency.Length ? transparency[index] : (byte)255;
                            break;
                        }
                    case 4:
                        {
                            int i = x * 2;
                            byte g = current[i];
                            pixels[o] = pixels[o + 1] = pixels[o + 2] = g; pixels[o + 3] = current[i + 1];
                            break;
                        }
                    case 6:
                        {
                            int i = x * 4;
                            pixels[o] = current[i]; pixels[o + 1] = current[i + 1]; pixels[o + 2] = current[i + 2]; pixels[o + 3] = current[i + 3];
                            break;
                        }
                }
            }
            (previous, current) = (current, previous);
        }
        return new PngImage(width, height, pixels);
    }

    public byte[] Encode()
    {
        using var output = new MemoryStream();
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header[..4], (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..8], (uint)Height);
        header[8] = 8;     // bit depth
        header[9] = 6;     // RGBA
        header[10] = 0;    // compression
        header[11] = 0;    // filter
        header[12] = 0;    // interlace
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[1 + Width * 4];
            row[0] = 0; // filter: none (deterministic output)
            for (int y = 0; y < Height; y++)
            {
                Buffer.BlockCopy(rgba, y * Width * 4, row, 1, Width * 4);
                z.Write(row);
            }
        }
        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        output.Write(length);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        byte[] all = new byte[4 + data.Length];
        Buffer.BlockCopy(typeBytes, 0, all, 0, 4);
        data.CopyTo(all.AsSpan(4));
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(all, 0, all.Length) ^ 0xFFFFFFFFu);
        output.Write(crc);
    }

    private static ushort ReadUInt16BigEndian(byte[] data, int offset) => (ushort)((data[offset] << 8) | data[offset + 1]);

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc(byte[] data, int offset, int count)
    {
        uint c = 0xFFFFFFFFu;
        for (int i = 0; i < count; i++) c = CrcTable[(c ^ data[offset + i]) & 0xFF] ^ (c >> 8);
        return c;
    }
}
