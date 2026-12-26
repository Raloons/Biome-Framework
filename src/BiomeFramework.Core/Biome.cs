using BiomeFramework.Game;
using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework;

public sealed record BackgroundLayerDefinition(string File, double RateX, double RateY, int Ground, double At, double Drift = 0);

public sealed record PictureDefinition(string Name, string File);
public sealed record MovingDefinition(string Name, string File, int FrameWidth, int FrameHeight, int Steps, int Across, double PerSecond);
public sealed record DropDefinition(string Name, string File);

public enum DecorationKind { Picture, Moving, Drop }

public enum EntranceCondition
{
    Always,
}

public enum EntranceSourceKind
{
    Supported,
    UnsupportedStock,
    Unknown,
}

public static class EntranceAdapters
{
    public const string DefaultSource = EntranceCatalog.DefaultSource;

    public static readonly IReadOnlyList<string> SupportedSources =
        EntranceCatalog.Supported.Select(s => s.Id).ToArray();

    public static IReadOnlyList<EntranceSourceInfo> Sources => EntranceCatalog.Supported;

    public static bool IsSupportedSource(string? source) => EntranceCatalog.IsSupported(source);

    public static string? UnsupportedReason(string? source) => EntranceCatalog.UnsupportedReason(source);

    public static string SupportedSummary => EntranceCatalog.SupportedSummary;

    public static string DefaultUid(string passageId) => "bf-entrance-" + passageId;

    public static string DefaultUid(string passageId, string sourceLevel)
    {
        string preferred = DefaultUid(passageId) + "-" + sourceLevel.ToLowerInvariant();
        if (preferred.Length <= 40) return preferred;
        // Keep the default within the native 40-character uid limit while differing per source.
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(preferred))).ToLowerInvariant()[..8];
        string prefix = DefaultUid(passageId);
        int room = 40 - hash.Length - 1;
        if (prefix.Length > room) prefix = prefix[..room];
        return prefix + "-" + hash;
    }

    public static EntranceSourceKind Classify(string? source)
    {
        if (IsSupportedSource(source)) return EntranceSourceKind.Supported;
        if (StockCatalog.IsStockLevel(source)) return EntranceSourceKind.UnsupportedStock;
        return EntranceSourceKind.Unknown;
    }

    public static EntranceSourceInfo? FindSource(string? source) =>
        Sources.FirstOrDefault(s => string.Equals(s.Id, source, StringComparison.Ordinal));

    public static string? SuggestSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        static string Key(string text) => new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        string wanted = Key(source);
        if (wanted.Length == 0) return null;
        var info = Sources.FirstOrDefault(s => Key(s.Id) == wanted || Key(s.LevelName) == wanted);
        return info is null ? null : $"{info.Id} ({info.LevelName})";
    }
}

/// <summary>
/// Optional physical entrance adapter. Supported ordinary stock source levels share one
/// late-route mechanism: the native buildMainRooms graph is built unchanged, then one Exit room
/// node is inserted immediately before the first reachable vanilla main exit so vanilla exits,
/// routes and branches stay intact. Specialized stock levels are rejected by validation instead
/// of guessed.
/// </summary>
public sealed record BiomeEntrance
{
    public required string SourceLevel { get; init; }
    public string? Destination { get; init; }
    public int ExitColor { get; init; } = 0x8B2BE2;
    public string? Uid { get; init; }
    public EntranceCondition Condition { get; init; } = EntranceCondition.Always;
}

/// <summary>A placed decoration. Coordinates are pixels from the room's top-left corner unless FloorAnchored.</summary>
public sealed record DecorationPlacement(
    DecorationKind Kind,
    string Room,
    string AssetName,
    int X,
    int Y,
    bool FloorAnchored = false,
    int Column = 0,
    int FloorRow = 0,
    int OffsetX = 0,
    int OffsetY = 0,
    string Depth = "room",
    double Rate = 1,
    double Size = 1,
    double Alpha = 1,
    double Pulse = 0,
    int Wide = 0,
    int Fall = 0,
    int Count = 0,
    double Seconds = 0);

public sealed record RoomReference(string Name, string TemplatePath);
public sealed record PoolDefinition(string Name, IReadOnlyList<string> Rooms);
public sealed record EnemySpawn(
    string Mob,
    double QuantityFactor = 1,
    int MinCombatRoomsBefore = 1,
    int MinDifficulty = 0,
    int? MaxCombatRoomsBefore = null,
    int[]? PackSize = null,
    int? MaxDifficulty = null);
public sealed record BiomeText(string Id, string Title, string Caption);

public sealed partial class Biome
{
    public const string DefaultSkyTop = "#3e444e";
    public const string DefaultSkyBottom = "#747a84";
    public const string DefaultMusicIntro = "music/default/prisonstart_intro.ogg";
    public const string DefaultMusicLoop = "music/default/prisonstart_loop.ogg";

    private readonly List<RoomReference> rooms = [];
    private readonly List<PoolDefinition> pools = [];
    private readonly List<string[]> ways = [];
    private readonly List<EnemySpawn> enemies = [];
    private readonly List<BiomeText> texts = [];
    private readonly List<PictureDefinition> pictures = [];
    private readonly List<MovingDefinition> moving = [];
    private readonly List<DropDefinition> drops = [];
    private readonly List<DecorationPlacement> placements = [];
    private readonly List<BackgroundLayerDefinition> layers = [];
    private readonly List<BiomeEntrance> additionalEntrances = [];
    private List<string>? passageServices;

    public Biome(string id)
    {
        if (!PathRules.IsIdentifier(id, 3, 48) || id.StartsWith("T_", StringComparison.Ordinal))
            throw new ArgumentException(
                $"Invalid biome id '{id}'. Use 3-48 letters, digits or '_', starting with a letter, and do not start with 'T_' (reserved for passages).",
                nameof(id));
        Id = id;
        PassageId = "T_" + id;
        string stem = id.StartsWith("BF_", StringComparison.Ordinal) && id.Length > 3 ? id : "BF_" + id;
        RoomPrefix = stem + "_";
        string pictureStem = id.StartsWith("BF_", StringComparison.Ordinal) && id.Length > 3 ? id[3..] : id;
        PicturesFolder = "biomes/" + pictureStem.ToLowerInvariant() + "/";
    }

    public string Id { get; }
    public string PassageId { get; set; }
    public string DisplayName { get; set; } = "";
    public string PassageName { get; set; } = "";
    public string RoomPrefix { get; set; }
    public string PicturesFolder { get; set; }

    /// <summary>Tileable PNG whose dimensions are multiples of 24 px; compiled into the 2048x2048 atlas.</summary>
    public string? FloorPattern { get; set; }
    public string? Background { get; set; }
    /// <summary>Optional sky image. If absent a 480x270 gradient from SkyTop to SkyBottom is generated.</summary>
    public string? Sky { get; set; }
    public string SkyTop { get; set; } = DefaultSkyTop;
    public string SkyBottom { get; set; } = DefaultSkyBottom;

    public string EntranceFrom { get; private set; } = "";
    public string Exit { get; private set; } = "";
    /// <summary>Optional physical entrance configuration; null keeps only the logical CDB edge.</summary>
    public BiomeEntrance? Entrance { get; set; }
    public IReadOnlyList<BiomeEntrance> AdditionalEntrances => additionalEntrances;
    /// <summary>All configured physical entrances in declaration order (primary first).</summary>
    public IReadOnlyList<BiomeEntrance> PhysicalEntrances
    {
        get
        {
            var list = new List<BiomeEntrance>(additionalEntrances.Count + 1);
            if (Entrance is not null) list.Add(Entrance);
            list.AddRange(additionalEntrances);
            return list;
        }
    }
    /// <summary>Relative path to an explicitly supplied stock-enemy catalog JSON file.</summary>
    public string? EnemyCatalog { get; set; }
    public string EffectiveEntranceSource => Entrance?.SourceLevel ?? EntranceFrom;
    public string EntranceMode => PhysicalEntrances.Count == 0 ? "logical" : "physical";
    public string EntranceUid => Entrance is { } primary ? EntranceUidFor(primary) : EntranceAdapters.DefaultUid(PassageId);
    public int EntranceColor => Entrance?.ExitColor ?? 0x8B2BE2;
    public string EntranceUidFor(BiomeEntrance entrance)
    {
        if (!string.IsNullOrWhiteSpace(entrance.Uid)) return entrance.Uid;
        return ReferenceEquals(entrance, Entrance)
            ? EntranceAdapters.DefaultUid(PassageId)
            : EntranceAdapters.DefaultUid(PassageId, entrance.SourceLevel);
    }
    public string PassageBase { get; set; } = "T_Courtyard";
    public string DifficultyDonor { get; set; } = "PrisonStart";
    public string LookBiome { get; set; } = "PrisonStart";

    public bool HasCustomPassageServices => passageServices is not null;
    public IReadOnlyList<string> PassageServiceIds =>
        passageServices is null ? [.. PassageServiceCatalog.DefaultIds] : [.. passageServices];

    public IReadOnlyList<PassageServiceInfo> ResolvePassageServices()
    {
        var resolved = new List<PassageServiceInfo>();
        foreach (string id in PassageServiceIds)
            resolved.Add(PassageServiceCatalog.Find(id)
                ?? throw new InvalidOperationException($"Unknown passage service '{id}'. Supported: {PassageServiceCatalog.Summary}."));
        return resolved;
    }

    public string MusicLoop { get; set; } = DefaultMusicLoop;
    public string MusicIntro { get; set; } = DefaultMusicIntro;
    public int DoorColor { get; set; } = 7681473;
    public int ZDoorColor { get; set; } = 12684325;
    public int ViewerColor { get; set; } = 2370433;
    public int LoadingColor { get; set; } = 464424;
    public int LoadingDescColor { get; set; } = 6652612;
    public int ChromaColor { get; set; } = 39679;

    public double MobDensity { get; set; } = 0.5;
    public int RoomIndexBase { get; set; } = 1000;
    public string ModVersion { get; set; } = "0.1.0";
    public string DccmVersion { get; set; } = "35.13.8";

    public IReadOnlyList<RoomReference> Rooms => rooms;
    public IReadOnlyList<PoolDefinition> Pools => pools;
    public IReadOnlyList<string[]> Ways => ways;
    public IReadOnlyList<EnemySpawn> Enemies => enemies;
    public IReadOnlyList<BiomeText> Texts => texts;
    public IReadOnlyList<PictureDefinition> Pictures => pictures;
    public IReadOnlyList<MovingDefinition> Moving => moving;
    public IReadOnlyList<DropDefinition> Drops => drops;
    public IReadOnlyList<DecorationPlacement> Placements => placements;
    public IReadOnlyList<BackgroundLayerDefinition> ExtraLayers => layers;

    public string EffectivePassageName =>
        string.IsNullOrWhiteSpace(PassageName)
            ? (string.IsNullOrWhiteSpace(DisplayName) ? "" : "Passage to " + DisplayName)
            : PassageName;

    public string PlayableModName => Id + "Playable";
    public string EnvironmentModName => Id + "Env";
    public string ContentFolderName => Id + "Content";

    public Biome AddRoom(string name, string templatePath)
    {
        if (!PathRules.IsIdentifier(name, 1, 32))
            throw new ArgumentException($"Invalid room name '{name}': use 1-32 letters, digits or '_', starting with a letter.", nameof(name));
        if (rooms.Any(r => r.Name == name))
            throw new ArgumentException($"A room named '{name}' is already defined.", nameof(name));
        if (string.IsNullOrWhiteSpace(templatePath))
            throw new ArgumentException("Room template path is required.", nameof(templatePath));
        rooms.Add(new RoomReference(name, templatePath));
        return this;
    }

    public Biome AddPool(string name, params string[] roomNames)
    {
        if (!PathRules.IsIdentifier(name, 1, 32))
            throw new ArgumentException($"Invalid pool name '{name}': use 1-32 letters, digits or '_', starting with a letter.", nameof(name));
        if (pools.Any(p => p.Name == name))
            throw new ArgumentException($"A pool named '{name}' is already defined.", nameof(name));
        pools.Add(new PoolDefinition(name, roomNames.ToArray()));
        return this;
    }

    public Biome AddWay(params string[] poolNames)
    {
        ways.Add(poolNames.ToArray());
        return this;
    }

    public Biome ConnectFrom(string stockLevelId)
    {
        EntranceFrom = stockLevelId;
        return this;
    }

    public Biome ConnectTo(string stockLevelId)
    {
        Exit = stockLevelId;
        return this;
    }

    public Biome UsePhysicalEntrance(string sourceLevel = EntranceAdapters.DefaultSource, int exitColor = 0x8B2BE2, string? uid = null, EntranceCondition condition = EntranceCondition.Always)
    {
        Entrance = new BiomeEntrance
        {
            SourceLevel = sourceLevel,
            Destination = PassageId,
            ExitColor = exitColor,
            Uid = uid,
            Condition = condition,
        };
        return this;
    }

    public Biome AddPhysicalEntrance(string sourceLevel, int exitColor = 0x8B2BE2, string? uid = null, EntranceCondition condition = EntranceCondition.Always)
    {
        if (Entrance is null) return UsePhysicalEntrance(sourceLevel, exitColor, uid, condition);
        additionalEntrances.Add(new BiomeEntrance
        {
            SourceLevel = sourceLevel,
            Destination = PassageId,
            ExitColor = exitColor,
            Uid = uid,
            Condition = condition,
        });
        return this;
    }

    /// <summary>
    /// Selects the stock transition-room services placed before this biome in generated passages.
    /// Accepts service ids, templates or uids from PassageServiceCatalog.All (collector, fountain, shop).
    /// Call with no arguments to generate a direct Entrance -> Exit passage; call ResetPassageServices
    /// to restore the default merchant-free Collector + Fountain chain.
    /// </summary>
    public Biome UsePassageServices(params string[] services)
    {
        passageServices = services is null ? [] : [.. services];
        return this;
    }

    public Biome ResetPassageServices()
    {
        passageServices = null;
        return this;
    }

    public Biome AddEnemy(
        string mob,
        double quantityFactor = 1,
        int minCombatRoomsBefore = 1,
        int minDifficulty = 0,
        int? maxCombatRoomsBefore = null,
        int[]? packSize = null,
        int? maxDifficulty = null)
    {
        enemies.Add(new EnemySpawn(mob, quantityFactor, minCombatRoomsBefore, minDifficulty, maxCombatRoomsBefore, packSize?.ToArray(), maxDifficulty));
        return this;
    }

    public Biome AddText(string id, string title, string caption)
    {
        texts.Add(new BiomeText(id, title, caption));
        return this;
    }

    public Biome AddPicture(string name, string file)
    {
        pictures.Add(new PictureDefinition(name, file));
        return this;
    }

    public Biome AddMoving(string name, string file, int frameWidth, int frameHeight, int steps, int across, double perSecond)
    {
        moving.Add(new MovingDefinition(name, file, frameWidth, frameHeight, steps, across, perSecond));
        return this;
    }

    public Biome AddDrop(string name, string file)
    {
        drops.Add(new DropDefinition(name, file));
        return this;
    }

    public Biome AddBackgroundLayer(string file, double rateX, double rateY, int ground, double at, double drift = 0)
    {
        layers.Add(new BackgroundLayerDefinition(file, rateX, rateY, ground, at, drift));
        return this;
    }

    public Biome PlacePicture(string room, string picture, int x, int y, string depth = "room", double rate = 1, double size = 1, double alpha = 1, double pulse = 0)
    {
        placements.Add(new DecorationPlacement(DecorationKind.Picture, room, picture, x, y, Depth: depth, Rate: rate, Size: size, Alpha: alpha, Pulse: pulse));
        return this;
    }

    /// <summary>Places a picture so its bottom edge stands on the floor cell row: y = floorRow*24 - height + offsetY.</summary>
    public Biome PlacePictureOnFloor(string room, string picture, int column, int floorRow, string depth = "room", double rate = 1, double size = 1, double alpha = 1, double pulse = 0, int offsetX = 0, int offsetY = 0)
    {
        placements.Add(new DecorationPlacement(DecorationKind.Picture, room, picture, 0, 0, FloorAnchored: true, Column: column, FloorRow: floorRow, OffsetX: offsetX, OffsetY: offsetY, Depth: depth, Rate: rate, Size: size, Alpha: alpha, Pulse: pulse));
        return this;
    }

    public Biome PlaceMoving(string room, string movingName, int x, int y, string depth = "room")
    {
        placements.Add(new DecorationPlacement(DecorationKind.Moving, room, movingName, x, y, Depth: depth));
        return this;
    }

    /// <summary>Places falling particles: centreX is the middle of the line, y is its top; wide and fall are in pixels.</summary>
    public Biome PlaceDrop(string room, string dropName, int centerX, int y, int wide, int fall, int count, double seconds)
    {
        placements.Add(new DecorationPlacement(DecorationKind.Drop, room, dropName, centerX, y, Wide: wide, Fall: fall, Count: count, Seconds: seconds));
        return this;
    }

    public ValidationReport Validate(string projectRoot) => BiomeValidator.Validate(this, projectRoot);

    public WayTable BuildWayTable() => HasRouteConfiguration
        ? RoutePlanner.BuildWayTable(this)
        : new WayTable(
            pools.ToDictionary(p => p.Name, p => p.Rooms.ToArray(), StringComparer.Ordinal),
            ways.Select(w => w.ToArray()).ToArray());

    /// <summary>Deterministic room selection for a seed; identical to what the game module builds.</summary>
    public SelectionPlan Select(int seed) => GraphPlanBuilder.Build(BuildWayTable(), seed, RoomPrefix);

    public long Variety() => GraphPlanBuilder.Variety(BuildWayTable());
}
