using System.Text.Json;

namespace BiomeFramework.Game;

public sealed record NativeRewardKindInfo
{
    public string Status { get; init; } = "";
    public bool PlanningOnly { get; init; }
    public bool Limited { get; init; }
    public bool Experimental { get; init; }
    public string? NativeEntity { get; init; }
    public string? NativeItem { get; init; }
    public string? Note { get; init; }
}

public sealed record NativeRewardRoomInfo
{
    public string Room { get; init; } = "";
    public string RoomId { get; init; } = "";
    public string? LogicalRoom { get; init; }
    public int? VariantIndex { get; init; }
}

public sealed record NativeRewardSpawnInfo
{
    public int Difficulty { get; init; }
    public string Kind { get; init; } = "";
    public string Room { get; init; } = "";
    public string RoomId { get; init; } = "";
    public string? LogicalRoom { get; init; }
    public int? VariantIndex { get; init; }
    public int Column { get; init; }
    public int Row { get; init; }
    public string Source { get; init; } = "";
    public bool Default { get; init; }
    public string NativeEntity { get; init; } = "";
    public string? NativeItem { get; init; }
    public string[] Contents { get; init; } = [];
    public double? HealPct { get; init; }
    public int? GoldValue { get; init; }
    public bool Limited { get; init; }
    public bool Experimental { get; init; }
    public string? Variant { get; init; }
}

/// <summary>
/// Shared parser and model for <c>reward-spawns.json</c>, embedded in the playable module only when
/// the compiler produced native reward spawn instructions. Kept dependency-free so both the
/// runtime module and offline tests use the same contract.
/// </summary>
public sealed record NativeRewardPlan
{
    public const string CurrentSchema = "bf-reward-spawns/1";
    public const string RuntimeType = "BiomeFramework.Playable.NativeRewardRuntime";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string Schema { get; init; } = "";
    public bool NativeWired { get; init; }
    public string Runtime { get; init; } = "";
    public bool GameplayVerified { get; init; }
    public int Seed { get; init; }
    public string DifficultyMode { get; init; } = "";
    public int DifficultyMin { get; init; }
    public int DifficultyMax { get; init; } = 5;
    public int SpawnCount { get; init; }
    public string[] WiredKinds { get; init; } = [];
    public string[] LimitedKinds { get; init; } = [];
    public string[] PlanningOnlyKinds { get; init; } = [];
    public Dictionary<string, NativeRewardKindInfo> Kinds { get; init; } = new(StringComparer.Ordinal);
    public NativeRewardRoomInfo[] Rooms { get; init; } = [];
    public NativeRewardSpawnInfo[] Spawns { get; init; } = [];
    public string[] Notes { get; init; } = [];

    public static NativeRewardPlan Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        NativeRewardPlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<NativeRewardPlan>(stream, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("reward-spawns.json is not valid JSON: " + ex.Message, ex);
        }
        if (plan is null) throw new InvalidDataException("reward-spawns.json is empty");
        Validate(plan);
        return plan;
    }

    public static NativeRewardPlan Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return Parse(stream);
    }

    public NativeRewardSpawnInfo[] ForDifficulty(int difficulty) =>
        [.. Spawns.Where(s => s.Difficulty == difficulty)];

    private static void Validate(NativeRewardPlan plan)
    {
        if (!string.Equals(plan.Schema, CurrentSchema, StringComparison.Ordinal))
            throw new InvalidDataException($"reward-spawns.json schema must be '{CurrentSchema}'.");
        if (plan.DifficultyMin < 0 || plan.DifficultyMax > 5 || plan.DifficultyMin > plan.DifficultyMax)
            throw new InvalidDataException("reward-spawns.json has an invalid difficulty range.");
        if (plan.Spawns is null) throw new InvalidDataException("reward-spawns.json has no spawns array.");
        if (plan.SpawnCount != plan.Spawns.Length)
            throw new InvalidDataException("reward-spawns.json spawnCount does not match spawns.");
        if (plan.Rooms is null) throw new InvalidDataException("reward-spawns.json has no rooms array.");
        if (plan.Kinds is null) throw new InvalidDataException("reward-spawns.json has no kinds map.");
        foreach (var spawn in plan.Spawns)
        {
            if (spawn is null) throw new InvalidDataException("reward-spawns.json has a null spawn entry.");
            if (spawn.Difficulty < plan.DifficultyMin || spawn.Difficulty > plan.DifficultyMax)
                throw new InvalidDataException($"reward-spawns.json spawn difficulty {spawn.Difficulty} is outside the declared range.");
            if (string.IsNullOrWhiteSpace(spawn.Kind) || string.IsNullOrWhiteSpace(spawn.Room) ||
                string.IsNullOrWhiteSpace(spawn.RoomId) || string.IsNullOrWhiteSpace(spawn.NativeEntity))
                throw new InvalidDataException("reward-spawns.json spawn is missing kind, room, roomId or nativeEntity.");
            if (spawn.Column < 0 || spawn.Row < 0)
                throw new InvalidDataException("reward-spawns.json spawn has negative coordinates.");
            if (spawn.HealPct is { } heal && (!double.IsFinite(heal) || heal <= 0))
                throw new InvalidDataException("reward-spawns.json spawn has an invalid healPct.");
            if (spawn.GoldValue is { } gold && gold <= 0)
                throw new InvalidDataException("reward-spawns.json spawn has an invalid goldValue.");
        }
    }
}
