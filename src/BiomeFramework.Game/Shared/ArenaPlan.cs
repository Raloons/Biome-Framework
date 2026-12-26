using System.Text.Json;

namespace BiomeFramework.Game;

public sealed record BarrierSpec(string Name, int X, int Y, int Width, int Height)
{
    public bool Contains(int column, int row)
    {
        long endX = (long)X + Width, endY = (long)Y + Height;
        return column >= X && column < endX && row >= Y && row < endY;
    }
}

public sealed record ArenaSpec(string Name, string Room, string Boss, int Column, int Row, BarrierSpec[] Barriers)
{
    public int BossColumn => Column;
    public int BossRow => Row;
}

public readonly record struct RoomBounds(int X, int Y, int Width, int Height)
{
    public long Right => (long)X + Width - 1;
    public long Bottom => (long)Y + Height - 1;
    public bool IsValid => Width > 0 && Height > 0 && Right <= int.MaxValue && Bottom <= int.MaxValue;
    public bool Contains(int x, int y) => IsValid && x >= X && x <= Right && y >= Y && y <= Bottom;
}

public static class ArenaPlan
{
    private const int MaxCell = 1_000_000;

    public static ArenaSpec[] Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return ParseRoot(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("biome.json arenas are not valid JSON: " + ex.Message, ex);
        }
    }

    public static ArenaSpec[] Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            using var document = JsonDocument.Parse(stream);
            return ParseRoot(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("biome.json arenas are not valid JSON: " + ex.Message, ex);
        }
    }

    private static ArenaSpec[] ParseRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("biome.json root must be a JSON object");
        if (!TryGet(root, "arenas", out var arenas))
            return [];
        if (arenas.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("biome.json \"arenas\" must be an array");
        var result = new List<ArenaSpec>();
        int index = 0;
        foreach (var item in arenas.EnumerateArray())
        {
            result.Add(ParseArena(item, index));
            index++;
        }
        return [.. result];
    }

    private static ArenaSpec ParseArena(JsonElement item, int index)
    {
        string where = "arenas[" + index + "]";
        if (item.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(where + " must be an object");
        string name = RequireString(item, "name", where);
        string room = RequireString(item, "room", where);
        string boss = RequireString(item, "boss", where);
        int column = RequireInt(item, "column", where);
        int row = RequireInt(item, "row", where);
        if (column is < 0 or > MaxCell)
            throw new InvalidDataException(where + ".column is out of range");
        if (row is < 1 or > MaxCell)
            throw new InvalidDataException(where + ".row must be at least 1 so that row - 1 is inside the room");
        if (!TryGet(item, "barriers", out var barriers) || barriers.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(where + ".barriers must be an array");
        var parsedBarriers = new List<BarrierSpec>();
        int barrierIndex = 0;
        foreach (var barrier in barriers.EnumerateArray())
        {
            parsedBarriers.Add(ParseBarrier(barrier, where + ".barriers[" + barrierIndex + "]"));
            barrierIndex++;
        }
        if (parsedBarriers.Count == 0)
            throw new InvalidDataException(where + ".barriers must contain at least one barrier");
        return new ArenaSpec(name, room, boss, column, row, [.. parsedBarriers]);
    }

    private static BarrierSpec ParseBarrier(JsonElement item, string where)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(where + " must be an object");
        string name = RequireString(item, "name", where);
        int x = RequireInt(item, "x", where);
        int y = RequireInt(item, "y", where);
        int width = RequireInt(item, "width", where);
        int height = RequireInt(item, "height", where);
        if (x is < 0 or > MaxCell || y is < 0 or > MaxCell || width is < 1 or > MaxCell || height is < 1 or > MaxCell)
            throw new InvalidDataException(where + " has an out-of-range rectangle");
        return new BarrierSpec(name, x, y, width, height);
    }

    private static string RequireString(JsonElement obj, string name, string where)
    {
        if (!TryGet(obj, name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(where + "." + name + " must be a non-empty string");
        string? text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException(where + "." + name + " must be a non-empty string");
        return text;
    }

    private static int RequireInt(JsonElement obj, string name, string where)
    {
        if (!TryGet(obj, name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
            throw new InvalidDataException(where + "." + name + " must be an integer");
        return number;
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var property in obj.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    public static bool RoomMatches(ArenaSpec arena, string? roomName, string? roomPrefix)
    {
        if (arena is null || string.IsNullOrEmpty(roomName)) return false;
        if (string.Equals(arena.Room, roomName, StringComparison.Ordinal)) return true;
        if (string.IsNullOrEmpty(roomPrefix)) return false;
        if (arena.Room.StartsWith(roomPrefix, StringComparison.Ordinal) &&
            string.Equals(arena.Room[roomPrefix.Length..], roomName, StringComparison.Ordinal)) return true;
        if (roomName.StartsWith(roomPrefix, StringComparison.Ordinal) &&
            string.Equals(roomName[roomPrefix.Length..], arena.Room, StringComparison.Ordinal)) return true;
        return string.Equals(roomPrefix + arena.Room, roomName, StringComparison.Ordinal);
    }

    public static ArenaSpec? FindByRoom(IReadOnlyList<ArenaSpec> arenas, string? roomName, string? roomPrefix)
    {
        if (arenas is null) return null;
        foreach (var arena in arenas)
            if (RoomMatches(arena, roomName, roomPrefix)) return arena;
        return null;
    }

    public static RoomBounds Bounds(int roomX, int roomY, int roomWidth, int roomHeight) =>
        new(roomX, roomY, roomWidth, roomHeight);

    /// <summary>Global cell where the arena boss is spawned: the floor row minus one.</summary>
    public static (int X, int Y) SpawnCell(RoomBounds room, ArenaSpec arena) =>
        (room.X + arena.Column, room.Y + arena.Row - 1);

    public static (int X, int Y) SpawnCell(int roomX, int roomY, int column, int row) =>
        (roomX + column, roomY + row - 1);

    /// <summary>Global floor cell under the arena boss (room-relative row).</summary>
    public static (int X, int Y) FloorCell(RoomBounds room, ArenaSpec arena) =>
        (room.X + arena.Column, room.Y + arena.Row);

    public static bool SpawnInsideRoom(RoomBounds room, ArenaSpec arena)
    {
        var (x, y) = SpawnCell(room, arena);
        return room.Contains(x, y);
    }

    public static bool FitsRoom(RoomBounds room, ArenaSpec arena)
    {
        if (!room.IsValid || arena is null || arena.Column < 0 || arena.Column >= room.Width) return false;
        if (arena.Row < 1 || arena.Row >= room.Height) return false;
        var (fx, fy) = FloorCell(room, arena);
        var (sx, sy) = SpawnCell(room, arena);
        return room.Contains(fx, fy) && room.Contains(sx, sy);
    }

    public static bool IsSpawnInBarrier(ArenaSpec arena)
    {
        if (arena is null) return false;
        int spawnRow = arena.Row - 1;
        foreach (var barrier in arena.Barriers)
            if (barrier.Contains(arena.Column, spawnRow)) return true;
        return false;
    }

    public static IEnumerable<(int X, int Y)> BarrierCells(RoomBounds room, BarrierSpec barrier)
    {
        if (!room.IsValid || barrier is null || barrier.Width <= 0 || barrier.Height <= 0) yield break;
        // Barrier coordinates are relative to the room's top-left corner.
        long left = Math.Max(0L, barrier.X);
        long top = Math.Max(0L, barrier.Y);
        long right = Math.Min((long)room.Width - 1, (long)barrier.X + barrier.Width - 1);
        long bottom = Math.Min((long)room.Height - 1, (long)barrier.Y + barrier.Height - 1);
        if (left > right || top > bottom) yield break;
        for (long y = top; y <= bottom; y++)
            for (long x = left; x <= right; x++)
                yield return ((int)((long)room.X + x), (int)((long)room.Y + y));
    }

    public static IEnumerable<(int X, int Y)> ArenaCells(RoomBounds room, ArenaSpec arena)
    {
        if (!room.IsValid || arena is null) return [];
        var cells = new HashSet<(int X, int Y)>();
        foreach (var barrier in arena.Barriers)
            foreach (var cell in BarrierCells(room, barrier))
                cells.Add(cell);
        return [.. cells.OrderBy(c => c.Y).ThenBy(c => c.X)];
    }

    public static int CellIndex(int globalX, int globalY, int mapWidth) => checked(globalX + globalY * mapWidth);
}
