using System.Text.Json;

namespace BiomeFramework.Game;

public sealed record NativeEnemySpawn(
    string Id,
    string Mob,
    int Column,
    int Row,
    bool Elite,
    int MinDifficulty,
    int MaxDifficulty,
    string Source,
    string? Rule,
    string? Surface,
    string? Group,
    string? CompanionOf,
    int MinCombatRoomsBefore,
    int? MaxCombatRoomsBefore);

public sealed record NativeEnemyGroup(string Id, int Min, int Max);

public sealed record NativeEnemyRoom(string RoomId, string Name, IReadOnlyList<NativeEnemySpawn> Spawns);

public sealed record NativeEnemyPlacedSpawn(
    string Id,
    string RoomId,
    string Mob,
    int GlobalColumn,
    int GlobalRow,
    bool Elite,
    string Source,
    string? Rule,
    string? Group,
    string? CompanionOf,
    int MinDifficulty,
    int MaxDifficulty);

public sealed class NativeEnemyPlan
{
    public const string SchemaName = "bf-enemy-spawns/1";

    private readonly HashSet<string> roomIds;

    private NativeEnemyPlan(
        string level,
        IReadOnlyList<NativeEnemyRoom> rooms,
        IReadOnlyDictionary<string, NativeEnemyGroup> groups,
        IReadOnlyDictionary<string, bool> sections,
        IReadOnlyList<string> notes)
    {
        Level = level;
        Rooms = rooms;
        Groups = groups;
        Sections = sections;
        Notes = notes;
        roomIds = new HashSet<string>(rooms.Select(r => r.RoomId), StringComparer.Ordinal);
        SpawnCount = rooms.Sum(r => r.Spawns.Count);
        RoomCount = rooms.Count;
    }

    public string Level { get; }
    public IReadOnlyList<NativeEnemyRoom> Rooms { get; }
    public IReadOnlyDictionary<string, NativeEnemyGroup> Groups { get; }
    public IReadOnlyDictionary<string, bool> Sections { get; }
    public IReadOnlyList<string> Notes { get; }
    public int SpawnCount { get; }
    public int RoomCount { get; }

    public bool HasRoom(string? roomId) => roomId is not null && roomIds.Contains(roomId);
    public bool IsSectionWired(string name) => Sections.TryGetValue(name, out bool value) && value;

    public static NativeEnemyPlan Parse(string json) =>
        TryParse(json) ?? throw new InvalidDataException("invalid enemy-spawns.json: not a bf-enemy-spawns/1 plan");

    public static NativeEnemyPlan Parse(Stream stream) =>
        TryParse(stream) ?? throw new InvalidDataException("invalid enemy-spawns.json: not a bf-enemy-spawns/1 plan");

    public static NativeEnemyPlan? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return ParseDocument(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    public static NativeEnemyPlan? TryParse(Stream? stream)
    {
        if (stream is null) return null;
        try
        {
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return ParseDocument(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static NativeEnemyPlan? ParseDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String ||
            !string.Equals(schema.GetString(), SchemaName, StringComparison.Ordinal)) return null;
        string level = root.TryGetProperty("level", out var levelElement) && levelElement.ValueKind == JsonValueKind.String
            ? levelElement.GetString() ?? ""
            : "";
        if (!root.TryGetProperty("rooms", out var roomsElement) || roomsElement.ValueKind != JsonValueKind.Object) return null;

        var groups = new Dictionary<string, NativeEnemyGroup>(StringComparer.Ordinal);
        if (root.TryGetProperty("groups", out var groupsElement))
        {
            if (groupsElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var property in groupsElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name) || groups.ContainsKey(property.Name)) return null;
                if (property.Value.ValueKind != JsonValueKind.Object) return null;
                if (!TryRequiredInt(property.Value, "min", out int min) || !TryRequiredInt(property.Value, "max", out int max)) return null;
                if (min < 0 || max < min) return null;
                groups.Add(property.Name, new NativeEnemyGroup(property.Name, min, max));
            }
        }

        var sections = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (root.TryGetProperty("sections", out var sectionsElement))
        {
            if (sectionsElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var property in sectionsElement.EnumerateObject())
            {
                if (sections.ContainsKey(property.Name) || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                sections.Add(property.Name, property.Value.GetBoolean());
            }
        }

        var notes = new List<string>();
        if (root.TryGetProperty("notes", out var notesElement))
        {
            if (notesElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in notesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) return null;
                notes.Add(item.GetString() ?? "");
            }
        }

        var rooms = new List<NativeEnemyRoom>();
        var roomIds = new HashSet<string>(StringComparer.Ordinal);
        var spawnIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var roomProperty in roomsElement.EnumerateObject())
        {
            string roomId = roomProperty.Name;
            if (string.IsNullOrWhiteSpace(roomId) || !roomIds.Add(roomId)) return null;
            if (roomProperty.Value.ValueKind != JsonValueKind.Object) return null;
            if (!roomProperty.Value.TryGetProperty("spawns", out var spawnsElement) || spawnsElement.ValueKind != JsonValueKind.Array) return null;
            string name = roomProperty.Value.TryGetProperty("name", out var nameElement)
                ? (nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() ?? roomId : throw new InvalidDataException("room name must be a string"))
                : roomId;
            var spawns = new List<NativeEnemySpawn>();
            foreach (var spawnElement in spawnsElement.EnumerateArray())
            {
                if (spawnElement.ValueKind != JsonValueKind.Object) return null;
                string? id = OptionalString(spawnElement, "id", required: true);
                string? mob = OptionalString(spawnElement, "mob", required: true);
                string? source = OptionalString(spawnElement, "source", required: true);
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(mob) || string.IsNullOrWhiteSpace(source)) return null;
                if (!spawnIds.Add(id)) return null;
                if (!TryRequiredInt(spawnElement, "column", out int column) || column < 0) return null;
                if (!TryRequiredInt(spawnElement, "row", out int row) || row < 0) return null;
                if (!spawnElement.TryGetProperty("elite", out var eliteElement) || eliteElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                if (!TryRequiredInt(spawnElement, "minDifficulty", out int minDifficulty) || minDifficulty is < 0 or > 5) return null;
                if (!TryRequiredInt(spawnElement, "maxDifficulty", out int maxDifficulty) || maxDifficulty is < 0 or > 5 || maxDifficulty < minDifficulty) return null;
                string? rule = OptionalString(spawnElement, "rule", required: false);
                string? surface = OptionalString(spawnElement, "surface", required: false);
                string? group = OptionalString(spawnElement, "group", required: false);
                string? companionOf = OptionalString(spawnElement, "companionOf", required: false);
                if (group is not null && !groups.ContainsKey(group)) return null;
                int minCombat = 0;
                if (spawnElement.TryGetProperty("minCombatRoomsBefore", out var minCombatElement))
                {
                    if (minCombatElement.ValueKind != JsonValueKind.Number || !minCombatElement.TryGetInt32(out minCombat) || minCombat < 0) return null;
                }
                int? maxCombat = null;
                if (spawnElement.TryGetProperty("maxCombatRoomsBefore", out var maxCombatElement) && maxCombatElement.ValueKind != JsonValueKind.Null)
                {
                    if (maxCombatElement.ValueKind != JsonValueKind.Number || !maxCombatElement.TryGetInt32(out int maxValue) ||
                        maxValue < minCombat) return null;
                    maxCombat = maxValue;
                }
                spawns.Add(new NativeEnemySpawn(id, mob, column, row, eliteElement.GetBoolean(), minDifficulty, maxDifficulty,
                    source, rule, surface, group, companionOf, minCombat, maxCombat));
            }
            rooms.Add(new NativeEnemyRoom(roomId, name, spawns));
        }
        return new NativeEnemyPlan(level, rooms, groups, sections, notes);
    }

    private static bool TryRequiredInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }

    private static string? OptionalString(JsonElement obj, string name, bool required)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            if (required) throw new InvalidDataException($"missing required string '{name}'");
            return null;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            if (required) throw new InvalidDataException($"'{name}' must be a string");
            return null;
        }
        return element.GetString();
    }

    /// <summary>
    /// Maps room-relative instructions to global map cells for the rooms present in a level and
    /// applies deterministic group quotas. <paramref name="presentRooms"/> maps resolved room row
    /// id to the native room's cell origin (room.x, room.y). When <paramref name="difficulty"/> is
    /// given (0..5), only instructions whose minDifficulty..maxDifficulty range includes it are
    /// considered, including for group quota candidate counts. Instruction order is stable: plan
    /// room order, then spawn order, with groups taking the first candidates up to their maximum quota.
    /// </summary>
    public IReadOnlyList<NativeEnemyPlacedSpawn> ResolvePlacements(
        IReadOnlyDictionary<string, (int X, int Y)>? presentRooms, int? difficulty = null)
    {
        if (difficulty is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(difficulty), "difficulty must be 0..5");
        if (presentRooms is null || presentRooms.Count == 0) return [];
        bool Eligible(NativeEnemySpawn spawn) =>
            difficulty is not { } d || (spawn.MinDifficulty <= d && d <= spawn.MaxDifficulty);
        var matched = new List<(NativeEnemyRoom Room, int X, int Y)>();
        foreach (var room in Rooms)
            if (presentRooms.TryGetValue(room.RoomId, out var origin)) matched.Add((room, origin.X, origin.Y));
        if (matched.Count == 0) return [];

        var candidateCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (room, _, _) in matched)
            foreach (var spawn in room.Spawns)
                if (spawn.Group is not null && Groups.ContainsKey(spawn.Group) && Eligible(spawn))
                    candidateCounts[spawn.Group] = candidateCounts.GetValueOrDefault(spawn.Group) + 1;
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (groupId, count) in candidateCounts)
        {
            var group = Groups[groupId];
            int max = Math.Max(group.Min, group.Max);
            remaining[groupId] = Math.Min(max, count);
        }

        var placements = new List<NativeEnemyPlacedSpawn>();
        foreach (var (room, originX, originY) in matched)
        {
            foreach (var spawn in room.Spawns)
            {
                if (!Eligible(spawn)) continue;
                if (spawn.Group is not null && Groups.ContainsKey(spawn.Group))
                {
                    if (remaining[spawn.Group] <= 0) continue;
                    remaining[spawn.Group]--;
                }
                placements.Add(new NativeEnemyPlacedSpawn(
                    spawn.Id, room.RoomId, spawn.Mob, originX + spawn.Column, originY + spawn.Row,
                    spawn.Elite, spawn.Source, spawn.Rule, spawn.Group, spawn.CompanionOf,
                    spawn.MinDifficulty, spawn.MaxDifficulty));
            }
        }
        return placements;
    }
}
