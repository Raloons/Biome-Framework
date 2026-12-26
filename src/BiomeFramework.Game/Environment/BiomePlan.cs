using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BiomeFramework.Game;

namespace BiomeFramework.Environment;

public sealed record Rect(int X, int Y, int W, int H);

public sealed record Picture(string File, int X, int Y, int Width, int Height, double Rate = 1, double Size = 1, string Depth = "room", double Alpha = 1, double Pulse = 0);
public sealed record Moving(string File, int SheetWidth, int SheetHeight, int X, int Y, int Width, int Height, int Steps, int Across, double PerSecond, string Depth = "room");
public sealed record Drops(string File, int Width, int Height, int X, int Y, int Wide, int Fall, int Count, double Seconds);
public sealed record Layer(string File, int Width, int Height, double RateX, double RateY, int Ground, double At, double Drift = 0);
// Collision: 0 nothing, 1 stone, 2 a thin floor, 3 a ladder, 6 and 7 stairs up to the right and to the left.
// Loose: cells the game counts as stone only while something stands there (planks, a lift); the drawing must not.
public sealed record RoomPlan(int Width, int Height, int West, int[] Mass, string CollisionSha256, int[] Collision, int[] Loose, Picture[] Pictures, Moving[] Moving, Drops[] Drops);

// biome-plan.json, written by the framework compiler. A wrong file must fail here, before anything of the game's own picture has been touched.
// Extensions is the additive map of optional feature data ("atmosphere", "gameplay", "encounters", ...). Unknown keys are preserved and ignored;
// a present atmosphere extension is parsed and validated into Atmosphere before Scene.Build runs.
public sealed record BiomePlan(string Schema, string Sky, int SkyWidth, int SkyHeight, Layer[] Layers, Dictionary<string, RoomPlan> Rooms, Dictionary<string, JsonElement>? Extensions = null)
{
    public const string SchemaName = "bf-biome/1";
    public const int Beyond = 24;
    public static readonly string[] Depths = ["back", "room", "over", "front"];

    [JsonIgnore]
    public AtmospherePlan? Atmosphere { get; init; }

    public static BiomePlan Parse(Stream stream)
    {
        BiomePlan plan;
        try
        {
            plan = JsonSerializer.Deserialize<BiomePlan>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("no plan");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("the plan is not valid JSON: " + ex.Message, ex);
        }
        if (plan.Schema != SchemaName || plan.Rooms.Count is < 1 or > 200) throw new InvalidDataException("not a plan of this biome");
        if (plan.Sky is null || plan.Layers is null || plan.Rooms is null || !File(plan.Sky, plan.SkyWidth, plan.SkyHeight) || plan.Layers.Length > 16 ||
            plan.Layers.Any(l => l is null || !File(l.File, l.Width, l.Height) || l.RateX is not (>= 0 and < 1) || l.RateY is not (>= 0 and < 1) || !double.IsFinite(l.At) || l.At is < 0 or > 1 || !double.IsFinite(l.Drift) || Math.Abs(l.Drift) > 1000 || l.Ground < 0 || l.Ground > l.Height))
            throw new InvalidDataException("the background");
        foreach (var (id, room) in plan.Rooms)
        {
            if (room is null || !id.StartsWith(BiomeProfile.Current.RoomPrefix, StringComparison.Ordinal) || room.Width is < 16 or > 200 || room.Height is < 16 or > 200 || room.West < 0 || room.West >= room.Height ||
                room.Mass is null || room.Mass.Length is not (0 or 2) || room.Mass is [var from, var many] && (from < 0 || many < 1 || from + many > room.Width) ||
                room.Collision is null || room.Loose is null || room.Pictures is null || room.Moving is null || room.Drops is null ||
                room.Collision.Length != room.Width * room.Height || room.Collision.Any(v => v is < 0 or 4 or 5 or > 7) || room.Loose.Any(v => v < 0 || v >= room.Collision.Length || room.Collision[v] != 0))
                throw new InvalidDataException(id + ": size or collision");
            var bytes = new byte[room.Collision.Length * 4];
            for (int i = 0; i < room.Collision.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), room.Collision[i]);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(room.CollisionSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(id + ": collision digest");
            if (room.Pictures.Length > 64 || room.Pictures.Any(p => p is null || !File(p.File, p.Width, p.Height) || p.Rate is not (> 0 and < 2) || p.Size is not (> 0 and <= 16) || p.Alpha is not (> 0 and <= 1) || p.Pulse is not (>= 0 and < 1) || !Depths.Contains(p.Depth)))
                throw new InvalidDataException(id + ": pictures");
            if (room.Moving.Length > 32 || room.Moving.Any(m => m is null || !File(m.File, m.SheetWidth, m.SheetHeight) || m.Width < 1 || m.Height < 1 || m.Steps is < 2 or > 64 || m.Across < 1 || m.PerSecond is not (> 0 and <= 30) || !Depths.Contains(m.Depth) ||
                    m.Width * Math.Min(m.Across, m.Steps) > m.SheetWidth || m.Height * ((m.Steps - 1) / m.Across + 1) > m.SheetHeight))
                throw new InvalidDataException(id + ": moving things");
            if (room.Drops.Length > 8 || room.Drops.Any(d => d is null || !File(d.File, d.Width, d.Height) || d.Wide < 1 || d.Fall < 1 || d.Count is < 1 or > 64 || d.Seconds is not (>= .2 and <= 60))) throw new InvalidDataException(id + ": drops");
        }
        AtmospherePlan? atmosphere = null;
        if (plan.Extensions is not null && plan.Extensions.TryGetValue("atmosphere", out var atmosphereElement))
            atmosphere = AtmospherePlan.Parse(atmosphereElement, plan.Rooms);
        return plan with { Atmosphere = atmosphere };
    }

    private static bool File(string? name, int width, int height) =>
        name is not null && name.StartsWith(BiomeProfile.Current.Pictures, StringComparison.Ordinal) && !name.Contains("..") && width is > 0 and <= 2048 && height is > 0 and <= 2048;

    // Is a cell of a plan what the game has there? Its flags: stone 3, a thin floor 11, a ladder 16. A slope has two bits of its
    // own: that it is one, and that it rises to the left. Later bits of the game say other things about the cell.
    public static bool Same(int cell, int native) => cell switch
    {
        3 => (native & 27) == 16,
        1 => (native & 11) == 3,
        2 => (native & 11) == 11,
        6 => (native & 1537) == 512,
        7 => (native & 1537) == 1536,
        _ => false,
    };
}
