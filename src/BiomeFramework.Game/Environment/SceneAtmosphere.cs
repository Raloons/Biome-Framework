using ModCore.Utilities;

namespace BiomeFramework.Environment;

internal sealed class SceneAtmosphere : IDisposable
{
    private enum Kind { Rain, Snow, Dust, Fog, Mist }
    private enum Zone { Everywhere, Indoors, Outdoors }

    private sealed class RoomInfo
    {
        internal readonly double Left, Top, Width, Height, Right, Bottom;
        private readonly double[] indoors;

        internal RoomInfo(PlacedRoom placed, int[][] boxes)
        {
            var room = placed.Room;
            var plan = placed.Plan!;
            Left = room.x * 24.0;
            Top = room.y * 24.0;
            Width = plan.Width * 24.0;
            Height = plan.Height * 24.0;
            Right = Left + Width;
            Bottom = Top + Height;
            indoors = new double[boxes.Length * 4];
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                indoors[i * 4] = Left + b[0] * 24.0;
                indoors[i * 4 + 1] = Top + b[1] * 24.0;
                indoors[i * 4 + 2] = Left + (b[2] + 1) * 24.0;
                indoors[i * 4 + 3] = Top + (b[3] + 1) * 24.0;
            }
        }

        internal bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;

        internal bool IsIndoor(double x, double y)
        {
            for (int i = 0; i < indoors.Length; i += 4)
                if (x >= indoors[i] && x < indoors[i + 2] && y >= indoors[i + 1] && y < indoors[i + 3]) return true;
            return false;
        }
    }

    private sealed class RuntimeDefinition
    {
        internal required AtmosphereDefinitionPlan Plan { get; init; }
        internal Kind Kind { get; init; }
        internal Zone Zone { get; init; }
        internal required RoomInfo[] Rooms { get; init; }
        internal required WeatherSprite[] Sprites { get; init; }
        internal WeatherSprite? Tint { get; init; }
        internal required double[] PhaseX { get; init; }
        internal required double[] PhaseY { get; init; }
        internal required double[] Variance { get; init; }
        internal double TransitionSeconds { get; init; }
        internal double Opacity { get; init; }
        internal double Scale { get; init; }
        internal double Wind { get; init; }
        internal double Speed { get; init; }
        internal double HeightStart { get; init; }
        internal double HeightEnd { get; init; }
        internal double HeightFade { get; init; }
        internal double AmbientAlpha { get; init; }
        internal double Weight;
        internal bool Initialized;
    }

    private sealed class WeatherSprite
    {
        private readonly dc.h2d.Bitmap bitmap;
        private readonly double width;
        private readonly double height;
        private readonly DisplayState state = new();
        private double alpha;
        private bool shown;

        internal WeatherSprite(dc.h2d.Bitmap bitmap, double width, double height)
        {
            this.bitmap = bitmap;
            this.width = width;
            this.height = height;
        }

        internal bool Show(ViewRect view, double x, double y, double scale, double opacity)
        {
            bool visible = opacity > 0 && view.Intersects(x, y, width, height, scale);
            if (!visible)
            {
                Hide();
                return false;
            }
            var changes = state.Change(true, x, y, scale);
            if ((changes & DisplayChange.X) != 0) bitmap.x = x;
            if ((changes & DisplayChange.Y) != 0) bitmap.y = y;
            if ((changes & DisplayChange.Scale) != 0) bitmap.scaleX = bitmap.scaleY = scale;
            if ((changes & (DisplayChange.X | DisplayChange.Y | DisplayChange.Scale)) != 0) bitmap.posChanged = true;
            if (opacity != alpha) bitmap.alpha = alpha = opacity;
            if ((changes & DisplayChange.Visibility) != 0) bitmap.visible = true;
            shown = true;
            return visible;
        }

        internal void Hide()
        {
            if (!shown) return;
            shown = false;
            var changes = state.Change(false, 0, 0, 1);
            if ((changes & DisplayChange.Visibility) != 0) bitmap.visible = false;
        }
    }

    private sealed class RuntimeAudioCue
    {
        internal required AtmosphereAudioCuePlan Plan { get; init; }
        internal required RoomInfo[] Rooms { get; init; }
        internal Zone Zone { get; init; }
        internal dc.hxd.res.Sound? Sound { get; set; }
        internal dc.hxd.snd.Channel? Channel;
        internal bool Active;
        internal bool Failed;
    }

    private readonly dc.pr.Level level;
    private readonly RuntimeDefinition[] definitions;
    private readonly RuntimeAudioCue[] audioCues;
    private double lastSeconds = -1;
    private bool disposed;

    internal int VisibleSprites { get; private set; }
    internal int Definitions => definitions.Length;
    internal int AudioCues => audioCues.Length;

    private SceneAtmosphere(dc.pr.Level level, RuntimeDefinition[] definitions, RuntimeAudioCue[] audioCues)
    {
        this.level = level;
        this.definitions = definitions;
        this.audioCues = audioCues;
    }

    internal static SceneAtmosphere? Create(dc.pr.Level level, BiomePlan biome, PlacedRoom[] placed,
        Func<string, int, int, dc.h2d.Tile> load, Func<string, int, dc.h2d.Object> root)
    {
        if (biome.Atmosphere is not { } plan) return null;

        var placedById = new Dictionary<string, PlacedRoom>(StringComparer.Ordinal);
        foreach (var room in placed)
            if (room.Plan is not null) placedById[room.Id] = room;
        var allRooms = new Dictionary<string, RoomInfo>(StringComparer.Ordinal);
        foreach (var room in placed)
        {
            if (room.Plan is null) continue;
            int[][] boxes = plan.Rooms.TryGetValue(room.Id, out var roomPlan) ? roomPlan.Indoors : [];
            allRooms[room.Id] = new RoomInfo(room, boxes);
        }

        bool anyTint = false;
        foreach (var def in plan.Definitions) anyTint |= def.AmbientSprite is not null;
        var weatherRoot = root("atmosphere-weather", dc.Const.Class.DP_FOREGROUND_FX);
        var tintRoot = anyTint ? root("atmosphere-tint", dc.Const.Class.DP_FOREGROUND) : null;

        // Sound handles are loaded once per staged file; a missing or unreadable cue is reported once
        // and never retried, so the visual scene keeps running without it.
        var soundCache = new Dictionary<string, dc.hxd.res.Sound?>(StringComparer.Ordinal);
        dc.hxd.res.Sound? LoadSound(string file)
        {
            if (soundCache.TryGetValue(file, out var cached)) return cached;
            dc.hxd.res.Sound? result = null;
            try
            {
                result = dc.hxd.Res.Class.get_loader().loadCache(file.AsHaxeString(), dc.hxd.res.Sound.Class) as dc.hxd.res.Sound;
                if (result is null) EnvironmentMod.Emit("ambient-missing", new { file, why = "not found" });
            }
            catch (Exception ex)
            {
                EnvironmentMod.Emit("ambient-missing", new { file, why = ex.Message });
            }
            soundCache[file] = result;
            return result;
        }

        var audioCues = new List<RuntimeAudioCue>();
        var definitions = new RuntimeDefinition[plan.Definitions.Length];
        for (int di = 0; di < plan.Definitions.Length; di++)
        {
            var p = plan.Definitions[di];
            var kind = p.Kind switch
            {
                "Rain" => Kind.Rain,
                "Snow" => Kind.Snow,
                "Dust" => Kind.Dust,
                "Fog" => Kind.Fog,
                "Mist" => Kind.Mist,
                _ => throw new InvalidDataException($"atmosphere: unknown kind '{p.Kind}'"),
            };
            var zone = p.Zone switch
            {
                "Everywhere" => Zone.Everywhere,
                "Indoors" => Zone.Indoors,
                "Outdoors" => Zone.Outdoors,
                _ => throw new InvalidDataException($"atmosphere: unknown zone '{p.Zone}'"),
            };

            var tile = load(p.Sprite, p.SpriteWidth, p.SpriteHeight);
            var sprites = new WeatherSprite[p.ParticleCount];
            var phaseX = new double[p.ParticleCount];
            var phaseY = new double[p.ParticleCount];
            var variance = new double[p.ParticleCount];
            bool smooth = kind is Kind.Snow or Kind.Fog or Kind.Mist;
            for (int i = 0; i < p.ParticleCount; i++)
            {
                var bitmap = new dc.h2d.Bitmap(tile, weatherRoot) { smooth = smooth, alpha = 0 };
                bitmap.visible = false;
                sprites[i] = new WeatherSprite(bitmap, p.SpriteWidth, p.SpriteHeight);
                ulong seed = (ulong)(uint)(di * 7919 + i * 104729 + 17);
                phaseX[i] = Unit(seed);
                phaseY[i] = Unit(seed + 1);
                variance[i] = 0.65 + 0.35 * Unit(seed + 2);
            }

            WeatherSprite? tint = null;
            if (p.AmbientSprite is not null)
            {
                var tintTile = load(p.AmbientSprite, p.AmbientSpriteWidth, p.AmbientSpriteHeight);
                var bitmap = new dc.h2d.Bitmap(tintTile, tintRoot!) { smooth = true, alpha = 0 };
                bitmap.visible = false;
                tint = new WeatherSprite(bitmap, p.AmbientSpriteWidth, p.AmbientSpriteHeight);
            }

            var targetRooms = new List<RoomInfo>();
            foreach (string id in p.Rooms)
                if (allRooms.TryGetValue(id, out var info)) targetRooms.Add(info);

            if (p.Audio.AmbientNativePlayback)
            {
                foreach (var cue in p.Audio.AmbientSounds)
                {
                    if (!cue.NativePlayback) continue;
                    var cueRooms = new List<RoomInfo>();
                    if (cue.Rooms.Length > 0)
                    {
                        for (int ci = 0; ci < cue.Rooms.Length; ci++)
                            if (allRooms.TryGetValue(cue.Rooms[ci], out var info) && !cueRooms.Contains(info)) cueRooms.Add(info);
                    }
                    else if (cue.Room is not null)
                    {
                        if (allRooms.TryGetValue(cue.Room, out var info)) cueRooms.Add(info);
                    }
                    else cueRooms.AddRange(targetRooms);
                    if (cueRooms.Count == 0) continue;
                    var cueZone = cue.Zone switch
                    {
                        "Everywhere" => Zone.Everywhere,
                        "Indoors" => Zone.Indoors,
                        "Outdoors" => Zone.Outdoors,
                        _ => throw new InvalidDataException($"atmosphere: unknown audio zone '{cue.Zone}'"),
                    };
                    audioCues.Add(new RuntimeAudioCue
                    {
                        Plan = cue,
                        Rooms = [.. cueRooms],
                        Zone = cueZone,
                        Sound = LoadSound(cue.File),
                    });
                }
            }

            definitions[di] = new RuntimeDefinition
            {
                Plan = p,
                Kind = kind,
                Zone = zone,
                Rooms = [.. targetRooms],
                Sprites = sprites,
                Tint = tint,
                PhaseX = phaseX,
                PhaseY = phaseY,
                Variance = variance,
                TransitionSeconds = p.TransitionSeconds,
                Opacity = p.Opacity,
                Scale = p.Scale,
                Wind = p.Wind,
                Speed = p.Speed,
                HeightStart = p.HeightStart,
                HeightEnd = p.HeightEnd,
                HeightFade = p.HeightFade,
                AmbientAlpha = p.AmbientAlpha,
            };
        }
        return new SceneAtmosphere(level, definitions, [.. audioCues]);
    }

    private static double Unit(ulong seed)
    {
        ulong z = seed * 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / 9007199254740992.0);
    }

    private static double Wrap(double value, double period)
    {
        double result = value % period;
        return result < 0 ? result + period : result;
    }

    private double Target(RuntimeDefinition def, double x, double y)
    {
        RoomInfo? room = null;
        for (int i = 0; i < def.Rooms.Length; i++)
            if (def.Rooms[i].Contains(x, y)) { room = def.Rooms[i]; break; }
        if (room is null) return 0;
        bool indoor = room.IsIndoor(x, y);
        if (def.Zone == Zone.Indoors && !indoor) return 0;
        if (def.Zone == Zone.Outdoors && indoor) return 0;
        double bandTop = room.Top + def.HeightStart * room.Height;
        double bandBottom = room.Top + def.HeightEnd * room.Height;
        if (y < bandTop) return Fade(bandTop - y, def.HeightFade * room.Height);
        if (y > bandBottom) return Fade(y - bandBottom, def.HeightFade * room.Height);
        return 1;
    }

    private static double Fade(double distance, double fade)
    {
        if (distance <= 0) return 1;
        if (fade <= 0 || distance >= fade) return 0;
        return 1 - distance / fade;
    }

    internal void Update(double x, double y, double width, double height, double seconds)
    {
        if (disposed || width <= 0 || height <= 0) return;
        double dt = lastSeconds >= 0 && seconds > lastSeconds ? Math.Min(seconds - lastSeconds, 0.5) : 0;
        lastSeconds = seconds;
        var view = ViewRect.Camera(x, y, width, height);
        double left = x - width / 2, top = y - height / 2;
        int visible = 0;

        foreach (var def in definitions)
        {
            double target = Target(def, x, y);
            if (!def.Initialized)
            {
                def.Weight = target;
                def.Initialized = true;
            }
            else if (def.TransitionSeconds <= 0)
            {
                def.Weight = target;
            }
            else
            {
                double step = dt / def.TransitionSeconds;
                if (def.Weight < target) def.Weight = Math.Min(target, def.Weight + step);
                else if (def.Weight > target) def.Weight = Math.Max(target, def.Weight - step);
            }
            if (def.Weight <= 0.001)
            {
                HideDefinition(def);
                continue;
            }
            double weight = def.Weight;

            if (def.Tint is { } tint)
            {
                double opacity = weight * def.AmbientAlpha;
                if (opacity <= 0.0005)
                {
                    tint.Hide();
                }
                else
                {
                    double scale = Math.Max(width / def.Plan.AmbientSpriteWidth, height / def.Plan.AmbientSpriteHeight);
                    double tx = x - def.Plan.AmbientSpriteWidth * scale / 2;
                    double ty = y - def.Plan.AmbientSpriteHeight * scale / 2;
                    if (tint.Show(view, tx, ty, scale, opacity)) visible++;
                }
            }

            switch (def.Kind)
            {
                case Kind.Rain: visible += UpdateRain(def, view, left, top, width, height, seconds, weight); break;
                case Kind.Snow: visible += UpdateSnow(def, view, left, top, width, height, seconds, weight); break;
                case Kind.Dust: visible += UpdateDust(def, view, left, top, width, height, seconds, weight); break;
                case Kind.Fog: visible += UpdateDrift(def, view, left, top, width, height, seconds, weight, 18, 2, 10); break;
                case Kind.Mist: visible += UpdateDrift(def, view, left, top, width, height, seconds, weight, 30, 3, 8); break;
            }
        }
        UpdateAudio(x, y);
        VisibleSprites = visible;
    }

    private static bool CueActive(RuntimeAudioCue cue, double x, double y)
    {
        for (int i = 0; i < cue.Rooms.Length; i++)
        {
            var room = cue.Rooms[i];
            if (!room.Contains(x, y)) continue;
            if (cue.Zone == Zone.Everywhere) return true;
            bool indoor = room.IsIndoor(x, y);
            return cue.Zone == Zone.Indoors ? indoor : !indoor;
        }
        return false;
    }

    private void UpdateAudio(double fallbackX, double fallbackY)
    {
        if (audioCues.Length == 0) return;
        var hero = level.game?.hero;
        double x = hero is not null ? hero.cx * 24.0 + 12.0 : fallbackX;
        double y = hero is not null ? hero.cy * 24.0 + 12.0 : fallbackY;
        var audio = level.lAudio;
        for (int i = 0; i < audioCues.Length; i++)
        {
            var cue = audioCues[i];
            bool active = CueActive(cue, x, y);
            if (cue.Plan.Loop) UpdateLoop(cue, active, audio);
            else UpdateOneShot(cue, active, audio);
        }
    }

    private static void UpdateLoop(RuntimeAudioCue cue, bool active, dc.level.LevelAudio? audio)
    {
        if (active)
        {
            if (cue.Channel is null && !cue.Failed && cue.Sound is not null && audio is not null)
            {
                try
                {
                    var channel = audio.addAmbientLoop(cue.Sound, cue.Plan.Volume);
                    if (channel is null)
                    {
                        cue.Failed = true;
                        EnvironmentMod.Emit("ambient-error", new { file = cue.Plan.File, phase = "loop-start", why = "no channel returned" });
                    }
                    else cue.Channel = channel;
                }
                catch (Exception ex)
                {
                    cue.Failed = true;
                    EnvironmentMod.Emit("ambient-error", new { file = cue.Plan.File, phase = "loop-start", why = ex.Message });
                }
            }
        }
        else if (cue.Channel is not null)
        {
            try { cue.Channel.stop(); }
            catch (Exception ex)
            {
                EnvironmentMod.Emit("ambient-error", new { file = cue.Plan.File, phase = "loop-stop", why = ex.Message });
            }
            cue.Channel = null;
        }
    }

    private static void UpdateOneShot(RuntimeAudioCue cue, bool active, dc.level.LevelAudio? audio)
    {
        if (!active)
        {
            cue.Active = false;
            return;
        }
        if (cue.Active) return;
        if (cue.Sound is null || cue.Failed)
        {
            cue.Active = true;
            return;
        }
        if (audio is null) return;
        cue.Active = true;
        try { audio.playEvent(cue.Sound, cue.Plan.Volume, 1.0, null!); }
        catch (Exception ex)
        {
            cue.Failed = true;
            EnvironmentMod.Emit("ambient-error", new { file = cue.Plan.File, phase = "one-shot", why = ex.Message });
        }
    }

    private static int UpdateRain(RuntimeDefinition def, ViewRect view, double left, double top, double width, double height, double seconds, double weight)
    {
        const double margin = 24;
        double periodX = width + margin * 2, periodY = height + margin * 2;
        double windVelocity = def.Wind * 260 * def.Speed;
        double fall = 560 * def.Speed;
        int shown = 0;
        for (int i = 0; i < def.Sprites.Length; i++)
        {
            double px = Wrap(def.PhaseX[i] * periodX + windVelocity * seconds, periodX);
            double py = Wrap(def.PhaseY[i] * periodY + fall * seconds, periodY);
            double alpha = def.Opacity * def.Variance[i] * weight;
            if (def.Sprites[i].Show(view, left - margin + Motion.Quarter(px), top - margin + Motion.Quarter(py), def.Scale, alpha)) shown++;
        }
        return shown;
    }

    private static int UpdateSnow(RuntimeDefinition def, ViewRect view, double left, double top, double width, double height, double seconds, double weight)
    {
        const double margin = 16;
        double periodX = width + margin * 2, periodY = height + margin * 2;
        double windVelocity = def.Wind * 120 * def.Speed;
        double fall = 85 * def.Speed;
        int shown = 0;
        for (int i = 0; i < def.Sprites.Length; i++)
        {
            double phase = def.PhaseX[i] * Math.Tau;
            double sway = Math.Sin(seconds * 1.3 + phase) * 14;
            double px = Wrap(def.PhaseX[i] * periodX + windVelocity * seconds + sway, periodX);
            double py = Wrap(def.PhaseY[i] * periodY + fall * seconds, periodY);
            double alpha = def.Opacity * def.Variance[i] * weight * (0.75 + 0.25 * Math.Sin(seconds * 0.9 + def.PhaseY[i] * Math.Tau));
            if (def.Sprites[i].Show(view, left - margin + Motion.Quarter(px), top - margin + Motion.Quarter(py), def.Scale, alpha)) shown++;
        }
        return shown;
    }

    private static int UpdateDust(RuntimeDefinition def, ViewRect view, double left, double top, double width, double height, double seconds, double weight)
    {
        const double margin = 12;
        double periodX = width + margin * 2, periodY = height + margin * 2;
        double velocity = (28 + def.Wind * 110) * def.Speed;
        int shown = 0;
        for (int i = 0; i < def.Sprites.Length; i++)
        {
            double phase = def.PhaseY[i] * Math.Tau;
            double px = Wrap(def.PhaseX[i] * periodX + velocity * seconds + Math.Sin(seconds * 0.8 + phase) * 10, periodX);
            double py = Wrap(def.PhaseY[i] * periodY + Math.Sin(seconds * 0.6 + def.PhaseX[i] * Math.Tau) * 12, periodY);
            double alpha = def.Opacity * def.Variance[i] * weight * (0.7 + 0.3 * Math.Sin(seconds * 1.1 + phase));
            if (def.Sprites[i].Show(view, left - margin + Motion.Quarter(px), top - margin + Motion.Quarter(py), def.Scale, alpha)) shown++;
        }
        return shown;
    }

    private static int UpdateDrift(RuntimeDefinition def, ViewRect view, double left, double top, double width, double height, double seconds, double weight,
        double baseVelocity, double bob, double sway)
    {
        double spriteWidth = def.Plan.SpriteWidth * def.Scale, spriteHeight = def.Plan.SpriteHeight * def.Scale;
        double periodX = width + spriteWidth * 2, periodY = height + spriteHeight * 2;
        double velocity = (baseVelocity + def.Wind * 55) * def.Speed;
        double vertical = bob * def.Speed;
        int shown = 0;
        for (int i = 0; i < def.Sprites.Length; i++)
        {
            double phase = def.PhaseY[i] * Math.Tau;
            double px = Wrap(def.PhaseX[i] * periodX + velocity * seconds + Math.Sin(seconds * 0.25 + phase) * sway, periodX);
            double py = Wrap(def.PhaseY[i] * periodY + vertical * seconds + Math.Sin(seconds * 0.3 + def.PhaseX[i] * Math.Tau) * 8, periodY);
            double alpha = def.Opacity * def.Variance[i] * weight * (0.65 + 0.35 * Math.Sin(seconds * 0.4 + phase));
            if (def.Sprites[i].Show(view, left - spriteWidth + Motion.Quarter(px), top - spriteHeight + Motion.Quarter(py), def.Scale, alpha)) shown++;
        }
        return shown;
    }

    private static void HideDefinition(RuntimeDefinition def)
    {
        for (int i = 0; i < def.Sprites.Length; i++) def.Sprites[i].Hide();
        def.Tint?.Hide();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        VisibleSprites = 0;
        foreach (var cue in audioCues)
        {
            if (cue.Channel is not null)
            {
                try { cue.Channel.stop(); } catch { }
                cue.Channel = null;
            }
            cue.Active = false;
            cue.Sound = null;
        }
        Array.Clear(audioCues);
        foreach (var def in definitions)
        {
            if (def.Sprites is not null)
                for (int i = 0; i < def.Sprites.Length; i++) def.Sprites[i]?.Hide();
            def.Tint?.Hide();
        }
        Array.Clear(definitions);
    }
}
