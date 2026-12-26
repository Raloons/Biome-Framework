using BiomeFramework.Imaging;
using BiomeFramework.Rooms;
using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework;

internal static class BiomeResolver
{
    private static readonly string[] Depths = ["back", "room", "over", "front"];

    private sealed record LoadedPng(string RelativePath, PngImage Image, byte[] Bytes);

    public static ResolveResult Resolve(Biome biome, string projectRoot)
    {
        var report = new ValidationReport();
        BiomeIdentityRules.Validate(biome, report);
        if (!StockCatalog.IsAvailable) return new(report, null);
        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        }
        catch (Exception ex)
        {
            report.Error(ValidationCodes.ProjectRootInvalid, "project", $"Project root '{projectRoot}' is not a valid path: {ex.Message}");
            return new(report, null);
        }
        if (!Directory.Exists(root))
        {
            report.Error(ValidationCodes.ProjectRootInvalid, "project", $"Project root '{projectRoot}' does not exist.");
            return new(report, null);
        }

        PngImage? pattern = null;
        if (string.IsNullOrWhiteSpace(biome.FloorPattern))
        {
            report.Error(ValidationCodes.MissingFloorPattern, "biome:FloorPattern", "FloorPattern is required: set it to a tileable PNG whose dimensions are multiples of 24 pixels.");
        }
        else if (LoadPng(report, root, biome.FloorPattern, "biome:FloorPattern", "FloorPattern") is { } loadedPattern)
        {
            int w = loadedPattern.Image.Width, h = loadedPattern.Image.Height;
            if (w < AtlasLayout.Cell || h < AtlasLayout.Cell || w % AtlasLayout.Cell != 0 || h % AtlasLayout.Cell != 0 || w > 2048 || h > 2048)
            {
                report.Error(ValidationCodes.InvalidFloorPattern, "biome:FloorPattern",
                    $"FloorPattern '{loadedPattern.RelativePath}' must be between 24 and 2048 pixels in each direction and a multiple of 24 (got {w} x {h}).");
            }
            else if (!IsOpaque(loadedPattern.Image))
            {
                report.Error(ValidationCodes.InvalidFloorPattern, "biome:FloorPattern",
                    $"FloorPattern '{loadedPattern.RelativePath}' must be fully opaque (alpha 255 everywhere).");
            }
            else
            {
                pattern = loadedPattern.Image;
            }
        }

        PngImage? skyImage = null;
        byte[]? skyBytes = null;
        if (!string.IsNullOrWhiteSpace(biome.Sky))
        {
            if (LoadPng(report, root, biome.Sky, "biome:Sky", "Sky") is { } loadedSky)
            {
                if (loadedSky.Image.Width > 2048 || loadedSky.Image.Height > 2048)
                    report.Error(ValidationCodes.InvalidPng, "biome:Sky", $"Sky '{loadedSky.RelativePath}' must be at most 2048 x 2048 (got {loadedSky.Image.Width} x {loadedSky.Image.Height}).");
                else
                {
                    skyImage = loadedSky.Image;
                    skyBytes = loadedSky.Bytes;
                }
            }
        }
        else
        {
            Rgb top = default, bottom = default;
            bool colorsOk = true;
            try { top = Rgb.FromHex(biome.SkyTop); }
            catch (FormatException) { report.Error(ValidationCodes.InvalidSkyColor, "biome:SkyTop", $"SkyTop '{biome.SkyTop}' is not a #RRGGBB colour."); colorsOk = false; }
            try { bottom = Rgb.FromHex(biome.SkyBottom); }
            catch (FormatException) { report.Error(ValidationCodes.InvalidSkyColor, "biome:SkyBottom", $"SkyBottom '{biome.SkyBottom}' is not a #RRGGBB colour."); colorsOk = false; }
            if (colorsOk)
            {
                skyImage = ProceduralArt.Sky(top, bottom);
                skyBytes = skyImage.Encode();
            }
        }

        var layers = new List<ResolvedLayer>();
        var layerFiles = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(biome.Background))
        {
            report.Error(ValidationCodes.MissingBackground, "biome:Background", "Background is required: set it to the far background layer PNG.");
        }
        else if (LoadPng(report, root, biome.Background, "biome:Background", "Background") is { } loadedBackground)
        {
            if (loadedBackground.Image.Width > 2048 || loadedBackground.Image.Height > 2048)
            {
                report.Error(ValidationCodes.InvalidLayer, "biome:Background",
                    $"Background '{loadedBackground.RelativePath}' must be at most 2048 x 2048 (got {loadedBackground.Image.Width} x {loadedBackground.Image.Height}).");
            }
            else
            {
                string file = LayerFileName(0, loadedBackground.RelativePath);
                layerFiles.Add(file);
                layers.Add(new ResolvedLayer
                {
                    File = file,
                    SourcePath = loadedBackground.RelativePath,
                    Image = loadedBackground.Image,
                    Bytes = loadedBackground.Bytes,
                    RateX = 0.06,
                    RateY = 0.02,
                    Ground = loadedBackground.Image.Height * 3 / 4,
                    At = 0.80,
                    Drift = 0,
                });
            }
        }
        for (int i = 0; i < biome.ExtraLayers.Count; i++)
        {
            var layer = biome.ExtraLayers[i];
            string issuePath = $"biome:ExtraLayers[{i}]";
            if (LoadPng(report, root, layer.File, issuePath, "Background layer") is not { } loaded) continue;
            bool ok = true;
            if (loaded.Image.Width > 2048 || loaded.Image.Height > 2048)
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath,
                    $"Background layer '{loaded.RelativePath}' is {loaded.Image.Width} x {loaded.Image.Height}; the limit is 2048 x 2048.");
                ok = false;
            }
            if (!double.IsFinite(layer.RateX) || layer.RateX is < 0 or >= 1 || !double.IsFinite(layer.RateY) || layer.RateY is < 0 or >= 1)
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath, "Layer rateX and rateY must be finite and between 0 (inclusive) and 1 (exclusive).");
                ok = false;
            }
            if (layer.Ground < 0 || layer.Ground > loaded.Image.Height)
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath, $"Layer ground line {layer.Ground} must be inside the picture (0..{loaded.Image.Height}).");
                ok = false;
            }
            if (!double.IsFinite(layer.At) || layer.At is < 0 or > 1)
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath, "Layer 'at' must be between 0 (top) and 1 (bottom) of the view.");
                ok = false;
            }
            if (!double.IsFinite(layer.Drift) || Math.Abs(layer.Drift) > 1000)
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath, "Layer drift must be finite and within -1000..1000 pixels per second.");
                ok = false;
            }
            if (!ok) continue;
            string file = LayerFileName(i + 1, loaded.RelativePath);
            if (!layerFiles.Add(file))
            {
                report.Error(ValidationCodes.InvalidLayer, issuePath, $"Layer output name '{file}' collides with another layer.");
                continue;
            }
            layers.Add(new ResolvedLayer
            {
                File = file,
                SourcePath = loaded.RelativePath,
                Image = loaded.Image,
                Bytes = loaded.Bytes,
                RateX = layer.RateX,
                RateY = layer.RateY,
                Ground = layer.Ground,
                At = layer.At,
                Drift = layer.Drift,
            });
        }
        if (layers.Count > 16) report.Error(ValidationCodes.InvalidLayer, "biome:Background", "At most 16 background layers are supported by the drawing plan.");

        var usedAssetNames = new HashSet<string>(StringComparer.Ordinal);
        var failedAssets = new HashSet<string>(StringComparer.Ordinal);
        var declaredNames = new HashSet<string>(StringComparer.Ordinal);
        var pictures = new Dictionary<string, ResolvedPicture>(StringComparer.Ordinal);
        var moving = new Dictionary<string, ResolvedMoving>(StringComparer.Ordinal);
        var drops = new Dictionary<string, ResolvedDrop>(StringComparer.Ordinal);

        bool AcceptName(string? name, string kind, string path)
        {
            if (string.IsNullOrEmpty(name) || !PathRules.IsIdentifier(name, 1, 32))
            {
                report.Error(ValidationCodes.InvalidSpriteDefinition, path, $"{kind} name '{name}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
                return false;
            }
            declaredNames.Add(name);
            if (!usedAssetNames.Add(name))
            {
                report.Error(ValidationCodes.DuplicateAssetName, path, $"Asset name '{name}' is used more than once (pictures, moving and drops share one namespace).");
                failedAssets.Add(name);
                return false;
            }
            return true;
        }

        foreach (var def in biome.Pictures)
        {
            string path = "picture:" + def.Name;
            bool nameOk = AcceptName(def.Name, "Picture", path);
            LoadedPng? loaded = LoadPng(report, root, def.File, path + ":" + def.File, $"Picture '{def.Name}'");
            if (nameOk && loaded is not null)
            {
                if (loaded.Image.Width > 2048 || loaded.Image.Height > 2048)
                {
                    report.Error(ValidationCodes.InvalidSpriteDefinition, path,
                        $"Picture '{def.Name}' ('{loaded.RelativePath}') is {loaded.Image.Width} x {loaded.Image.Height}; the limit is 2048 x 2048.");
                    failedAssets.Add(def.Name);
                }
                else
                {
                    pictures[def.Name] = new ResolvedPicture
                    {
                        Name = def.Name,
                        File = "pic-" + def.Name + ".png",
                        SourcePath = loaded.RelativePath,
                        Image = loaded.Image,
                        Bytes = loaded.Bytes,
                    };
                }
            }
            else if (nameOk) failedAssets.Add(def.Name);
        }

        foreach (var def in biome.Moving)
        {
            string path = "moving:" + def.Name;
            bool nameOk = AcceptName(def.Name, "Moving", path);
            bool numbersOk = true;
            if (def.FrameWidth < 1 || def.FrameHeight < 1)
            {
                report.Error(ValidationCodes.InvalidSpriteDefinition, path, "Moving frame width and height must be at least 1 pixel.");
                numbersOk = false;
            }
            if (def.Steps is < 2 or > 64)
            {
                report.Error(ValidationCodes.InvalidSpriteDefinition, path, $"Moving steps must be between 2 and 64 (got {def.Steps}).");
                numbersOk = false;
            }
            if (def.Across < 1)
            {
                report.Error(ValidationCodes.InvalidSpriteDefinition, path, "Moving across must be at least 1.");
                numbersOk = false;
            }
            if (!double.IsFinite(def.PerSecond) || def.PerSecond is <= 0 or > 30)
            {
                report.Error(ValidationCodes.InvalidSpriteDefinition, path, "Moving perSecond must be greater than 0 and at most 30.");
                numbersOk = false;
            }
            LoadedPng? loaded = LoadPng(report, root, def.File, path + ":" + def.File, $"Moving sprite '{def.Name}'");
            if (loaded is not null && numbersOk)
            {
                var image = loaded.Image;
                if (image.Width > 2048 || image.Height > 2048)
                {
                    report.Error(ValidationCodes.InvalidSpriteDefinition, path,
                        $"Moving sprite sheet '{loaded.RelativePath}' is {image.Width} x {image.Height}; the limit is 2048 x 2048.");
                    numbersOk = false;
                }
                else if (def.Across >= 1 && def.Steps >= 2 &&
                         (def.FrameWidth * Math.Min(def.Across, def.Steps) > image.Width ||
                          def.FrameHeight * ((def.Steps - 1) / def.Across + 1) > image.Height))
                {
                    report.Error(ValidationCodes.InvalidSpriteDefinition, path,
                        $"Moving sprite sheet '{loaded.RelativePath}' ({image.Width} x {image.Height}) is too small for {def.Steps} frames of {def.FrameWidth} x {def.FrameHeight} with {def.Across} across.");
                    numbersOk = false;
                }
            }
            if (nameOk && loaded is not null && numbersOk)
            {
                moving[def.Name] = new ResolvedMoving
                {
                    Name = def.Name,
                    File = "move-" + def.Name + ".png",
                    SourcePath = loaded.RelativePath,
                    Image = loaded.Image,
                    Bytes = loaded.Bytes,
                    FrameWidth = def.FrameWidth,
                    FrameHeight = def.FrameHeight,
                    Steps = def.Steps,
                    Across = def.Across,
                    PerSecond = def.PerSecond,
                };
            }
            else if (nameOk) failedAssets.Add(def.Name);
        }

        foreach (var def in biome.Drops)
        {
            string path = "drop:" + def.Name;
            bool nameOk = AcceptName(def.Name, "Drop", path);
            LoadedPng? loaded = LoadPng(report, root, def.File, path + ":" + def.File, $"Drop sprite '{def.Name}'");
            if (nameOk && loaded is not null)
            {
                if (loaded.Image.Width > 2048 || loaded.Image.Height > 2048)
                {
                    report.Error(ValidationCodes.InvalidSpriteDefinition, path,
                        $"Drop sprite '{def.Name}' ('{loaded.RelativePath}') is {loaded.Image.Width} x {loaded.Image.Height}; the limit is 2048 x 2048.");
                    failedAssets.Add(def.Name);
                }
                else
                {
                    drops[def.Name] = new ResolvedDrop
                    {
                        Name = def.Name,
                        File = "drop-" + def.Name + ".png",
                        SourcePath = loaded.RelativePath,
                        Image = loaded.Image,
                        Bytes = loaded.Bytes,
                    };
                }
            }
            else if (nameOk) failedAssets.Add(def.Name);
        }

        var textsById = new Dictionary<string, BiomeText>(StringComparer.Ordinal);
        var usedTextIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in biome.Texts)
        {
            string path = "text:" + text.Id;
            bool ok = true;
            if (string.IsNullOrEmpty(text.Id) || !PathRules.IsIdentifier(text.Id, 3, 64, allowDot: true, allowHyphen: true))
            {
                report.Error(ValidationCodes.InvalidTextId, path, $"Text id '{text.Id}' is invalid: use 3-64 letters, digits, '_', '.' or '-', starting with a letter.");
                ok = false;
            }
            if (string.IsNullOrWhiteSpace(text.Title) || text.Title.Length > 64 || text.Title.Any(c => char.IsControl(c)))
            {
                report.Error(ValidationCodes.InvalidTextTitle, path, "Text title must be 1-64 printable characters.");
                ok = false;
            }
            if (string.IsNullOrWhiteSpace(text.Caption) || text.Caption.Length > 420 || text.Caption.Any(c => char.IsControl(c) && c != '\n'))
            {
                report.Error(ValidationCodes.InvalidTextCaption, path, "Text caption must be 1-420 characters (newlines allowed, other control characters not).");
                ok = false;
            }
            if (!ok) continue;
            if (!textsById.TryAdd(text.Id, text))
            {
                report.Error(ValidationCodes.DuplicateTextId, path, $"Text id '{text.Id}' is defined more than once.");
            }
        }

        int logicalRoomCount = biome.Rooms.Count + biome.ProceduralRooms.Count + biome.HybridRooms.Count;
        if (logicalRoomCount == 0)
            report.Error(ValidationCodes.MissingRooms, "rooms", "No rooms are defined; call AddRoom(...), AddProceduralRoom(...) or AddHybridRoom(...) at least once.");
        if (logicalRoomCount > 200)
            report.Error(ValidationCodes.RoomTooLarge, "rooms", "At most 200 rooms are supported by the drawing plan.");

        var declaredRoomNames = new HashSet<string>(biome.Rooms.Select(r => r.Name), StringComparer.Ordinal);
        var generatedLogicalNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in biome.ProceduralRooms) { declaredRoomNames.Add(def.Name); generatedLogicalNames.Add(def.Name); }
        foreach (var def in biome.HybridRooms) { declaredRoomNames.Add(def.Name); generatedLogicalNames.Add(def.Name); }
        var resolvedRooms = new List<ResolvedRoom>();
        var roomByName = new Dictionary<string, ResolvedRoom>(StringComparer.Ordinal);
        var roomVariants = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var generatedRooms = new List<ResolvedGeneratedRoom>();
        foreach (var roomRef in biome.Rooms)
        {
            var room = ResolveRoom(biome, roomRef, root, textsById, usedTextIds, report);
            if (room is not null)
            {
                resolvedRooms.Add(room);
                roomByName[room.Name] = room;
            }
        }
        GeneratedRoomResolver.ResolveAll(biome, root, textsById, usedTextIds, report, resolvedRooms, roomByName, roomVariants, generatedRooms);
        foreach (var textId in textsById.Keys)
            if (!usedTextIds.Contains(textId))
                report.Warning(ValidationCodes.TextWithoutMarker, "text:" + textId, $"Text '{textId}' is not used by any Examinable marker.");

        foreach (var placement in biome.Placements)
        {
            string issuePath = $"placement:{placement.Room}/{placement.AssetName}";
            if (!declaredRoomNames.Contains(placement.Room))
            {
                report.Error(ValidationCodes.MissingPlacementTarget, issuePath, $"Placement refers to room '{placement.Room}', which is not defined.");
                continue;
            }
            if (generatedLogicalNames.Contains(placement.Room))
            {
                report.Error(ProceduralCodes.PlacementTargetGeneratedRoom, issuePath,
                    $"Placement targets generated room '{placement.Room}' whose variants differ in geometry; target an authored room instead.");
                continue;
            }
            if (!roomByName.TryGetValue(placement.Room, out var room)) continue;
            switch (placement.Kind)
            {
                case DecorationKind.Picture:
                    if (!pictures.TryGetValue(placement.AssetName, out var picture))
                    {
                        if (!declaredNames.Contains(placement.AssetName))
                            report.Error(ValidationCodes.MissingPlacementTarget, issuePath, $"Placement refers to picture '{placement.AssetName}', which is not defined.");
                        continue;
                    }
                    ResolvePicturePlacement(room, picture, placement, issuePath, report);
                    break;
                case DecorationKind.Moving:
                    if (!moving.TryGetValue(placement.AssetName, out var movingAsset))
                    {
                        if (!declaredNames.Contains(placement.AssetName))
                            report.Error(ValidationCodes.MissingPlacementTarget, issuePath, $"Placement refers to moving sprite '{placement.AssetName}', which is not defined.");
                        continue;
                    }
                    if (!Depths.Contains(placement.Depth))
                    {
                        report.Error(ValidationCodes.InvalidPlacement, issuePath, $"Depth '{placement.Depth}' is invalid; use back, room, over or front.");
                        continue;
                    }
                    if (placement.X < 0 || placement.Y < 0 || placement.X + movingAsset.FrameWidth > room.Width * 24 || placement.Y + movingAsset.FrameHeight > room.Height * 24)
                    {
                        report.Error(ValidationCodes.PlacementOutOfBounds, issuePath, $"Moving sprite '{movingAsset.Name}' at ({placement.X},{placement.Y}) does not fit inside room '{room.Name}' ({room.Width * 24} x {room.Height * 24} px).");
                        continue;
                    }
                    room.Moving.Add(new ResolvedPlacement
                    {
                        X = placement.X, Y = placement.Y, Depth = placement.Depth, Moving = movingAsset,
                    });
                    break;
                case DecorationKind.Drop:
                    if (!drops.TryGetValue(placement.AssetName, out var drop))
                    {
                        if (!declaredNames.Contains(placement.AssetName))
                            report.Error(ValidationCodes.MissingPlacementTarget, issuePath, $"Placement refers to drop sprite '{placement.AssetName}', which is not defined.");
                        continue;
                    }
                    if (placement.Wide < 1 || placement.Fall < 1)
                    {
                        report.Error(ValidationCodes.InvalidPlacement, issuePath, "Drop wide and fall must be at least 1 pixel.");
                        continue;
                    }
                    if (placement.Count is < 1 or > 64)
                    {
                        report.Error(ValidationCodes.InvalidPlacement, issuePath, $"Drop count must be between 1 and 64 (got {placement.Count}).");
                        continue;
                    }
                    if (!double.IsFinite(placement.Seconds) || placement.Seconds is < 0.2 or > 60)
                    {
                        report.Error(ValidationCodes.InvalidPlacement, issuePath, "Drop seconds must be between 0.2 and 60.");
                        continue;
                    }
                    int left = placement.X - placement.Wide / 2;
                    int right = placement.X + (placement.Wide - placement.Wide / 2);
                    if (left < 0 || right > room.Width * 24 || placement.Y < 0 || placement.Y + placement.Fall > room.Height * 24)
                    {
                        report.Error(ValidationCodes.PlacementOutOfBounds, issuePath,
                            $"Drop area (x {left}..{right}, y {placement.Y}..{placement.Y + placement.Fall}) does not fit inside room '{room.Name}' ({room.Width * 24} x {room.Height * 24} px).");
                        continue;
                    }
                    room.Drops.Add(new ResolvedPlacement
                    {
                        X = placement.X, Y = placement.Y, Depth = "room", Drop = drop,
                        Wide = placement.Wide, Fall = placement.Fall, Count = placement.Count, Seconds = placement.Seconds,
                    });
                    break;
            }
        }
        foreach (var room in resolvedRooms)
        {
            if (room.Pictures.Count + room.Indoors.Length > 64 || room.Moving.Count > 32 || room.Drops.Count > 8)
                report.Error(ValidationCodes.TooManyDecorations, "room:" + room.Name,
                    $"Room '{room.Name}' has too many decorations (max 64 pictures including indoor back walls, 32 moving sprites, 8 drop emitters; got {room.Pictures.Count + room.Indoors.Length}, {room.Moving.Count}, {room.Drops.Count}).");
        }

        var poolNames = new HashSet<string>(StringComparer.Ordinal);
        var roomUsage = new Dictionary<string, int>(StringComparer.Ordinal);
        var poolRooms = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (biome.Pools.Count == 0) report.Error(ValidationCodes.NoPools, "graph", "No pools are defined; add at least one pool with AddPool(...).");
        foreach (var pool in biome.Pools)
        {
            string path = "pool:" + pool.Name;
            if (!poolNames.Add(pool.Name))
            {
                report.Error(ValidationCodes.NoPools, path, $"Pool '{pool.Name}' is defined more than once.");
                continue;
            }
            if (pool.Rooms.Count == 0)
            {
                report.Error(ValidationCodes.EmptyPool, path, $"Pool '{pool.Name}' is empty.");
                continue;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var roomName in pool.Rooms)
            {
                if (!declaredRoomNames.Contains(roomName))
                {
                    report.Error(ValidationCodes.UnknownPoolRoom, path, $"Pool '{pool.Name}' names room '{roomName}', which is not defined.");
                    continue;
                }
                if (!seen.Add(roomName))
                {
                    report.Error(ValidationCodes.DuplicatePoolRoom, path, $"Pool '{pool.Name}' lists room '{roomName}' more than once.");
                    continue;
                }
                roomUsage[roomName] = roomUsage.GetValueOrDefault(roomName) + 1;
            }
            poolRooms[pool.Name] = seen;
        }
        var logicalRoomNames = biome.Rooms.Select(r => r.Name)
            .Concat(biome.ProceduralRooms.Select(p => p.Name))
            .Concat(biome.HybridRooms.Select(h => h.Name));
        foreach (string roomName in logicalRoomNames)
        {
            int count = roomUsage.GetValueOrDefault(roomName);
            if (count == 0) report.Error(ValidationCodes.RoomNotInAnyPool, "room:" + roomName, $"Room '{roomName}' is not in any pool, so no run can visit it.");
            else if (count > 1) report.Error(ValidationCodes.RoomInMultiplePools, "room:" + roomName, $"Room '{roomName}' is listed in {count} pools; each room may belong to exactly one pool.");
        }
        if (biome.Ways.Count == 0) report.Error(ValidationCodes.NoWays, "graph", "No ways are defined; add at least one with AddWay(pool, pool, ...).");
        var usedPools = new HashSet<string>(StringComparer.Ordinal);
        var seenWays = new HashSet<string>(StringComparer.Ordinal);
        foreach (var way in biome.Ways)
        {
            string path = "way:" + string.Join(">", way);
            if (way.Length == 0)
            {
                report.Error(ValidationCodes.WayEmpty, path, "A way must name at least one pool.");
                continue;
            }
            if (!seenWays.Add(string.Join("\u001f", way)))
                report.Error(ValidationCodes.DuplicateWay, path, "This way is listed more than once.");
            foreach (var group in way.GroupBy(p => p, StringComparer.Ordinal))
            {
                string poolName = group.Key;
                usedPools.Add(poolName);
                if (!poolRooms.TryGetValue(poolName, out var rooms))
                {
                    report.Error(ValidationCodes.WayUnknownPool, path, $"Way refers to pool '{poolName}', which is not defined.");
                    continue;
                }
                if (rooms.Count < group.Count())
                    report.Error(ValidationCodes.PoolTooSmall, path, $"Way uses pool '{poolName}' {group.Count()} times but it has only {rooms.Count} room(s).");
            }
        }
        foreach (var pool in biome.Pools)
            if (!usedPools.Contains(pool.Name) && poolNames.Contains(pool.Name))
                report.Warning(ValidationCodes.PoolUnused, "pool:" + pool.Name, $"Pool '{pool.Name}' is not used by any way.");

        if (!double.IsFinite(biome.MobDensity) || biome.MobDensity <= 0 || biome.MobDensity > 10)
            report.Error(ValidationCodes.InvalidMobDensity, "biome:MobDensity", $"MobDensity must be greater than 0 and at most 10 (got {biome.MobDensity}).");
        if (biome.Enemies.Count == 0)
            report.Warning(ValidationCodes.NoEnemies, "enemies", "No enemies are configured; this biome will have no stock enemy spawns.");
        EnemyCatalogFile? catalog = null;
        string catalogPath = "";
        if (biome.Enemies.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(biome.EnemyCatalog))
            {
                report.Error(ValidationCodes.EnemyCatalogMissing, "enemies", "Enemies are configured but no enemy catalog is supplied. Set biome.EnemyCatalog to an explicit 'bf-enemy-catalog/1' JSON file (the framework bundles no game enemy database).");
            }
            else if (!PathRules.TryResolveFile(root, biome.EnemyCatalog, out catalogPath, out string catalogFull, out string pathError))
            {
                report.Error(ValidationCodes.UnsafeAssetPath, "enemyCatalog", $"Enemy catalog path '{biome.EnemyCatalog}' is not allowed: {pathError}.");
            }
            else if (!File.Exists(catalogFull))
            {
                report.Error(ValidationCodes.EnemyCatalogMissing, "enemyCatalog", $"Enemy catalog file '{catalogPath}' was not found under the project root.");
            }
            else
            {
                string json;
                try { json = File.ReadAllText(catalogFull); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    json = "";
                    report.Error(ValidationCodes.EnemyCatalogInvalid, "enemyCatalog", $"Enemy catalog '{catalogPath}' could not be read: {ex.Message}");
                }
                if (json.Length > 0 && !EnemyCatalogLoader.TryParse(json, out catalog, out string catalogError))
                    report.Error(ValidationCodes.EnemyCatalogInvalid, "enemyCatalog", $"Enemy catalog '{catalogPath}': {catalogError}.");
            }
        }
        var seenMobs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var enemy in biome.Enemies)
        {
            string path = "enemy:" + enemy.Mob;
            if (string.IsNullOrWhiteSpace(enemy.Mob))
            {
                report.Error(ValidationCodes.UnsupportedEnemy, path, "Enemy mob name is empty.");
                continue;
            }
            if (catalog is not null)
            {
                if (!catalog.Enemies.TryGetValue(enemy.Mob, out var entry))
                    report.Error(ValidationCodes.EnemyNotInCatalog, path,
                        $"Enemy '{enemy.Mob}' is not present in the supplied enemy catalog '{catalogPath}'. Add its entry from your local game data, or remove this spawn.");
                else
                {
                    if (!entry.Active)
                        report.Error(ValidationCodes.EnemyInactive, path, $"Enemy '{enemy.Mob}' is marked inactive in the supplied catalog and cannot be selected by the game.");
                    if (entry.Dlc)
                        report.Error(ValidationCodes.EnemyDlc, path, $"Enemy '{enemy.Mob}' is marked as DLC in the supplied catalog; it is not available to every player.");
                }
            }
            else if (string.IsNullOrWhiteSpace(biome.EnemyCatalog))
            {
            }
            else if (!PathRules.TryResolveFile(root, biome.EnemyCatalog, out _, out _, out _))
            {
            }
            if (!seenMobs.Add(enemy.Mob))
                report.Error(ValidationCodes.DuplicateEnemy, path, $"Enemy '{enemy.Mob}' is configured more than once.");
            if (!double.IsFinite(enemy.QuantityFactor) || enemy.QuantityFactor <= 0 || enemy.QuantityFactor > 100)
                report.Error(ValidationCodes.InvalidEnemyQuantity, path, "quantityFactor must be greater than 0 and at most 100.");
            if (enemy.MinDifficulty is < 0 or > 5)
                report.Error(ValidationCodes.InvalidEnemyDifficulty, path, "minDifficulty must be between 0 and 5.");
            if (enemy.MaxDifficulty is { } maxDifficulty && (maxDifficulty is < 0 or > 5 || maxDifficulty < enemy.MinDifficulty))
                report.Error(ValidationCodes.InvalidEnemyDifficulty, path, "maxDifficulty must be between 0 and 5 and at least minDifficulty.");
            if (enemy.MinCombatRoomsBefore is < 0 or > 32)
                report.Error(ValidationCodes.InvalidEnemyCombatRooms, path, "minCombatRoomsBefore must be between 0 and 32.");
            if (enemy.MaxCombatRoomsBefore is { } maxCombat && (maxCombat < enemy.MinCombatRoomsBefore || maxCombat > 64))
                report.Error(ValidationCodes.InvalidEnemyCombatRooms, path, "maxCombatRoomsBefore must be at least minCombatRoomsBefore and at most 64.");
            if (enemy.PackSize is { } pack && (pack.Length != 2 || pack[0] < 1 || pack[1] < pack[0] || pack[1] > 20))
                report.Error(ValidationCodes.InvalidEnemyPackSize, path, "packSize must be [least, most] with 1 <= least <= most <= 20.");
        }

        EnemyEstimate? estimate = null;
        if (catalog is not null && biome.Enemies.Count > 0 && resolvedRooms.Count > 0 && biome.Pools.Count > 0 && biome.Ways.Count > 0)
        {
            try
            {
                estimate = EnemyEstimator.Simulate(resolvedRooms, biome, catalog);
                foreach (var enemy in biome.Enemies)
                {
                    if (!catalog.Enemies.ContainsKey(enemy.Mob) || !estimate.MeanByKind.TryGetValue(enemy.Mob, out double mean)) continue;
                    int eligible = estimate.EligibleLevelsByKind.GetValueOrDefault(enemy.Mob);
                    if (eligible > 0 && mean == 0)
                        report.Error(ValidationCodes.EnemyNeverSpawns, "enemy:" + enemy.Mob,
                            $"Enemy '{enemy.Mob}' is configured but the planning model places none of it in {estimate.LevelsSimulated} simulated levels. Check catalog fields (minPfSize, pfCost, maxPerPlatform/room), quantityFactor, MobDensity, room floors and minCombatRoomsBefore/minDifficulty.");
                    else if (estimate.AbsenceRateByKind.GetValueOrDefault(enemy.Mob) > 0.02)
                        report.Warning(ValidationCodes.EnemySpawnVariance, "enemy:" + enemy.Mob,
                            $"Planning estimate only: '{enemy.Mob}' is absent in {estimate.AbsenceRateByKind[enemy.Mob] * 100:0}% of eligible simulated runs ({estimate.AbsentLevelsByKind.GetValueOrDefault(enemy.Mob)}/{eligible}).");
                }
                if (estimate.MaxInRoom > 8)
                    report.Warning(ValidationCodes.EnemyCrowdEstimate, "enemies", $"Planning estimate only: up to {estimate.MaxInRoom} enemies land in one room (above the usual limit of 8).");
                if (estimate.LevelsSimulated > 0 && estimate.MeanTotal < 1)
                    report.Warning(ValidationCodes.EnemyCrowdEstimate, "enemies", $"Planning estimate only: mean {estimate.MeanTotal:0.0} enemies per level; most rooms will be empty.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
            {
                report.Warning(ValidationCodes.EnemyCrowdEstimate, "enemies", "Enemy estimate could not be simulated for this configuration: " + ex.Message);
            }
        }
        foreach (var resolvedRoom in resolvedRooms)
        {
            string id = resolvedRoom.Id;
            if (StockCatalog.LevelIds.Contains(id))
                report.Error(ValidationCodes.StockIdCollision, "room:" + resolvedRoom.Name, $"Room id '{id}' collides with a stock room id.");
        }
        var featureContext = new BiomeValidationContext
        {
            Biome = biome,
            ProjectRoot = root,
            Rooms = resolvedRooms,
            RoomByName = roomByName,
            Report = report,
        };
        foreach (var feature in BiomeFeatures.Validators)
        {
            try
            {
                feature.Validate(featureContext);
            }
            catch (Exception ex)
            {
                report.Error(ValidationCodes.FeatureFailed, "feature:" + feature.Name,
                    $"Feature '{feature.Name}' failed while validating: {ex.Message}");
            }
        }

        long variety = 0;
        if (report.IsValid)
        {
            try
            {
                WayTable table = biome.HasRouteConfiguration
                    ? biome.BuildWayTable()
                    : new WayTable(
                        biome.Pools.GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Rooms.ToArray(), StringComparer.Ordinal),
                        biome.Ways.Select(w => w.ToArray()).ToArray());
                variety = GraphPlanBuilder.Variety(table);
            }
            catch (RouteCompileException ex)
            {
                report.Error(RouteValidationCodes.CompileFailed, "routes", "Route compilation failed while computing variety: " + ex.Message);
            }
            catch (ArgumentException)
            {
            }
        }

        if (!report.IsValid || pattern is null || skyImage is null || skyBytes is null)
            return new(report, null);

        var resolved = new ResolvedBiome
        {
            Biome = biome,
            ProjectRoot = root,
            FloorPattern = pattern,
            Palette = ArtPalette.From(pattern),
            SkyFile = "sky.png",
            SkyImage = skyImage,
            SkyBytes = skyBytes,
            Layers = layers,
            Pictures = pictures,
            Moving = moving,
            Drops = drops,
            Rooms = resolvedRooms,
            RoomByName = roomByName,
            RoomVariants = roomVariants,
            GeneratedRooms = generatedRooms,
            Variety = variety,
            CrowdEstimate = estimate?.MeanTotal ?? 0,
            EnemyCatalog = catalog,
            EnemyEstimate = estimate,
        };
        return new(report, resolved);
    }

    private static string LayerFileName(int index, string sourceRelativePath)
    {
        string stem = PathRules.SafeFileStem(Path.GetFileNameWithoutExtension(sourceRelativePath)) ?? "layer";
        return $"bg-{index}-{stem}.png";
    }

    private static bool IsOpaque(PngImage image)
    {
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).A != 255) return false;
        return true;
    }

    private static LoadedPng? LoadPng(ValidationReport report, string root, string? relative, string issuePath, string what)
    {
        if (string.IsNullOrWhiteSpace(relative))
        {
            report.Error(ValidationCodes.UnsafeAssetPath, issuePath, $"{what} path is empty.");
            return null;
        }
        if (!PathRules.TryResolveFile(root, relative, out string relativePath, out string fullPath, out string error))
        {
            report.Error(ValidationCodes.UnsafeAssetPath, issuePath, $"{what} path '{relative}' is not allowed: {error}.");
            return null;
        }
        if (!string.Equals(Path.GetExtension(relativePath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            report.Error(ValidationCodes.UnsupportedAssetType, issuePath, $"{what} '{relativePath}' must be a .png file.");
            return null;
        }
        if (!File.Exists(fullPath))
        {
            report.Error(ValidationCodes.MissingAsset, issuePath, $"{what} file '{relativePath}' was not found under the project root.");
            return null;
        }
        byte[] bytes;
        try { bytes = File.ReadAllBytes(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Error(ValidationCodes.MissingAsset, issuePath, $"{what} file '{relativePath}' could not be read: {ex.Message}");
            return null;
        }
        try
        {
            var image = PngImage.Decode(bytes);
            return new LoadedPng(relativePath, image, bytes);
        }
        catch (PngFormatException ex)
        {
            report.Error(ValidationCodes.InvalidPng, issuePath, $"{what} '{relativePath}' is not a readable PNG: {ex.Message}.");
            return null;
        }
    }

    private static void ResolvePicturePlacement(ResolvedRoom room, ResolvedPicture picture, DecorationPlacement placement, string issuePath, ValidationReport report)
    {
        bool ok = true;
        if (!Depths.Contains(placement.Depth))
        {
            report.Error(ValidationCodes.InvalidPlacement, issuePath, $"Depth '{placement.Depth}' is invalid; use back, room, over or front.");
            ok = false;
        }
        if (!double.IsFinite(placement.Rate) || placement.Rate is <= 0 or >= 2)
        {
            report.Error(ValidationCodes.InvalidPlacement, issuePath, "Picture rate must be greater than 0 and below 2.");
            ok = false;
        }
        if (!double.IsFinite(placement.Size) || placement.Size is <= 0 or > 16)
        {
            report.Error(ValidationCodes.InvalidPlacement, issuePath, "Picture size must be greater than 0 and at most 16.");
            ok = false;
        }
        if (!double.IsFinite(placement.Alpha) || placement.Alpha is <= 0 or > 1)
        {
            report.Error(ValidationCodes.InvalidPlacement, issuePath, "Picture alpha must be greater than 0 and at most 1.");
            ok = false;
        }
        if (!double.IsFinite(placement.Pulse) || placement.Pulse is < 0 or >= 1)
        {
            report.Error(ValidationCodes.InvalidPlacement, issuePath, "Picture pulse must be 0 or greater and below 1.");
            ok = false;
        }
        int x = placement.X, y = placement.Y;
        if (placement.FloorAnchored)
        {
            if (placement.Column < 0 || placement.Column >= room.Width || placement.FloorRow < 0 || placement.FloorRow >= room.Height)
            {
                report.Error(ValidationCodes.InvalidPlacement, issuePath,
                    $"Floor placement column {placement.Column}, row {placement.FloorRow} is outside room '{room.Name}' ({room.Width} x {room.Height} cells).");
                return;
            }
            if (room.At(placement.Column, placement.FloorRow) != 1)
            {
                report.Error(ValidationCodes.InvalidPlacement, issuePath,
                    $"Floor placement at column {placement.Column}, row {placement.FloorRow} in room '{room.Name}' does not stand on stone.");
                return;
            }
            x = placement.Column * 24 + placement.OffsetX;
            y = placement.FloorRow * 24 - picture.Image.Height + placement.OffsetY;
        }
        if (!ok) return;
        if (x < 0 || y < 0 || x + picture.Image.Width > room.Width * 24 || y + picture.Image.Height > room.Height * 24)
        {
            report.Error(ValidationCodes.PlacementOutOfBounds, issuePath,
                $"Picture '{picture.Name}' at ({x},{y}) size {picture.Image.Width} x {picture.Image.Height} does not fit inside room '{room.Name}' ({room.Width * 24} x {room.Height * 24} px).");
            return;
        }
        room.Pictures.Add(new ResolvedPlacement
        {
            X = x, Y = y, Depth = placement.Depth, Rate = placement.Rate, Size = placement.Size,
            Alpha = placement.Alpha, Pulse = placement.Pulse, Picture = picture,
        });
    }

    private static double EstimateCrowd(List<ResolvedRoom> rooms, double density)
    {
        double total = 0;
        foreach (var room in rooms)
        {
            int floors = 0, widthSum = 0;
            for (int y = 4; y < room.Height; y++)
            {
                int x = 0;
                while (x < room.Width)
                {
                    int a = x;
                    while (x < room.Width && room.Collision[y * room.Width + x] == 1 && room.Collision[(y - 1) * room.Width + x] is 0 or 2) x++;
                    if (x - a >= 3) { floors++; widthSum += x - a; }
                    if (x == a) x++;
                }
            }
            total += (2 + 0.55 * floors + widthSum / 30.0) * density;
        }
        return total;
    }

    private static ResolvedRoom? ResolveRoom(Biome biome, RoomReference roomRef, string root, Dictionary<string, BiomeText> texts, HashSet<string> usedTextIds, ValidationReport report)
    {
        string name = roomRef.Name;
        string path = "room:" + name;
        if (!PathRules.TryResolveFile(root, roomRef.TemplatePath, out string relativePath, out string fullPath, out string error))
        {
            report.Error(ValidationCodes.RoomUnsafePath, path, $"Room template path '{roomRef.TemplatePath}' is not allowed: {error}.");
            return null;
        }
        if (!File.Exists(fullPath))
        {
            report.Error(ValidationCodes.RoomFileMissing, path, $"Room template file '{relativePath}' was not found under the project root.");
            return null;
        }
        string json;
        try { json = File.ReadAllText(fullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Error(ValidationCodes.RoomFileMissing, path, $"Room template file '{relativePath}' could not be read: {ex.Message}");
            return null;
        }
        if (!RoomTemplateLoader.TryParse(json, out var template, out string parseError) || template is null)
        {
            report.Error(ValidationCodes.RoomFileInvalid, path, $"Room '{name}' ({relativePath}): {parseError}");
            return null;
        }

        return RoomTemplateValidator.Resolve(template, name, biome.RoomPrefix + name, relativePath, texts, usedTextIds, report);
    }
}
