namespace BiomeFramework;

public enum EncounterRoomRole
{
    Arena,
    Entry,
    Exit,
    Transition,
    Reward,
}

public enum EncounterStartCondition
{
    OnArenaEnter,
    OnEntryFlagsSatisfied,
    Manual,
}

public enum EncounterPhase
{
    Idle,
    Entered,
    Started,
    Victory,
    Failure,
    Exited,
}

public sealed class EncounterRoomRoleAssignment
{
    public EncounterRoomRole Role { get; init; }
    public required string Room { get; init; }
}

public sealed class EncounterConstraints
{
    public EncounterStartCondition StartCondition { get; init; } = EncounterStartCondition.OnArenaEnter;
    public IReadOnlyList<string> EntryRequiredFlags { get; init; } = [];
    public IReadOnlyList<string> ExitRequiredFlags { get; init; } = [];
    public string? GateFlag { get; init; }
    public string? VictoryFlag { get; init; }
    public string? FailureFlag { get; init; }
    public bool ExitOnlyAfterVictory { get; init; } = true;
}

/// <summary>
/// A scoped encounter/boss arena extension point. It carries declarative room roles, constraints
/// and flags only: custom bosses, arena gates and victory progression are not natively wired by
/// the base framework. External boss mods implement <see cref="IEncounterRuntime"/> and drive an
/// <see cref="EncounterLifecycle"/> (optionally registered through <see cref="EncounterHost"/>).
/// </summary>
public sealed class EncounterDefinition
{
    public required string Name { get; init; }
    public IReadOnlyList<EncounterRoomRoleAssignment> RoomRoles { get; init; } = [];
    public EncounterConstraints Constraints { get; init; } = new();
}

public sealed class EncounterRuntimeState
{
    public required EncounterDefinition Definition { get; init; }
    public EncounterPhase Phase { get; internal set; } = EncounterPhase.Idle;
    public string? FailureReason { get; internal set; }
    public bool IsActive => Phase is EncounterPhase.Entered or EncounterPhase.Started;
    public bool IsResolved => Phase is EncounterPhase.Victory or EncounterPhase.Failure;
}

public interface IEncounterRuntime
{
    void Entered(EncounterRuntimeState state);
    void Started(EncounterRuntimeState state);
    void Victory(EncounterRuntimeState state);
    void Failure(EncounterRuntimeState state, string? reason);
    void Exited(EncounterRuntimeState state);
    void Cleaned(EncounterRuntimeState state);
}

public sealed class EncounterLifecycle : IDisposable
{
    private readonly EncounterDefinition definition;
    private readonly IEncounterRuntime? runtime;
    private bool disposed;

    public EncounterRuntimeState State { get; }
    public EncounterPhase Phase => State.Phase;

    public EncounterLifecycle(EncounterDefinition definition, IEncounterRuntime? runtime = null)
    {
        this.definition = definition ?? throw new ArgumentNullException(nameof(definition));
        this.runtime = runtime;
        State = new EncounterRuntimeState { Definition = definition };
    }

    public void Enter()
    {
        ThrowIfDisposed();
        Require(EncounterPhase.Idle, nameof(Enter), "an encounter can only be entered from Idle");
        State.FailureReason = null;
        State.Phase = EncounterPhase.Entered;
        runtime?.Entered(State);
    }

    public void Start()
    {
        ThrowIfDisposed();
        Require(EncounterPhase.Entered, nameof(Start), "an encounter can only start after Enter()");
        State.Phase = EncounterPhase.Started;
        runtime?.Started(State);
    }

    public void Victory()
    {
        ThrowIfDisposed();
        Require(EncounterPhase.Started, nameof(Victory), "victory requires a started encounter");
        State.Phase = EncounterPhase.Victory;
        runtime?.Victory(State);
    }

    public void Fail(string? reason = null)
    {
        ThrowIfDisposed();
        if (State.Phase is not (EncounterPhase.Entered or EncounterPhase.Started))
            throw new InvalidOperationException($"Fail() requires Entered or Started phase (current: {State.Phase}).");
        State.FailureReason = reason;
        State.Phase = EncounterPhase.Failure;
        runtime?.Failure(State, reason);
    }

    public void Exit()
    {
        ThrowIfDisposed();
        if (State.Phase is not (EncounterPhase.Entered or EncounterPhase.Victory or EncounterPhase.Failure))
            throw new InvalidOperationException($"Exit() requires Entered, Victory or Failure phase (current: {State.Phase}); resolve a Started encounter first.");
        State.Phase = EncounterPhase.Exited;
        runtime?.Exited(State);
    }

    public void Cleanup()
    {
        ThrowIfDisposed();
        if (State.Phase == EncounterPhase.Idle) return;
        if (State.Phase != EncounterPhase.Exited)
            throw new InvalidOperationException($"Cleanup() requires the Exited phase (current: {State.Phase}); call Exit() first.");
        State.FailureReason = null;
        State.Phase = EncounterPhase.Idle;
        runtime?.Cleaned(State);
    }

    public void Dispose()
    {
        if (disposed) return;
        try
        {
            if (State.Phase == EncounterPhase.Started) Fail("disposed");
            if (State.Phase is EncounterPhase.Entered or EncounterPhase.Victory or EncounterPhase.Failure) Exit();
            if (State.Phase == EncounterPhase.Exited) Cleanup();
        }
        finally
        {
            disposed = true;
        }
    }

    private void Require(EncounterPhase expected, string method, string message)
    {
        if (State.Phase != expected)
            throw new InvalidOperationException($"{method}() requires {expected} phase (current: {State.Phase}): {message}.");
    }

    private void ThrowIfDisposed()
    {
        if (disposed) throw new ObjectDisposedException(nameof(EncounterLifecycle));
    }
}

public sealed class EncounterHost : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, EncounterLifecycle> byName = new(StringComparer.Ordinal);
    private readonly List<EncounterLifecycle> order = [];

    public IReadOnlyList<EncounterLifecycle> Registered => [.. order];

    public EncounterLifecycle Register(EncounterDefinition definition, IEncounterRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(runtime);
        if (string.IsNullOrEmpty(definition.Name)) throw new ArgumentException("Encounter definition needs a name.", nameof(definition));
        lock (gate)
        {
            if (byName.ContainsKey(definition.Name))
                throw new InvalidOperationException($"Encounter '{definition.Name}' already has a registered runtime.");
            var lifecycle = new EncounterLifecycle(definition, runtime);
            byName.Add(definition.Name, lifecycle);
            order.Add(lifecycle);
            return lifecycle;
        }
    }

    public bool TryGet(string name, out EncounterLifecycle? lifecycle)
    {
        lock (gate) return byName.TryGetValue(name, out lifecycle);
    }

    public void CleanupAll()
    {
        EncounterLifecycle[] snapshot;
        lock (gate) snapshot = [.. order];
        foreach (var lifecycle in snapshot)
        {
            if (lifecycle.Phase == EncounterPhase.Idle) continue;
            if (lifecycle.Phase == EncounterPhase.Started) lifecycle.Fail("cleanup");
            if (lifecycle.Phase is EncounterPhase.Entered or EncounterPhase.Victory or EncounterPhase.Failure) lifecycle.Exit();
            if (lifecycle.Phase == EncounterPhase.Exited) lifecycle.Cleanup();
        }
    }

    public void Dispose() => CleanupAll();
}
