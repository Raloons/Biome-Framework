using System.Text.Json;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class EncounterTests
{
    private static EncounterDefinition ExampleEncounter(string name = "Warden") => new()
    {
        Name = name,
        RoomRoles =
        [
            new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" },
            new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Entry, Room = "B" },
            new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Exit, Room = "C" },
        ],
        Constraints = new EncounterConstraints
        {
            StartCondition = EncounterStartCondition.OnArenaEnter,
            EntryRequiredFlags = ["gate.cell.open"],
            ExitRequiredFlags = ["arena.clear"],
            GateFlag = "arena.gate",
            VictoryFlag = "arena.victory",
            FailureFlag = "arena.failure",
            ExitOnlyAfterVictory = true,
        },
    };

    private sealed class Recorder : IEncounterRuntime
    {
        public readonly List<string> Events = [];
        public void Entered(EncounterRuntimeState state) => Events.Add($"entered:{state.Phase}:{state.Definition.Name}");
        public void Started(EncounterRuntimeState state) => Events.Add($"started:{state.Phase}:{state.Definition.Name}");
        public void Victory(EncounterRuntimeState state) => Events.Add($"victory:{state.Phase}:{state.Definition.Name}");
        public void Failure(EncounterRuntimeState state, string? reason) => Events.Add($"failure:{state.Phase}:{state.Definition.Name}:{reason}");
        public void Exited(EncounterRuntimeState state) => Events.Add($"exited:{state.Phase}:{state.Definition.Name}");
        public void Cleaned(EncounterRuntimeState state) => Events.Add($"cleaned:{state.Phase}:{state.Definition.Name}:{state.FailureReason ?? "none"}");
    }

    private static ValidationReport Validate(TestProject p, Action<Biome> add)
    {
        var biome = p.MinimalBiome();
        add(biome);
        return biome.Validate(p.Root);
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("encounters: unused by default; valid definitions publish deterministic extension-point plan and generation data", () =>
        {
            using var p = new TestProject();
            var plain = p.MinimalBiome();
            Fixtures.Clean(plain.Validate(p.Root));
            var plainFiles = BiomeCompiler.CreateFiles(plain, p.Root).Files!;
            using (var plan = JsonDocument.Parse(plainFiles["plan/biome-plan.json"]))
                Check.False(plan.RootElement.TryGetProperty("extensions", out _), "no plan extension when unused");
            using (var generation = JsonDocument.Parse(plainFiles["generation.json"]))
                Check.False(generation.RootElement.TryGetProperty("extensions", out _), "no generation extension when unused");

            var biome = p.MinimalBiome();
            biome.AddEncounter(ExampleEncounter());
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(1, report.Issues.Count, "one honest warning");
            Fixtures.HasWarning(report, EncounterCodes.ExtensionOnly);
            Check.Equal(IssueSeverity.Warning, report.Issues[0].Severity);

            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.SequenceEqual(first.Files!.Keys.Order(StringComparer.Ordinal), second.Files!.Keys.Order(StringComparer.Ordinal));
            foreach (var (file, bytes) in first.Files) Check.SequenceEqual(bytes, second.Files[file], "deterministic " + file);

            using var planDoc = JsonDocument.Parse(first.Files["plan/biome-plan.json"]);
            var encounters = planDoc.RootElement.GetProperty("extensions").GetProperty("encounters");
            Check.Equal("bf-encounters/1", encounters.GetProperty("schema").GetString());
            Check.Equal("extension-point", encounters.GetProperty("mode").GetString());
            Check.False(encounters.GetProperty("baseRuntimeEnforced").GetBoolean(), "baseRuntimeEnforced false");
            Check.False(encounters.GetProperty("nativeBossesWired").GetBoolean(), "nativeBossesWired false");
            Check.False(encounters.GetProperty("nativeGatesWired").GetBoolean(), "nativeGatesWired false");
            Check.False(encounters.GetProperty("nativeVictoryProgressionWired").GetBoolean(), "nativeVictoryProgressionWired false");
            var one = encounters.GetProperty("encounters")[0];
            Check.Equal("Warden", one.GetProperty("name").GetString());
            var roles = one.GetProperty("roomRoles").EnumerateArray().ToArray();
            Check.Equal(3, roles.Length);
            Check.Equal("Arena", roles[0].GetProperty("role").GetString());
            Check.Equal("BF_TestBiome_A", roles[0].GetProperty("room").GetString());
            Check.Equal("A", roles[0].GetProperty("roomName").GetString());
            Check.Equal("Entry", roles[1].GetProperty("role").GetString());
            Check.Equal("BF_TestBiome_B", roles[1].GetProperty("room").GetString());
            var constraints = one.GetProperty("constraints");
            Check.Equal("OnArenaEnter", constraints.GetProperty("startCondition").GetString());
            Check.SequenceEqual(["gate.cell.open"], constraints.GetProperty("entryRequiredFlags").EnumerateArray().Select(e => e.GetString()!));
            Check.SequenceEqual(["arena.clear"], constraints.GetProperty("exitRequiredFlags").EnumerateArray().Select(e => e.GetString()!));
            Check.Equal("arena.gate", constraints.GetProperty("gateFlag").GetString());
            Check.Equal("arena.victory", constraints.GetProperty("victoryFlag").GetString());
            Check.Equal("arena.failure", constraints.GetProperty("failureFlag").GetString());
            Check.True(constraints.GetProperty("exitOnlyAfterVictory").GetBoolean(), "exitOnlyAfterVictory true");

            using var generationDoc = JsonDocument.Parse(first.Files["generation.json"]);
            var gen = generationDoc.RootElement.GetProperty("extensions").GetProperty("encounters");
            Check.Equal("bf-encounters/1", gen.GetProperty("schema").GetString());
            Check.True(JsonElement.DeepEquals(encounters, gen), "generation carries the deterministic encounter plan");
        });

        runner.Case("encounters: validation rejects missing arenas, unknown rooms, bad constraints, flags and limits", () =>
        {
            using var p = new TestProject();
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition { Name = "bad name", RoomRoles = [new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" }] })), EncounterCodes.InvalidDefinition, "name");
            Fixtures.HasError(Validate(p, b =>
            {
                b.AddEncounter(ExampleEncounter("Same"));
                b.AddEncounter(ExampleEncounter("Same"));
            }), EncounterCodes.InvalidDefinition, "more than once");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition { Name = "NoRooms" })), EncounterCodes.InvalidDefinition, "at least one");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "NoArena", RoomRoles = [new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Entry, Room = "A" }],
            })), EncounterCodes.InvalidDefinition, "Arena");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "TwoArenas",
                RoomRoles =
                [
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" },
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "B" },
                ],
            })), EncounterCodes.InvalidDefinition, "exactly one Arena");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadRole", RoomRoles = [new EncounterRoomRoleAssignment { Role = (EncounterRoomRole)99, Room = "A" }],
            })), EncounterCodes.InvalidDefinition, "not supported");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "DupRole",
                RoomRoles =
                [
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" },
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "A" },
                ],
            })), EncounterCodes.InvalidDefinition, "more than once");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "UnknownRoom", RoomRoles = [new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "Missing" }],
            })), EncounterCodes.UnknownRoom, "Missing");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "TooManyRoles",
                RoomRoles = [.. Enumerable.Range(0, 9).Select(i => new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Transition, Room = new[] { "A", "B", "C" }[i % 3] })],
            })), EncounterCodes.LimitExceeded, "8");

            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "NullConstraints", RoomRoles = ExampleEncounter().RoomRoles, Constraints = null!,
            })), EncounterCodes.InvalidConstraints, "must not be null");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadStart", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { StartCondition = (EncounterStartCondition)99 },
            })), EncounterCodes.InvalidConstraints, "start condition");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadGate", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { GateFlag = "bad flag" },
            })), EncounterCodes.InvalidConstraints, "GateFlag");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadVictory", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { VictoryFlag = "1bad" },
            })), EncounterCodes.InvalidConstraints, "VictoryFlag");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadFailure", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { FailureFlag = "" },
            })), EncounterCodes.InvalidConstraints, "FailureFlag");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "NullEntryFlags", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { EntryRequiredFlags = null! },
            })), EncounterCodes.InvalidConstraints, "EntryRequiredFlags");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "BadEntryFlags", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { EntryRequiredFlags = ["good", "bad flag"] },
            })), EncounterCodes.InvalidConstraints, "EntryRequiredFlags");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "DupFlags", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { ExitRequiredFlags = ["same", "same"] },
            })), EncounterCodes.InvalidConstraints, "more than once");
            Fixtures.HasError(Validate(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "TooManyFlags", RoomRoles = ExampleEncounter().RoomRoles,
                Constraints = new EncounterConstraints { EntryRequiredFlags = [.. Enumerable.Range(0, 9).Select(i => "f" + i)] },
            })), EncounterCodes.LimitExceeded, "at most");
            Fixtures.HasError(Validate(p, b =>
            {
                for (int i = 0; i < 17; i++) b.AddEncounter(ExampleEncounter("E" + i));
            }), EncounterCodes.LimitExceeded, "16");
        });

        runner.Case("encounters: lifecycle state machine fires callbacks in order and rejects invalid transitions", () =>
        {
            var def = ExampleEncounter();
            var recorder = new Recorder();
            using var life = new EncounterLifecycle(def, recorder);
            Check.Equal(EncounterPhase.Idle, life.Phase, "starts idle");
            Check.Equal("Warden", life.State.Definition.Name);
            Check.Throws<InvalidOperationException>(() => life.Start(), "requires Entered phase");
            Check.Throws<InvalidOperationException>(() => life.Victory(), "requires Started phase");
            Check.Throws<InvalidOperationException>(() => life.Fail(), "requires Entered or Started phase");
            Check.Throws<InvalidOperationException>(() => life.Exit(), "requires Entered, Victory or Failure phase");
            life.Cleanup();
            Check.Equal(0, recorder.Events.Count, "Cleanup on Idle is a no-op");

            life.Enter();
            Check.Equal(EncounterPhase.Entered, life.Phase);
            Check.Throws<InvalidOperationException>(() => life.Enter(), "requires Idle phase");
            Check.Throws<InvalidOperationException>(() => life.Victory(), "requires Started phase");
            Check.Throws<InvalidOperationException>(() => life.Cleanup(), "requires the Exited phase");
            life.Start();
            Check.Equal(EncounterPhase.Started, life.Phase);
            Check.Throws<InvalidOperationException>(() => life.Exit(), "requires Entered, Victory or Failure phase");
            life.Victory();
            Check.Equal(EncounterPhase.Victory, life.Phase);
            Check.Throws<InvalidOperationException>(() => life.Victory(), "requires Started phase");
            Check.Throws<InvalidOperationException>(() => life.Cleanup(), "requires the Exited phase");
            life.Exit();
            Check.Equal(EncounterPhase.Exited, life.Phase);
            Check.Throws<InvalidOperationException>(() => life.Exit(), "requires Entered, Victory or Failure phase");
            life.Cleanup();
            Check.Equal(EncounterPhase.Idle, life.Phase, "cleanup returns to Idle");
            Check.SequenceEqual([
                "entered:Entered:Warden",
                "started:Started:Warden",
                "victory:Victory:Warden",
                "exited:Exited:Warden",
                "cleaned:Idle:Warden:none",
            ], recorder.Events, "happy path callback order");
            life.Cleanup();
            Check.Equal(5, recorder.Events.Count, "cleanup is idempotent");

            // Reusable after cleanup.
            life.Enter();
            life.Start();
            life.Victory();
            life.Exit();
            life.Cleanup();
            Check.Equal(10, recorder.Events.Count, "reuse after cleanup");

            // Failure from Entered (abort) and from Started with a reason.
            int before = recorder.Events.Count;
            life.Enter();
            life.Fail("aborted");
            Check.Equal(EncounterPhase.Failure, life.Phase);
            Check.Equal("aborted", life.State.FailureReason);
            life.Exit();
            life.Cleanup();
            Check.Equal(null, life.State.FailureReason, "cleanup clears reason");
            Check.SequenceEqual([
                "entered:Entered:Warden",
                "failure:Failure:Warden:aborted",
                "exited:Exited:Warden",
                "cleaned:Idle:Warden:none",
            ], recorder.Events.Skip(before), "failure path from Entered");

            before = recorder.Events.Count;
            life.Enter();
            life.Start();
            life.Fail("timeout");
            Check.Equal("timeout", life.State.FailureReason);
            Check.Throws<InvalidOperationException>(() => life.Start(), "requires Entered phase");
            life.Exit();
            life.Cleanup();
            Check.SequenceEqual([
                "entered:Entered:Warden",
                "started:Started:Warden",
                "failure:Failure:Warden:timeout",
                "exited:Exited:Warden",
                "cleaned:Idle:Warden:none",
            ], recorder.Events.Skip(before), "failure path from Started");

            // Exit directly from Entered is allowed (aborted before start).
            before = recorder.Events.Count;
            life.Enter();
            life.Exit();
            life.Cleanup();
            Check.SequenceEqual(["entered:Entered:Warden", "exited:Exited:Warden", "cleaned:Idle:Warden:none"], recorder.Events.Skip(before));
        });

        runner.Case("encounters: dispose cleans active lifecycles and EncounterHost registers external runtimes safely", () =>
        {
            var recorder = new Recorder();
            var life = new EncounterLifecycle(ExampleEncounter(), recorder);
            life.Dispose();
            Check.Equal(0, recorder.Events.Count, "dispose idle is silent");
            life = new EncounterLifecycle(ExampleEncounter(), recorder);
            life.Enter();
            life.Start();
            life.Dispose();
            Check.SequenceEqual([
                "entered:Entered:Warden",
                "started:Started:Warden",
                "failure:Failure:Warden:disposed",
                "exited:Exited:Warden",
                "cleaned:Idle:Warden:none",
            ], recorder.Events, "dispose ends active encounter cleanly");
            Check.Equal(EncounterPhase.Idle, life.Phase);
            life.Dispose();
            Check.Equal(5, recorder.Events.Count, "second dispose no-op");
            Check.Throws<ObjectDisposedException>(() => life.Enter(), "disposed object");

            using var host = new EncounterHost();
            var r1 = new Recorder();
            var r2 = new Recorder();
            var r3 = new Recorder();
            var l1 = host.Register(ExampleEncounter("First"), r1);
            var l2 = host.Register(ExampleEncounter("Second"), r2);
            var l3 = host.Register(ExampleEncounter("Idle"), r3);
            Check.Equal(3, host.Registered.Count);
            Check.Throws<InvalidOperationException>(() => host.Register(ExampleEncounter("First"), new Recorder()), "already has a registered");
            Check.True(host.TryGet("Second", out var found) && ReferenceEquals(found, l2), "lookup by name");
            Check.False(host.TryGet("Missing", out _), "unknown name");
            l1.Enter();
            l1.Start();
            l2.Enter();
            host.CleanupAll();
            Check.SequenceEqual([
                "entered:Entered:First",
                "started:Started:First",
                "failure:Failure:First:cleanup",
                "exited:Exited:First",
                "cleaned:Idle:First:none",
            ], r1.Events, "started encounter forced to failure and cleaned");
            Check.SequenceEqual([
                "entered:Entered:Second",
                "exited:Exited:Second",
                "cleaned:Idle:Second:none",
            ], r2.Events, "entered encounter exited and cleaned");
            Check.Equal(0, r3.Events.Count, "idle encounter untouched");
            host.CleanupAll();
            Check.Equal(5, r1.Events.Count, "host cleanup idempotent");

            // Registration order is deterministic when two active lifecycles clean together.
            l1.Enter();
            l2.Enter();
            host.CleanupAll();
            Check.Equal("exited:Exited:First", r1.Events[^2]);
            Check.Equal("exited:Exited:Second", r2.Events[^2]);
        });
    }
}
