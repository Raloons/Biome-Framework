namespace BiomeFramework;

public enum GameplaySurfaceKind
{
    Default,
    Ice,
    Slippery,
    Mud,
}

/// <summary>
/// A cell-aligned gameplay region in one room. All fields are declarative extension-point data:
/// the base framework never changes gravity, friction, movement, damage or triggers in game.
/// </summary>
public sealed class GameplayRegion
{
    public required string Name { get; init; }
    /// <summary>
    /// Authored room name or concrete generated variant name (for example <c>Combat__v1</c>).
    /// Coordinate-fixed regions cannot target a logical procedural/hybrid room name because its
    /// variants differ in geometry; target each concrete variant separately instead.
    /// </summary>
    public required string Room { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; } = 1;
    public int Height { get; init; } = 1;
    public double GravityScale { get; init; } = 1;
    public double MovementSpeedScale { get; init; } = 1;
    public double JumpScale { get; init; } = 1;
    public double FrictionScale { get; init; } = 1;
    public GameplaySurfaceKind Surface { get; init; } = GameplaySurfaceKind.Default;
    public double DamagePerSecond { get; init; }
    public string? DamageType { get; init; }
    public IReadOnlyList<string> Effects { get; init; } = [];
    public IReadOnlyList<string> Triggers { get; init; } = [];
}

public sealed class GameplayProperties
{
    public double GravityScale { get; init; } = 1;
    public double MovementSpeedScale { get; init; } = 1;
    public double JumpScale { get; init; } = 1;
    public double FrictionScale { get; init; } = 1;
    public double DamagePerSecond { get; init; }
    public IReadOnlyList<string> Effects { get; init; } = [];
    public IReadOnlyList<GameplayRegion> Regions { get; init; } = [];
}

public sealed class BiomeGameplayState
{
    internal readonly List<string> regions = [];
    internal readonly List<string> effects = [];
    internal readonly List<GameplaySurfaceKind> surfaces = [];

    public bool InBiome { get; internal set; }
    public string? Room { get; internal set; }
    public int Column { get; internal set; }
    public int Row { get; internal set; }
    public double GravityScale { get; internal set; } = 1;
    public double MovementSpeedScale { get; internal set; } = 1;
    public double JumpScale { get; internal set; } = 1;
    public double FrictionScale { get; internal set; } = 1;
    public double DamagePerSecond { get; internal set; }
    public IReadOnlyList<string> ActiveRegions => regions;
    public IReadOnlyList<string> ActiveEffects => effects;
    public IReadOnlyList<GameplaySurfaceKind> ActiveSurfaces => surfaces;
}

public interface IBiomeGameplayRuntime
{
    void BiomeEntered(BiomeGameplayState state);
    void RegionEntered(BiomeGameplayState state, GameplayRegion region);
    void RegionLeft(BiomeGameplayState state, GameplayRegion region);
    void Triggered(BiomeGameplayState state, GameplayRegion region, string trigger);
    void BiomeExited(BiomeGameplayState state);
    void Cleanup(BiomeGameplayState state);
}

public sealed class GameplayLifecycle : IDisposable
{
    private readonly GameplayProperties properties;
    private readonly IBiomeGameplayRuntime? runtime;
    private readonly GameplayRegion[] regions;
    private readonly bool[] active;
    private readonly bool[] wanted;
    private readonly IReadOnlyList<string> baseEffects;
    private bool inBiome;
    private bool disposed;

    public BiomeGameplayState State { get; } = new();
    public bool InBiome => inBiome;

    public GameplayLifecycle(GameplayProperties properties, IBiomeGameplayRuntime? runtime = null)
    {
        this.properties = properties ?? throw new ArgumentNullException(nameof(properties));
        this.runtime = runtime;
        regions = [.. (properties.Regions ?? [])];
        for (int i = 0; i < regions.Length; i++)
            if (regions[i] is null) throw new ArgumentException($"Gameplay region {i} is null.", nameof(properties));
        active = new bool[regions.Length];
        wanted = new bool[regions.Length];
        baseEffects = properties.Effects ?? [];
        ResetState();
    }

    public void EnterBiome()
    {
        ThrowIfDisposed();
        if (inBiome) return;
        inBiome = true;
        State.InBiome = true;
        Recompute();
        runtime?.BiomeEntered(State);
    }

    public bool UpdatePosition(string room, int column, int row)
    {
        ThrowIfDisposed();
        if (!inBiome) throw new InvalidOperationException("EnterBiome must be called before UpdatePosition.");
        State.Room = room;
        State.Column = column;
        State.Row = row;
        bool changed = false;
        for (int i = 0; i < regions.Length; i++) wanted[i] = Contains(regions[i], room, column, row);
        for (int i = regions.Length - 1; i >= 0; i--)
        {
            if (!active[i] || wanted[i]) continue;
            active[i] = false;
            changed = true;
            Recompute();
            runtime?.RegionLeft(State, regions[i]);
        }
        for (int i = 0; i < regions.Length; i++)
        {
            if (active[i] || !wanted[i]) continue;
            active[i] = true;
            changed = true;
            Recompute();
            runtime?.RegionEntered(State, regions[i]);
            foreach (string trigger in regions[i].Triggers ?? [])
                runtime?.Triggered(State, regions[i], trigger);
        }
        return changed;
    }

    public void ExitBiome()
    {
        ThrowIfDisposed();
        if (!inBiome) return;
        for (int i = regions.Length - 1; i >= 0; i--)
        {
            if (!active[i]) continue;
            active[i] = false;
            Recompute();
            runtime?.RegionLeft(State, regions[i]);
        }
        inBiome = false;
        State.InBiome = false;
        State.Room = null;
        State.Column = 0;
        State.Row = 0;
        Recompute();
        runtime?.BiomeExited(State);
        ResetState();
        runtime?.Cleanup(State);
    }

    public void Dispose()
    {
        if (disposed) return;
        if (inBiome) ExitBiome();
        disposed = true;
    }

    private static bool Contains(GameplayRegion region, string room, int column, int row) =>
        string.Equals(region.Room, room, StringComparison.Ordinal) &&
        column >= region.X && column < region.X + region.Width &&
        row >= region.Y && row < region.Y + region.Height;

    private void Recompute()
    {
        double gravity = properties.GravityScale, movement = properties.MovementSpeedScale;
        double jump = properties.JumpScale, friction = properties.FrictionScale;
        double damage = properties.DamagePerSecond;
        State.regions.Clear();
        State.effects.Clear();
        State.surfaces.Clear();
        foreach (string effect in baseEffects) State.effects.Add(effect);
        for (int i = 0; i < regions.Length; i++)
        {
            if (!active[i]) continue;
            var region = regions[i];
            gravity *= region.GravityScale;
            movement *= region.MovementSpeedScale;
            jump *= region.JumpScale;
            friction *= region.FrictionScale;
            damage += region.DamagePerSecond;
            State.regions.Add(region.Name);
            if (region.Surface != GameplaySurfaceKind.Default) State.surfaces.Add(region.Surface);
            if (region.Effects is not null)
                foreach (string effect in region.Effects) State.effects.Add(effect);
        }
        State.GravityScale = gravity;
        State.MovementSpeedScale = movement;
        State.JumpScale = jump;
        State.FrictionScale = friction;
        State.DamagePerSecond = damage;
    }

    private void ResetState()
    {
        State.InBiome = false;
        State.Room = null;
        State.Column = 0;
        State.Row = 0;
        State.GravityScale = 1;
        State.MovementSpeedScale = 1;
        State.JumpScale = 1;
        State.FrictionScale = 1;
        State.DamagePerSecond = 0;
        State.regions.Clear();
        State.effects.Clear();
        State.surfaces.Clear();
    }

    private void ThrowIfDisposed()
    {
        if (disposed) throw new ObjectDisposedException(nameof(GameplayLifecycle));
    }
}
