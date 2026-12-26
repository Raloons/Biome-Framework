using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using BiomeFramework.Imaging;
using BiomeFramework.Selection;

namespace BiomeFramework.Building;

public sealed record CompileFilesResult(ValidationReport Report, IReadOnlyDictionary<string, byte[]>? Files, ResolvedBiome? Resolved);

public static class BiomeCompiler
{
    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static ValidationReport Validate(Biome biome, string projectRoot) => BiomeValidator.Validate(biome, projectRoot);

    public static CompileFilesResult CreateFiles(Biome biome, string projectRoot)
    {
        var resolution = BiomeResolver.Resolve(biome, projectRoot);
        if (!resolution.Report.IsValid || resolution.Resolved is null)
            return new(resolution.Report, null, null);
        return new(resolution.Report, BuildFiles(resolution.Resolved), resolution.Resolved);
    }

    public static BiomeBuildResult Build(Biome biome, string projectRoot, string outputDirectory, BiomeBuildOptions? options = null)
    {
        options ??= new BiomeBuildOptions();
        if (options.RequireGameTools && !options.UseGameTools)
            throw new BiomeBuildException("RequireGameTools cannot be combined with UseGameTools=false.");
        var compiled = CreateFiles(biome, projectRoot);
        if (!compiled.Report.IsValid || compiled.Files is null || compiled.Resolved is null)
            return new BiomeBuildResult { Report = compiled.Report, Success = false };

        string outDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parent = Path.GetDirectoryName(outDir) ?? throw new BiomeBuildException($"Output directory '{outDir}' has no parent folder.");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, "." + Path.GetFileName(outDir) + ".bf-tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            WriteFiles(staging, compiled.Files);
            var notes = new List<string>();

            bool paks = false;
            if (options.UseGameTools)
            {
                string? tool = DccmTool.Find(options.MdkRoot);
                if (tool is null)
                {
                    if (options.RequireGameTools)
                        throw new BiomeBuildException(
                            "DCCMTool was not found (set DCCM_MDK_ROOT or --mdk-root to the Dead Cells Core Modding MDK folder). " +
                            "Add --require-tools only when the local MDK with tools/DCCMTool.exe is installed, or omit it to skip .pak packages.");
                    notes.Add("DCCMTool was not found (set DCCM_MDK_ROOT); biome_rooms.pak and biome_environment.pak were skipped.");
                }
                else
                {
                    BuildPaks(staging, compiled.Resolved, compiled.Files, tool);
                    paks = true;
                }
            }

            bool mods = false;
            if (options.CompileMods)
            {
                string mdkRoot = options.MdkRoot ?? Environment.GetEnvironmentVariable("DCCM_MDK_ROOT") ?? "";
                if (string.IsNullOrWhiteSpace(mdkRoot) || !Directory.Exists(Path.Combine(mdkRoot, "build")))
                    throw new BiomeBuildException("Compiling mods needs DCCM_MDK_ROOT (and DCCM_MDK_ROOT/build) to point at the Dead Cells Core Modding MDK of a local game install.");
                CompileMods(staging, compiled.Resolved, mdkRoot);
                mods = true;
            }

            var manifestBytes = WriteManifest(staging, biome);
            string manifestSha = DeterministicZip.Sha256(manifestBytes);

            if (options.CleanOutput)
            {
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
                Directory.Move(staging, outDir);
            }
            else
            {
                Directory.CreateDirectory(outDir);
                foreach (string file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(staging, file);
                    string target = Path.Combine(outDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }
                Directory.Delete(staging, true);
            }

            return new BiomeBuildResult
            {
                Report = compiled.Report,
                Success = true,
                OutputDirectory = outDir,
                Files = compiled.Files,
                ManifestSha256 = manifestSha,
                PaksBuilt = paks,
                ModsCompiled = mods,
                Notes = notes,
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            throw;
        }
    }


    private static Dictionary<string, byte[]> BuildFiles(ResolvedBiome resolved)
    {
        var biome = resolved.Biome;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        void Put(string path, byte[] bytes) => files[path] = bytes;
        void PutText(string path, string text) => Put(path, Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));

        string biomeJson = PrettyText(ProfileObject(biome, resolved));
        PutText("game/biome.json", biomeJson);
        PutText("mods/environment/biome.json", biomeJson);
        PutText("mods/playable/biome.json", biomeJson);

        string folder = biome.PicturesFolder;
        var planFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        void PutPlan(string name, byte[] bytes) => planFiles[folder + name] = bytes;
        PutPlan("atlas.png", AtlasBuilder.Build(resolved.FloorPattern).Encode());
        PutPlan(resolved.SkyFile, resolved.SkyBytes);

        var planLayers = new List<LayerDto>();
        foreach (var layer in resolved.Layers)
        {
            PutPlan(layer.File, layer.Bytes);
            planLayers.Add(new LayerDto(folder + layer.File, layer.Image.Width, layer.Image.Height, layer.RateX, layer.RateY, layer.Ground, layer.At, layer.Drift));
        }
        foreach (var picture in resolved.Pictures.Values) PutPlan(picture.File, picture.Bytes);
        foreach (var moving in resolved.Moving.Values) PutPlan(moving.File, moving.Bytes);
        foreach (var drop in resolved.Drops.Values) PutPlan(drop.File, drop.Bytes);

        var planRooms = new Dictionary<string, RoomPlanDto>(StringComparer.Ordinal);
        foreach (var room in resolved.Rooms)
        {
            var pictures = new List<PictureDto>();
            for (int i = 0; i < room.Indoors.Length; i++)
            {
                var (x0, y0, x1, y1) = room.Indoors[i];
                int w = (x1 - x0 + 1) * 24, h = (y1 - y0 + 1) * 24;
                string file = $"wall-{room.Name.ToLowerInvariant()}-{i}.png";
                PutPlan(file, ProceduralArt.Wall(w, h, resolved.Palette).Encode());
                pictures.Add(new PictureDto(folder + file, x0 * 24, y0 * 24, w, h, 1, 1, "room", 1, 0));
            }
            foreach (var p in room.Pictures)
                pictures.Add(new PictureDto(folder + p.Picture!.File, p.X, p.Y, p.Picture.Image.Width, p.Picture.Image.Height, p.Rate, p.Size, p.Depth, p.Alpha, p.Pulse));
            var moving = room.Moving.Select(m => new MovingDto(
                folder + m.Moving!.File, m.Moving.Image.Width, m.Moving.Image.Height, m.X, m.Y, m.Moving.FrameWidth, m.Moving.FrameHeight,
                m.Moving.Steps, m.Moving.Across, m.Moving.PerSecond, m.Depth)).ToArray();
            var drops = room.Drops.Select(d => new DropsDto(
                folder + d.Drop!.File, d.Drop.Image.Width, d.Drop.Image.Height, d.X, d.Y, d.Wide, d.Fall, d.Count, d.Seconds)).ToArray();
            int[] mass = room.Mass is null ? [] : [room.Mass[0], Math.Min(room.Mass[1] + 1, room.Width - 1) - room.Mass[0]];
            var looseSet = new SortedSet<int>();
            foreach (var marker in room.Markers)
            {
                if (marker.Type == "Elevator")
                {
                    foreach (int y in new[] { marker.Y + 1, marker.Y + marker.H })
                    {
                        if (y < 0 || y >= room.Height) continue;
                        for (int x = marker.X; x < marker.X + marker.W; x++)
                        {
                            int idx = y * room.Width + x;
                            if (room.Collision[idx] == 0) looseSet.Add(idx);
                        }
                    }
                }
                else if (marker.Type == "UnstablePF")
                {
                    int y = marker.Y + 1;
                    if (y >= 0 && y < room.Height)
                        for (int x = marker.X; x < marker.X + marker.W; x++) looseSet.Add(y * room.Width + x);
                }
            }
            int[] loose = [.. looseSet];
            planRooms[room.Id] = new RoomPlanDto(room.Width, room.Height, room.West, mass, CollisionSha(room.Collision), room.Collision, loose, [.. pictures], moving, drops);
        }
        PutText("mods/environment/texts.json", PrettyText(biome.Texts.Select(t => new Dictionary<string, object>
        {
            ["id"] = t.Id, ["title"] = t.Title, ["caption"] = t.Caption,
        })));

        PutText("mods/playable/way.json", PrettyText(WayObject(biome)));
        var levelObject = LevelObject(biome);

        var layoutRooms = new Dictionary<string, object>();
        foreach (var room in resolved.Rooms)
        {
            var markersExport = room.Markers.Select(m => new MarkerForExport(m.Type, m.X, m.Y, m.W, m.H, m.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToArray())).ToArray();
            string tmx = TmxWriter.Write(new RoomDefinitionForExport(room.Width, room.Height, room.Collision, room.Link, markersExport));
            string roomId = room.Id;
            PutText($"game/rooms/tmx/Common/{roomId}.tmx", tmx);

            var row = RoomRow(roomId, biome.RoomIndexBase + resolved.Rooms.IndexOf(room));
            string rowText = PrettyText(row);
            PutText($"mods/playable/rooms/{roomId}.json", rowText);
            PutText($"game/rooms/data.cdb_/room/{roomId}.json", rowText);

            var markerObjects = room.Markers.Select(m =>
            {
                var obj = new Dictionary<string, object?>
                {
                    ["type"] = m.Type, ["x"] = m.X, ["y"] = m.Y, ["w"] = m.W, ["h"] = m.H,
                };
                foreach (var (key, value) in m.Properties) obj[key] = value;
                return obj;
            }).ToArray();
            layoutRooms[roomId] = new Dictionary<string, object?>
            {
                ["width"] = room.Width, ["height"] = room.Height, ["west"] = room.West, ["east"] = room.East,
                ["collision"] = room.Collision, ["link"] = room.Link, ["collisionSha256"] = CollisionSha(room.Collision),
                ["markers"] = markerObjects, ["lifts"] = Array.Empty<object>(), ["inside"] = room.Indoors.Select(b => new[] { b.X0, b.Y0, b.X1, b.Y1 }).ToArray(),
                ["flights"] = Array.Empty<object>(), ["mass"] = room.Mass,
            };
            PutText($"layout/{room.Name}.txt", LayoutText(room));
        }
        PutText("game/rooms/col.tsx", TmxWriter.ColTsx);
        PutText("game/rooms/lnk.tsx", TmxWriter.LnkTsx);
        PutText("layout/rooms.json", CompactText(new Dictionary<string, object> { ["schema"] = "bf-biome-layout/1", ["rooms"] = layoutRooms }));

        // Optional deterministic variant map: written only when procedural/hybrid rooms exist so
        // authored-only outputs stay byte-for-byte unchanged.
        bool hasRoomVariants = resolved.RoomVariants.Count > 0;
        if (hasRoomVariants)
        {
            var variantRows = resolved.RoomVariants
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            PutText("mods/playable/room-variants.json", PrettyText(new Dictionary<string, object?>
            {
                ["schema"] = "bf-room-variants/1",
                ["rooms"] = variantRows,
            }));
        }

        foreach (var (name, bytes) in planFiles) Put("plan/" + name, bytes);

        var reservedPaths = new HashSet<string>(StringComparer.Ordinal)
        {
            "plan/biome-plan.json",
            "mods/environment/biome-plan.json",
            "mods/playable/level.json",
            "generation.json",
            "mods/environment/modinfo.json",
            "mods/environment/" + biome.EnvironmentModName + ".csproj",
            "mods/playable/modinfo.json",
            "mods/playable/" + biome.PlayableModName + ".csproj",
        };
        foreach (string resource in typeof(BiomeCompiler).Assembly.GetManifestResourceNames())
        {
            string normalized = resource.Replace('\\', '/');
            if (!normalized.StartsWith("game/", StringComparison.Ordinal)) continue;
            string relative = normalized["game/".Length..];
            int slash = relative.IndexOf('/');
            string resourceFolder = slash > 0 ? relative[..slash] : "";
            if (resourceFolder == "Environment") reservedPaths.Add("mods/environment/src/" + relative);
            else if (resourceFolder == "Playable") reservedPaths.Add("mods/playable/src/" + relative);
            else
            {
                reservedPaths.Add("mods/environment/src/" + relative);
                reservedPaths.Add("mods/playable/src/" + relative);
            }
        }
        var artifactContext = new BiomeArtifactContext { Resolved = resolved, Files = files, ReservedPaths = reservedPaths };
        foreach (var feature in BiomeFeatures.ArtifactWriters)
        {
            try
            {
                feature.EmitArtifacts(artifactContext);
            }
            catch (Exception ex) when (ex is not BiomeBuildException)
            {
                throw new BiomeBuildException($"Feature '{feature.Name}' failed while emitting artifacts: {ex.Message}", ex);
            }
        }
        foreach (var (key, value) in artifactContext.LevelFields) levelObject[key] = value?.DeepClone();
        PutText("mods/playable/level.json", PrettyText(levelObject));

        foreach (var (roomName, extras) in artifactContext.PlanPictures)
        {
            string roomId = resolved.RoomByName[roomName].Id;
            var basePlan = planRooms[roomId];
            var added = extras.Select(p => new PictureDto(
                p.File, p.X, p.Y, p.Width, p.Height, p.Rate, p.Size, p.Depth, p.Alpha, p.Pulse)).ToArray();
            planRooms[roomId] = basePlan with { Pictures = [.. basePlan.Pictures, .. added] };
        }
        Dictionary<string, JsonNode?>? planExtensions = artifactContext.PlanExtensions.Count == 0
            ? null
            : artifactContext.PlanExtensions.ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone(), StringComparer.Ordinal);
        var plan = new PlanDto("bf-biome/1", folder + resolved.SkyFile, resolved.SkyImage.Width, resolved.SkyImage.Height, [.. planLayers], planRooms, planExtensions);
        Put("plan/biome-plan.json", CompactBytes(plan));
        Put("mods/environment/biome-plan.json", CompactBytes(plan));

        var generation = GenerationObject(resolved);
        if (artifactContext.GenerationExtensions.Count > 0)
            generation["extensions"] = artifactContext.GenerationExtensions.ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone(), StringComparer.Ordinal);
        PutText("generation.json", PrettyText(generation));

        PutText("mods/environment/modinfo.json", ModuleTemplates.ModInfo(biome.EnvironmentModName, biome.ModVersion, biome.DccmVersion, biome.EnvironmentModName + ".dll", "BiomeFramework.Environment.EnvironmentMod", [biome.PlayableModName]));
        PutText("mods/environment/" + biome.EnvironmentModName + ".csproj", ModuleTemplates.EnvironmentProject(biome.EnvironmentModName));
        PutText("mods/playable/modinfo.json", ModuleTemplates.ModInfo(biome.PlayableModName, biome.ModVersion, biome.DccmVersion, biome.PlayableModName + ".dll", "BiomeFramework.Playable.PlayableMod", []));
        bool hasEnemySpawns = files.ContainsKey("mods/playable/enemy-spawns.json");
        bool hasRewardSpawns = files.ContainsKey("mods/playable/reward-spawns.json");
        PutText("mods/playable/" + biome.PlayableModName + ".csproj", ModuleTemplates.PlayableProject(biome.PlayableModName, hasRoomVariants, hasEnemySpawns, hasRewardSpawns));
        EmitGameSources(Put);

        return files;
    }

    private static void EmitGameSources(Action<string, byte[]> put)
    {
        var assembly = typeof(BiomeCompiler).Assembly;
        foreach (string resource in assembly.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal))
        {
            string normalized = resource.Replace('\\', '/');
            if (!normalized.StartsWith("game/", StringComparison.Ordinal)) continue;
            string relative = normalized["game/".Length..];
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            byte[] bytes = memory.ToArray();
            int slash = relative.IndexOf('/');
            string folder = slash > 0 ? relative[..slash] : "";
            if (folder == "Environment") put("mods/environment/src/" + relative, bytes);
            else if (folder == "Playable") put("mods/playable/src/" + relative, bytes);
            else
            {
                put("mods/environment/src/" + relative, bytes);
                put("mods/playable/src/" + relative, bytes);
            }
        }
    }

    private static Dictionary<string, object?> ProfileObject(Biome b, ResolvedBiome resolved)
    {
        var profile = new Dictionary<string, object?>
        {
            ["level"] = b.Id,
            ["passage"] = b.PassageId,
            ["name"] = b.DisplayName,
            ["passageName"] = b.EffectivePassageName,
            ["exit"] = b.Exit,
            ["roomPrefix"] = b.RoomPrefix,
            ["pictures"] = b.PicturesFolder,
            ["entrance"] = b.EffectiveEntranceSource,
            ["entranceMode"] = b.EntranceMode,
            ["entranceUid"] = b.EntranceUid,
            ["entranceColor"] = b.EntranceColor,
            ["entranceCondition"] = (b.Entrance?.Condition ?? EntranceCondition.Always).ToString(),
            ["passageBase"] = b.PassageBase,
            ["difficultyDonor"] = b.DifficultyDonor,
            ["lookBiome"] = b.LookBiome,
        };
        if (b.PhysicalEntrances.Count > 1)
            profile["entrances"] = b.PhysicalEntrances.Select(e => new Dictionary<string, object?>
            {
                ["source"] = e.SourceLevel,
                ["destination"] = string.IsNullOrWhiteSpace(e.Destination) ? b.PassageId : e.Destination,
                ["uid"] = b.EntranceUidFor(e),
                ["color"] = e.ExitColor,
                ["condition"] = e.Condition.ToString(),
            }).ToArray();
        if (b.HasCustomPassageServices)
            profile["passageServices"] = b.ResolvePassageServices().Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Id,
                ["template"] = s.Template,
                ["uid"] = s.Uid,
            }).ToArray();
        if (b.HasArenaConfiguration)
            profile["arenas"] = b.Arenas.Select(arena => new Dictionary<string, object?>
            {
                ["name"] = arena.Name,
                ["room"] = resolved.RoomByName[arena.Room].Id,
                ["boss"] = arena.Boss,
                ["column"] = arena.BossColumn,
                ["row"] = arena.BossRow,
                ["barriers"] = arena.Barriers.Select(barrier => new Dictionary<string, object?>
                {
                    ["name"] = barrier.Name,
                    ["x"] = barrier.X,
                    ["y"] = barrier.Y,
                    ["width"] = barrier.Width,
                    ["height"] = barrier.Height,
                }).ToArray(),
            }).ToArray();
        return profile;
    }

    private static Dictionary<string, object?> WayObject(Biome b)
    {
        var table = b.BuildWayTable();
        var result = new Dictionary<string, object?>
        {
            ["pools"] = table.Pools.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal),
            ["ways"] = table.Ways.Select(w => w.ToArray()).ToArray(),
        };
        if (table.PoolWeights is { Count: > 0 } poolWeights)
            result["poolWeights"] = poolWeights.ToDictionary(
                kv => kv.Key,
                kv => (object)kv.Value.ToDictionary(w => w.Key, w => w.Value, StringComparer.Ordinal),
                StringComparer.Ordinal);
        if (table.WayWeights is { } wayWeights)
            result["wayWeights"] = wayWeights.ToArray();
        return result;
    }

    private static JsonObject LevelObject(Biome b)
    {
        var mobs = new JsonArray();
        foreach (var enemy in b.Enemies)
        {
            var mob = new JsonObject
            {
                ["mob"] = enemy.Mob,
                ["quantityFactor"] = enemy.QuantityFactor,
                ["singleRoom"] = false,
                ["minCombatRoomsBefore"] = enemy.MinCombatRoomsBefore,
            };
            if (enemy.MaxCombatRoomsBefore is { } maxRooms) mob["maxCombatRoomsBefore"] = maxRooms;
            mob["minDifficulty"] = enemy.MinDifficulty;
            if (enemy.MaxDifficulty is { } maxDifficulty) mob["maxDifficulty"] = maxDifficulty;
            mob["props"] = new JsonObject();
            mob["spawnWith"] = new JsonArray();
            if (enemy.PackSize is { } pack) mob["packSize"] = new JsonArray(pack[0], pack[1]);
            mobs.Add(mob);
        }
        var props = new JsonObject
        {
            ["doorColor"] = b.DoorColor,
            ["musicIntro"] = b.MusicIntro,
            ["viewerColor"] = b.ViewerColor,
            ["musicLoop"] = b.MusicLoop,
            ["zDoorColor"] = b.ZDoorColor,
            ["noAdditionalElite"] = true,
            ["viewerY"] = 1.25,
            ["chromaColor"] = b.ChromaColor,
            ["biomeType"] = 0,
            ["loadingDescColor"] = b.LoadingDescColor,
            ["loadingColor"] = b.LoadingColor,
        };
        var icon = new JsonObject { ["x"] = 50, ["y"] = 15, ["file"] = "cardIcons.png", ["size"] = 24 };
        var flags = new JsonObject { ["lootFlags"] = 0, ["visualFlags"] = 0, ["metaFlags"] = 0, ["gameplayFlags"] = 0, ["genFlags"] = 525 };
        return new JsonObject
        {
            ["eliteRoomChance"] = 0,
            ["props"] = props,
            ["biome"] = b.LookBiome,
            ["doubleUps"] = 0,
            ["group"] = 0,
            ["quarterUpsBC3"] = 0,
            ["quarterUpsBC4"] = 0,
            ["eliteWanderChance"] = 0,
            ["index"] = 0,
            ["worldDepth"] = 0,
            ["icon"] = icon,
            ["cellBonus"] = 0,
            ["mobs"] = mobs,
            ["mobDensity"] = b.MobDensity,
            ["specificLoots"] = new JsonArray(),
            ["mapDepth"] = 1,
            ["specificSubBiome"] = new JsonArray(),
            ["minGold"] = 0,
            ["tripleUps"] = 0,
            ["flagsProps"] = flags,
            ["baseLootLevel"] = 1,
            ["loreDescriptions"] = new JsonArray(),
            ["parallax"] = new JsonArray(),
            ["__original_Index"] = b.RoomIndexBase,
            ["__separator_group_ID"] = 0,
            ["__separator_group_Name"] = "MainLevels",
        };
    }

    private static Dictionary<string, object?> RoomRow(string roomId, int index) => new()
    {
        ["id"] = roomId,
        ["type"] = "Combat",
        ["active"] = false,
        ["flags"] = 4,
        ["group"] = 1,
        ["__original_Index"] = index,
        ["__separator_group_ID"] = 1,
        ["__separator_group_Name"] = "Common",
    };

    private static Dictionary<string, object?> GenerationObject(ResolvedBiome r)
    {
        var b = r.Biome;
        var wayTable = b.BuildWayTable();
        var samples = new List<object>();
        foreach (int seed in new[] { 0, 1, 2, 3, 4 })
        {
            var selection = b.Select(seed);
            samples.Add(new { seed, way = selection.Way, rooms = selection.Rooms });
        }
        var generation = new Dictionary<string, object?>
        {
            ["schema"] = "bf-generation/1",
            ["biome"] = b.Id,
            ["displayName"] = b.DisplayName,
            ["passage"] = b.PassageId,
            ["entrance"] = new Dictionary<string, object?>
            {
                ["mode"] = b.EntranceMode, ["source"] = b.EffectiveEntranceSource, ["destination"] = b.Entrance?.Destination ?? b.PassageId,
                ["uid"] = b.EntranceUid, ["color"] = b.EntranceColor, ["condition"] = (b.Entrance?.Condition ?? EntranceCondition.Always).ToString(),
            },
            ["exit"] = b.Exit,
            ["roomPrefix"] = b.RoomPrefix,
            ["picturesFolder"] = b.PicturesFolder,
            ["roomCount"] = r.Rooms.Count,
            ["variety"] = r.Variety,
            ["enemyCatalog"] = b.EnemyCatalog,
            ["enemyEstimate"] = r.EnemyEstimate is { } est ? new Dictionary<string, object?>
            {
                ["note"] = "Planning estimate only; not the native spawn distribution.",
                ["levelsSimulated"] = est.LevelsSimulated,
                ["minTotal"] = est.MinTotal, ["meanTotal"] = Math.Round(est.MeanTotal, 2), ["maxTotal"] = est.MaxTotal, ["maxInRoom"] = est.MaxInRoom,
                ["meanByKind"] = est.MeanByKind.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 2)),
                ["absenceRateByKind"] = est.AbsenceRateByKind.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 3)),
            } : null,
            ["pools"] = wayTable.Pools.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal),
            ["ways"] = wayTable.Ways.Select(w => w.ToArray()).ToArray(),
            ["sampleRuns"] = samples,
            ["assets"] = new Dictionary<string, object?>
            {
                ["atlas"] = b.PicturesFolder + "atlas.png",
                ["sky"] = b.PicturesFolder + r.SkyFile,
                ["layers"] = r.Layers.Select(l => b.PicturesFolder + l.File).ToArray(),
                ["pictures"] = r.Pictures.Values.Select(p => b.PicturesFolder + p.File).ToArray(),
                ["moving"] = r.Moving.Values.Select(m => b.PicturesFolder + m.File).ToArray(),
                ["drops"] = r.Drops.Values.Select(d => b.PicturesFolder + d.File).ToArray(),
            },
            ["rooms"] = r.Rooms.Select(room => new Dictionary<string, object?>
            {
                ["name"] = room.Name, ["id"] = room.Id, ["template"] = room.TemplatePath,
                ["width"] = room.Width, ["height"] = room.Height, ["west"] = room.West, ["east"] = room.East,
                ["markers"] = room.Markers.Length, ["pictures"] = room.Pictures.Count + room.Indoors.Length,
                ["moving"] = room.Moving.Count, ["drops"] = room.Drops.Count,
                ["stairs"] = room.Collision.Count(v => v is 6 or 7), ["ladders"] = room.Collision.Count(v => v == 3),
                ["lifts"] = room.Markers.Count(m => m.Type == "Elevator"), ["planks"] = room.Markers.Count(m => m.Type == "UnstablePF"),
                ["examinables"] = room.Markers.Count(m => m.Type == "Examinable"),
            }).ToArray(),
        };
        if (b.PhysicalEntrances.Count > 1)
            generation["entrances"] = b.PhysicalEntrances.Select(e => new Dictionary<string, object?>
            {
                ["source"] = e.SourceLevel,
                ["destination"] = string.IsNullOrWhiteSpace(e.Destination) ? b.PassageId : e.Destination,
                ["uid"] = b.EntranceUidFor(e),
                ["color"] = e.ExitColor,
                ["condition"] = e.Condition.ToString(),
            }).ToArray();
        if (b.HasCustomPassageServices)
            generation["passageServices"] = b.ResolvePassageServices().Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Id, ["template"] = s.Template, ["uid"] = s.Uid,
            }).ToArray();
        if (r.GeneratedRooms.Count > 0)
        {
            generation["geometry"] = r.GeneratedRooms.Select(group => new Dictionary<string, object?>
            {
                ["name"] = group.LogicalName,
                ["id"] = group.LogicalId,
                ["kind"] = group.Kind == GeneratedRoomKind.Hybrid ? "hybrid" : "procedural",
                ["variants"] = group.Variants.Select(v => new Dictionary<string, object?>
                {
                    ["index"] = v.Index,
                    ["name"] = v.Name,
                    ["id"] = v.Id,
                    ["seed"] = v.Seed,
                    ["objectPlacementRegions"] = v.CandidatePlacementRegions.Select(p => new[] { p.X, p.Y, p.Width, p.Height }).ToArray(),
                }).ToArray(),
            }).ToArray();
        }
        return generation;
    }


    private static string CompactText(object value) =>
        JsonSerializer.Serialize(value, CompactOptions).Replace("\r\n", "\n") + "\n";

    private static byte[] CompactBytes(object value) => Encoding.UTF8.GetBytes(CompactText(value));

    private static string PrettyText(object value) =>
        JsonSerializer.Serialize(value, PrettyOptions).Replace("\r\n", "\n") + "\n";

    private static string CollisionSha(int[] collision)
    {
        var bytes = new byte[collision.Length * 4];
        for (int i = 0; i < collision.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), collision[i]);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string LayoutText(ResolvedRoom room)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < room.Height; y++)
        {
            sb.Append(y.ToString().PadLeft(2)).Append(' ');
            for (int x = 0; x < room.Width; x++)
            {
                char c = room.Collision[y * room.Width + x] switch { 1 => '#', 2 => '=', 3 => 'H', 6 => '/', 7 => '\\', _ => '.' };
                foreach (var marker in room.Markers)
                    if (marker.Type != "InvisibleSlopes" && x >= marker.X && x < marker.X + marker.W && y >= marker.Y && y < marker.Y + marker.H)
                    {
                        c = marker.Type switch { "Examinable" => '?', "Elevator" => '|', "MultiPressurePlate" => '_', "UnstablePF" => '~', _ => c };
                        break;
                    }
                if (room.Link[y * room.Width + x] != 0) c = ':';
                sb.Append(c);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static void WriteFiles(string outDir, IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (path, bytes) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            string full = Path.Combine(outDir, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }
    }


    private static void BuildPaks(string outDir, ResolvedBiome resolved, IReadOnlyDictionary<string, byte[]> files, string tool)
    {
        string work = Path.Combine(Path.GetTempPath(), "bf-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string roomsDir = Path.Combine(outDir, "game", "rooms");
            string compiled = Path.Combine(work, "compiled");
            DccmTool.Run(tool, "tmx", "collapse", "-x", roomsDir, "-b", compiled);
            string package = Path.Combine(work, "package");
            CopyDirectory(Path.Combine(compiled, "tmx"), Path.Combine(package, "tiled", "tmx"));
            string rowDir = Path.Combine(package, "data.cdb_", "room");
            Directory.CreateDirectory(rowDir);
            foreach (var room in resolved.Rooms)
            {
                string compiledRoom = Path.Combine(compiled, "tmx", "Common", room.Id + ".tmx");
                if (!File.Exists(compiledRoom)) throw new BiomeBuildException("DCCMTool collapse produced no room: " + room.Id);
                byte[] raw = File.ReadAllBytes(compiledRoom);
                if (raw.Length < 4 || raw[0] != (byte)'B' || raw[1] != (byte)'T' || raw[2] != (byte)'M' || raw[3] != (byte)'X')
                    throw new BiomeBuildException($"DCCMTool output for {room.Id} is not a BTMX file.");
                int[] cells = ReadCompiledCells(raw, room.Width * room.Height, room.Id);
                if (!cells.SequenceEqual(room.Collision))
                    throw new BiomeBuildException($"Compiled collision for {room.Id} differs from the room template.");
                File.WriteAllBytes(Path.Combine(rowDir, room.Id + ".json"), files[$"mods/playable/rooms/{room.Id}.json"]);
            }
            string support = Path.Combine(work, "support");
            CopyDirectory(compiled, support);
            foreach (string name in new[] { "col.tsx", "lnk.tsx" })
                File.Copy(Path.Combine(roomsDir, name), Path.Combine(support, name), true);
            byte[] blank = new PngImage(24, 24).Encode();
            File.WriteAllBytes(Path.Combine(support, "col.png"), blank);
            File.WriteAllBytes(Path.Combine(support, "lnk.png"), blank);
            File.WriteAllText(Path.Combine(support, "objecttypes.json"), "[]");
            string opened = Path.Combine(work, "opened");
            DccmTool.Run(tool, "tmx", "expand", "-b", support, "-x", opened);
            foreach (var room in resolved.Rooms) VerifyExpandedRoom(Path.Combine(opened, "tmx", "Common", room.Id + ".tmx"), room);

            string roomsPak = Path.Combine(work, "biome_rooms.pak");
            DccmTool.Run(tool, "pak", "pack", "dir", "-i", package, "-o", roomsPak);
            string unpacked = Path.Combine(work, "rooms-unpacked");
            DccmTool.Run(tool, "pak", "unpack", "-i", roomsPak, "-o", unpacked);
            if (!TreeHashes(package).SequenceEqual(TreeHashes(unpacked)))
                throw new BiomeBuildException("biome_rooms.pak does not open to the packed files.");
            string contentDir = Path.Combine(outDir, "mods", "content");
            Directory.CreateDirectory(contentDir);
            File.Copy(roomsPak, Path.Combine(contentDir, "biome_rooms.pak"), true);

            string envPackage = Path.Combine(work, "envpkg");
            Directory.CreateDirectory(envPackage);
            foreach (var (path, bytes) in files)
            {
                if (!path.StartsWith("plan/", StringComparison.Ordinal) || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string relative = path["plan/".Length..];
                string target = Path.Combine(envPackage, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
            }
            string envPak = Path.Combine(work, "biome_environment.pak");
            DccmTool.Run(tool, "pak", "pack", "dir", "-i", envPackage, "-o", envPak);
            string envUnpacked = Path.Combine(work, "env-unpacked");
            DccmTool.Run(tool, "pak", "unpack", "-i", envPak, "-o", envUnpacked);
            if (!TreeHashes(envPackage).SequenceEqual(TreeHashes(envUnpacked)))
                throw new BiomeBuildException("biome_environment.pak does not open to the packed files.");
            File.Copy(envPak, Path.Combine(outDir, "mods", "environment", "biome_environment.pak"), true);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static void VerifyExpandedRoom(string path, ResolvedRoom room)
    {
        if (!File.Exists(path)) throw new BiomeBuildException($"DCCMTool expand produced no room file for {room.Id}.");
        var doc = XDocument.Load(path);
        var root = doc.Root ?? throw new BiomeBuildException($"{room.Id}: expanded room has no root.");
        if ((int?)root.Attribute("width") != room.Width || (int?)root.Attribute("height") != room.Height)
            throw new BiomeBuildException($"{room.Id}: expanded room dimensions differ.");
        var objects = root.Descendants("object").ToList();
        if (objects.Count != room.Markers.Length)
            throw new BiomeBuildException($"{room.Id}: expanded room has {objects.Count} markers, expected {room.Markers.Length}.");
        static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < room.Markers.Length; i++)
        {
            var m = room.Markers[i];
            var o = objects[i];
            string type = (string?)o.Attribute("type") ?? "";
            if (type != m.Type || (int?)o.Attribute("id") != i + 1)
                throw new BiomeBuildException($"{room.Id}: expanded marker {i} is '{type}', expected '{m.Type}'.");
            if (Math.Abs(Number((string)o.Attribute("x")!) / 24 - m.X) > 1e-6 || Math.Abs(Number((string)o.Attribute("y")!) / 24 - m.Y) > 1e-6 ||
                Math.Abs(Number((string)o.Attribute("width")!) / 24 - m.W) > 1e-6 || Math.Abs(Number((string)o.Attribute("height")!) / 24 - m.H) > 1e-6)
                throw new BiomeBuildException($"{room.Id}: expanded marker {m.Type} at ({m.X},{m.Y}) moved or resized.");
            var props = o.Descendants("property").ToDictionary(p => (string)p.Attribute("name")!, p => (string)p.Attribute("value")!);
            if (props.Count != m.Properties.Count)
                throw new BiomeBuildException($"{room.Id}: expanded marker {m.Type} has {props.Count} properties, expected {m.Properties.Count}.");
            foreach (var (key, value) in m.Properties)
            {
                if (!props.TryGetValue(key, out string? got))
                    throw new BiomeBuildException($"{room.Id}: expanded marker {m.Type} is missing property '{key}'.");
                bool same = key is "xr" or "yr" ? Math.Abs(Number(got) - Number(value)) < 1e-6 : got == value;
                if (!same) throw new BiomeBuildException($"{room.Id}: expanded marker {m.Type} property '{key}' is '{got}', expected '{value}'.");
            }
        }
    }

    private static int[] ReadCompiledCells(byte[] raw, int expectedCount, string roomId)
    {
        // The compiled room stores the collision layer as base64(zlib(uint32[])) after a small header.
        int index = FindSequence(raw, [0x03, (byte)'c', (byte)'o', (byte)'l']);
        if (index < 0) throw new BiomeBuildException($"Compiled room {roomId} has no collision layer marker.");
        int at = index + 4 + 23;
        if (at + 4 > raw.Length) throw new BiomeBuildException($"Compiled room {roomId} has a truncated collision header.");
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at, 4));
        if (size > raw.Length - at - 4) throw new BiomeBuildException($"Compiled room {roomId} has an invalid collision length.");
        byte[] encoded = new byte[size];
        Buffer.BlockCopy(raw, at + 4, encoded, 0, (int)size);
        byte[] compressed = Convert.FromBase64String(Encoding.ASCII.GetString(encoded));
        using var input = new MemoryStream(compressed);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        byte[] data = output.ToArray();
        if (data.Length != expectedCount * 4)
            throw new BiomeBuildException($"Compiled room {roomId} collision has {data.Length / 4} cells, expected {expectedCount}.");
        int[] cells = new int[expectedCount];
        for (int i = 0; i < expectedCount; i++) cells[i] = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 4)));
        return cells;
    }

    private static int FindSequence(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { match = false; break; }
            if (match) return i;
        }
        return -1;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static SortedDictionary<string, string> TreeHashes(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            result[relative] = DeterministicZip.Sha256(File.ReadAllBytes(file));
        }
        return result;
    }

    private static void CompileMods(string outDir, ResolvedBiome resolved, string mdkRoot)
    {
        var biome = resolved.Biome;
        var environment = new Dictionary<string, string?>
        {
            ["DCCM_MDK_ROOT"] = mdkRoot,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
        };
        foreach (var (folder, name) in new[] { ("environment", biome.EnvironmentModName), ("playable", biome.PlayableModName) })
        {
            string dir = Path.Combine(outDir, "mods", folder);
            string project = Path.Combine(dir, name + ".csproj");
            DccmTool.RunDotnet(dir, environment, TimeSpan.FromMinutes(4),
                "build", project, "-c", "Release", "--nologo", "-v", "q", "-t:Rebuild", "-p:UseSharedCompilation=false", "-p:RestoreIgnoreFailedSources=true");
            string built = Path.Combine(dir, "bin", "Release", "net10.0", name + ".dll");
            if (!File.Exists(built))
            {
                built = Directory.Exists(Path.Combine(dir, "bin"))
                    ? Directory.GetFiles(Path.Combine(dir, "bin"), name + ".dll", SearchOption.AllDirectories).FirstOrDefault() ?? ""
                    : "";
            }
            if (built.Length == 0 || !File.Exists(built)) throw new BiomeBuildException($"dotnet build produced no {name}.dll in {dir}.");
            File.Copy(built, Path.Combine(dir, name + ".dll"), true);
        }
    }

    private static byte[] WriteManifest(string outDir, Biome biome)
    {
        var entries = new List<object>();
        foreach (var file in Directory.GetFiles(outDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(outDir, file).Replace('\\', '/');
            if (relative == "manifest.json") continue;
            if (relative.Split('/').Any(segment => segment is "bin" or "obj")) continue;
            byte[] bytes = File.ReadAllBytes(file);
            entries.Add(new Dictionary<string, object>
            {
                ["path"] = relative,
                ["size"] = bytes.Length,
                ["sha256"] = DeterministicZip.Sha256(bytes),
            });
        }
        var manifest = new Dictionary<string, object?>
        {
            ["schema"] = "bf-build-manifest/1",
            ["biome"] = biome.Id,
            ["displayName"] = biome.DisplayName,
            ["version"] = biome.ModVersion,
            ["files"] = entries.OrderBy(e => (string)((Dictionary<string, object?>)e)["path"]!, StringComparer.Ordinal).ToArray(),
        };
        byte[] text = Encoding.UTF8.GetBytes(PrettyText(manifest));
        File.WriteAllBytes(Path.Combine(outDir, "manifest.json"), text);
        return text;
    }


    private sealed record PlanDto(
        [property: JsonPropertyName("schema")] string Schema,
        [property: JsonPropertyName("sky")] string Sky,
        [property: JsonPropertyName("skyWidth")] int SkyWidth,
        [property: JsonPropertyName("skyHeight")] int SkyHeight,
        [property: JsonPropertyName("layers")] LayerDto[] Layers,
        [property: JsonPropertyName("rooms")] Dictionary<string, RoomPlanDto> Rooms,
        [property: JsonPropertyName("extensions")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        Dictionary<string, JsonNode?>? Extensions = null);

    private sealed record LayerDto(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("rateX")] double RateX,
        [property: JsonPropertyName("rateY")] double RateY,
        [property: JsonPropertyName("ground")] int Ground,
        [property: JsonPropertyName("at")] double At,
        [property: JsonPropertyName("drift")] double Drift);

    private sealed record RoomPlanDto(
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("west")] int West,
        [property: JsonPropertyName("mass")] int[] Mass,
        [property: JsonPropertyName("collisionSha256")] string CollisionSha256,
        [property: JsonPropertyName("collision")] int[] Collision,
        [property: JsonPropertyName("loose")] int[] Loose,
        [property: JsonPropertyName("pictures")] PictureDto[] Pictures,
        [property: JsonPropertyName("moving")] MovingDto[] Moving,
        [property: JsonPropertyName("drops")] DropsDto[] Drops);

    private sealed record PictureDto(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("x")] int X,
        [property: JsonPropertyName("y")] int Y,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("rate")] double Rate,
        [property: JsonPropertyName("size")] double Size,
        [property: JsonPropertyName("depth")] string Depth,
        [property: JsonPropertyName("alpha")] double Alpha,
        [property: JsonPropertyName("pulse")] double Pulse);

    private sealed record MovingDto(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("sheetWidth")] int SheetWidth,
        [property: JsonPropertyName("sheetHeight")] int SheetHeight,
        [property: JsonPropertyName("x")] int X,
        [property: JsonPropertyName("y")] int Y,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("steps")] int Steps,
        [property: JsonPropertyName("across")] int Across,
        [property: JsonPropertyName("perSecond")] double PerSecond,
        [property: JsonPropertyName("depth")] string Depth);

    private sealed record DropsDto(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("x")] int X,
        [property: JsonPropertyName("y")] int Y,
        [property: JsonPropertyName("wide")] int Wide,
        [property: JsonPropertyName("fall")] int Fall,
        [property: JsonPropertyName("count")] int Count,
        [property: JsonPropertyName("seconds")] double Seconds);
}
