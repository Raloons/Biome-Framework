using System.Globalization;
using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework;

/// <summary>
/// Procedural and hybrid room authoring API. Generated rooms are logical rooms in pools/ways; each
/// emits a deterministic library of valid room variants at validation/build time. Variant 0 keeps
/// the logical room id and extra variants use the <c>__v&lt;index&gt;</c> suffix.
/// </summary>
public sealed partial class Biome
{
    private readonly List<ProceduralRoomDefinition> proceduralRooms = [];
    private readonly List<HybridRoomDefinition> hybridRooms = [];

    public IReadOnlyList<ProceduralRoomDefinition> ProceduralRooms => proceduralRooms;
    public IReadOnlyList<HybridRoomDefinition> HybridRooms => hybridRooms;

    /// <summary>
    /// Adds a procedural room with deterministic rules. The logical name is used in pools/ways;
    /// <paramref name="generation"/> defaults to a complete valid rule when omitted.
    /// </summary>
    public Biome AddProceduralRoom(string name, RoomGeneration? generation = null)
    {
        ValidateGeneratedRoomName(name);
        proceduralRooms.Add(new ProceduralRoomDefinition(name, generation ?? new RoomGeneration()));
        return this;
    }

    /// <summary>
    /// Adds a hybrid room: an authored base template JSON at <paramref name="templatePath"/> plus
    /// masks/regions where deterministic generated geometry may vary. Authored cells are immutable.
    /// </summary>
    public Biome AddHybridRoom(string name, string templatePath, HybridRoomGeneration? generation = null)
    {
        ValidateGeneratedRoomName(name);
        if (string.IsNullOrWhiteSpace(templatePath))
            throw new ArgumentException("Room template path is required.", nameof(templatePath));
        hybridRooms.Add(new HybridRoomDefinition(name, templatePath, generation ?? new HybridRoomGeneration()));
        return this;
    }

    private void ValidateGeneratedRoomName(string name)
    {
        if (!PathRules.IsIdentifier(name, 1, 32))
            throw new ArgumentException($"Invalid room name '{name}': use 1-32 letters, digits or '_', starting with a letter.", nameof(name));
        if (rooms.Any(r => r.Name == name) || proceduralRooms.Any(r => r.Name == name) || hybridRooms.Any(r => r.Name == name))
            throw new ArgumentException($"A room named '{name}' is already defined.", nameof(name));
    }

    public bool IsGeneratedRoom(string name) =>
        proceduralRooms.Any(p => p.Name == name) || hybridRooms.Any(h => h.Name == name);

    public static string VariantRoomName(string logicalName, int variantIndex) =>
        variantIndex == 0 ? logicalName : $"{logicalName}__v{variantIndex.ToString(CultureInfo.InvariantCulture)}";

    public IReadOnlyList<string> VariantRoomIds(string name)
    {
        int count = VariantCount(name, out bool generated);
        return generated
            ? [.. Enumerable.Range(0, count).Select(i => RoomPrefix + VariantRoomName(name, i))]
            : [RoomPrefix + name];
    }

    private int VariantCount(string name, out bool generated)
    {
        var procedural = proceduralRooms.FirstOrDefault(p => p.Name == name);
        if (procedural is not null) { generated = true; return Math.Max(0, procedural.Generation.Variants); }
        var hybrid = hybridRooms.FirstOrDefault(h => h.Name == name);
        if (hybrid is not null) { generated = true; return Math.Max(0, hybrid.Generation.Variants); }
        if (rooms.Any(r => r.Name == name)) { generated = false; return 1; }
        throw new ArgumentException($"Room '{name}' is not defined in biome '{Id}'.", nameof(name));
    }

    /// <summary>
    /// Deterministic run selection including variant row ids: identical to what the exported
    /// Playable module builds from the same seed and embedded room-variants map. Logical selection
    /// stays available from <see cref="Select(int)"/>.
    /// </summary>
    public SelectionPlan SelectWithVariants(int seed) =>
        GraphPlanBuilder.BuildWithVariants(BuildWayTable(), seed, RoomPrefix, BuildVariantMap());

    internal RoomVariants BuildVariantMap()
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var def in proceduralRooms)
        {
            if (def.Generation.Variants <= 0) continue;
            map[RoomPrefix + def.Name] = [.. Enumerable.Range(0, def.Generation.Variants).Select(i => RoomPrefix + VariantRoomName(def.Name, i))];
        }
        foreach (var def in hybridRooms)
        {
            if (def.Generation.Variants <= 0) continue;
            map[RoomPrefix + def.Name] = [.. Enumerable.Range(0, def.Generation.Variants).Select(i => RoomPrefix + VariantRoomName(def.Name, i))];
        }
        return new RoomVariants(map);
    }

    /// <summary>
    /// Offline seed/variant preview for a procedural room. Throws when the room is not procedural
    /// or generation fails; use <see cref="TryPreviewRoom"/> for the bounded result and report.
    /// </summary>
    public RoomTemplate PreviewProceduralRoom(string name, int variantIndex = 0)
    {
        var definition = proceduralRooms.FirstOrDefault(p => p.Name == name)
            ?? throw new ArgumentException($"Room '{name}' is not a procedural room in biome '{Id}'.", nameof(name));
        var outcome = ProceduralRoomGenerator.Generate(Id, name, definition.Generation, variantIndex);
        if (!outcome.Success || outcome.Result is null)
            throw new InvalidOperationException($"Could not preview procedural room '{name}' variant {variantIndex}:\n{outcome.Report.Format()}");
        return outcome.Result.Template;
    }

    public RoomTemplate PreviewHybridRoom(string name, int variantIndex, string projectRoot)
    {
        var outcome = TryPreviewRoom(name, variantIndex, projectRoot);
        if (!outcome.Success || outcome.Result is null)
        {
            if (outcome.Report.Issues.Any(i => i.Code == ProceduralCodes.PreviewTargetInvalid))
                throw new ArgumentException(outcome.Report.Issues.First(i => i.Code == ProceduralCodes.PreviewTargetInvalid).Message, nameof(name));
            throw new InvalidOperationException($"Could not preview hybrid room '{name}' variant {variantIndex}:\n{outcome.Report.Format()}");
        }
        return outcome.Result.Template;
    }

    public ProceduralGenerationOutcome TryPreviewRoom(string name, int variantIndex = 0, string? projectRoot = null)
    {
        var procedural = proceduralRooms.FirstOrDefault(p => p.Name == name);
        if (procedural is not null)
            return ProceduralRoomGenerator.Generate(Id, name, procedural.Generation, variantIndex);

        var hybrid = hybridRooms.FirstOrDefault(h => h.Name == name);
        if (hybrid is null)
            return PreviewFailure(name, $"Room '{name}' is not a procedural or hybrid room in biome '{Id}'.");
        if (string.IsNullOrWhiteSpace(projectRoot))
            return PreviewFailure(name, $"Previewing hybrid room '{name}' requires the project root (the base template is '{hybrid.TemplatePath}').");

        var report = new ValidationReport();
        if (!PathRules.TryResolveFile(projectRoot, hybrid.TemplatePath, out string relative, out string fullPath, out string error))
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, "room:" + name, $"Hybrid base template path '{hybrid.TemplatePath}' is not allowed: {error}.");
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        }
        if (!File.Exists(fullPath))
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, "room:" + name, $"Hybrid base template file '{relative}' was not found under the project root.");
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        }
        string json;
        try { json = File.ReadAllText(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, "room:" + name, $"Hybrid base template file '{relative}' could not be read: {ex.Message}");
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        }
        if (!RoomTemplateLoader.TryParse(json, out var template, out string parseError) || template is null)
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, "room:" + name, $"Room '{name}' hybrid base ({relative}): {parseError}");
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        }
        return HybridRoomGenerator.Generate(Id, name, template, hybrid.Generation, variantIndex);
    }

    /// <summary>
    /// Preview any generated room as a <see cref="RoomTemplate"/>. Throws <see cref="ArgumentException"/>
    /// for unknown rooms or missing hybrid project root and <see cref="InvalidOperationException"/> on generation failure.
    /// </summary>
    public RoomTemplate PreviewRoom(string name, int variantIndex = 0, string? projectRoot = null)
    {
        var outcome = TryPreviewRoom(name, variantIndex, projectRoot);
        if (!outcome.Success || outcome.Result is null)
        {
            var target = outcome.Report.Issues.FirstOrDefault(i => i.Code == ProceduralCodes.PreviewTargetInvalid);
            if (target is not null) throw new ArgumentException(target.Message, nameof(name));
            throw new InvalidOperationException($"Could not preview room '{name}' variant {variantIndex}:\n{outcome.Report.Format()}");
        }
        return outcome.Result.Template;
    }

    public string PreviewRoomJson(string name, int variantIndex = 0, string? projectRoot = null) =>
        RoomTemplateLoader.Serialize(PreviewRoom(name, variantIndex, projectRoot));

    private static ProceduralGenerationOutcome PreviewFailure(string name, string message)
    {
        var report = new ValidationReport();
        report.Error(ProceduralCodes.PreviewTargetInvalid, "room:" + name, message);
        return new ProceduralGenerationOutcome(false, null, report, 0, 0);
    }
}
