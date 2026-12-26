using System.Text.Json.Nodes;
using BiomeFramework.Game;

namespace BiomeFramework.Playable;

public static class Projection
{
    private static readonly (string Template, string Uid)[] DefaultPassageServices =
        [.. PassageServiceCatalog.Defaults.Select(s => (s.Template, s.Uid))];

    public static readonly (string Template, string Uid)[] PassageServices = DefaultPassageServices;
    public static readonly string[] PassRooms = [.. PassageServices.Select(s => s.Template)];

    /// <summary>
    /// Runtime passage service list for a profile: null uses the default merchant-free chain,
    /// an empty array builds a direct Entrance -> Exit passage, and non-empty entries follow the
    /// profile order. Kept as specs so old profiles remain readable.
    /// </summary>
    public static PassageServiceSpec[] ServicesFor(BiomeProfile profile)
    {
        if (profile.PassageServices is { } configured) return configured;
        return [.. PassageServiceCatalog.Defaults.Select(s => new PassageServiceSpec(s.Template, s.Uid))];
    }
    public static readonly string[] Parents = ["Normal", "Hard", "VeryHard", "Expert", "Nightmare", "Hell"];
    private static readonly string[] Metadata = ["__original_Index", "__separator_group_ID", "__separator_group_Name"];

    public static string ReadResource(string name)
    {
        using var stream = typeof(Projection).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("missing resource: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Apply(string input) => Apply(input, BiomeProfile.Current, ReadResource, null);

    public static string Apply(string input, BiomeProfile profile, Func<string, string> resourceText, string[]? roomIds = null)
    {
        if (input.Length is < 100 or > 32 * 1024 * 1024) throw new InvalidDataException("CDB size");
        var root = JsonNode.Parse(input)?.AsObject() ?? throw new InvalidDataException("CDB is not an object");
        var sheets = root["sheets"]?.AsArray()?.Select(x => x!.AsObject()).ToArray() ?? throw new InvalidDataException("CDB has no sheets");
        if (sheets.Select(s => s["name"]!.GetValue<string>()).Distinct().Count() != sheets.Length)
            throw new InvalidDataException("Duplicate CDB sheets");
        JsonObject Sheet(string name) => sheets.Single(s => s["name"]!.GetValue<string>() == name);
        var levels = Sheet("level")["lines"]!.AsArray();
        var roomSheet = Sheet("room");
        var rooms = roomSheet["lines"]!.AsArray();
        var parents = Sheet("difficulty")["lines"]!.AsArray();
        if (!parents.Select(p => p!["id"]!.GetValue<string>()).SequenceEqual(Parents))
            throw new InvalidDataException("Difficulty parent order");

        JsonObject Resource(string name)
        {
            var obj = JsonNode.Parse(resourceText(name))?.AsObject() ?? throw new InvalidDataException("resource is not an object: " + name);
            foreach (var key in Metadata) obj.Remove(key);
            return obj;
        }

        var level = Resource("level.json");
        level["id"] = profile.Level;
        level["name"] = profile.Name;
        level["biome"] = profile.LookBiome;
        level["nextLevels"] = To(profile.Exit);
        AddRow(Sheet("level"), levels, level, 0);

        // All rooms ship as rows; "active": false lets the game place them by name without
        // ever choosing them at random for another level.
        var ids = roomIds ?? GraphPlan.Rooms;
        foreach (var roomId in ids)
        {
            var row = Resource("room-" + roomId + ".json");
            if (row["active"]?.GetValue<bool>() != false) throw new InvalidDataException(roomId + " could turn up in other levels");
            AddRow(roomSheet, rooms, row, 1);
        }

        // Passage row derives from the current PassageBase row (same transition group), so changes
        // made by other mods to that row flow through.
        var passageBase = levels.SingleOrDefault(r => r?["id"]?.GetValue<string>() == profile.PassageBase)
            ?? throw new InvalidDataException("Passage base row missing: " + profile.PassageBase);
        var passage = passageBase.DeepClone().AsObject();
        passage["id"] = profile.Passage;
        passage["name"] = profile.PassageName;
        passage["biome"] = profile.LookBiome;
        passage["transitionTo"] = profile.Level;
        passage["nextLevels"] = To(profile.Level);
        foreach (var key in Metadata) passage.Remove(key);
        AddRow(Sheet("level"), levels, passage, 1);

        // Entrance edge(s): every configured physical source level gains an additive edge to the
        // passage (gates 0 = no native entitlement claim). Logical-only profiles keep the legacy
        // single ConnectFrom edge. Existing vanilla edges and their gate values are preserved.
        if (profile.EntranceMode == "physical")
        {
            foreach (var spec in EntrancePolicy.Entrances(profile))
            {
                if (string.IsNullOrWhiteSpace(spec.Source)) continue;
                AddEntranceEdge(levels, spec.Source, string.IsNullOrWhiteSpace(spec.Destination) ? profile.Passage : spec.Destination);
            }
        }
        else
        {
            AddEntranceEdge(levels, profile.Entrance, profile.Passage);
        }

        foreach (var parent in parents)
        {
            var settings = parent!["levelSettings"]?.AsArray() ?? throw new InvalidDataException("Difficulty parent has no levelSettings");
            var donor = settings.SingleOrDefault(t => t?["level"]?.GetValue<string>() == profile.DifficultyDonor)?.DeepClone().AsObject()
                ?? throw new InvalidDataException("Difficulty donor row missing: " + profile.DifficultyDonor);
            donor["level"] = profile.Level;
            var existing = settings.Where(t => t?["level"]?.GetValue<string>() == profile.Level).ToArray();
            if (existing.Length == 0) settings.Add(donor);
            else if (existing.Length != 1 || !JsonNode.DeepEquals(existing[0], donor))
                throw new InvalidDataException("Conflicting difficulty tier");
        }
        return root.ToJsonString();
    }

    private static void AddEntranceEdge(JsonArray levels, string source, string destination)
    {
        var entrance = levels.SingleOrDefault(r => r?["id"]?.GetValue<string>() == source)
            ?? throw new InvalidDataException("Entrance level row missing: " + source);
        if (entrance["nextLevels"] is not JsonArray edges)
        {
            edges = [];
            entrance["nextLevels"] = edges;
        }
        var existingEdges = edges.Where(e => e?["level"]?.GetValue<string>() == destination).ToArray();
        if (existingEdges.Length == 0) edges.Add(Edge(destination));
        else if (existingEdges.Length != 1 || existingEdges[0]?["gates"]?.GetValue<int>() != 0)
            throw new InvalidDataException("Conflicting entrance edge");
    }

    private static JsonObject Edge(string level) => new() { ["gates"] = 0, ["level"] = level };
    private static JsonArray To(string level) => [Edge(level)];

    private static JsonObject WithoutMetadata(JsonObject row)
    {
        var copy = row.DeepClone().AsObject();
        foreach (var key in Metadata) copy.Remove(key);
        return copy;
    }

    private static bool SameRow(JsonNode? a, JsonNode? b)
    {
        if (a is JsonObject ao && b is JsonObject bo) return JsonNode.DeepEquals(WithoutMetadata(ao), WithoutMetadata(bo));
        return JsonNode.DeepEquals(a, b);
    }

    private static void AddRow(JsonObject sheet, JsonArray rows, JsonObject row, int group)
    {
        var ids = rows.Select(r => r!["id"]!.GetValue<string>()).ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw new InvalidDataException("Duplicate row IDs");
        var id = row["id"]!.GetValue<string>();
        int index = Array.IndexOf(ids, id);
        if (index >= 0)
        {
            if (!SameRow(rows[index], row)) throw new InvalidDataException("Conflicting row: " + id);
            return;
        }
        var separators = sheet["separators"]?.AsArray() ?? throw new InvalidDataException("CDB sheet has no separators");
        if (group < 0 || group >= separators.Count) throw new InvalidDataException("Missing native group");
        int insertion = group + 1 < separators.Count ? separators[group + 1]!.GetValue<int>() : rows.Count;
        if (insertion < 0 || insertion > rows.Count) throw new InvalidDataException("CDB separator out of range");
        rows.Insert(insertion, row);
        for (int i = group + 1; i < separators.Count; i++) separators[i] = separators[i]!.GetValue<int>() + 1;
    }
}
