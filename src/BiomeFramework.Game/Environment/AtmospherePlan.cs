using System.Text.Json;
using BiomeFramework.Game;

namespace BiomeFramework.Environment;


public sealed record AtmosphereLightPlan(string Room, int X, int Y, int Radius, string Color, double Alpha, double Pulse, string Depth, string Picture);

public sealed record AtmosphereAudioCuePlan(string Name, string File, string? Source, string? Room, string Zone, bool Loop, double Volume, bool NativePlayback)
{
    /// <summary>Expanded target room row ids for this cue; empty means every room targeted by the definition.</summary>
    public string[] Rooms { get; init; } = [];
}

public sealed record AtmosphereAudioPlan(string? MusicIntro, string? MusicLoop, bool MusicPackaged, bool AmbientNativePlayback, bool AmbientExtensionPoint, AtmosphereAudioCuePlan[] AmbientSounds);

public sealed record AtmosphereDefinitionPlan
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required string[] Rooms { get; init; }
    public required string Zone { get; init; }
    public double Intensity { get; init; }
    public required string Sprite { get; init; }
    public int SpriteWidth { get; init; }
    public int SpriteHeight { get; init; }
    public int ParticleCount { get; init; }
    public double Opacity { get; init; }
    public double Scale { get; init; }
    public double Wind { get; init; }
    public double Speed { get; init; }
    public double HeightStart { get; init; }
    public double HeightEnd { get; init; }
    public double HeightFade { get; init; }
    public double TransitionSeconds { get; init; }
    public string? AmbientColor { get; init; }
    public double AmbientAlpha { get; init; }
    public string? AmbientSprite { get; init; }
    public int AmbientSpriteWidth { get; init; }
    public int AmbientSpriteHeight { get; init; }
    public required AtmosphereLightPlan[] Lights { get; init; }
    public required AtmosphereAudioPlan Audio { get; init; }
}

public sealed record AtmosphereRoomPlan(int[][] Indoors);

public sealed record AtmospherePlan(string Schema, AtmosphereDefinitionPlan[] Definitions, Dictionary<string, AtmosphereRoomPlan> Rooms)
{
    public const string SchemaName = "bf-atmosphere/1";

    public static AtmospherePlan Parse(JsonElement element, IReadOnlyDictionary<string, RoomPlan> planRooms)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("atmosphere: extension must be an object");
        string schema = String(element, "schema", "atmosphere");
        if (schema != SchemaName) throw new InvalidDataException($"atmosphere: unsupported schema '{schema}'");

        var rawDefinitions = Array(element, "definitions", "atmosphere");
        if (rawDefinitions.GetArrayLength() is < 1 or > 8)
            throw new InvalidDataException($"atmosphere: expected 1..8 definitions, got {rawDefinitions.GetArrayLength()}");
        var roomsElement = Object(element, "rooms", "atmosphere");
        var rooms = new Dictionary<string, AtmosphereRoomPlan>(StringComparer.Ordinal);
        foreach (var property in roomsElement.EnumerateObject())
        {
            if (!planRooms.TryGetValue(property.Name, out var planRoom))
                throw new InvalidDataException($"atmosphere: rooms entry '{property.Name}' is not a plan room");
            var roomElement = property.Value;
            if (roomElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"atmosphere: rooms.{property.Name} must be an object");
            var rawIndoors = Array(roomElement, "indoors", "rooms." + property.Name);
            var boxes = new int[rawIndoors.GetArrayLength()][];
            int index = 0;
            foreach (var box in rawIndoors.EnumerateArray())
            {
                if (box.ValueKind != JsonValueKind.Array || box.GetArrayLength() != 4)
                    throw new InvalidDataException($"atmosphere: rooms.{property.Name}.indoors[{index}] must be [x0,y0,x1,y1]");
                var boxValues = box.EnumerateArray().ToArray();
                int x0 = ElementInt(boxValues[0]), y0 = ElementInt(boxValues[1]), x1 = ElementInt(boxValues[2]), y1 = ElementInt(boxValues[3]);
                if (x0 < 0 || y0 < 0 || x1 < x0 || y1 < y0 || x1 >= planRoom.Width || y1 >= planRoom.Height)
                    throw new InvalidDataException($"atmosphere: rooms.{property.Name}.indoors[{index}] is outside the room");
                boxes[index++] = [x0, y0, x1, y1];
            }
            rooms[property.Name] = new AtmosphereRoomPlan(boxes);
        }

        var definitions = new List<AtmosphereDefinitionPlan>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        int totalParticles = 0, totalLights = 0;
        int defIndex = 0;
        foreach (var raw in rawDefinitions.EnumerateArray())
        {
            string ctx = $"definitions[{defIndex}]";
            if (raw.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"atmosphere: {ctx} must be an object");
            string name = String(raw, "name", ctx);
            if (!IsName(name)) throw new InvalidDataException($"atmosphere: {ctx}.name '{name}' is invalid");
            if (!names.Add(name)) throw new InvalidDataException($"atmosphere: duplicate definition name '{name}'");
            string kind = EnumName(raw, "kind", ctx, ["Rain", "Snow", "Dust", "Fog", "Mist"]);
            string zone = EnumName(raw, "zone", ctx, ["Everywhere", "Indoors", "Outdoors"]);
            var rawRoomIds = Array(raw, "rooms", ctx);
            if (rawRoomIds.GetArrayLength() is < 1 or > 200) throw new InvalidDataException($"atmosphere: {ctx}.rooms must list 1..200 rooms");
            var roomIds = new string[rawRoomIds.GetArrayLength()];
            var seenRooms = new HashSet<string>(StringComparer.Ordinal);
            int ri = 0;
            foreach (var r in rawRoomIds.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.String) throw new InvalidDataException($"atmosphere: {ctx}.rooms[{ri}] must be a string");
                string id = r.GetString()!;
                if (!planRooms.ContainsKey(id)) throw new InvalidDataException($"atmosphere: {ctx}.rooms[{ri}] '{id}' is not a plan room");
                if (!seenRooms.Add(id)) throw new InvalidDataException($"atmosphere: {ctx}.rooms lists '{id}' twice");
                roomIds[ri++] = id;
            }
            double intensity = Number(raw, "intensity", ctx, 0.05, 1);
            string sprite = PlanFile(raw, "sprite", ctx);
            int spriteWidth = Int(raw, "spriteWidth", ctx, 1, 512);
            int spriteHeight = Int(raw, "spriteHeight", ctx, 1, 512);
            int particleCount = Int(raw, "particleCount", ctx, 1, 256);
            totalParticles += particleCount;
            if (totalParticles > 256) throw new InvalidDataException("atmosphere: total particleCount exceeds 256");
            double opacity = Number(raw, "opacity", ctx, 0, 1);
            double scale = Number(raw, "scale", ctx, 0.01, 8);
            double wind = Number(raw, "wind", ctx, -1, 1);
            double speed = Number(raw, "speed", ctx, 0.01, 4);
            double heightStart = Number(raw, "heightStart", ctx, 0, 1);
            double heightEnd = Number(raw, "heightEnd", ctx, 0, 1);
            if (heightEnd <= heightStart) throw new InvalidDataException($"atmosphere: {ctx} heightEnd must exceed heightStart");
            double heightFade = Number(raw, "heightFade", ctx, 0, 0.5);
            double transition = Number(raw, "transitionSeconds", ctx, 0, 10);
            string? ambientColor = OptionalString(raw, "ambientColor", ctx);
            double ambientAlpha = Number(raw, "ambientAlpha", ctx, 0, 1);
            if (ambientColor is null && ambientAlpha > 0) throw new InvalidDataException($"atmosphere: {ctx} AmbientAlpha requires ambientColor");
            if (ambientColor is not null)
            {
                if (!IsHex(ambientColor)) throw new InvalidDataException($"atmosphere: {ctx}.ambientColor '{ambientColor}' is not #RRGGBB");
                if (ambientAlpha <= 0) throw new InvalidDataException($"atmosphere: {ctx} ambientColor requires ambientAlpha > 0");
            }
            string? ambientSprite = OptionalString(raw, "ambientSprite", ctx);
            int ambientW = Int(raw, "ambientSpriteWidth", ctx, 0, 64), ambientH = Int(raw, "ambientSpriteHeight", ctx, 0, 64);
            if (ambientColor is null)
            {
                if (ambientSprite is not null || ambientW != 0 || ambientH != 0)
                    throw new InvalidDataException($"atmosphere: {ctx} ambientSprite requires ambientColor");
            }
            else
            {
                if (ambientSprite is null) throw new InvalidDataException($"atmosphere: {ctx}.ambientSprite is required with ambientColor");
                ValidatePlanFile(ambientSprite, ctx + ".ambientSprite");
                if (ambientW is < 1 or > 64 || ambientH is < 1 or > 64) throw new InvalidDataException($"atmosphere: {ctx} ambient sprite dimensions out of range");
            }

            var rawLights = Array(raw, "lights", ctx);
            if (rawLights.GetArrayLength() > 32) throw new InvalidDataException($"atmosphere: {ctx}.lights exceeds 32");
            var lights = new List<AtmosphereLightPlan>();
            int li = 0;
            foreach (var lightElement in rawLights.EnumerateArray())
            {
                string lctx = $"{ctx}.lights[{li++}]";
                if (lightElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"atmosphere: {lctx} must be an object");
                string lightRoom = String(lightElement, "room", lctx);
                if (!planRooms.TryGetValue(lightRoom, out var roomPlan)) throw new InvalidDataException($"atmosphere: {lctx}.room '{lightRoom}' is not a plan room");
                int lx = Int(lightElement, "x", lctx, int.MinValue, int.MaxValue), ly = Int(lightElement, "y", lctx, int.MinValue, int.MaxValue);
                if (lx < 0 || ly < 0 || lx > roomPlan.Width * 24 || ly > roomPlan.Height * 24)
                    throw new InvalidDataException($"atmosphere: {lctx} centre ({lx},{ly}) is outside room '{lightRoom}'");
                int radius = Int(lightElement, "radius", lctx, 8, 512);
                string color = String(lightElement, "color", lctx);
                if (!IsHex(color)) throw new InvalidDataException($"atmosphere: {lctx}.color '{color}' is not #RRGGBB");
                double alpha = Number(lightElement, "alpha", lctx, 0.0001, 1);
                double pulse = Number(lightElement, "pulse", lctx, 0, 0.999999);
                string depth = EnumName(lightElement, "depth", lctx, BiomePlan.Depths);
                string picture = PlanFile(lightElement, "picture", lctx);
                totalLights++;
                if (totalLights > 32) throw new InvalidDataException("atmosphere: total lights exceed 32");
                lights.Add(new AtmosphereLightPlan(lightRoom, lx, ly, radius, color, alpha, pulse, depth, picture));
            }

            var audioElement = Object(raw, "audio", ctx);
            string actx = ctx + ".audio";
            string? musicIntro = SafeMusicPath(OptionalString(audioElement, "musicIntro", actx), actx + ".musicIntro");
            string? musicLoop = SafeMusicPath(OptionalString(audioElement, "musicLoop", actx), actx + ".musicLoop");
            bool musicPackaged = Bool(audioElement, "musicPackaged", actx);
            bool ambientNativePlayback = Bool(audioElement, "ambientNativePlayback", actx);
            bool ambientExtensionPoint = Bool(audioElement, "ambientExtensionPoint", actx);
            var rawCues = Array(audioElement, "ambientSounds", actx);
            if (rawCues.GetArrayLength() > 8) throw new InvalidDataException($"atmosphere: {actx}.ambientSounds exceeds 8");
            var cues = new List<AtmosphereAudioCuePlan>();
            int ci = 0;
            foreach (var cueElement in rawCues.EnumerateArray())
            {
                string cctx = $"{actx}.ambientSounds[{ci++}]";
                if (cueElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"atmosphere: {cctx} must be an object");
                string cueName = String(cueElement, "name", cctx);
                if (!IsName(cueName)) throw new InvalidDataException($"atmosphere: {cctx}.name '{cueName}' is invalid");
                string cueFile = SafeMusicPath(String(cueElement, "file", cctx), cctx + ".file")!;
                string? cueSource = OptionalString(cueElement, "source", cctx);
                string? cueRoom = OptionalString(cueElement, "room", cctx);
                if (cueRoom is not null && !planRooms.ContainsKey(cueRoom)) throw new InvalidDataException($"atmosphere: {cctx}.room '{cueRoom}' is not a plan room");
                var cueRooms = new List<string>();
                if (cueElement.TryGetProperty("rooms", out var rawCueRooms) && rawCueRooms.ValueKind != JsonValueKind.Null)
                {
                    if (rawCueRooms.ValueKind != JsonValueKind.Array) throw new InvalidDataException($"atmosphere: {cctx}.rooms must be an array");
                    if (rawCueRooms.GetArrayLength() > 200) throw new InvalidDataException($"atmosphere: {cctx}.rooms exceeds 200 rooms");
                    var seenCueRooms = new HashSet<string>(StringComparer.Ordinal);
                    int cri = 0;
                    foreach (var rawCueRoom in rawCueRooms.EnumerateArray())
                    {
                        if (rawCueRoom.ValueKind != JsonValueKind.String) throw new InvalidDataException($"atmosphere: {cctx}.rooms[{cri}] must be a string");
                        string id = rawCueRoom.GetString()!;
                        if (!planRooms.ContainsKey(id)) throw new InvalidDataException($"atmosphere: {cctx}.rooms[{cri}] '{id}' is not a plan room");
                        if (!seenCueRooms.Add(id)) throw new InvalidDataException($"atmosphere: {cctx}.rooms lists '{id}' twice");
                        cueRooms.Add(id);
                        cri++;
                    }
                }
                if (cueRooms.Count == 0 && cueRoom is not null) cueRooms.Add(cueRoom);
                string cueZone = EnumName(cueElement, "zone", cctx, ["Everywhere", "Indoors", "Outdoors"]);
                bool loop = Bool(cueElement, "loop", cctx);
                double volume = Number(cueElement, "volume", cctx, 0, 1);
                bool nativePlayback = Bool(cueElement, "nativePlayback", cctx);
                cues.Add(new AtmosphereAudioCuePlan(cueName, cueFile, cueSource, cueRoom, cueZone, loop, volume, nativePlayback)
                {
                    Rooms = [.. cueRooms],
                });
            }
            definitions.Add(new AtmosphereDefinitionPlan
            {
                Name = name,
                Kind = kind,
                Rooms = roomIds,
                Zone = zone,
                Intensity = intensity,
                Sprite = sprite,
                SpriteWidth = spriteWidth,
                SpriteHeight = spriteHeight,
                ParticleCount = particleCount,
                Opacity = opacity,
                Scale = scale,
                Wind = wind,
                Speed = speed,
                HeightStart = heightStart,
                HeightEnd = heightEnd,
                HeightFade = heightFade,
                TransitionSeconds = transition,
                AmbientColor = ambientColor,
                AmbientAlpha = ambientAlpha,
                AmbientSprite = ambientSprite,
                AmbientSpriteWidth = ambientW,
                AmbientSpriteHeight = ambientH,
                Lights = [.. lights],
                Audio = new AtmosphereAudioPlan(musicIntro, musicLoop, musicPackaged, ambientNativePlayback, ambientExtensionPoint, [.. cues]),
            });
            defIndex++;
        }
        return new AtmospherePlan(schema, [.. definitions], rooms);
    }

    private static bool IsName(string value)
    {
        if (value.Length is < 1 or > 32 || !char.IsAsciiLetter(value[0])) return false;
        return value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }

    private static bool IsHex(string value) =>
        value.Length == 7 && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private static void ValidatePlanFile(string value, string ctx)
    {
        if (!value.StartsWith(BiomeProfile.Current.Pictures, StringComparison.Ordinal) || value.Contains("..", StringComparison.Ordinal) ||
            value.Contains('\\') || value.EndsWith('/'))
            throw new InvalidDataException($"atmosphere: {ctx} '{value}' is not a plan file in this biome's pictures folder");
    }

    private static string? SafeMusicPath(string? value, string ctx)
    {
        if (value is null) return null;
        if (value.Length is < 5 or > 160 || value.StartsWith('/') || value.Contains('\\') || value.Contains(':') ||
            !value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || value.Split('/').Any(s => s is "" or "." or ".."))
            throw new InvalidDataException($"atmosphere: {ctx} '{value}' is not a safe relative .ogg path");
        return value;
    }

    private static string PlanFile(JsonElement obj, string name, string ctx)
    {
        string file = String(obj, name, ctx);
        if (!file.StartsWith(BiomeProfile.Current.Pictures, StringComparison.Ordinal) || file.Contains("..", StringComparison.Ordinal) ||
            file.Contains('\\') || file.EndsWith('/'))
            throw new InvalidDataException($"atmosphere: {ctx}.{name} '{file}' is not a plan file in this biome's pictures folder");
        return file;
    }

    private static string EnumName(JsonElement obj, string name, string ctx, string[] allowed)
    {
        string value = String(obj, name, ctx);
        if (!allowed.Contains(value, StringComparer.Ordinal)) throw new InvalidDataException($"atmosphere: {ctx}.{name} '{value}' is invalid");
        return value;
    }

    private static JsonElement Object(JsonElement obj, string name, string ctx)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be an object");
        return value;
    }

    private static JsonElement Array(JsonElement obj, string name, string ctx)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be an array");
        return value;
    }

    private static string String(JsonElement obj, string name, string ctx)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be a string");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement obj, string name, string ctx)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new InvalidDataException($"atmosphere: {ctx}.{name} must be a string or null");
        return value.GetString();
    }

    private static bool Bool(JsonElement obj, string name, string ctx)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be a boolean");
        return value.GetBoolean();
    }

    private static int Int(JsonElement obj, string name, string ctx, int min, int max)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result))
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be an integer");
        if (result < min || result > max) throw new InvalidDataException($"atmosphere: {ctx}.{name} {result} is outside {min}..{max}");
        return result;
    }

    private static int ElementInt(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result))
            throw new InvalidDataException("atmosphere: indoors element must be an integer");
        return result;
    }

    private static double Number(JsonElement obj, string name, string ctx, double min, double max)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double result) || !double.IsFinite(result))
            throw new InvalidDataException($"atmosphere: {ctx}.{name} must be a finite number");
        if (result < min || result > max) throw new InvalidDataException($"atmosphere: {ctx}.{name} {result} is outside {min}..{max}");
        return result;
    }
}
