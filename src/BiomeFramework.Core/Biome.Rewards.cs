namespace BiomeFramework;

public sealed partial class Biome
{
    private readonly List<RewardPlacement> rewardPlacements = [];
    private readonly List<RewardRule> rewardRules = [];
    private RewardLevelSettings? rewardLevelFields;
    private bool rewardsConfigured;
    private bool rewardDefaultsEnabled;

    public IReadOnlyList<RewardPlacement> RewardPlacements => rewardPlacements;
    public IReadOnlyList<RewardRule> RewardRules => rewardRules;
    public RewardLevelSettings? RewardLevelFields => rewardLevelFields;
    public bool RewardDefaultsEnabled => rewardDefaultsEnabled;

    public bool HasRewardsConfiguration =>
        rewardsConfigured || rewardDefaultsEnabled || rewardPlacements.Count > 0 ||
        rewardRules.Count > 0 || rewardLevelFields is not null;

    /// <summary>
    /// Configures rewards with sensible defaults: default distribution rules fill reward kinds that
    /// have no explicit placement or rule, unless <see cref="RewardOptions.UseDefaults"/> is set false.
    /// </summary>
    public Biome ConfigureRewards(Action<RewardOptions>? configure = null)
    {
        rewardsConfigured = true;
        var options = new RewardOptions();
        configure?.Invoke(options);
        foreach (var placement in options.Placements) AddRewardPlacement(placement);
        foreach (var rule in options.Rules) AddRewardRule(rule);
        if (options.LevelFields is not null) SetRewardLevelFields(options.LevelFields);
        rewardDefaultsEnabled = options.UseDefaults;
        return this;
    }

    public Biome EnableDefaultRewards(bool enabled = true)
    {
        rewardsConfigured = true;
        rewardDefaultsEnabled = enabled;
        return this;
    }

    public Biome AddReward(RewardKind kind, string room, int? column = null, int? row = null, int count = 1,
        int minDifficulty = 0, int? maxDifficulty = null, string? variant = null) =>
        AddRewardPlacement(new RewardPlacement(kind, room, column, row, count, minDifficulty, maxDifficulty, variant));

    public Biome AddRewardPlacement(RewardPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        rewardPlacements.Add(placement);
        return this;
    }

    public Biome AssignRewardRoom(string room, RewardKind role)
    {
        if (!RewardKinds.IsSpecialRoom(role))
            throw new ArgumentException($"Reward kind '{role}' is not a special room role.", nameof(role));
        rewardPlacements.Add(new RewardPlacement(role, room));
        return this;
    }

    public Biome AddRewardRule(RewardRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        rewardRules.Add(rule with
        {
            Rooms = rule.Rooms?.ToArray(),
            RoomPools = rule.RoomPools?.ToArray(),
            ExcludeRooms = rule.ExcludeRooms?.ToArray(),
        });
        return this;
    }

    public Biome AddRewardRule(RewardKind kind, int minCount = 0, int maxCount = 1, double chance = 1.0,
        int minDifficulty = 0, int? maxDifficulty = null, int weight = 1, string[]? rooms = null,
        string[]? roomPools = null, string[]? excludeRooms = null, int priority = 0, string? variant = null) =>
        AddRewardRule(new RewardRule(kind, minCount, maxCount, chance, minDifficulty, maxDifficulty, weight,
            rooms, roomPools, excludeRooms, priority, variant));

    /// <summary>Sets the verified optional native level-row reward fields emitted into <c>level.json</c>.</summary>
    public Biome SetRewardLevelFields(RewardLevelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        rewardLevelFields = settings with
        {
            SpecificLoots = settings.SpecificLoots?.ToArray(),
            LoreDescriptions = settings.LoreDescriptions?.ToArray(),
        };
        return this;
    }
}
