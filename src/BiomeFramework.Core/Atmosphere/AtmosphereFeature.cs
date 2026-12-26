using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BiomeFramework.Imaging;

namespace BiomeFramework;

public static class AtmosphereCodes
{
    public const string InvalidDefinition = "BF5701";
    public const string InvalidSprite = "BF5702";
    public const string UnknownRoom = "BF5703";
    public const string InvalidLight = "BF5704";
    public const string InvalidAudio = "BF5705";
    public const string Conflict = "BF5706";
    public const string LimitExceeded = "BF5707";
    public const string AmbientSoundExtensionOnly = "BF5790";
}

internal static class AtmosphereRules
{
    public static readonly string[] Depths = ["back", "room", "over", "front"];

    public static bool TryResolveImage(string root, string relative, out PngImage? image, out byte[]? bytes, out string error)
    {
        image = null;
        bytes = null;
        error = "";
        if (!PathRules.TryResolveFile(root, relative, out string relativePath, out string fullPath, out string pathError))
        {
            error = $"Atmosphere sprite path '{relative}' is not allowed: {pathError}.";
            return false;
        }
        if (!string.Equals(Path.GetExtension(relativePath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Atmosphere sprite '{relativePath}' must be a .png file.";
            return false;
        }
        if (!File.Exists(fullPath))
        {
            error = $"Atmosphere sprite file '{relativePath}' was not found under the project root.";
            return false;
        }
        try
        {
            bytes = File.ReadAllBytes(fullPath);
            image = PngImage.Decode(bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PngFormatException)
        {
            bytes = null;
            error = $"Atmosphere sprite '{relativePath}' is not readable: {ex.Message}";
            return false;
        }
    }

    public static bool TryReadAudio(string root, string relative, string what, out byte[]? bytes, out string error)
    {
        bytes = null;
        error = "";
        if (!PathRules.TryResolveFile(root, relative, out string relativePath, out string fullPath, out string pathError))
        {
            error = $"{what} path '{relative}' is not allowed: {pathError}.";
            return false;
        }
        if (!relativePath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            error = $"{what} '{relativePath}' must be an .ogg file.";
            return false;
        }
        if (!File.Exists(fullPath))
        {
            error = $"{what} file '{relativePath}' was not found under the project root.";
            return false;
        }
        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length < 4 || info.Length > AtmosphereDefaults.MaxAudioBytes)
            {
                error = $"{what} file '{relativePath}' must be an OGG file of 4 bytes to {AtmosphereDefaults.MaxAudioBytes} bytes (got {info.Length}).";
                return false;
            }
            using var stream = File.OpenRead(fullPath);
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) != 4 || !header.SequenceEqual("OggS"u8))
            {
                error = $"{what} file '{relativePath}' is not an Ogg stream (missing OggS header).";
                return false;
            }
            bytes = File.ReadAllBytes(fullPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"{what} file '{relativePath}' could not be read: {ex.Message}";
            return false;
        }
    }
}

public sealed class AtmosphereFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "atmosphere";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (biome.Atmospheres.Count == 0) return;
        var report = context.Report;
        string root = context.ProjectRoot;

        if (biome.Atmospheres.Count > AtmosphereDefaults.MaxDefinitions)
            report.Error(AtmosphereCodes.LimitExceeded, "atmosphere:definitions",
                $"At most {AtmosphereDefaults.MaxDefinitions} atmosphere definitions are supported (got {biome.Atmospheres.Count}).");

        var names = new HashSet<string>(StringComparer.Ordinal);
        var lightsPerRoom = new Dictionary<string, int>(StringComparer.Ordinal);
        int totalLights = 0, totalParticles = 0, totalAmbient = 0;
        string? expectedIntro = null, expectedLoop = null;
        var ambientTargets = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < biome.Atmospheres.Count; i++)
        {
            var def = biome.Atmospheres[i];
            if (def is null)
            {
                report.Error(AtmosphereCodes.InvalidDefinition, $"atmosphere:definitions[{i}]", "Atmosphere definition is null.");
                continue;
            }
            string name = AtmospherePackaging.DefinitionName(def, i);
            string path = "atmosphere:" + name;
            if (def.Name is not null && !PathRules.IsIdentifier(def.Name, 1, 32, allowHyphen: true))
                report.Error(AtmosphereCodes.InvalidDefinition, path, $"Atmosphere name '{def.Name}' is invalid: use 1-32 letters, digits, '_' or '-', starting with a letter.");
            if (!names.Add(name))
                report.Error(AtmosphereCodes.Conflict, path, $"Atmosphere name '{name}' is used more than once.");

            bool kindOk = Enum.IsDefined(def.Kind);
            if (!kindOk) report.Error(AtmosphereCodes.InvalidDefinition, path, $"Atmosphere kind '{def.Kind}' is not supported.");
            if (!Enum.IsDefined(def.Zone)) report.Error(AtmosphereCodes.InvalidDefinition, path, $"Atmosphere zone '{def.Zone}' is not supported.");
            if (!double.IsFinite(def.Intensity) || def.Intensity is < 0.05 or > 1)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere Intensity must be finite and between 0.05 and 1.");
            if (!double.IsFinite(def.Wind) || def.Wind is < -1 or > 1)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere Wind must be finite and between -1 and 1.");
            if (!double.IsFinite(def.Speed) || def.Speed is <= 0 or > 4)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere Speed must be finite, greater than 0 and at most 4.");
            if (!double.IsFinite(def.HeightStart) || def.HeightStart is < 0 or >= 1)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere HeightStart must be finite and in [0, 1).");
            if (!double.IsFinite(def.HeightEnd) || def.HeightEnd is <= 0 or > 1)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere HeightEnd must be finite and in (0, 1].");
            if (double.IsFinite(def.HeightStart) && double.IsFinite(def.HeightEnd) && def.HeightEnd <= def.HeightStart)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere HeightEnd must be greater than HeightStart.");
            if (!double.IsFinite(def.HeightFade) || def.HeightFade is < 0 or > 0.5)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere HeightFade must be finite and between 0 and 0.5.");
            if (!double.IsFinite(def.TransitionSeconds) || def.TransitionSeconds is < 0 or > 10)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere TransitionSeconds must be finite and between 0 and 10.");
            if (!double.IsFinite(def.AmbientAlpha) || def.AmbientAlpha is < 0 or > 1)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere AmbientAlpha must be finite and between 0 and 1.");
            if (def.AmbientColor is null && def.AmbientAlpha > 0)
                report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere AmbientAlpha requires AmbientColor (#RRGGBB).");
            if (def.AmbientColor is not null)
            {
                bool colorOk = true;
                try { Rgb.FromHex(def.AmbientColor); }
                catch (FormatException)
                {
                    colorOk = false;
                    report.Error(AtmosphereCodes.InvalidDefinition, path, $"Atmosphere AmbientColor '{def.AmbientColor}' is not a #RRGGBB colour.");
                }
                if (colorOk && def.AmbientAlpha <= 0)
                    report.Error(AtmosphereCodes.InvalidDefinition, path, "Atmosphere AmbientColor requires AmbientAlpha greater than 0 (otherwise the tint would have no effect).");
            }

            if (def.Rooms is not null)
            {
                var seenRooms = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? room in def.Rooms)
                {
                    if (string.IsNullOrEmpty(room) || ExpandRooms(biome, context.Rooms, context.RoomByName, room).Count == 0)
                        report.Error(AtmosphereCodes.UnknownRoom, path, $"Atmosphere refers to room '{room}', which is not defined in this biome.");
                    else if (!seenRooms.Add(room))
                        report.Error(AtmosphereCodes.InvalidDefinition, path, $"Atmosphere lists room '{room}' more than once.");
                }
            }

            if (def.Sprite is not null)
            {
                if (!AtmosphereRules.TryResolveImage(root, def.Sprite, out var image, out _, out string error))
                    report.Error(AtmosphereCodes.InvalidSprite, path + ":sprite", error);
                else if (image!.Width > AtmosphereDefaults.MaxParticleSpriteSize || image.Height > AtmosphereDefaults.MaxParticleSpriteSize)
                    report.Error(AtmosphereCodes.InvalidSprite, path + ":sprite",
                        $"Atmosphere particle sprite is {image.Width} x {image.Height}; the limit is {AtmosphereDefaults.MaxParticleSpriteSize} x {AtmosphereDefaults.MaxParticleSpriteSize}.");
            }

            if (kindOk && double.IsFinite(def.Intensity) && def.Intensity is >= 0.05 and <= 1)
                totalParticles += AtmosphereDefaults.ParticleCount(def.Kind, def.Intensity);

            if (def.Lights is not null)
            {
                for (int li = 0; li < def.Lights.Count; li++)
                {
                    var light = def.Lights[li];
                    string lightPath = path + $":light[{li}]";
                    if (light is null)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, "Atmosphere light is null.");
                        continue;
                    }
                    if (biome.IsGeneratedRoom(light.Room))
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath,
                            $"Atmosphere light refers to generated logical room '{light.Room}' with absolute pixel coordinates, which is ambiguous across that room's variant geometries. Target a specific generated variant row name (for example '{light.Room}__v1') or an authored room.");
                        continue;
                    }
                    var lightTargets = string.IsNullOrEmpty(light.Room)
                        ? []
                        : ExpandRooms(biome, context.Rooms, context.RoomByName, light.Room);
                    if (lightTargets.Count == 0)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, $"Atmosphere light refers to room '{light.Room}', which is not defined in this biome.");
                        continue;
                    }
                    bool lightOk = true;
                    foreach (var room in lightTargets)
                    {
                        int maxX = room.Width * 24, maxY = room.Height * 24;
                        if (light.X < 0 || light.X > maxX || light.Y < 0 || light.Y > maxY)
                        {
                            report.Error(AtmosphereCodes.InvalidLight, lightPath,
                                $"Atmosphere light centre ({light.X},{light.Y}) must lie inside room '{room.Name}' ({maxX} x {maxY} px).");
                            lightOk = false;
                        }
                    }
                    if (light.Radius is < 8 or > AtmosphereDefaults.MaxGlowRadius)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath,
                            $"Atmosphere light Radius must be between 8 and {AtmosphereDefaults.MaxGlowRadius} pixels (got {light.Radius}).");
                        lightOk = false;
                    }
                    try { Rgb.FromHex(light.Color); }
                    catch (FormatException)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, $"Atmosphere light Color '{light.Color}' is not a #RRGGBB colour.");
                        lightOk = false;
                    }
                    if (!double.IsFinite(light.Alpha) || light.Alpha is <= 0 or > 1)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, "Atmosphere light Alpha must be greater than 0 and at most 1.");
                        lightOk = false;
                    }
                    if (!double.IsFinite(light.Pulse) || light.Pulse is < 0 or >= 1)
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, "Atmosphere light Pulse must be 0 or greater and below 1.");
                        lightOk = false;
                    }
                    if (!AtmosphereRules.Depths.Contains(light.Depth))
                    {
                        report.Error(AtmosphereCodes.InvalidLight, lightPath, $"Atmosphere light Depth '{light.Depth}' is invalid; use back, room, over or front.");
                        lightOk = false;
                    }
                    if (lightOk)
                    {
                        totalLights += lightTargets.Count;
                        foreach (var room in lightTargets)
                            lightsPerRoom[room.Name] = lightsPerRoom.GetValueOrDefault(room.Name) + 1;
                    }
                }
            }

            ValidateMusic(def, name, "intro", def.MusicIntro, biome, report, root, ref expectedIntro);
            ValidateMusic(def, name, "loop", def.MusicLoop, biome, report, root, ref expectedLoop);

            if (def.AmbientSounds is not null)
            {
                var cueNames = new HashSet<string>(StringComparer.Ordinal);
                for (int ai = 0; ai < def.AmbientSounds.Count; ai++)
                {
                    var cue = def.AmbientSounds[ai];
                    string cuePath = path + $":ambient[{ai}]";
                    totalAmbient++;
                    if (cue is null)
                    {
                        report.Error(AtmosphereCodes.InvalidDefinition, cuePath, "Ambient sound cue is null.");
                        continue;
                    }
                    if (string.IsNullOrEmpty(cue.Name) || !PathRules.IsIdentifier(cue.Name, 1, 32, allowHyphen: true))
                        report.Error(AtmosphereCodes.InvalidDefinition, cuePath, $"Ambient sound name '{cue.Name}' is invalid.");
                    else if (!cueNames.Add(cue.Name))
                        report.Error(AtmosphereCodes.Conflict, cuePath, $"Ambient sound name '{cue.Name}' is used more than once in atmosphere '{name}'.");
                    if (!Enum.IsDefined(cue.Zone))
                        report.Error(AtmosphereCodes.InvalidDefinition, cuePath, $"Ambient sound zone '{cue.Zone}' is not supported.");
                    if (!double.IsFinite(cue.Volume) || cue.Volume is < 0 or > 1)
                        report.Error(AtmosphereCodes.InvalidDefinition, cuePath, "Ambient sound Volume must be finite and between 0 and 1.");
                    if (cue.Room is not null && ExpandRooms(biome, context.Rooms, context.RoomByName, cue.Room).Count == 0)
                        report.Error(AtmosphereCodes.UnknownRoom, cuePath, $"Ambient sound refers to room '{cue.Room}', which is not defined in this biome.");
                    if (AtmosphereRules.TryReadAudio(root, cue.File, "Ambient sound", out _, out string audioError))
                    {
                        string target = AtmospherePackaging.PackagedAmbientPath(biome.Id, name, cue.Name);
                        if (!ambientTargets.Add(target))
                            report.Error(AtmosphereCodes.Conflict, cuePath, $"Ambient sound packaged path '{target}' collides with another cue; give the cue a unique name.");
                    }
                    else report.Error(AtmosphereCodes.InvalidAudio, cuePath, audioError);
                }
            }
        }

        if (totalLights > AtmosphereDefaults.MaxLights)
            report.Error(AtmosphereCodes.LimitExceeded, "atmosphere:lights",
                $"At most {AtmosphereDefaults.MaxLights} atmosphere lights are supported (got {totalLights}).");
        if (totalParticles > AtmosphereDefaults.MaxTotalParticles)
            report.Error(AtmosphereCodes.LimitExceeded, "atmosphere:particles",
                $"Atmosphere definitions request {totalParticles} particles; the runtime budget is {AtmosphereDefaults.MaxTotalParticles}.");
        if (totalAmbient > AtmosphereDefaults.MaxAmbientSounds)
            report.Error(AtmosphereCodes.LimitExceeded, "atmosphere:ambient",
                $"At most {AtmosphereDefaults.MaxAmbientSounds} ambient sound cues are supported (got {totalAmbient}).");
        foreach (var (roomName, added) in lightsPerRoom)
        {
            if (!context.RoomByName.TryGetValue(roomName, out var room)) continue;
            int existing = context.PictureUsage(room);
            if (existing + added > 64)
                report.Error(AtmosphereCodes.LimitExceeded, "atmosphere:" + roomName,
                    $"Room '{roomName}' would have {existing + added} plan pictures ({existing} existing or already planned picture(s) plus {added} atmosphere lights); the plan limit is 64.");
            else
                context.ReservePictures(room, added);
        }
    }

    private static void ValidateMusic(AtmosphereDefinition def, string name, string role, string? source, Biome biome,
        ValidationReport report, string root, ref string? expected)
    {
        if (source is null) return;
        string path = $"atmosphere:{name}:music";
        if (!AtmosphereRules.TryReadAudio(root, source, "Music", out _, out string error))
        {
            report.Error(AtmosphereCodes.InvalidAudio, path, error);
            return;
        }
        string target = AtmospherePackaging.PackagedMusicPath(biome.Id, role, source);
        if (expected is not null && expected != target)
        {
            report.Error(AtmosphereCodes.Conflict, path, $"Atmosphere music {role} '{source}' conflicts with another atmosphere music source.");
            return;
        }
        expected = target;
        string actual = role == "intro" ? biome.MusicIntro : biome.MusicLoop;
        if (actual != target)
            report.Error(AtmosphereCodes.Conflict, path,
                $"Custom atmosphere music for {role} stages at '{target}', but biome.Music{(role == "intro" ? "Intro" : "Loop")} is '{actual}'. Add the music through AddAtmosphere or keep the generated music path.");
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var resolved = context.Resolved;
        var biome = resolved.Biome;
        if (biome.Atmospheres.Count == 0) return;
        string folder = biome.PicturesFolder;
        string root = resolved.ProjectRoot;

        var definitions = new JsonArray();
        var glowAssets = new HashSet<string>(StringComparer.Ordinal);
        int totalLights = 0, totalAmbient = 0, totalParticles = 0;
        var kinds = new JsonArray();

        for (int i = 0; i < biome.Atmospheres.Count; i++)
        {
            var def = biome.Atmospheres[i];
            string name = AtmospherePackaging.DefinitionName(def, i);
            string particleAsset = AtmospherePackaging.ParticleAssetName(name);
            int spriteWidth, spriteHeight;
            if (def.Sprite is not null)
            {
                if (!AtmosphereRules.TryResolveImage(root, def.Sprite, out var image, out var bytes, out string error) || image is null || bytes is null)
                    throw new InvalidDataException(error);
                context.PutPlanAsset(particleAsset, bytes);
                spriteWidth = image.Width;
                spriteHeight = image.Height;
            }
            else
            {
                var image = AtmosphereArt.Particle(def.Kind);
                context.PutPlanAsset(particleAsset, image.Encode());
                spriteWidth = image.Width;
                spriteHeight = image.Height;
            }

            string? ambientSprite = null;
            int tintWidth = 0, tintHeight = 0;
            if (def.AmbientColor is not null)
            {
                string tintAsset = AtmospherePackaging.TintAssetName(name);
                var tint = AtmosphereArt.Tint(Rgb.FromHex(def.AmbientColor));
                context.PutPlanAsset(tintAsset, tint.Encode());
                ambientSprite = folder + tintAsset;
                tintWidth = tint.Width;
                tintHeight = tint.Height;
            }

            var lightArray = new JsonArray();
            if (def.Lights is not null)
            {
                foreach (var light in def.Lights)
                {
                    totalLights++;
                    string glowAsset = AtmospherePackaging.GlowAssetName(light.Color);
                    if (glowAssets.Add(glowAsset))
                        context.PutPlanAsset(glowAsset, AtmosphereArt.Glow(Rgb.FromHex(light.Color)).Encode());
                    var lightTargets = ExpandRooms(biome, resolved.Rooms, resolved.RoomByName, light.Room);
                    foreach (var target in lightTargets)
                    {
                        context.AddPlanPicture(target.Name, glowAsset,
                            light.X - AtmosphereDefaults.GlowSize / 2, light.Y - AtmosphereDefaults.GlowSize / 2,
                            AtmosphereDefaults.GlowSize, AtmosphereDefaults.GlowSize,
                            rate: 1, size: light.Radius / (AtmosphereDefaults.GlowSize / 2.0), depth: light.Depth,
                            alpha: light.Alpha, pulse: light.Pulse);
                        lightArray.Add(new JsonObject
                        {
                            ["room"] = target.Id,
                            ["x"] = light.X,
                            ["y"] = light.Y,
                            ["radius"] = light.Radius,
                            ["color"] = light.Color,
                            ["alpha"] = light.Alpha,
                            ["pulse"] = light.Pulse,
                            ["depth"] = light.Depth,
                            ["picture"] = folder + glowAsset,
                        });
                    }
                    totalLights += lightTargets.Count - 1;
                }
            }

            string? introTarget = null, loopTarget = null;
            if (def.MusicIntro is not null)
            {
                if (!AtmosphereRules.TryReadAudio(root, def.MusicIntro, "Music", out var bytes, out string error) || bytes is null)
                    throw new InvalidDataException(error);
                introTarget = AtmospherePackaging.PackagedMusicPath(biome.Id, "intro", def.MusicIntro);
                context.Put("plan/" + introTarget, bytes);
            }
            if (def.MusicLoop is not null)
            {
                if (!AtmosphereRules.TryReadAudio(root, def.MusicLoop, "Music", out var bytes, out string error) || bytes is null)
                    throw new InvalidDataException(error);
                loopTarget = AtmospherePackaging.PackagedMusicPath(biome.Id, "loop", def.MusicLoop);
                context.Put("plan/" + loopTarget, bytes);
            }

            var ambientArray = new JsonArray();
            if (def.AmbientSounds is not null)
            {
                foreach (var cue in def.AmbientSounds)
                {
                    totalAmbient++;
                    if (!AtmosphereRules.TryReadAudio(root, cue.File, "Ambient sound", out var bytes, out string error) || bytes is null)
                        throw new InvalidDataException(error);
                    string target = AtmospherePackaging.PackagedAmbientPath(biome.Id, name, cue.Name);
                    context.Put("plan/" + target, bytes);
                    var cueRooms = new JsonArray();
                    string? primaryRoom = null;
                    if (cue.Room is not null)
                    {
                        foreach (var room in ExpandRooms(biome, resolved.Rooms, resolved.RoomByName, cue.Room))
                        {
                            if (cueRooms.Count > 0 && cueRooms.Any(n => n!.GetValue<string>() == room.Id)) continue;
                            primaryRoom ??= room.Id;
                            cueRooms.Add(room.Id);
                        }
                    }
                    ambientArray.Add(new JsonObject
                    {
                        ["name"] = cue.Name,
                        ["file"] = target,
                        ["source"] = cue.File,
                        ["room"] = primaryRoom,
                        ["rooms"] = cueRooms,
                        ["zone"] = cue.Zone.ToString(),
                        ["loop"] = cue.Loop,
                        ["volume"] = cue.Volume,
                        ["nativePlayback"] = true,
                    });
                }
            }

            var roomIds = new JsonArray();
            var emittedRoomIds = new HashSet<string>(StringComparer.Ordinal);
            if (def.Rooms is not null && def.Rooms.Count > 0)
            {
                foreach (string roomName in def.Rooms)
                {
                    foreach (var room in ExpandRooms(biome, resolved.Rooms, resolved.RoomByName, roomName))
                        if (emittedRoomIds.Add(room.Id)) roomIds.Add(room.Id);
                }
            }
            else
            {
                foreach (var room in resolved.Rooms)
                    if (emittedRoomIds.Add(room.Id)) roomIds.Add(room.Id);
            }

            int particleCount = AtmosphereDefaults.ParticleCount(def.Kind, def.Intensity);
            totalParticles += particleCount;
            kinds.Add(def.Kind.ToString());

            definitions.Add(new JsonObject
            {
                ["name"] = name,
                ["kind"] = def.Kind.ToString(),
                ["rooms"] = roomIds,
                ["zone"] = def.Zone.ToString(),
                ["intensity"] = def.Intensity,
                ["sprite"] = folder + particleAsset,
                ["spriteWidth"] = spriteWidth,
                ["spriteHeight"] = spriteHeight,
                ["particleCount"] = particleCount,
                ["opacity"] = AtmosphereDefaults.BaseOpacity(def.Kind),
                ["scale"] = AtmosphereDefaults.BaseScale(def.Kind),
                ["wind"] = def.Wind,
                ["speed"] = def.Speed,
                ["heightStart"] = def.HeightStart,
                ["heightEnd"] = def.HeightEnd,
                ["heightFade"] = def.HeightFade,
                ["transitionSeconds"] = def.TransitionSeconds,
                ["ambientColor"] = def.AmbientColor,
                ["ambientAlpha"] = def.AmbientAlpha,
                ["ambientSprite"] = ambientSprite,
                ["ambientSpriteWidth"] = tintWidth,
                ["ambientSpriteHeight"] = tintHeight,
                ["lights"] = lightArray,
                ["audio"] = new JsonObject
                {
                    ["musicIntro"] = introTarget,
                    ["musicLoop"] = loopTarget,
                    ["musicPackaged"] = introTarget is not null || loopTarget is not null,
                    ["ambientNativePlayback"] = ambientArray.Count > 0,
                    ["ambientExtensionPoint"] = true,
                    ["ambientSounds"] = ambientArray,
                },
            });
        }

        var roomsObject = new JsonObject();
        foreach (var room in resolved.Rooms)
        {
            var indoors = new JsonArray();
            foreach (var box in room.Indoors)
                indoors.Add(new JsonArray(box.X0, box.Y0, box.X1, box.Y1));
            roomsObject[room.Id] = new JsonObject { ["indoors"] = indoors };
        }

        var extension = new JsonObject
        {
            ["schema"] = "bf-atmosphere/1",
            ["runtime"] = "scene",
            ["definitions"] = definitions,
            ["rooms"] = roomsObject,
        };
        context.AddPlanExtension("atmosphere", extension);

        var generationDefinitions = new JsonArray();
        for (int i = 0; i < biome.Atmospheres.Count; i++)
        {
            var def = biome.Atmospheres[i];
            generationDefinitions.Add(new JsonObject
            {
                ["name"] = AtmospherePackaging.DefinitionName(def, i),
                ["kind"] = def.Kind.ToString(),
                ["particleCount"] = AtmosphereDefaults.ParticleCount(def.Kind, def.Intensity),
            });
        }
        context.AddGenerationExtension("atmosphere", new JsonObject
        {
            ["schema"] = "bf-atmosphere/1",
            ["runtime"] = "scene",
            ["definitions"] = generationDefinitions,
            ["lights"] = totalLights,
            ["ambientSounds"] = totalAmbient,
            ["ambientNativePlayback"] = totalAmbient > 0,
            ["totalParticles"] = totalParticles,
            ["kinds"] = kinds,
        });
    }

    internal static List<ResolvedRoom> ExpandRooms(
        Biome biome, IReadOnlyList<ResolvedRoom> rooms, IReadOnlyDictionary<string, ResolvedRoom> roomByName, string roomName)
    {
        var result = new List<ResolvedRoom>();
        if (roomByName.TryGetValue(roomName, out var exact)) result.Add(exact);
        if (biome.IsGeneratedRoom(roomName))
        {
            foreach (var room in rooms)
                if (room.LogicalRoomName == roomName && !result.Any(r => r.Name == room.Name))
                    result.Add(room);
        }
        return result;
    }

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Register() => BiomeFeatures.Register(new AtmosphereFeature());
#pragma warning restore CA2255
}
