using System.Globalization;
using System.Runtime.CompilerServices;
using BiomeFramework.Imaging;

namespace BiomeFramework;

internal sealed record EmittedExaminable(int X, int Y, string CustomId, double Xr, double Yr);

internal sealed class PlannedDecoration
{
    public required string RoomName { get; init; }
    public required string RuleName { get; init; }
    public required bool Explicit { get; init; }
    public required string DefinitionName { get; init; }
    public required int VariantIndex { get; init; }
    public required string SourcePath { get; init; }
    public required BakedDecorationAsset Main { get; init; }
    public required BakedDecorationAsset? Glow { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required double Size { get; init; }
    public required double Alpha { get; init; }
    public required string Depth { get; init; }
    public required double RotationNormalized { get; init; }
    public required bool BakedFlipX { get; init; }
    public required bool BakedFlipY { get; init; }
    public required string? Tint { get; init; }
    public required int GlowX { get; init; }
    public required int GlowY { get; init; }
    public required string? GlowDepth { get; init; }
    public required double GlowAlpha { get; init; }
    public required double GlowPulse { get; init; }
    public required double GlowRadius { get; init; }
    public required string? ObjectType { get; init; }
    public required DecorationObjectInteraction ObjectInteraction { get; init; }
    public required EmittedExaminable? Marker { get; init; }
}

internal sealed class DecorationRoomPlan
{
    public List<PlannedDecoration> Placements { get; } = [];
}

internal static class DecorationPlans
{
    private static readonly ConditionalWeakTable<ResolvedRoom, DecorationRoomPlan> Table = new();

    public static void Set(ResolvedRoom room, DecorationRoomPlan plan) => Table.AddOrUpdate(room, plan);

    public static bool TryGet(ResolvedRoom room, out DecorationRoomPlan plan) => Table.TryGetValue(room, out plan!);
}

internal static class DecorationEngine
{
    public static bool HasConfiguration(Biome biome) =>
        biome.Decorations.Count > 0 || biome.DecorationRules.Count > 0 || biome.DecorationPlacements.Count > 0 ||
        biome.DecorationObjectTypes.Count > 0 || biome.DecorationRegions.Count > 0;

    public static void Validate(BiomeValidationContext context)
    {
        if (!HasConfiguration(context.Biome)) return;
        new DecorationRun(context).Execute();
    }
}

internal sealed class DecorationRun
{
    private sealed record RuleCandidate(
        int Index,
        ulong Priority,
        DecorationSite Site,
        BakedDecorationAsset Baked,
        int VariantIndex,
        bool FlipX,
        bool FlipY,
        DecorationPlacementGeometry Geometry,
        EmittedExaminable? Marker);

    private readonly Biome biome;
    private readonly BiomeValidationContext context;
    private readonly ValidationReport report;
    private readonly string projectRoot;
    private readonly HashSet<string> authoredRoomNames;
    private readonly HashSet<string> knownRoomNames;
    private readonly Dictionary<string, ResolvedRoom> roomsByName;

    private readonly Dictionary<string, DecorationLoadedDefinition> loaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DecorationObjectType> validObjects = new(StringComparer.Ordinal);
    private readonly List<DecorationRegionDefinition> validRegions = [];
    private readonly HashSet<string> definedRegionNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DecorationRule> validRules = new(StringComparer.Ordinal);

    private readonly Dictionary<string, DecorationRoomPlan> plans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> pictureUsage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(int X, int Y)>> reachableByRoom = new(StringComparer.Ordinal);
    private readonly HashSet<string> metadataUsed = new(StringComparer.Ordinal);
    private readonly HashSet<string> emittedTextIds = new(StringComparer.Ordinal);

    public DecorationRun(BiomeValidationContext context)
    {
        this.context = context;
        biome = context.Biome;
        report = context.Report;
        projectRoot = context.ProjectRoot;
        authoredRoomNames = new HashSet<string>(biome.Rooms.Select(r => r.Name), StringComparer.Ordinal);
        knownRoomNames = new HashSet<string>(authoredRoomNames, StringComparer.Ordinal);
        foreach (var def in biome.ProceduralRooms) knownRoomNames.Add(def.Name);
        foreach (var def in biome.HybridRooms) knownRoomNames.Add(def.Name);
        foreach (var room in context.Rooms) knownRoomNames.Add(room.Name);
        roomsByName = new Dictionary<string, ResolvedRoom>(context.RoomByName, StringComparer.Ordinal);
    }

    private void Error(string code, string path, string message) => report.Error(code, path, message);
    private void Warning(string code, string path, string message) => report.Warning(code, path, message);

    public void Execute()
    {
        ValidateDefinitions();
        ValidateObjectTypes();
        ValidateRegions();
        ValidateRules();

        foreach (var room in context.Rooms)
        {
            plans[room.Name] = new DecorationRoomPlan();
            pictureUsage[room.Name] = context.PictureUsage(room);
        }

        ResolveExplicitPlacements();
        ResolveRules();
        PruneStaleTextWarnings();

        foreach (var room in context.Rooms)
        {
            int added = 0;
            foreach (var placement in plans[room.Name].Placements)
                added += placement.Glow is null ? 1 : 2;
            context.ReservePictures(room, added);
        }

        foreach (string name in metadataUsed.OrderBy(n => n, StringComparer.Ordinal))
            Warning(DecorationCodes.MetadataOnlyObject, "object:" + name,
                $"Object type '{name}' is metadata-only: placements referencing it are recorded in plan extensions but emit no native marker. " +
                "It is not native-playable without your own runtime mod implementing it.");

        foreach (var room in context.Rooms) DecorationPlans.Set(room, plans[room.Name]);
    }


    private void ValidateDefinitions()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in biome.Decorations)
        {
            if (def is null) continue;
            string path = "decoration:" + def.Name;
            bool ok = true;
            if (!PathRules.IsIdentifier(def.Name, 1, 48, allowHyphen: true))
            {
                Error(DecorationCodes.DefinitionInvalid, path,
                    $"Decoration name '{def.Name}' is invalid: use 1-48 letters, digits, '_' or '-', starting with a letter.");
                ok = false;
            }
            if (!seen.Add(def.Name))
            {
                Error(DecorationCodes.DefinitionInvalid, path, $"Decoration '{def.Name}' is defined more than once.");
                continue;
            }
            if (def.Kind != DecorationRenderKind.Still)
            {
                if (def.Kind == DecorationRenderKind.Animated)
                    Error(DecorationCodes.DefinitionInvalid, path,
                        $"Decoration '{def.Name}' uses Kind=Animated, which the decoration artifact pipeline cannot emit (plan contributions support still pictures only). " +
                        "Define an animated strip with Biome.AddMoving(name, file, frameWidth, frameHeight, steps, across, perSecond) and place it with Biome.PlaceMoving(room, name, x, y).");
                else
                    Error(DecorationCodes.DefinitionInvalid, path, $"Decoration '{def.Name}' has unknown Kind value {(int)def.Kind}.");
                ok = false;
            }

            bool rotationFinite = double.IsFinite(def.Rotation);
            double rotation = 0;
            if (!rotationFinite)
            {
                Error(DecorationCodes.TransformInvalid, path, $"Decoration '{def.Name}' Rotation must be finite (got {def.Rotation}).");
                ok = false;
            }
            else
            {
                rotation = DecorationAssetBaker.NormalizeRotation(def.Rotation);
            }
            if (!double.IsFinite(def.Scale) || def.Scale <= 0 || def.Scale > 16)
            {
                Error(DecorationCodes.TransformInvalid, path, $"Decoration '{def.Name}' Scale must be greater than 0 and at most 16 (got {def.Scale}).");
                ok = false;
            }
            if (!double.IsFinite(def.Opacity) || def.Opacity <= 0 || def.Opacity > 1)
            {
                Error(DecorationCodes.TransformInvalid, path, $"Decoration '{def.Name}' Opacity must be greater than 0 and at most 1 (got {def.Opacity}).");
                ok = false;
            }
            Rgb? tint = null;
            if (def.Tint is not null)
            {
                try
                {
                    tint = Rgb.FromHex(def.Tint);
                }
                catch (FormatException)
                {
                    Error(DecorationCodes.TransformInvalid, path, $"Decoration '{def.Name}' Tint '{def.Tint}' is not a #RRGGBB colour.");
                    ok = false;
                }
            }
            string depth = def.Depth ?? "";
            if (!DecorationGeometry.Depths.Contains(depth, StringComparer.Ordinal))
            {
                Error(DecorationCodes.TransformInvalid, path, $"Decoration '{def.Name}' Depth '{depth}' is invalid; use back, room, over or front.");
                ok = false;
            }

            LoadedDecorationPng? glow = null;
            if (def.Light is { } light)
            {
                string lightPath = path + "/light";
                if (!double.IsFinite(light.Alpha) || light.Alpha <= 0 || light.Alpha > 1)
                {
                    Error(DecorationCodes.TransformInvalid, lightPath, $"Decoration '{def.Name}' light Alpha must be greater than 0 and at most 1 (got {light.Alpha}).");
                    ok = false;
                }
                if (!double.IsFinite(light.Pulse) || light.Pulse < 0 || light.Pulse >= 1)
                {
                    Error(DecorationCodes.TransformInvalid, lightPath, $"Decoration '{def.Name}' light Pulse must be 0 or greater and below 1 (got {light.Pulse}).");
                    ok = false;
                }
                if (!double.IsFinite(light.Radius) || light.Radius < 0 || light.Radius > 4096)
                {
                    Error(DecorationCodes.TransformInvalid, lightPath, $"Decoration '{def.Name}' light Radius is metadata only but must be finite and within 0..4096 (got {light.Radius}).");
                    ok = false;
                }
                if (Math.Abs(light.OffsetX) > 2048 || Math.Abs(light.OffsetY) > 2048)
                {
                    Error(DecorationCodes.TransformInvalid, lightPath, $"Decoration '{def.Name}' light offsets must be within -2048..2048.");
                    ok = false;
                }
                if (light.Depth is not null && !DecorationGeometry.Depths.Contains(light.Depth, StringComparer.Ordinal))
                {
                    Error(DecorationCodes.TransformInvalid, lightPath, $"Decoration '{def.Name}' light Depth '{light.Depth}' is invalid; use back, room, over or front.");
                    ok = false;
                }
                glow = LoadPng(light.GlowFile, lightPath, "Decoration glow");
                if (glow is null) ok = false;
                else if (glow.Image.Width > 2048 || glow.Image.Height > 2048)
                {
                    Error(DecorationCodes.AssetInvalid, lightPath,
                        $"Decoration '{def.Name}' glow '{glow.SourcePath}' is {glow.Image.Width} x {glow.Image.Height}; the limit is 2048 x 2048.");
                    ok = false;
                    glow = null;
                }
            }

            var variants = new List<LoadedDecorationPng>();
            if (def.Variants is null || def.Variants.Count == 0)
            {
                Error(DecorationCodes.AssetInvalid, path, $"Decoration '{def.Name}' needs at least one PNG variant.");
                ok = false;
            }
            else if (def.Variants.Count > 64)
            {
                Error(DecorationCodes.AssetInvalid, path, $"Decoration '{def.Name}' has {def.Variants.Count} variants; at most 64 are supported.");
                ok = false;
            }
            else
            {
                for (int i = 0; i < def.Variants.Count; i++)
                {
                    var variant = def.Variants[i];
                    string variantPath = path + "/variant" + i;
                    if (variant is null)
                    {
                        Error(DecorationCodes.AssetInvalid, variantPath, $"Decoration '{def.Name}' variant {i} is null.");
                        ok = false;
                        continue;
                    }
                    if (!double.IsFinite(variant.Weight) || variant.Weight <= 0 || variant.Weight > 1_000_000)
                    {
                        Error(DecorationCodes.AssetInvalid, variantPath,
                            $"Decoration '{def.Name}' variant {i} weight must be finite, greater than 0 and at most 1,000,000 (got {variant.Weight}).");
                        ok = false;
                    }
                    var png = LoadPng(variant.File, variantPath, $"Decoration '{def.Name}' variant");
                    if (png is null)
                    {
                        ok = false;
                        continue;
                    }
                    if (png.Image.Width > 2048 || png.Image.Height > 2048)
                    {
                        Error(DecorationCodes.AssetInvalid, variantPath,
                            $"Decoration '{def.Name}' variant '{png.SourcePath}' is {png.Image.Width} x {png.Image.Height}; the limit is 2048 x 2048.");
                        ok = false;
                        continue;
                    }
                    if (rotationFinite)
                    {
                        var (ow, oh) = DecorationAssetBaker.OutputSize(png.Image.Width, png.Image.Height, rotation);
                        if (ow > 2048 || oh > 2048)
                        {
                            Error(DecorationCodes.AssetInvalid, variantPath,
                                $"Decoration '{def.Name}' variant '{png.SourcePath}' becomes {ow} x {oh} after {rotation:0.###} degree rotation; the plan picture limit is 2048 x 2048.");
                            ok = false;
                            continue;
                        }
                    }
                    variants.Add(png);
                }
            }

            if (!ok) continue;
            loaded.Add(def.Name, new DecorationLoadedDefinition
            {
                Definition = def,
                Variants = variants,
                RotationNormalized = rotation,
                Tint = tint,
                GlowAsset = glow is null ? null : DecorationAssetBaker.Bake(glow, 0, false, false, null),
            });
        }
    }

    private LoadedDecorationPng? LoadPng(string? relative, string issuePath, string what)
    {
        if (string.IsNullOrWhiteSpace(relative))
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} path is empty.");
            return null;
        }
        if (!PathRules.TryResolveFile(projectRoot, relative, out string relativePath, out string fullPath, out string error))
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} path '{relative}' is not allowed: {error}.");
            return null;
        }
        if (!string.Equals(Path.GetExtension(relativePath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} '{relativePath}' must be a .png file.");
            return null;
        }
        if (!File.Exists(fullPath))
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} file '{relativePath}' was not found under the project root.");
            return null;
        }
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} file '{relativePath}' could not be read: {ex.Message}");
            return null;
        }
        try
        {
            var image = PngImage.Decode(bytes);
            return new LoadedDecorationPng { SourcePath = relativePath, Bytes = bytes, Image = image };
        }
        catch (PngFormatException ex)
        {
            Error(DecorationCodes.AssetInvalid, issuePath, $"{what} '{relativePath}' is not a readable PNG: {ex.Message}.");
            return null;
        }
    }

    private void ValidateObjectTypes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in biome.DecorationObjectTypes)
        {
            if (type is null) continue;
            string path = "object:" + type.Name;
            bool ok = true;
            if (!PathRules.IsIdentifier(type.Name, 1, 48, allowDot: true, allowHyphen: true))
            {
                Error(DecorationCodes.ObjectTypeInvalid, path,
                    $"Object type name '{type.Name}' is invalid: use 1-48 letters, digits, '_', '.' or '-', starting with a letter.");
                ok = false;
            }
            if (!seen.Add(type.Name))
            {
                Error(DecorationCodes.ObjectTypeInvalid, path, $"Object type '{type.Name}' is defined more than once.");
                continue;
            }
            if (!Enum.IsDefined(typeof(DecorationObjectInteraction), type.Interaction))
            {
                Error(DecorationCodes.ObjectTypeInvalid, path, $"Object type '{type.Name}' has unknown interaction value {(int)type.Interaction}.");
                ok = false;
            }
            else if (type.Interaction == DecorationObjectInteraction.Examinable)
            {
                if (string.IsNullOrWhiteSpace(type.TextId))
                {
                    Error(DecorationCodes.ObjectTypeInvalid, path,
                        $"Examinable object type '{type.Name}' needs a TextId matching an existing Biome.AddText entry.");
                    ok = false;
                }
                else if (!biome.Texts.Any(t => t.Id == type.TextId))
                {
                    Error(DecorationCodes.ObjectTypeInvalid, path,
                        $"Examinable object type '{type.Name}' references text '{type.TextId}', which is not defined; call Biome.AddText(\"{type.TextId}\", ...).");
                    ok = false;
                }
                if (!double.IsFinite(type.Xr) || Math.Abs(type.Xr) > 1000)
                {
                    Error(DecorationCodes.ObjectTypeInvalid, path, $"Examinable object type '{type.Name}' Xr must be finite and within -1000..1000 (got {type.Xr}).");
                    ok = false;
                }
                if (!double.IsFinite(type.Yr) || Math.Abs(type.Yr) > 1000)
                {
                    Error(DecorationCodes.ObjectTypeInvalid, path, $"Examinable object type '{type.Name}' Yr must be finite and within -1000..1000 (got {type.Yr}).");
                    ok = false;
                }
            }
            else if (type.TextId is not null)
            {
                Error(DecorationCodes.ObjectTypeInvalid, path,
                    $"Object type '{type.Name}' has TextId '{type.TextId}' but TextId is only valid for Examinable object types.");
                ok = false;
            }
            if (type.Note is { } note && (note.Length > 240 || note.Any(char.IsControl)))
            {
                Error(DecorationCodes.ObjectTypeInvalid, path, $"Object type '{type.Name}' Note must be at most 240 printable characters.");
                ok = false;
            }
            if (ok) validObjects[type.Name] = type;
        }
    }

    private void ValidateRegions()
    {
        var seen = new HashSet<(string Name, string Room)>();
        foreach (var region in biome.DecorationRegions)
        {
            if (region is null) continue;
            string path = "region:" + region.Name;
            bool ok = true;
            if (!PathRules.IsIdentifier(region.Name, 1, 48, allowHyphen: true))
            {
                Error(DecorationCodes.RegionInvalid, path,
                    $"Decoration region name '{region.Name}' is invalid: use 1-48 letters, digits, '_' or '-', starting with a letter.");
                ok = false;
            }
            else if (DecorationGeometry.IsBuiltInRegion(region.Name))
            {
                Error(DecorationCodes.RegionInvalid, path,
                    $"Decoration region '{region.Name}' conflicts with a built-in geometry region name ({string.Join(", ", DecorationGeometry.BuiltInRegions)}).");
                ok = false;
            }
            if (!seen.Add((region.Name, region.Room)))
            {
                Error(DecorationCodes.RegionInvalid, path, $"Decoration region '{region.Name}' is defined more than once for room '{region.Room}'.");
                continue;
            }
            if (!knownRoomNames.Contains(region.Room))
            {
                Error(DecorationCodes.RegionInvalid, path, $"Decoration region '{region.Name}' refers to room '{region.Room}', which is not defined.");
                ok = false;
            }
            var regionRooms = new List<ResolvedRoom>();
            if (roomsByName.TryGetValue(region.Room, out var exactRoom)) regionRooms.Add(exactRoom);
            if (biome.IsGeneratedRoom(region.Room))
            {
                foreach (var variant in context.Rooms)
                    if (variant.LogicalRoomName == region.Room && !regionRooms.Any(r => r.Name == variant.Name))
                        regionRooms.Add(variant);
            }
            if (ok)
            {
                foreach (var room in regionRooms)
                {
                    if (region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 ||
                        region.X + region.Width > room.Width || region.Y + region.Height > room.Height)
                    {
                        Error(DecorationCodes.RegionInvalid, path,
                            $"Decoration region '{region.Name}' rectangle ({region.X},{region.Y}) {region.Width} x {region.Height} is outside room '{room.Name}' ({room.Width} x {room.Height} cells).");
                        ok = false;
                        break;
                    }
                }
            }
            if (ok)
            {
                definedRegionNames.Add(region.Name);
                foreach (var room in regionRooms)
                    validRegions.Add(region with { Room = room.Name });
            }
        }
    }

    private void ValidateRules()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var builtIn = new HashSet<string>(DecorationGeometry.BuiltInRegions, StringComparer.Ordinal);
        foreach (var rule in biome.DecorationRules)
        {
            if (rule is null) continue;
            string path = "rule:" + rule.Name;
            bool ok = true;
            bool nameValid = PathRules.IsIdentifier(rule.Name, 1, 48, allowDot: true, allowHyphen: true);
            if (!nameValid)
            {
                Error(DecorationCodes.RuleInvalid, path,
                    $"Rule name '{rule.Name}' is invalid: use 1-48 letters, digits, '_', '.' or '-', starting with a letter.");
                ok = false;
            }
            if (!seen.Add(rule.Name))
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' is defined more than once.");
                continue;
            }
            bool definitionKnown = biome.Decorations.Any(d => d.Name == rule.Decoration);
            if (!definitionKnown)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' refers to decoration '{rule.Decoration}', which is not defined.");
                ok = false;
            }
            else if (!loaded.ContainsKey(rule.Decoration))
            {
                ok = false;
            }

            bool ValidateRoomList(IReadOnlyList<string>? list, string label)
            {
                if (list is null) return true;
                bool listOk = true;
                var listSeen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string roomName in list)
                {
                    if (!knownRoomNames.Contains(roomName))
                    {
                        Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' {label} refers to room '{roomName}', which is not defined.");
                        listOk = false;
                    }
                    if (!listSeen.Add(roomName))
                    {
                        Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' {label} lists room '{roomName}' more than once.");
                        listOk = false;
                    }
                }
                return listOk;
            }
            if (!ValidateRoomList(rule.Rooms, "Rooms")) ok = false;
            if (!ValidateRoomList(rule.ExcludeRooms, "ExcludeRooms")) ok = false;

            const DecorationAnchors knownAnchors =
                DecorationAnchors.Floor | DecorationAnchors.Platform | DecorationAnchors.Ceiling |
                DecorationAnchors.Wall | DecorationAnchors.Corner | DecorationAnchors.Point;
            if (rule.Anchors == DecorationAnchors.None || (rule.Anchors & ~knownAnchors) != 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' Anchors '{rule.Anchors}' must name at least one known anchor type.");
                ok = false;
            }
            if (!Enum.IsDefined(typeof(DecorationAnchorOrientation), rule.Orientation))
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' has unknown Orientation value {(int)rule.Orientation}.");
                ok = false;
            }

            DecorationObjectType? objectType = null;
            if (rule.ObjectType is not null)
            {
                if (!validObjects.TryGetValue(rule.ObjectType, out objectType))
                {
                    if (!biome.DecorationObjectTypes.Any(t => t.Name == rule.ObjectType))
                        Error(DecorationCodes.ObjectTypeInvalid, path,
                            $"Rule '{rule.Name}' refers to object type '{rule.ObjectType}', which is not registered with Biome.AddObjectType.");
                    ok = false;
                }
                else
                {
                    if (objectType.Interaction == DecorationObjectInteraction.Examinable && rule.Anchors != DecorationAnchors.Floor)
                    {
                        Error(DecorationCodes.ExaminableInvalid, path,
                            $"Rule '{rule.Name}' uses Examinable object type '{objectType.Name}' but Anchors={rule.Anchors}; Examinable objects require exactly DecorationAnchors.Floor (an air cell above stone).");
                        ok = false;
                    }
                    if (objectType.Interaction == DecorationObjectInteraction.MetadataOnly) metadataUsed.Add(objectType.Name);
                }
            }

            bool ValidateRegionList(IReadOnlyList<string>? list, string label)
            {
                if (list is null) return true;
                bool listOk = true;
                foreach (string regionName in list)
                {
                    if (!builtIn.Contains(regionName) && !definedRegionNames.Contains(regionName))
                    {
                        Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' {label} refers to unknown region '{regionName}'.");
                        listOk = false;
                    }
                }
                return listOk;
            }
            if (!ValidateRegionList(rule.EligibleRegions, "EligibleRegions")) ok = false;
            if (!ValidateRegionList(rule.ExcludedRegions, "ExcludedRegions")) ok = false;

            if (rule.EntranceMargin is < 0 or > 32)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' EntranceMargin must be between 0 and 32 cells (got {rule.EntranceMargin}).");
                ok = false;
            }
            if (rule.MarkerMargin is < 0 or > 32)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MarkerMargin must be between 0 and 32 cells (got {rule.MarkerMargin}).");
                ok = false;
            }
            if (rule.SpacingCells < 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' SpacingCells must be 0 or greater (got {rule.SpacingCells}).");
                ok = false;
            }
            if (rule.MinPerRoom < 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MinPerRoom must be 0 or greater (got {rule.MinPerRoom}).");
                ok = false;
            }
            if (rule.MaxPerRoom is < 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MaxPerRoom must be 0 or greater (got {rule.MaxPerRoom}).");
                ok = false;
            }
            if (rule.CountPerRoom is <= 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' CountPerRoom must be at least 1 when set (got {rule.CountPerRoom}).");
                ok = false;
            }
            if (rule.MaxPerBiome is < 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MaxPerBiome must be 0 or greater (got {rule.MaxPerBiome}).");
                ok = false;
            }
            if (rule.MinPerBiome < 0)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MinPerBiome must be 0 or greater (got {rule.MinPerBiome}).");
                ok = false;
            }
            if (rule.MaxPerRoom is { } maxRoom && rule.MinPerRoom > maxRoom)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MinPerRoom {rule.MinPerRoom} is greater than MaxPerRoom {maxRoom}.");
                ok = false;
            }
            if (rule.CountPerRoom is { } count && (count < rule.MinPerRoom || (rule.MaxPerRoom is { } maxRoom2 && count > maxRoom2)))
            {
                Error(DecorationCodes.RuleInvalid, path,
                    $"Rule '{rule.Name}' CountPerRoom {count} must be within MinPerRoom {rule.MinPerRoom} and MaxPerRoom {(rule.MaxPerRoom is { } m ? m.ToString(CultureInfo.InvariantCulture) : "unlimited")}.");
                ok = false;
            }
            if (rule.MaxPerBiome is { } maxBiome && rule.MinPerBiome > maxBiome)
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' MinPerBiome {rule.MinPerBiome} is greater than MaxPerBiome {maxBiome}.");
                ok = false;
            }
            if (!rule.Repeat && (rule.MinPerRoom > 1 || rule.MaxPerRoom is > 1 || rule.CountPerRoom is > 1))
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' sets Repeat=false but requests more than one decoration per room.");
                ok = false;
            }
            if (rule.MaxPerRoom == 0 && (rule.Required || rule.MinPerRoom > 0 || rule.CountPerRoom is not null))
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' sets MaxPerRoom=0 but is required or requests placements.");
                ok = false;
            }
            if (rule.MaxPerBiome == 0 && (rule.Required || rule.MinPerRoom > 0 || rule.CountPerRoom is not null || rule.MinPerBiome > 0))
            {
                Error(DecorationCodes.RuleInvalid, path, $"Rule '{rule.Name}' sets MaxPerBiome=0 but is required or requests placements.");
                ok = false;
            }
            if (!ok) continue;
            validRules.Add(rule.Name, rule);
        }
    }


    private void ResolveExplicitPlacements()
    {
        int index = 0;
        foreach (var placement in biome.DecorationPlacements)
        {
            if (placement is null) continue;
            int explicitIndex = index++;
            string path = "placement:" + placement.Room + "/" + placement.Decoration;
            if (!authoredRoomNames.Contains(placement.Room))
            {
                if (knownRoomNames.Contains(placement.Room) && biome.IsGeneratedRoom(placement.Room) ||
                    roomsByName.TryGetValue(placement.Room, out var candidate) && candidate.GeneratedKind != GeneratedRoomKind.None)
                {
                    Error(DecorationCodes.PlacementInvalid, path,
                        $"Explicit placement targets generated room '{placement.Room}', whose variants differ in geometry; use AddDecorationRule instead (rules apply to every resolved variant).");
                }
                else
                {
                    Error(DecorationCodes.PlacementInvalid, path, $"Explicit placement refers to room '{placement.Room}', which is not defined.");
                }
                continue;
            }
            if (!roomsByName.TryGetValue(placement.Room, out var room))
                continue;
            if (!biome.Decorations.Any(d => d.Name == placement.Decoration))
            {
                Error(DecorationCodes.PlacementInvalid, path, $"Explicit placement refers to decoration '{placement.Decoration}', which is not defined.");
                continue;
            }
            if (!loaded.TryGetValue(placement.Decoration, out var def))
                continue;

            DecorationObjectType? objectType = null;
            if (placement.ObjectType is not null)
            {
                if (!validObjects.TryGetValue(placement.ObjectType, out objectType))
                {
                    if (!biome.DecorationObjectTypes.Any(t => t.Name == placement.ObjectType))
                        Error(DecorationCodes.ObjectTypeInvalid, path,
                            $"Explicit placement refers to object type '{placement.ObjectType}', which is not registered with Biome.AddObjectType.");
                    continue;
                }
                if (objectType.Interaction == DecorationObjectInteraction.MetadataOnly) metadataUsed.Add(objectType.Name);
            }

            int variantIndex = PickVariant(def, room.Name, "explicit", explicitIndex);
            var baked = GetBaked(def, variantIndex, def.Definition.FlipX, def.Definition.FlipY);
            var geometry = DecorationGeometry.ComputeExplicit(
                room, placement.X, placement.Y, baked.Width, baked.Height, def.Definition.Scale,
                def.Definition.Light, def.GlowAsset?.Width ?? 0, def.GlowAsset?.Height ?? 0);
            if (!geometry.Fits)
            {
                Error(DecorationCodes.PlacementInvalid, path,
                    $"Decoration '{def.Definition.Name}' at ({placement.X},{placement.Y}) drawn size {geometry.Width:0.##} x {geometry.Height:0.##} does not fit inside room '{room.Name}' ({room.Width * 24} x {room.Height * 24} px).");
                continue;
            }
            if (def.Definition.Light is not null && !geometry.GlowFits)
            {
                Error(DecorationCodes.PlacementInvalid, path,
                    $"Decoration '{def.Definition.Name}' glow at ({geometry.GlowX},{geometry.GlowY}) does not fit inside room '{room.Name}' ({room.Width * 24} x {room.Height * 24} px).");
                continue;
            }
            int cost = 1 + (def.Definition.Light is not null ? 1 : 0);
            if (pictureUsage[room.Name] + cost > DecorationGeometry.PictureLimit)
            {
                Error(DecorationCodes.CapacityExceeded, path,
                    $"Room '{room.Name}' can hold at most {DecorationGeometry.PictureLimit} plan pictures including indoor back walls; {pictureUsage[room.Name]} are already used and explicit decoration '{def.Definition.Name}' needs {cost}.");
                continue;
            }

            EmittedExaminable? marker = null;
            if (objectType is { Interaction: DecorationObjectInteraction.Examinable })
            {
                if (!TryDeriveExplicitExaminableCell(geometry, out int cellX, out int cellY, out string cellReason))
                {
                    Error(DecorationCodes.ExaminableInvalid, path, $"Examinable placement in room '{room.Name}' is invalid: {cellReason}.");
                    continue;
                }
                if (!ValidateExaminableCell(room, cellX, cellY, GetReachable(room), out string reason))
                {
                    Error(DecorationCodes.ExaminableInvalid, path, $"Examinable placement in room '{room.Name}' is invalid: {reason}.");
                    continue;
                }
                marker = CreateMarker(objectType, cellX, cellY);
            }

            var planned = BuildPlanned(room, "explicit", true, def, variantIndex, baked, def.Definition.FlipX, def.Definition.FlipY, geometry, objectType, marker);
            plans[room.Name].Placements.Add(planned);
            pictureUsage[room.Name] += cost;
            if (marker is not null) AppendExaminableMarker(room, marker);
        }
    }

    private static bool TryDeriveExplicitExaminableCell(DecorationPlacementGeometry geometry, out int cellX, out int cellY, out string reason)
    {
        cellX = 0;
        cellY = 0;
        double bottom = geometry.Y + geometry.Height;
        int floorRow = (int)Math.Round(bottom / 24.0);
        if (Math.Abs(bottom - floorRow * 24.0) > 1e-6)
        {
            reason = $"bottom edge at y={bottom:0.###} must stand exactly on a 24-pixel floor row boundary for an Examinable marker";
            return false;
        }
        cellX = (int)Math.Floor((geometry.X + geometry.Width / 2.0) / 24.0);
        cellY = floorRow - 1;
        reason = "";
        return true;
    }

    private void ResolveRules()
    {
        foreach (var rule in validRules.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var def = loaded[rule.Decoration];
            DecorationObjectType? objectType = rule.ObjectType is null ? null : validObjects[rule.ObjectType];
            bool examinable = objectType is { Interaction: DecorationObjectInteraction.Examinable };

            var selected = new List<ResolvedRoom>();
            var selectedNames = new HashSet<string>(StringComparer.Ordinal);
            void AddSelected(ResolvedRoom room)
            {
                if (selectedNames.Add(room.Name)) selected.Add(room);
            }
            if (rule.Rooms is { Count: > 0 })
            {
                foreach (string roomName in rule.Rooms)
                {
                    if (roomsByName.TryGetValue(roomName, out var room)) AddSelected(room);
                    if (biome.IsGeneratedRoom(roomName))
                    {
                        foreach (var variant in context.Rooms)
                            if (variant.LogicalRoomName == roomName) AddSelected(variant);
                    }
                }
            }
            else
            {
                foreach (var room in context.Rooms) AddSelected(room);
            }
            if (rule.ExcludeRooms is { Count: > 0 })
            {
                var excluded = new HashSet<string>(rule.ExcludeRooms, StringComparer.Ordinal);
                selected.RemoveAll(r => excluded.Contains(r.Name) ||
                                        (r.LogicalRoomName is not null && excluded.Contains(r.LogicalRoomName)));
            }
            selected.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

            if (selected.Count == 0)
            {
                if (rule.Required || rule.MinPerRoom > 0 || rule.MinPerBiome > 0 || rule.CountPerRoom is not null)
                    Error(DecorationCodes.RuleUnsatisfied, "rule:" + rule.Name,
                        $"Rule '{rule.Name}' selects no resolved rooms but requires placements.");
                else
                    Warning(DecorationCodes.RuleUnsatisfied, "rule:" + rule.Name, $"Rule '{rule.Name}' applies to no resolved rooms.");
                continue;
            }

            int placedTotal = 0;
            bool quotaErrorReported = false;
            foreach (var room in selected)
            {
                string roomPath = "rule:" + rule.Name + "/" + room.Name;
                int minHere = rule.CountPerRoom ?? rule.MinPerRoom;
                if (rule.Required) minHere = Math.Max(minHere, 1);
                int desiredBase = rule.CountPerRoom ?? rule.MaxPerRoom ?? int.MaxValue;
                if (!rule.Repeat) desiredBase = Math.Min(desiredBase, 1);
                if (desiredBase == 0) continue;

                if (rule.MaxPerBiome is { } maxBiome && placedTotal >= maxBiome)
                {
                    if (minHere > 0 && !quotaErrorReported)
                    {
                        Error(DecorationCodes.RuleUnsatisfied, roomPath,
                            $"Rule '{rule.Name}' cannot meet its minimum in room '{room.Name}': MaxPerBiome {maxBiome} was already used by earlier rooms.");
                        quotaErrorReported = true;
                    }
                    continue;
                }
                int remainingBiome = rule.MaxPerBiome is { } biomeCap ? biomeCap - placedTotal : int.MaxValue;

                var candidates = CollectCandidates(rule, def, room, examinable, objectType, out string? examinableReason, out bool pointOut);
                if (candidates.Count == 0)
                {
                    string detail;
                    if (pointOut) detail = "Point coordinates do not fit inside the room";
                    else if (examinable && examinableReason is not null) detail = examinableReason;
                    else detail = "no eligible anchor candidates (geometry, regions, entrance/marker avoidance)";
                    if (minHere > 0)
                        Error(DecorationCodes.RuleUnsatisfied, roomPath,
                            $"Rule '{rule.Name}' requires at least {minHere} decoration(s) in room '{room.Name}' but none could be placed: {detail}.");
                    else
                        Warning(DecorationCodes.RuleUnsatisfied, roomPath,
                            $"Rule '{rule.Name}' placed no decorations in room '{room.Name}': {detail}.");
                    continue;
                }

                candidates.Sort((a, b) => a.Priority != b.Priority ? a.Priority.CompareTo(b.Priority) : a.Index.CompareTo(b.Index));
                int cost = 1 + (def.Definition.Light is not null ? 1 : 0);
                int capacitySlots = Math.Max(0, (DecorationGeometry.PictureLimit - pictureUsage[room.Name]) / cost);
                int requested = desiredBase == int.MaxValue ? candidates.Count : desiredBase;
                int wanted = Math.Min(requested, remainingBiome);
                int limit = Math.Min(Math.Min(requested, candidates.Count), Math.Min(capacitySlots, remainingBiome));
                if (!rule.Repeat) limit = Math.Min(limit, 1);

                var selectedCandidates = new List<RuleCandidate>();
                foreach (var candidate in candidates)
                {
                    if (selectedCandidates.Count >= limit) break;
                    if (rule.SpacingCells > 0 && selectedCandidates.Any(s =>
                            Math.Max(Math.Abs(s.Geometry.CellX - candidate.Geometry.CellX), Math.Abs(s.Geometry.CellY - candidate.Geometry.CellY)) < rule.SpacingCells))
                        continue;
                    selectedCandidates.Add(candidate);
                }

                bool countFailed = false;
                if (rule.CountPerRoom is { } exactCount && selectedCandidates.Count < exactCount)
                {
                    countFailed = true;
                    if (capacitySlots < exactCount)
                        Error(DecorationCodes.CapacityExceeded, roomPath,
                            $"Rule '{rule.Name}' needs exactly {exactCount} decoration(s) in room '{room.Name}' but only {capacitySlots} picture slot(s) remain within the {DecorationGeometry.PictureLimit}-picture room cap (including indoor back walls).");
                    else
                        Error(DecorationCodes.RuleUnsatisfied, roomPath,
                            $"Rule '{rule.Name}' needs exactly {exactCount} decoration(s) in room '{room.Name}' but only {selectedCandidates.Count} could be placed (SpacingCells={rule.SpacingCells}, eligible candidates={candidates.Count}).");
                }
                if (!countFailed && selectedCandidates.Count < minHere)
                {
                    if (capacitySlots < minHere)
                        Error(DecorationCodes.CapacityExceeded, roomPath,
                            $"Rule '{rule.Name}' requires at least {minHere} decoration(s) in room '{room.Name}' but only {capacitySlots} picture slot(s) remain within the {DecorationGeometry.PictureLimit}-picture room cap (including indoor back walls).");
                    else
                        Error(DecorationCodes.RuleUnsatisfied, roomPath,
                            $"Rule '{rule.Name}' requires at least {minHere} decoration(s) in room '{room.Name}' but only {selectedCandidates.Count} could be placed (SpacingCells={rule.SpacingCells}, eligible candidates={candidates.Count}).");
                }
                if (!countFailed && selectedCandidates.Count >= minHere && selectedCandidates.Count < wanted && capacitySlots < wanted)
                {
                    Warning(DecorationCodes.CapacityLimited, roomPath,
                        $"Rule '{rule.Name}' placed {selectedCandidates.Count} decoration(s) in room '{room.Name}' instead of {wanted}: only {capacitySlots} picture slot(s) remain within the {DecorationGeometry.PictureLimit}-picture room cap.");
                }
                if (selectedCandidates.Count == 0) continue;

                foreach (var candidate in selectedCandidates)
                {
                    var planned = BuildPlanned(room, rule.Name, false, def, candidate.VariantIndex, candidate.Baked, candidate.FlipX, candidate.FlipY, candidate.Geometry, objectType, candidate.Marker);
                    plans[room.Name].Placements.Add(planned);
                    pictureUsage[room.Name] += cost;
                    if (candidate.Marker is not null) AppendExaminableMarker(room, candidate.Marker);
                    placedTotal++;
                }
            }

            if (placedTotal < rule.MinPerBiome)
                Error(DecorationCodes.RuleUnsatisfied, "rule:" + rule.Name,
                    $"Rule '{rule.Name}' placed {placedTotal} decoration(s) across the biome but MinPerBiome is {rule.MinPerBiome}.");
        }
    }

    private List<RuleCandidate> CollectCandidates(
        DecorationRule rule, DecorationLoadedDefinition def, ResolvedRoom room, bool examinable,
        DecorationObjectType? objectType, out string? examinableReason, out bool pointOutOfBounds)
    {
        var candidates = new List<RuleCandidate>();
        examinableReason = null;
        pointOutOfBounds = false;
        var sites = DecorationGeometry.EnumerateSites(room, rule.Anchors, rule.PointX, rule.PointY);
        HashSet<(int X, int Y)>? reachable = null;
        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            bool autoFlipX = false, autoFlipY = false;
            if (rule.Orientation == DecorationAnchorOrientation.AutoFlip)
            {
                if (site.Kind == DecorationAnchors.Ceiling) autoFlipY = true;
                else if (site.Kind == DecorationAnchors.Wall) autoFlipX = site.WallSide > 0;
                else if (site.Kind == DecorationAnchors.Corner)
                {
                    autoFlipX = site.WallSide > 0;
                    autoFlipY = site.VerticalSide < 0;
                }
            }
            bool flipX = def.Definition.FlipX ^ autoFlipX;
            bool flipY = def.Definition.FlipY ^ autoFlipY;

            int variantIndex = PickVariant(def, room.Name, rule.Name, i);
            var baked = GetBaked(def, variantIndex, flipX, flipY);
            var geometry = DecorationGeometry.ComputeForSite(
                room, site, baked.Width, baked.Height, def.Definition.Scale,
                def.Definition.Light, def.GlowAsset?.Width ?? 0, def.GlowAsset?.Height ?? 0);
            if (!geometry.Fits)
            {
                if (site.Kind == DecorationAnchors.Point) pointOutOfBounds = true;
                continue;
            }
            if (def.Definition.Light is not null && !geometry.GlowFits) continue;
            if (rule.AvoidEntrances && DecorationGeometry.InDoorZone(room, geometry, rule.EntranceMargin)) continue;
            if (rule.AvoidMarkers && DecorationGeometry.OverlapsInteractiveMarker(room, geometry, rule.MarkerMargin)) continue;
            if (rule.ExcludedRegions is { Count: > 0 } excludedRegions &&
                excludedRegions.Any(name => DecorationGeometry.AnyRegionInFootprint(room, name, geometry, validRegions))) continue;
            if (rule.EligibleRegions is { Count: > 0 } eligibleRegions &&
                !eligibleRegions.Any(name => DecorationGeometry.AnyRegionInFootprint(room, name, geometry, validRegions))) continue;

            EmittedExaminable? marker = null;
            if (examinable)
            {
                reachable ??= GetReachable(room);
                if (!ValidateExaminableCell(room, site.CellX, site.CellY, reachable, out string why))
                {
                    examinableReason ??= why;
                    continue;
                }
                marker = CreateMarker(objectType!, site.CellX, site.CellY);
            }

            ulong priority = StableHash($"{biome.Id}\u001f{room.Name}\u001f{rule.Name}\u001f{i}\u001fpriority");
            candidates.Add(new RuleCandidate(i, priority, site, baked, variantIndex, flipX, flipY, geometry, marker));
        }
        return candidates;
    }

    private HashSet<(int X, int Y)> GetReachable(ResolvedRoom room)
    {
        if (!reachableByRoom.TryGetValue(room.Name, out var reachable))
        {
            reachable = DecorationGeometry.ReachableFromWestDoor(room);
            reachableByRoom[room.Name] = reachable;
        }
        return reachable;
    }

    private static bool ValidateExaminableCell(ResolvedRoom room, int cellX, int cellY, HashSet<(int X, int Y)> reachable, out string reason)
    {
        reason = "";
        if (room.Markers.Any(m => m.Type == "Elevator"))
        {
            reason = "room has a lift (Elevator marker), and native Examinable markers cannot share a room with a lift";
            return false;
        }
        if (cellX < 0 || cellY < 0 || cellX >= room.Width || cellY >= room.Height)
        {
            reason = $"cell ({cellX},{cellY}) is outside room '{room.Name}'";
            return false;
        }
        if (room.At(cellX, cellY) != 0)
        {
            reason = $"cell ({cellX},{cellY}) in room '{room.Name}' must be open air";
            return false;
        }
        if (cellY + 1 >= room.Height || room.At(cellX, cellY + 1) != 1)
        {
            reason = $"cell ({cellX},{cellY}) in room '{room.Name}' needs a stone floor directly below it";
            return false;
        }
        string? occupied = DecorationGeometry.MarkerAt(room, cellX, cellY);
        if (occupied is not null)
        {
            reason = $"cell ({cellX},{cellY}) in room '{room.Name}' already has a {occupied} marker";
            return false;
        }
        if (!reachable.Contains((cellX, cellY + 1)))
        {
            reason = $"the floor at ({cellX},{cellY + 1}) below marker ({cellX},{cellY}) in room '{room.Name}' cannot be reached from the west door";
            return false;
        }
        return true;
    }

    private static EmittedExaminable CreateMarker(DecorationObjectType type, int cellX, int cellY) =>
        new(cellX, cellY, type.TextId!, type.Xr, type.Yr);

    private void AppendExaminableMarker(ResolvedRoom room, EmittedExaminable marker)
    {
        var resolved = new ResolvedMarker
        {
            Type = "Examinable",
            X = marker.X,
            Y = marker.Y,
            W = 1,
            H = 1,
            Properties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["customId"] = marker.CustomId,
                ["xr"] = DecorationFormat.Coordinate(marker.Xr),
                ["yr"] = DecorationFormat.Coordinate(marker.Yr),
            },
        };
        room.Markers = [.. room.Markers, resolved];
        emittedTextIds.Add(marker.CustomId);
    }

    private void PruneStaleTextWarnings()
    {
        if (emittedTextIds.Count == 0) return;
        if (report.Issues is not List<ValidationIssue> issues) return;
        issues.RemoveAll(issue =>
            issue.Severity == IssueSeverity.Warning &&
            issue.Code == ValidationCodes.TextWithoutMarker &&
            issue.Path.StartsWith("text:", StringComparison.Ordinal) &&
            emittedTextIds.Contains(issue.Path["text:".Length..]));
    }

    private PlannedDecoration BuildPlanned(
        ResolvedRoom room, string ruleName, bool isExplicit, DecorationLoadedDefinition def,
        int variantIndex, BakedDecorationAsset baked, bool flipX, bool flipY,
        DecorationPlacementGeometry geometry, DecorationObjectType? objectType, EmittedExaminable? marker)
    {
        var definition = def.Definition;
        return new PlannedDecoration
        {
            RoomName = room.Name,
            RuleName = ruleName,
            Explicit = isExplicit,
            DefinitionName = definition.Name,
            VariantIndex = variantIndex,
            SourcePath = def.Variants[variantIndex].SourcePath,
            Main = baked,
            Glow = definition.Light is null ? null : def.GlowAsset,
            X = geometry.X,
            Y = geometry.Y,
            Size = definition.Scale,
            Alpha = definition.Opacity,
            Depth = definition.Depth,
            RotationNormalized = def.RotationNormalized,
            BakedFlipX = flipX,
            BakedFlipY = flipY,
            Tint = definition.Tint,
            GlowX = geometry.GlowX,
            GlowY = geometry.GlowY,
            GlowDepth = definition.Light?.Depth ?? definition.Depth,
            GlowAlpha = definition.Light?.Alpha ?? 1,
            GlowPulse = definition.Light?.Pulse ?? 0,
            GlowRadius = definition.Light?.Radius ?? 0,
            ObjectType = objectType?.Name,
            ObjectInteraction = objectType?.Interaction ?? DecorationObjectInteraction.None,
            Marker = marker,
        };
    }

    private BakedDecorationAsset GetBaked(DecorationLoadedDefinition def, int variantIndex, bool flipX, bool flipY)
    {
        string key = variantIndex.ToString(CultureInfo.InvariantCulture) + "|" + (flipX ? "1" : "0") + "|" + (flipY ? "1" : "0");
        if (def.Baked.TryGetValue(key, out var existing)) return existing;
        var baked = DecorationAssetBaker.Bake(def.Variants[variantIndex], def.RotationNormalized, flipX, flipY, def.Tint);
        def.Baked[key] = baked;
        return baked;
    }

    private int PickVariant(DecorationLoadedDefinition def, string roomName, string ruleName, int candidateIndex)
    {
        var variants = def.Definition.Variants;
        long total = 0;
        for (int i = 0; i < variants.Count; i++) total += WeightUnits(variants[i].Weight);
        ulong hash = StableHash($"{biome.Id}\u001f{roomName}\u001f{ruleName}\u001f{candidateIndex.ToString(CultureInfo.InvariantCulture)}\u001fvariant");
        long roll = (long)(hash % (ulong)total);
        for (int i = 0; i < variants.Count; i++)
        {
            long units = WeightUnits(variants[i].Weight);
            if (roll < units) return i;
            roll -= units;
        }
        return variants.Count - 1;
    }

    private static long WeightUnits(double weight) =>
        Math.Max(1L, (long)Math.Round(weight * 1_000_000.0, MidpointRounding.AwayFromZero));

    private static ulong StableHash(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
