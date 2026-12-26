using BiomeFramework.Rooms;

namespace BiomeFramework;

internal static class GeneratedRoomResolver
{
    public static void ResolveAll(
        Biome biome,
        string root,
        Dictionary<string, BiomeText> texts,
        HashSet<string> usedTextIds,
        ValidationReport report,
        List<ResolvedRoom> resolvedRooms,
        Dictionary<string, ResolvedRoom> roomByName,
        Dictionary<string, string[]> roomVariants,
        List<ResolvedGeneratedRoom> generatedRooms)
    {
        foreach (var def in biome.ProceduralRooms)
        {
            string path = "room:" + def.Name;
            string logicalId = biome.RoomPrefix + def.Name;
            if (!RoomGenerationRules.Validate(def.Generation, path, report)) continue;
            var ids = new List<string>(def.Generation.Variants);
            var variants = new List<ResolvedGeneratedRoomVariant>(def.Generation.Variants);
            bool ok = true;
            for (int i = 0; i < def.Generation.Variants && ok; i++)
            {
                string variantName = Biome.VariantRoomName(def.Name, i);
                string variantId = biome.RoomPrefix + variantName;
                if (VariantCollides(variantName, variantId, path, resolvedRooms, roomByName, report)) { ok = false; break; }
                int seed = StableSeeds.Derive(biome.Id, def.Name, i, def.Generation.Salt);
                var generated = ProceduralRoomGenerator.GenerateWithSeed(def.Name, def.Generation, i, seed, report, out _);
                if (generated is null) { ok = false; break; }
                var resolved = ResolveGeneratedVariant(
                    generated.Template, variantName, variantId, $"procedural:{def.Name}#{i}",
                    def.Name, i, seed, GeneratedRoomKind.Procedural, generated.ObjectPlacementRegions,
                    texts, usedTextIds, report, path, resolvedRooms, roomByName);
                if (resolved is null) { ok = false; break; }
                ids.Add(variantId);
                variants.Add(new ResolvedGeneratedRoomVariant(i, variantName, variantId, seed, generated.ObjectPlacementRegions));
            }
            if (ok && ids.Count == def.Generation.Variants)
            {
                roomVariants[logicalId] = [.. ids];
                generatedRooms.Add(new ResolvedGeneratedRoom(def.Name, logicalId, GeneratedRoomKind.Procedural, variants));
            }
        }

        foreach (var def in biome.HybridRooms)
        {
            string path = "room:" + def.Name;
            string logicalId = biome.RoomPrefix + def.Name;
            if (!RoomGenerationRules.Validate(def.Generation, path, report)) continue;
            var baseTemplate = LoadHybridBase(biome, def, root, report);
            if (baseTemplate is null) continue;
            var ids = new List<string>(def.Generation.Variants);
            var variants = new List<ResolvedGeneratedRoomVariant>(def.Generation.Variants);
            bool ok = true;
            for (int i = 0; i < def.Generation.Variants && ok; i++)
            {
                string variantName = Biome.VariantRoomName(def.Name, i);
                string variantId = biome.RoomPrefix + variantName;
                if (VariantCollides(variantName, variantId, path, resolvedRooms, roomByName, report)) { ok = false; break; }
                int seed = StableSeeds.Derive(biome.Id, def.Name, i, def.Generation.Salt);
                var generated = HybridRoomGenerator.GenerateWithSeed(def.Name, baseTemplate, def.Generation, i, seed, report, out _);
                if (generated is null) { ok = false; break; }
                var resolved = ResolveGeneratedVariant(
                    generated.Template, variantName, variantId, $"hybrid:{def.TemplatePath}#{i}",
                    def.Name, i, seed, GeneratedRoomKind.Hybrid, generated.ObjectPlacementRegions,
                    texts, usedTextIds, report, path, resolvedRooms, roomByName);
                if (resolved is null) { ok = false; break; }
                ids.Add(variantId);
                variants.Add(new ResolvedGeneratedRoomVariant(i, variantName, variantId, seed, generated.ObjectPlacementRegions));
            }
            if (ok && ids.Count == def.Generation.Variants)
            {
                roomVariants[logicalId] = [.. ids];
                generatedRooms.Add(new ResolvedGeneratedRoom(def.Name, logicalId, GeneratedRoomKind.Hybrid, variants));
            }
        }
    }

    private static bool VariantCollides(
        string variantName, string variantId, string path,
        List<ResolvedRoom> resolvedRooms, Dictionary<string, ResolvedRoom> roomByName, ValidationReport report)
    {
        if (roomByName.ContainsKey(variantName) || resolvedRooms.Any(r => r.Id == variantId))
        {
            report.Error(ProceduralCodes.VariantLibraryInvalid, path,
                $"Generated variant '{variantName}' ({variantId}) collides with another room id or name; rename the room or reduce its variant count.");
            return true;
        }
        if (resolvedRooms.Count >= 200)
        {
            report.Error(ProceduralCodes.VariantLibraryInvalid, path,
                $"Generated variants exceed the 200 room limit of the drawing plan at '{variantName}' ({variantId}).");
            return true;
        }
        return false;
    }

    private static ResolvedRoom? ResolveGeneratedVariant(
        RoomTemplate template, string variantName, string variantId, string templatePath,
        string logicalName, int index, int seed, GeneratedRoomKind kind, IReadOnlyList<RoomRegion> placementRegions,
        Dictionary<string, BiomeText> texts, HashSet<string> usedTextIds, ValidationReport report, string path,
        List<ResolvedRoom> resolvedRooms, Dictionary<string, ResolvedRoom> roomByName)
    {
        var variantReport = new ValidationReport();
        var resolved = RoomTemplateValidator.Resolve(
            template, variantName, variantId, templatePath, texts, usedTextIds, variantReport, validateWalk: true,
            metadata: new RoomVariantMetadata(index, kind, logicalName, seed, placementRegions));
        if (resolved is null || !variantReport.IsValid)
        {
            report.Error(ProceduralCodes.GeneratedRoomInvalid, path,
                $"Generated variant '{variantName}' ({templatePath}) failed room validation: {ProceduralRoomGenerator.Describe(variantReport) ?? "invalid room"}.");
            foreach (var issue in variantReport.Issues)
                report.Add(issue);
            return null;
        }
        foreach (var issue in variantReport.Issues)
            if (issue.Severity == IssueSeverity.Warning) report.Add(issue);
        resolvedRooms.Add(resolved);
        roomByName[variantName] = resolved;
        return resolved;
    }

    private static RoomTemplate? LoadHybridBase(Biome biome, HybridRoomDefinition def, string root, ValidationReport report)
    {
        string path = "room:" + def.Name;
        if (!PathRules.TryResolveFile(root, def.TemplatePath, out string relativePath, out string fullPath, out string error))
        {
            report.Error(ValidationCodes.RoomUnsafePath, path, $"Room '{def.Name}' hybrid base path '{def.TemplatePath}' is not allowed: {error}.");
            return null;
        }
        if (!File.Exists(fullPath))
        {
            report.Error(ValidationCodes.RoomFileMissing, path, $"Room '{def.Name}' hybrid base file '{relativePath}' was not found under the project root.");
            return null;
        }
        string json;
        try { json = File.ReadAllText(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Error(ValidationCodes.RoomFileMissing, path, $"Room '{def.Name}' hybrid base file '{relativePath}' could not be read: {ex.Message}");
            return null;
        }
        if (!RoomTemplateLoader.TryParse(json, out var template, out string parseError) || template is null)
        {
            report.Error(ValidationCodes.RoomFileInvalid, path, $"Room '{def.Name}' hybrid base ({relativePath}): {parseError}");
            return null;
        }
        return template;
    }
}
