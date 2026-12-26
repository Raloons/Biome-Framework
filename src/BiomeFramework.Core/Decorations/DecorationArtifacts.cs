using System.Text.Json.Nodes;

namespace BiomeFramework;

internal static class DecorationArtifacts
{
    private const string Schema = "bf-decorations/1";

    public static void Emit(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (!DecorationEngine.HasConfiguration(biome)) return;

        var roomPlans = new Dictionary<string, DecorationRoomPlan>(StringComparer.Ordinal);
        foreach (var room in context.Resolved.Rooms)
        {
            if (!DecorationPlans.TryGet(room, out var plan))
                throw new InvalidOperationException($"Decoration validation state is missing for room '{room.Name}'.");
            roomPlans[room.Name] = plan;
        }

        var assets = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        void AddAsset(BakedDecorationAsset asset)
        {
            if (assets.TryGetValue(asset.FileName, out var existing))
            {
                if (!existing.AsSpan().SequenceEqual(asset.Bytes))
                    throw new InvalidOperationException($"Decoration asset '{asset.FileName}' has conflicting content.");
                return;
            }
            assets[asset.FileName] = asset.Bytes;
        }
        foreach (var room in context.Resolved.Rooms)
            foreach (var placement in roomPlans[room.Name].Placements)
            {
                AddAsset(placement.Main);
                if (placement.Glow is not null) AddAsset(placement.Glow);
            }
        foreach (var (fileName, bytes) in assets) context.PutPlanAsset(fileName, bytes);

        string folder = context.PicturesFolder;
        foreach (var room in context.Resolved.Rooms)
        {
            foreach (var p in roomPlans[room.Name].Placements)
            {
                if (p.Glow is not null)
                {
                    context.AddPlanPicture(room.Name, p.Glow.FileName, p.GlowX, p.GlowY, p.Glow.Width, p.Glow.Height,
                        rate: 1, size: 1, depth: p.GlowDepth ?? p.Depth, alpha: p.GlowAlpha, pulse: p.GlowPulse);
                }
                context.AddPlanPicture(room.Name, p.Main.FileName, p.X, p.Y, p.Main.Width, p.Main.Height,
                    rate: 1, size: p.Size, depth: p.Depth, alpha: p.Alpha, pulse: 0);
            }
        }

        context.AddPlanExtension("decorations", BuildPlanExtension(biome, context.Resolved.Rooms, folder, roomPlans));
        context.AddGenerationExtension("decorations", BuildGenerationExtension(biome, context.Resolved.Rooms, roomPlans, assets.Keys));
    }

    private static JsonObject BuildPlanExtension(Biome biome, IReadOnlyList<ResolvedRoom> resolvedRooms, string folder, Dictionary<string, DecorationRoomPlan> roomPlans)
    {
        var definitions = new JsonObject();
        foreach (var def in biome.Decorations.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            var variants = new JsonArray();
            if (def.Variants is not null)
            {
                foreach (var variant in def.Variants)
                {
                    if (variant is null) continue;
                    variants.Add(new JsonObject { ["file"] = variant.File, ["weight"] = variant.Weight });
                }
            }
            var obj = new JsonObject
            {
                ["kind"] = def.Kind == DecorationRenderKind.Still ? "still" : "animated",
                ["depth"] = def.Depth,
                ["scale"] = def.Scale,
                ["opacity"] = def.Opacity,
                ["rotation"] = DecorationAssetBaker.NormalizeRotation(def.Rotation),
                ["flipX"] = def.FlipX,
                ["flipY"] = def.FlipY,
                ["tint"] = def.Tint,
                ["variants"] = variants,
            };
            if (def.Light is { } light)
            {
                obj["light"] = new JsonObject
                {
                    ["glowFile"] = light.GlowFile,
                    ["alpha"] = light.Alpha,
                    ["pulse"] = light.Pulse,
                    ["radius"] = light.Radius,
                    ["radiusNote"] = "metadata only; plan pictures expose alpha/pulse light curves, not radius",
                    ["texture"] = "picture",
                    ["offsetX"] = light.OffsetX,
                    ["offsetY"] = light.OffsetY,
                    ["depth"] = light.Depth ?? def.Depth,
                };
            }
            definitions[def.Name] = obj;
        }

        var objectTypes = new JsonObject();
        foreach (var type in biome.DecorationObjectTypes.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            string interaction = type.Interaction switch
            {
                DecorationObjectInteraction.Examinable => "examinable",
                DecorationObjectInteraction.MetadataOnly => "metadata",
                _ => "none",
            };
            var obj = new JsonObject
            {
                ["interaction"] = interaction,
                ["nativePlayable"] = DecorationObjectTypes.IsNativePlayable(type.Interaction),
            };
            if (type.TextId is not null) obj["textId"] = type.TextId;
            if (type.Interaction == DecorationObjectInteraction.Examinable)
            {
                obj["xr"] = type.Xr;
                obj["yr"] = type.Yr;
            }
            if (type.Note is not null) obj["note"] = type.Note;
            if (type.Interaction == DecorationObjectInteraction.MetadataOnly)
                obj["runtimeNote"] = DecorationObjectTypes.MetadataOnlyNotice;
            objectTypes[type.Name] = obj;
        }

        var rooms = new JsonObject();
        foreach (var room in resolvedRooms.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            if (!roomPlans.TryGetValue(room.Name, out var plan) || plan.Placements.Count == 0) continue;
            var pictures = new JsonArray();
            foreach (var p in plan.Placements)
            {
                var entry = new JsonObject
                {
                    ["rule"] = p.RuleName,
                    ["explicit"] = p.Explicit,
                    ["decoration"] = p.DefinitionName,
                    ["variant"] = p.VariantIndex,
                    ["source"] = p.SourcePath,
                    ["file"] = folder + p.Main.FileName,
                    ["x"] = p.X,
                    ["y"] = p.Y,
                    ["width"] = p.Main.Width,
                    ["height"] = p.Main.Height,
                    ["size"] = p.Size,
                    ["depth"] = p.Depth,
                    ["alpha"] = p.Alpha,
                    ["rotation"] = p.RotationNormalized,
                    ["flipX"] = p.BakedFlipX,
                    ["flipY"] = p.BakedFlipY,
                    ["tint"] = p.Tint,
                };
                if (p.Glow is not null)
                {
                    entry["light"] = new JsonObject
                    {
                        ["file"] = folder + p.Glow.FileName,
                        ["x"] = p.GlowX,
                        ["y"] = p.GlowY,
                        ["width"] = p.Glow.Width,
                        ["height"] = p.Glow.Height,
                        ["alpha"] = p.GlowAlpha,
                        ["pulse"] = p.GlowPulse,
                        ["radius"] = p.GlowRadius,
                        ["depth"] = p.GlowDepth ?? p.Depth,
                    };
                }
                if (p.ObjectType is not null)
                {
                    entry["objectType"] = p.ObjectType;
                    entry["objectInteraction"] = p.ObjectInteraction switch
                    {
                        DecorationObjectInteraction.Examinable => "examinable",
                        DecorationObjectInteraction.MetadataOnly => "metadata",
                        _ => "none",
                    };
                }
                if (p.Marker is { } marker)
                {
                    entry["marker"] = new JsonObject
                    {
                        ["type"] = "Examinable",
                        ["x"] = marker.X,
                        ["y"] = marker.Y,
                        ["customId"] = marker.CustomId,
                        ["xr"] = DecorationFormat.Coordinate(marker.Xr),
                        ["yr"] = DecorationFormat.Coordinate(marker.Yr),
                    };
                }
                pictures.Add(entry);
            }
            rooms[room.Name] = new JsonObject { ["pictures"] = pictures };
        }

        return new JsonObject
        {
            ["schema"] = Schema,
            ["note"] = "Visual decorations are emitted as standard plan pictures; rotation, mirroring and tint are baked into PNG assets at build time, while scale/opacity map to plan size/alpha. " +
                       "Only Examinable object types emit native room markers. Metadata-only object types require an external runtime mod. Light radius and tint colour metadata have no separate runtime binding.",
            ["definitions"] = definitions,
            ["objectTypes"] = objectTypes,
            ["rooms"] = rooms,
        };
    }

    private static JsonObject BuildGenerationExtension(
        Biome biome, IReadOnlyList<ResolvedRoom> resolvedRooms, Dictionary<string, DecorationRoomPlan> roomPlans, IEnumerable<string> assetNames)
    {
        var rooms = new JsonObject();
        var markers = new JsonArray();
        var metadataOnly = new SortedSet<string>(StringComparer.Ordinal);
        int totalDecorations = 0, totalPictures = 0, examinableCount = 0;
        foreach (var room in resolvedRooms.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            if (!roomPlans.TryGetValue(room.Name, out var plan) || plan.Placements.Count == 0) continue;
            int pictures = 0, roomMarkers = 0;
            foreach (var p in plan.Placements)
            {
                pictures += p.Glow is null ? 1 : 2;
                if (p.ObjectInteraction == DecorationObjectInteraction.MetadataOnly && p.ObjectType is not null)
                    metadataOnly.Add(p.ObjectType);
                if (p.Marker is { } marker)
                {
                    roomMarkers++;
                    markers.Add(new JsonObject
                    {
                        ["room"] = room.Name,
                        ["x"] = marker.X,
                        ["y"] = marker.Y,
                        ["customId"] = marker.CustomId,
                    });
                }
            }
            totalDecorations += plan.Placements.Count;
            totalPictures += pictures;
            examinableCount += roomMarkers;
            rooms[room.Name] = new JsonObject
            {
                ["decorations"] = plan.Placements.Count,
                ["pictures"] = pictures,
                ["examinableMarkers"] = roomMarkers,
            };
        }

        var bakedAssets = new JsonArray();
        foreach (string name in assetNames.OrderBy(n => n, StringComparer.Ordinal)) bakedAssets.Add(name);

        var metadataOnlyNames = new JsonArray();
        foreach (string name in metadataOnly) metadataOnlyNames.Add(name);

        var limitations = new JsonArray
        {
            "Offline plan metadata only; no native gameplay verification is implied.",
            "Animated decorations are rejected by this feature; use Biome.AddMoving and Biome.PlaceMoving for animated sprites.",
            "Breakable decoration and pressure-plate interactions are not part of this decoration API.",
            "Light radius is metadata only; pulse/alpha use the existing plan picture light curve.",
            "MetadataOnly object types emit no marker and need an external runtime mod.",
        };

        return new JsonObject
        {
            ["schema"] = Schema,
            ["note"] = "Decorations contribute standard plan pictures and (for Examinable) validated room markers. Metadata-only objects are not native-playable without an external runtime mod.",
            ["definitions"] = new JsonArray([.. biome.Decorations.Select(d => (JsonNode?)JsonValue.Create(d.Name)).OrderBy(n => n?.GetValue<string>(), StringComparer.Ordinal)]),
            ["bakedAssets"] = bakedAssets,
            ["totalDecorations"] = totalDecorations,
            ["totalPictures"] = totalPictures,
            ["examinableMarkers"] = markers,
            ["examinableMarkerCount"] = examinableCount,
            ["metadataOnlyObjects"] = metadataOnlyNames,
            ["rooms"] = rooms,
            ["limitations"] = limitations,
        };
    }
}
