using System.IO.Compression;
using System.Security;
using System.Text;

namespace BiomeFramework.Building;

internal static class TmxWriter
{
    public const string ColTsx =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<tileset version=\"1.2\" tiledversion=\"2020.01.22\" name=\"col\" tilewidth=\"24\" tileheight=\"24\" tilecount=\"7\" columns=\"7\">\n" +
        " <image source=\"col.png\" width=\"120\" height=\"24\"/>\n" +
        "</tileset>\n";

    public const string LnkTsx =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<tileset version=\"1.2\" tiledversion=\"2020.01.22\" name=\"lnk\" tilewidth=\"24\" tileheight=\"24\" tilecount=\"8\" columns=\"8\">\n" +
        " <image source=\"lnk.png\" width=\"192\" height=\"24\"/>\n" +
        "</tileset>\n";

    public static string Write(RoomDefinitionForExport room)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append($"<map version=\"1.4\" tiledversion=\"1.4.2\" orientation=\"orthogonal\" renderorder=\"right-down\" width=\"{room.Width}\" height=\"{room.Height}\" tilewidth=\"24\" tileheight=\"24\" infinite=\"0\" nextlayerid=\"4\" nextobjectid=\"{room.Markers.Length + 1}\">\n");
        sb.Append("  <tileset firstgid=\"6\" source=\"../../lnk.tsx\" />\n");
        sb.Append("  <tileset firstgid=\"1\" source=\"../../col.tsx\" />\n");
        AppendLayer(sb, 1, "col", room.Width, room.Height, room.Collision);
        AppendLayer(sb, 2, "lnk", room.Width, room.Height, room.Link);
        sb.Append("  <objectgroup id=\"3\" name=\"markers\">\n");
        int id = 0;
        foreach (var marker in room.Markers)
        {
            id++;
            sb.Append($"    <object id=\"{id}\" name={Quote(marker.Type)} type={Quote(marker.Type)} x=\"{marker.X * 24}\" y=\"{marker.Y * 24}\" width=\"{marker.W * 24}\" height=\"{marker.H * 24}\">\n");
            if (marker.Properties.Length > 0)
            {
                sb.Append("      <properties>\n");
                foreach (var (key, value) in marker.Properties.OrderByDescending(p => p.Key, StringComparer.Ordinal))
                    sb.Append($"        <property name={Quote(key)} value={Quote(value)} />\n");
                sb.Append("      </properties>\n");
            }
            sb.Append("    </object>\n");
        }
        sb.Append("  </objectgroup>\n</map>\n");
        return sb.ToString();
    }

    private static void AppendLayer(StringBuilder sb, int id, string name, int width, int height, int[] cells)
    {
        byte[] raw = new byte[cells.Length * 4];
        for (int i = 0; i < cells.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(i * 4), (uint)cells[i]);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        string data = Convert.ToBase64String(compressed.ToArray());
        sb.Append($"  <layer id=\"{id}\" name=\"{name}\" width=\"{width}\" height=\"{height}\">\n");
        sb.Append($"    <data encoding=\"base64\" compression=\"zlib\">{data}</data>\n");
        sb.Append("  </layer>\n");
    }

    private static string Quote(string value)
    {
        string escaped = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        return "\"" + escaped + "\"";
    }
}

internal sealed record MarkerForExport(string Type, int X, int Y, int W, int H, (string Key, string Value)[] Properties);
internal sealed record RoomDefinitionForExport(int Width, int Height, int[] Collision, int[] Link, MarkerForExport[] Markers);
