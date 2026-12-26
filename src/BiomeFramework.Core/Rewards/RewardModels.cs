namespace BiomeFramework;

public enum RewardKind
{
    PowerScroll,
    DualStatScroll,
    Chest,
    CursedChest,
    Equipment,
    Food,
    Healing,
    Gold,
    Cells,
    TreasureRoom,
    Shop,
    LoreRoom,
    ChallengeRoom,
    OptionalBranch,
}

public static class RewardKinds
{
    public static bool IsSpecialRoom(RewardKind kind) =>
        kind is RewardKind.TreasureRoom or RewardKind.Shop or RewardKind.LoreRoom or
            RewardKind.ChallengeRoom or RewardKind.OptionalBranch;
}

public sealed record RewardPlacement(
    RewardKind Kind,
    string Room,
    int? Column = null,
    int? Row = null,
    int Count = 1,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    string? Variant = null);

public sealed record RewardRule(
    RewardKind Kind,
    int MinCount = 0,
    int MaxCount = 1,
    double Chance = 1.0,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    int Weight = 1,
    string[]? Rooms = null,
    string[]? RoomPools = null,
    string[]? ExcludeRooms = null,
    int Priority = 0,
    string? Variant = null);

public sealed record NativeSpecificLoot(int Kind, int MinDistToSpawn = 0, int? MaxDistToSpawn = null);

public sealed record RewardLevelSettings
{
    public int? MinGold { get; init; }
    public int? CellBonus { get; init; }
    public double? EliteRoomChance { get; init; }
    public double? EliteWanderChance { get; init; }
    public int? DoubleUps { get; init; }
    public int? TripleUps { get; init; }
    public int? QuarterUpsBC3 { get; init; }
    public int? QuarterUpsBC4 { get; init; }
    public int? BaseLootLevel { get; init; }
    public int? LootFlags { get; init; }
    public IReadOnlyList<NativeSpecificLoot>? SpecificLoots { get; init; }
    public IReadOnlyList<string>? LoreDescriptions { get; init; }
}

public sealed class RewardOptions
{
    public bool UseDefaults { get; set; } = true;

    internal List<RewardPlacement> Placements { get; } = [];
    internal List<RewardRule> Rules { get; } = [];
    internal RewardLevelSettings? LevelFields { get; private set; }

    public RewardOptions AddPlacement(RewardPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        Placements.Add(placement);
        return this;
    }

    public RewardOptions AddReward(RewardKind kind, string room, int? column = null, int? row = null, int count = 1,
        int minDifficulty = 0, int? maxDifficulty = null, string? variant = null) =>
        AddPlacement(new RewardPlacement(kind, room, column, row, count, minDifficulty, maxDifficulty, variant));

    public RewardOptions AddRule(RewardRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Rules.Add(rule);
        return this;
    }

    public RewardOptions AddRule(RewardKind kind, int minCount = 0, int maxCount = 1, double chance = 1.0,
        int minDifficulty = 0, int? maxDifficulty = null, int weight = 1, string[]? rooms = null,
        string[]? roomPools = null, string[]? excludeRooms = null, int priority = 0, string? variant = null) =>
        AddRule(new RewardRule(kind, minCount, maxCount, chance, minDifficulty, maxDifficulty, weight,
            rooms, roomPools, excludeRooms, priority, variant));

    public RewardOptions AssignRoom(string room, RewardKind role)
    {
        if (!RewardKinds.IsSpecialRoom(role))
            throw new ArgumentException($"Reward kind '{role}' is not a special room role.", nameof(role));
        Placements.Add(new RewardPlacement(role, room));
        return this;
    }

    public RewardOptions SetLevelFields(RewardLevelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        LevelFields = settings;
        return this;
    }
}
