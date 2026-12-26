using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BiomeFramework.Imaging;

namespace BiomeFramework.TileSupport;

internal sealed class TileFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "tiles";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (!biome.HasCustomTiles) return;

        var report = context.Report;
        string root = context.ProjectRoot;
        bool ok = true;
        var roomAliases = GeneratedRoomAliases(biome);

        var declaredNames = new HashSet<string>(StringComparer.Ordinal);
        var rawTileNames = new HashSet<string>(StringComparer.Ordinal);
        var rawMaterialNames = new HashSet<string>(StringComparer.Ordinal);
        var validTiles = new List<NamedTile>();
        var validMaterials = new List<NamedMaterial>();
        var validTileVisuals = new Dictionary<string, TileVisual>(StringComparer.Ordinal);
        var validMaterialVisuals = new Dictionary<string, TileVisual>(StringComparer.Ordinal);

        foreach (var tile in biome.Tiles)
        {
            rawTileNames.Add(tile.Name);
            string issuePath = "tiles:Tile@" + tile.Name;
            bool entryOk = true;
            if (!PathRules.IsIdentifier(tile.Name, 1, 32))
            {
                report.Error(TileValidationCodes.InvalidName, issuePath,
                    $"Tile name '{tile.Name}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
                entryOk = false;
            }
            if (!declaredNames.Add(tile.Name))
            {
                report.Error(TileValidationCodes.DuplicateName, issuePath,
                    $"Tile/material name '{tile.Name}' is defined more than once; tile and material names share one namespace.");
                entryOk = false;
            }
            var definition = tile.Definition;
            var textures = TileRules.Textures(definition);
            if (!ValidateDefinition(report, issuePath, "Tile", definition.Role, definition.Collision, definition.Layer,
                    definition.Size, definition.AutoSelectEdges, textures.Length))
                entryOk = false;
            for (int i = 0; i < textures.Length; i++)
            {
                string label = textures.Length == 1 ? "Tile texture" : i == 0 ? "Tile primary texture" : $"Tile variant {i} texture";
                if (!ValidateTexture(report, root, issuePath, label, textures[i], definition.Size)) entryOk = false;
            }
            if (!entryOk) { ok = false; continue; }
            validTiles.Add(tile);
            validTileVisuals[tile.Name] = TileRules.ToVisual(tile);
        }

        foreach (var material in biome.Materials)
        {
            rawMaterialNames.Add(material.Name);
            string issuePath = "tiles:Material@" + material.Name;
            bool entryOk = true;
            if (!PathRules.IsIdentifier(material.Name, 1, 32))
            {
                report.Error(TileValidationCodes.InvalidName, issuePath,
                    $"Material name '{material.Name}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
                entryOk = false;
            }
            if (!declaredNames.Add(material.Name))
            {
                report.Error(TileValidationCodes.DuplicateName, issuePath,
                    $"Tile/material name '{material.Name}' is defined more than once; tile and material names share one namespace.");
                entryOk = false;
            }
            var definition = material.Material;
            var textures = TileRules.Textures(definition);
            if (!ValidateDefinition(report, issuePath, "Material", definition.Role, definition.Collision, definition.Layer,
                    definition.Size, definition.AutoSelectEdges, textures.Length))
                entryOk = false;
            for (int i = 0; i < textures.Length; i++)
            {
                string label = textures.Length == 1 ? "Material texture" : $"Material texture {i + 1}";
                if (!ValidateTexture(report, root, issuePath, label, textures[i], definition.Size)) entryOk = false;
            }
            if (!entryOk) { ok = false; continue; }
            validMaterials.Add(material);
            validMaterialVisuals[material.Name] = TileRules.ToVisual(material);
        }

        foreach (var assignment in biome.TileAssignments)
        {
            string issuePath = $"tiles:Assignment@{assignment.Room}/{assignment.Target}";
            string kind = assignment.IsMaterial ? "Material" : "Tile";
            bool declared = assignment.IsMaterial
                ? rawMaterialNames.Contains(assignment.Target)
                : rawTileNames.Contains(assignment.Target);
            if (!declared)
            {
                report.Error(TileValidationCodes.UnknownTarget, issuePath,
                    $"{kind} '{assignment.Target}' is not defined; call {(assignment.IsMaterial ? "AddMaterial" : "AddTile")}(\"{assignment.Target}\", ...) before assigning it.");
                ok = false;
                continue;
            }
            TileVisual? visual = assignment.IsMaterial
                ? (validMaterialVisuals.TryGetValue(assignment.Target, out var materialVisual) ? materialVisual : null)
                : (validTileVisuals.TryGetValue(assignment.Target, out var tileVisual) ? tileVisual : null);
            if (visual is null) continue;

            var targetNames = roomAliases.TryGetValue(assignment.Room, out var aliasTargets) ? aliasTargets : [assignment.Room];
            var targetRooms = new List<ResolvedRoom>();
            foreach (string targetName in targetNames)
                if (context.RoomByName.TryGetValue(targetName, out var resolvedTarget)) targetRooms.Add(resolvedTarget);
            if (targetRooms.Count == 0)
            {
                if (!biome.Rooms.Any(r => string.Equals(r.Name, assignment.Room, StringComparison.Ordinal)) &&
                    !biome.IsGeneratedRoom(assignment.Room) &&
                    !context.Rooms.Any(r => string.Equals(r.Name, assignment.Room, StringComparison.Ordinal)))
                {
                    report.Error(TileValidationCodes.UnknownRoom, issuePath,
                        $"Assignment targets room '{assignment.Room}', which is not a defined or resolved room.");
                    ok = false;
                }
                continue;
            }

            if (assignment.Fill)
            {
                if (!assignment.IsMaterial || !TileRules.IsFillableRole(visual.Role))
                {
                    report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                        $"{kind} '{visual.Name}' (role {visual.Role}) cannot be filled by FillRoomMaterial; fills need a Solid, Wall, Ceiling, Platform, Stairs or Ladder material. Use PaintTile or PaintMaterial for decorative layers.");
                    ok = false;
                }
                continue;
            }

            long right = (long)assignment.X + assignment.Width;
            long bottom = (long)assignment.Y + assignment.Height;
            bool assignmentOk = true;
            foreach (var room in targetRooms)
            {
                if (assignment.X < 0 || assignment.Y < 0 || assignment.Width < 1 || assignment.Height < 1 ||
                    right > room.Width || bottom > room.Height)
                {
                    report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                        $"Paint rectangle x={assignment.X}, y={assignment.Y}, width={assignment.Width}, height={assignment.Height} is outside room '{room.Name}' ({room.Width} x {room.Height} cells).");
                    assignmentOk = false;
                    continue;
                }

                int mismatches = 0, firstX = 0, firstY = 0, firstCell = 0;
                for (int y = assignment.Y; y < bottom; y++)
                {
                    for (int x = assignment.X; x < right; x++)
                    {
                        if (TileRules.CellMatchesRole(room, x, y, visual.Role)) continue;
                        if (mismatches == 0)
                        {
                            firstX = x;
                            firstY = y;
                            firstCell = room.Collision[y * room.Width + x];
                        }
                        mismatches++;
                    }
                }
                if (mismatches > 0)
                {
                    int total = assignment.Width * assignment.Height;
                    report.Error(TileValidationCodes.CollisionMismatch, issuePath,
                        $"{kind} '{visual.Name}' has role {visual.Role}, which requires {TileRules.RequiredCellDescription(visual.Role)}; cell ({firstX},{firstY}) in room '{room.Name}' is {TileRules.CellDescription(firstCell)} ({mismatches} of {total} painted cell(s) mismatch). Tile overlays never change collision.");
                    assignmentOk = false;
                }
            }
            if (!assignmentOk) ok = false;
        }

        var mappedRoles = new HashSet<TileRole>();
        foreach (var binding in biome.RoleMaterials)
        {
            string issuePath = $"tiles:RoleMaterial@{binding.Role}";
            if (!Enum.IsDefined(binding.Role))
            {
                report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                    $"Role '{binding.Role}' is not a valid TileRole.");
                ok = false;
                continue;
            }
            if (!mappedRoles.Add(binding.Role))
            {
                report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                    $"Role {binding.Role} is mapped to more than one material.");
                ok = false;
                continue;
            }
            if (!rawMaterialNames.Contains(binding.MaterialName))
            {
                report.Error(TileValidationCodes.UnknownTarget, issuePath,
                    $"Material '{binding.MaterialName}' mapped to role {binding.Role} is not defined; call AddMaterial(\"{binding.MaterialName}\", ...) first.");
                ok = false;
                continue;
            }
            if (!validMaterialVisuals.TryGetValue(binding.MaterialName, out var visual)) continue;
            if (!TileRules.IsFillableRole(binding.Role))
            {
                report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                    $"Role {binding.Role} cannot be mapped to material '{visual.Name}'; only Solid, Wall, Ceiling, Platform, Stairs and Ladder roles can be filled. Use PaintTile or PaintMaterial for decorative layers.");
                ok = false;
                continue;
            }
            if (visual.Role != binding.Role)
            {
                report.Error(TileValidationCodes.InvalidAssignment, issuePath,
                    $"Material '{visual.Name}' has role {visual.Role}, but UseMaterialForRole was called for role {binding.Role}; roles must match the material role exactly.");
                ok = false;
            }
        }

        if (!ok) return;
        var plan = TilePlanner.Build(context.Rooms, validTiles, validMaterials, biome.TileAssignments, biome.RoleMaterials, roomAliases);
        foreach (var roomPlan in plan.Rooms)
        {
            if (roomPlan.Overlays.Count == 0) continue;
            if (!context.RoomByName.TryGetValue(roomPlan.RoomName, out var room)) continue;
            int existing = context.PictureUsage(room);
            int total = existing + roomPlan.Overlays.Count;
            if (total > TileRules.MaxPictureCount)
            {
                report.Error(TileValidationCodes.TooManyPictures, "tiles:Room@" + room.Name,
                    $"Room '{room.Name}' would need {total} plan pictures: {existing} existing or already planned picture(s) (including {room.Indoors.Length} indoor back wall(s)) plus {roomPlan.Overlays.Count} tile overlay picture(s). The plan limit is {TileRules.MaxPictureCount}; remove pictures/indoor boxes or paint fewer cells/layers.");
                continue;
            }
            context.ReservePictures(room, roomPlan.Overlays.Count);
        }
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (!biome.HasCustomTiles) return;

        var tiles = biome.Tiles;
        var materials = biome.Materials;
        var roomAliases = GeneratedRoomAliases(biome);
        var plan = TilePlanner.Build(context.Resolved.Rooms, tiles, materials, biome.TileAssignments, biome.RoleMaterials, roomAliases);

        var textures = new Dictionary<string, PngImage[]>(StringComparer.Ordinal);
        foreach (var tile in tiles)
        {
            var visual = TileRules.ToVisual(tile);
            textures[TileRules.Key(visual)] = LoadTextures(context.Resolved.ProjectRoot, TileRules.Textures(tile.Definition));
        }
        foreach (var material in materials)
        {
            var visual = TileRules.ToVisual(material);
            textures[TileRules.Key(visual)] = LoadTextures(context.Resolved.ProjectRoot, TileRules.Textures(material.Material));
        }

        foreach (var roomPlan in plan.Rooms)
        {
            foreach (var chunk in roomPlan.Overlays)
            {
                byte[] bytes = TileRenderer.Render(chunk, textures);
                context.PutPlanAsset(chunk.FileName, bytes);
                context.AddPlanPicture(roomPlan.RoomName, chunk.FileName,
                    chunk.CellX0 * TileRules.Cell, chunk.CellY0 * TileRules.Cell,
                    chunk.PixelWidth, chunk.PixelHeight,
                    depth: TileRules.PlanDepth(chunk.Layer));
            }
        }

        var metadata = BuildMetadata(plan, biome, roomAliases, context.PicturesFolder);
        context.AddPlanExtension("tiles", metadata);
        context.AddGenerationExtension("tiles", metadata.DeepClone());
    }

    private static Dictionary<string, string[]> GeneratedRoomAliases(Biome biome)
    {
        var aliases = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var def in biome.ProceduralRooms)
        {
            if (def.Generation.Variants <= 0) continue;
            aliases[def.Name] = [.. Enumerable.Range(0, def.Generation.Variants).Select(i => Biome.VariantRoomName(def.Name, i))];
        }
        foreach (var def in biome.HybridRooms)
        {
            if (def.Generation.Variants <= 0) continue;
            aliases[def.Name] = [.. Enumerable.Range(0, def.Generation.Variants).Select(i => Biome.VariantRoomName(def.Name, i))];
        }
        return aliases;
    }

    private static bool ValidateDefinition(
        ValidationReport report, string path, string kind,
        TileRole role, TileCollision collision, TileLayer? layer, int size, bool autoSelectEdges, int textureCount)
    {
        bool ok = true;
        void Fail(string message)
        {
            report.Error(TileValidationCodes.InvalidDefinition, path, $"{kind}: {message}");
            ok = false;
        }

        bool roleDefined = Enum.IsDefined(role);
        if (!roleDefined) Fail($"role '{role}' is not a valid TileRole.");
        if (!Enum.IsDefined(collision)) Fail($"collision '{collision}' is not a valid TileCollision.");
        if (roleDefined)
        {
            var required = TileRules.RequiredCollision(role);
            if (collision != required)
                Fail($"role {role} requires Collision = TileCollision.{required} (got {collision}).");
            if (layer is { } requestedLayer && !Enum.IsDefined(requestedLayer))
            {
                Fail($"layer '{requestedLayer}' is not a valid TileLayer.");
            }
            else
            {
                var effective = TileRules.EffectiveLayer(layer, role);
                if (!TileRules.LayerAllowsRole(effective, role))
                    Fail($"role {role} is not supported on layer {effective}; terrain roles use Terrain, Background uses Background, Foreground uses Foreground, and Decorative may use any layer.");
            }
        }
        if (size is not (24 or 48))
            Fail($"Size must be 24 or 48 pixels (got {size}).");
        if (textureCount < 1)
            Fail("at least one texture is required.");
        if (autoSelectEdges && textureCount < 2)
            Fail("AutoSelectEdges requires at least two textures (a primary plus variants, or multiple material textures).");
        return ok;
    }

    private static bool ValidateTexture(
        ValidationReport report, string root, string path, string label, string? relative, int size)
    {
        void Fail(string message) => report.Error(TileValidationCodes.InvalidTexture, path, $"{label}: {message}");
        if (string.IsNullOrWhiteSpace(relative))
        {
            Fail("texture path is empty.");
            return false;
        }
        if (!PathRules.TryResolveFile(root, relative, out string relativePath, out string fullPath, out string error))
        {
            Fail($"texture path '{relative}' is not allowed: {error}.");
            return false;
        }
        if (!string.Equals(Path.GetExtension(relativePath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            Fail($"texture '{relativePath}' must be a .png file.");
            return false;
        }
        if (!File.Exists(fullPath))
        {
            Fail($"texture file '{relativePath}' was not found under the project root.");
            return false;
        }
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"texture file '{relativePath}' could not be read: {ex.Message}");
            return false;
        }
        try
        {
            var image = PngImage.Decode(bytes);
            if (size is 24 or 48 && (image.Width != size || image.Height != size))
            {
                Fail($"texture '{relativePath}' is {image.Width} x {image.Height}; tile Size {size} requires exactly {size} x {size} pixels.");
                return false;
            }
            return true;
        }
        catch (PngFormatException ex)
        {
            Fail($"texture '{relativePath}' is not a readable PNG: {ex.Message}");
            return false;
        }
    }

    private static PngImage[] LoadTextures(string root, string[] paths)
    {
        var images = new PngImage[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            if (!PathRules.TryResolveFile(root, paths[i], out string relativePath, out string fullPath, out string error))
                throw new InvalidOperationException($"Tile texture path '{paths[i]}' is not allowed: {error}.");
            try
            {
                images[i] = PngImage.Decode(File.ReadAllBytes(fullPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PngFormatException)
            {
                throw new InvalidOperationException($"Tile texture '{relativePath}' could not be read: {ex.Message}");
            }
        }
        return images;
    }

    private static JsonObject BuildMetadata(TilePlan plan, Biome biome, IReadOnlyDictionary<string, string[]> roomAliases, string picturesFolder)
    {
        var tilesObject = new JsonObject();
        foreach (var tile in biome.Tiles)
        {
            var definition = tile.Definition;
            var variants = new JsonArray();
            IReadOnlyList<string> variantList = definition.Variants ?? Array.Empty<string>();
            foreach (string variant in variantList) variants.Add(variant);
            tilesObject[tile.Name] = new JsonObject
            {
                ["texture"] = definition.Texture,
                ["variants"] = variants,
                ["collision"] = TileRules.CollisionName(definition.Collision),
                ["role"] = TileRules.RoleName(definition.Role),
                ["layer"] = TileRules.LayerName(TileRules.EffectiveLayer(definition.Layer, definition.Role)),
                ["size"] = definition.Size,
                ["autoSelectEdges"] = definition.AutoSelectEdges,
                ["renderDepth"] = definition.RenderDepth,
            };
        }

        var materialsObject = new JsonObject();
        foreach (var material in biome.Materials)
        {
            var definition = material.Material;
            var textureList = new JsonArray();
            IReadOnlyList<string> texturePaths = definition.Textures ?? Array.Empty<string>();
            foreach (string texture in texturePaths) textureList.Add(texture);
            materialsObject[material.Name] = new JsonObject
            {
                ["textures"] = textureList,
                ["collision"] = TileRules.CollisionName(definition.Collision),
                ["role"] = TileRules.RoleName(definition.Role),
                ["layer"] = TileRules.LayerName(TileRules.EffectiveLayer(definition.Layer, definition.Role)),
                ["size"] = definition.Size,
                ["autoSelectEdges"] = definition.AutoSelectEdges,
                ["renderDepth"] = definition.RenderDepth,
            };
        }

        var roleMaterials = new JsonObject();
        foreach (var binding in biome.RoleMaterials)
            roleMaterials[TileRules.RoleName(binding.Role)] = binding.MaterialName;

        var roomsObject = new JsonObject();
        foreach (var roomPlan in plan.Rooms)
        {
            var configured = biome.TileAssignments
                .Where(a => TilePlanner.AppliesToRoom(a, roomPlan.RoomName, roomAliases))
                .ToArray();
            if (roomPlan.Overlays.Count == 0 && roomPlan.PaintedCells.Count == 0 && configured.Length == 0) continue;

            var overlays = new JsonArray();
            foreach (var chunk in roomPlan.Overlays)
            {
                overlays.Add(new JsonObject
                {
                    ["file"] = picturesFolder + chunk.FileName,
                    ["layer"] = TileRules.LayerName(chunk.Layer),
                    ["depth"] = TileRules.PlanDepth(chunk.Layer),
                    ["x"] = chunk.CellX0 * TileRules.Cell,
                    ["y"] = chunk.CellY0 * TileRules.Cell,
                    ["width"] = chunk.PixelWidth,
                    ["height"] = chunk.PixelHeight,
                    ["cells"] = chunk.Cells.Count,
                });
            }
            var assignments = new JsonArray();
            foreach (var assignment in configured)
            {
                var assignmentObject = new JsonObject
                {
                    ["kind"] = assignment.Fill ? "fillMaterial" : assignment.IsMaterial ? "paintMaterial" : "paintTile",
                    ["target"] = assignment.Target,
                    ["x"] = assignment.Fill ? 0 : assignment.X,
                    ["y"] = assignment.Fill ? 0 : assignment.Y,
                    ["width"] = assignment.Fill ? 0 : assignment.Width,
                    ["height"] = assignment.Fill ? 0 : assignment.Height,
                };
                if (!string.Equals(assignment.Room, roomPlan.RoomName, StringComparison.Ordinal))
                    assignmentObject["configuredRoom"] = assignment.Room;
                assignments.Add(assignmentObject);
            }
            var paintedCells = new JsonObject();
            foreach (var (name, count) in roomPlan.PaintedCells) paintedCells[name] = count;
            roomsObject[roomPlan.RoomName] = new JsonObject
            {
                ["overlays"] = overlays,
                ["assignments"] = assignments,
                ["paintedCells"] = paintedCells,
            };
        }

        return new JsonObject
        {
            ["schema"] = "bf-tiles/1",
            ["tiles"] = tilesObject,
            ["materials"] = materialsObject,
            ["roleMaterials"] = roleMaterials,
            ["rooms"] = roomsObject,
        };
    }
}

internal static class TileFeatureRegistration
{
#pragma warning disable CA2255 // The shared feature pipeline contract registers features from [ModuleInitializer].
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new TileFeature());
#pragma warning restore CA2255
}
