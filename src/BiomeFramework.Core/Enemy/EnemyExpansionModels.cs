namespace BiomeFramework;

public enum EnemySurface
{
    Any,
    Grounded,
    Flying,
}

public sealed record EnemyCompanion(string Mob, int Min = 0, int Max = 1);

public sealed record EnemyPoolEntry(
    string Mob,
    double Weight = 1,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    int[]? PackSize = null,
    int MinCombatRoomsBefore = 0,
    int? MaxCombatRoomsBefore = null,
    EnemySurface Surface = EnemySurface.Any,
    bool Elite = false,
    IReadOnlyList<EnemyCompanion>? Companions = null);

public sealed record EnemyPoolRule(
    string Name,
    IReadOnlyList<EnemyPoolEntry> Entries,
    int MinPopulation = 1,
    int MaxPopulation = 4,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    bool NativeMobs = true);

public sealed record RoomEnemyPoolRule(
    string Name,
    IReadOnlyList<EnemyPoolEntry> Entries,
    string[]? Rooms = null,
    string[]? RoomPools = null,
    int MinPopulation = 1,
    int MaxPopulation = 4,
    int MinDifficulty = 0,
    int? MaxDifficulty = null);

public sealed record EnemySpawnPlacement(
    string Mob,
    string Room,
    int Column,
    int Row,
    EnemySurface Surface = EnemySurface.Any,
    bool Elite = false,
    int MinDifficulty = 0,
    int? MaxDifficulty = null);

public sealed record EnemySpawnRule(
    string Name,
    string Mob,
    int MinCount = 0,
    int MaxCount = 1,
    EnemySurface Surface = EnemySurface.Any,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    string[]? Rooms = null,
    string[]? RoomPools = null,
    bool Elite = false,
    int MinCombatRoomsBefore = 0);

public sealed record EliteEncounterRule(
    string Name,
    string Mob,
    int MinCount = 1,
    int MaxCount = 1,
    double Chance = 1.0,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    EnemySurface Surface = EnemySurface.Any,
    string[]? Rooms = null,
    string[]? RoomPools = null);

public sealed record GuaranteedEncounter(
    string Name,
    string Mob,
    int MinCount = 1,
    int MaxCount = 1,
    int MinDifficulty = 0,
    int? MaxDifficulty = null,
    EnemySurface Surface = EnemySurface.Any,
    bool Elite = false,
    string[]? Rooms = null,
    string[]? RoomPools = null);

public sealed record EnemyCompositionMember(string Mob, double MinShare = 0, double MaxShare = 1);

public sealed record EnemyCompositionRule(
    string Name,
    IReadOnlyList<EnemyCompositionMember> Members,
    string? Pool = null);

public sealed record ExcludedEnemySpawnRegion(
    string Room,
    int X,
    int Y,
    int Width,
    int Height,
    string? Reason = null);

public sealed record EnemyTypeDescriptor(
    string Mob,
    bool Active = true,
    bool Dlc = false,
    int MinPfSize = 8,
    double PfCost = 1.0,
    int MaxPerRoom = 0,
    int MaxPerPlatform = 0,
    int GenTags = 0,
    EnemySurface Surface = EnemySurface.Any,
    bool EliteCapable = true,
    bool NativeWired = false);

public interface IEnemyTypeProvider
{
    string Name { get; }
    IReadOnlyList<EnemyTypeDescriptor> Types { get; }
}

public sealed record RegisteredEnemyType(string Provider, EnemyTypeDescriptor Descriptor);

public static class EnemyExtensionRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IEnemyTypeProvider> Registered = new(StringComparer.Ordinal);

    public static void Register(IEnemyTypeProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!PathRules.IsIdentifier(provider.Name, 1, 48, allowDot: true, allowHyphen: true))
            throw new ArgumentException($"Enemy provider name '{provider.Name}' is not a valid identifier.", nameof(provider));
        var types = provider.Types ?? [];
        foreach (var type in types)
        {
            if (type is null || string.IsNullOrWhiteSpace(type.Mob) || !PathRules.IsIdentifier(type.Mob, 1, 64, allowDot: true, allowHyphen: true))
                throw new ArgumentException($"Enemy provider '{provider.Name}' contains an invalid mob name.", nameof(provider));
            if (!double.IsFinite(type.PfCost) || type.PfCost <= 0 || type.PfCost > 100)
                throw new ArgumentException($"Enemy provider '{provider.Name}' mob '{type.Mob}': PfCost must be > 0 and <= 100.", nameof(provider));
            if (type.MinPfSize is < 0 or > 400)
                throw new ArgumentException($"Enemy provider '{provider.Name}' mob '{type.Mob}': MinPfSize must be 0..400.", nameof(provider));
        }
        lock (Gate)
        {
            if (Registered.TryGetValue(provider.Name, out var existing))
            {
                if (ReferenceEquals(existing, provider) || existing.GetType() == provider.GetType()) return;
                throw new InvalidOperationException($"Enemy provider '{provider.Name}' is already registered by {existing.GetType().FullName}.");
            }
            foreach (var other in Registered.Values)
            {
                foreach (var descriptor in other.Types ?? [])
                {
                    if (types.Any(t => string.Equals(t.Mob, descriptor.Mob, StringComparison.Ordinal)))
                        throw new InvalidOperationException($"Enemy mob '{descriptor.Mob}' is already provided by '{other.Name}'.");
                }
            }
            foreach (var group in types.GroupBy(t => t.Mob, StringComparer.Ordinal))
                if (group.Count() > 1)
                    throw new ArgumentException($"Enemy provider '{provider.Name}' registers mob '{group.Key}' more than once.", nameof(provider));
            Registered.Add(provider.Name, provider);
        }
    }

    public static bool Unregister(string providerName)
    {
        lock (Gate) return Registered.Remove(providerName);
    }

    public static void Clear()
    {
        lock (Gate) Registered.Clear();
    }

    public static IReadOnlyList<IEnemyTypeProvider> Providers
    {
        get { lock (Gate) return [.. Registered.Values.OrderBy(p => p.Name, StringComparer.Ordinal)]; }
    }

    public static bool TryResolve(string? mob, out RegisteredEnemyType type)
    {
        type = null!;
        if (string.IsNullOrWhiteSpace(mob)) return false;
        lock (Gate)
        {
            foreach (var provider in Registered.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                foreach (var descriptor in provider.Types ?? [])
                {
                    if (string.Equals(descriptor.Mob, mob, StringComparison.Ordinal))
                    {
                        type = new RegisteredEnemyType(provider.Name, descriptor);
                        return true;
                    }
                }
            }
        }
        return false;
    }
}
