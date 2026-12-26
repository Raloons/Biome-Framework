namespace BiomeFramework;

public sealed record ArenaBarrier(string Name, int X, int Y, int Width, int Height);

public sealed record BossArenaDefinition
{
    public required string Name { get; init; }
    public required string Room { get; init; }
    public required string Boss { get; init; }
    public int BossColumn { get; init; }
    public int BossRow { get; init; }
    public IReadOnlyList<ArenaBarrier> Barriers { get; init; } = [];
}

public static class ArenaValidationCodes
{
    public const string InvalidDefinition = "BF6001";
    public const string UnknownRoom = "BF6002";
    public const string GeneratedRoomUnsupported = "BF6003";
    public const string InvalidBarrier = "BF6004";
    public const string BarrierCellSolid = "BF6005";
    public const string InvalidBoss = "BF6006";
    public const string InvalidBossCell = "BF6007";
    public const string LimitExceeded = "BF6008";
}

public sealed partial class Biome
{
    private readonly List<BossArenaDefinition> arenas = [];

    public IReadOnlyList<BossArenaDefinition> Arenas => arenas;

    public bool HasArenaConfiguration => arenas.Count > 0;

    public Biome AddBossArena(BossArenaDefinition arena)
    {
        ArgumentNullException.ThrowIfNull(arena);
        arenas.Add(arena);
        return this;
    }
}
