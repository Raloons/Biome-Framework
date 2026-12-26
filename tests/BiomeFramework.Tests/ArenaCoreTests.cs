using System.Text.Json;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class ArenaCoreTests
{
    private static BossArenaDefinition ValidArena(
        string name = "Warden",
        string room = "A",
        string boss = "Behemoth",
        int column = 4,
        int row = 8,
        IReadOnlyList<ArenaBarrier>? barriers = null) => new()
    {
        Name = name,
        Room = room,
        Boss = boss,
        BossColumn = column,
        BossRow = row,
        Barriers = barriers ?? [new ArenaBarrier("Gate", 8, 6, 2, 2)],
    };

    private static ValidationReport Validate(TestProject p, Action<Biome> add)
    {
        var biome = p.MinimalBiome();
        add(biome);
        return biome.Validate(p.Root);
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("arenas: valid arena emits profile arenas and deterministic plan/generation extensions", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            biome.AddBossArena(ValidArena());
            Fixtures.Clean(biome.Validate(p.Root));
            Check.Equal(1, biome.Arenas.Count, "one arena declared");

            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());
            Check.Equal(0, first.Report.Issues.Count, "no warnings or errors for valid config");
            Check.True(first.Files is not null && second.Files is not null, "files built");
            Check.SequenceEqual(
                first.Files!.Keys.Order(StringComparer.Ordinal),
                second.Files!.Keys.Order(StringComparer.Ordinal),
                "same generated file list");
            foreach (var (file, bytes) in first.Files)
                Check.SequenceEqual(bytes, second.Files[file], "deterministic " + file);

            using (var plan = JsonDocument.Parse(first.Files["plan/biome-plan.json"]))
            {
                var arenas = plan.RootElement.GetProperty("extensions").GetProperty("arenas");
                Check.Equal("bf-arenas/1", arenas.GetProperty("schema").GetString());
                Check.Equal("native-boss-arena", arenas.GetProperty("mode").GetString());
                Check.True(arenas.GetProperty("nativeWired").GetBoolean(), "nativeWired true");
                Check.Equal("native-boss-collision-barriers", arenas.GetProperty("runtimeModel").GetString());
                var list = arenas.GetProperty("arenas").EnumerateArray().ToArray();
                Check.Equal(1, list.Length, "one plan arena");
                var arena = list[0];
                Check.Equal("Warden", arena.GetProperty("name").GetString());
                Check.Equal("BF_TestBiome_A", arena.GetProperty("room").GetString());
                Check.Equal("A", arena.GetProperty("roomName").GetString());
                Check.Equal("Behemoth", arena.GetProperty("boss").GetString());
                Check.Equal(4, arena.GetProperty("bossColumn").GetInt32());
                Check.Equal(8, arena.GetProperty("bossRow").GetInt32());
                var barriers = arena.GetProperty("barriers").EnumerateArray().ToArray();
                Check.Equal(1, barriers.Length, "one plan barrier");
                Check.Equal("Gate", barriers[0].GetProperty("name").GetString());
                Check.Equal(8, barriers[0].GetProperty("x").GetInt32());
                Check.Equal(6, barriers[0].GetProperty("y").GetInt32());
                Check.Equal(2, barriers[0].GetProperty("width").GetInt32());
                Check.Equal(2, barriers[0].GetProperty("height").GetInt32());
            }

            using (var plan = JsonDocument.Parse(first.Files["plan/biome-plan.json"]))
            using (var generation = JsonDocument.Parse(first.Files["generation.json"]))
            {
                Check.True(JsonElement.DeepEquals(
                    plan.RootElement.GetProperty("extensions").GetProperty("arenas"),
                    generation.RootElement.GetProperty("extensions").GetProperty("arenas")),
                    "generation carries the deterministic arena plan");
            }

            foreach (string path in new[] { "game/biome.json", "mods/environment/biome.json", "mods/playable/biome.json" })
            {
                using var profile = JsonDocument.Parse(first.Files[path]);
                var arenas = profile.RootElement.GetProperty("arenas").EnumerateArray().ToArray();
                Check.Equal(1, arenas.Length, path + " arena count");
                var arena = arenas[0];
                Check.SequenceEqual(
                    new[] { "name", "room", "boss", "column", "row", "barriers" },
                    arena.EnumerateObject().Select(prop => prop.Name),
                    path + " arena shape");
                Check.Equal("Warden", arena.GetProperty("name").GetString());
                Check.Equal("BF_TestBiome_A", arena.GetProperty("room").GetString());
                Check.Equal("Behemoth", arena.GetProperty("boss").GetString());
                Check.Equal(4, arena.GetProperty("column").GetInt32());
                Check.Equal(8, arena.GetProperty("row").GetInt32());
                var barriers = arena.GetProperty("barriers").EnumerateArray().ToArray();
                Check.Equal(1, barriers.Length, path + " barrier count");
                Check.SequenceEqual(
                    new[] { "name", "x", "y", "width", "height" },
                    barriers[0].EnumerateObject().Select(prop => prop.Name),
                    path + " barrier shape");
                Check.Equal("Gate", barriers[0].GetProperty("name").GetString());
                Check.Equal(8, barriers[0].GetProperty("x").GetInt32());
                Check.Equal(6, barriers[0].GetProperty("y").GetInt32());
                Check.Equal(2, barriers[0].GetProperty("width").GetInt32());
                Check.Equal(2, barriers[0].GetProperty("height").GetInt32());
            }

            // External-style boss ids using dots and hyphens and multiple barriers are accepted.
            Fixtures.Clean(Validate(p, b => b.AddBossArena(ValidArena(
                boss: "mod.custom-boss.v2",
                barriers: [new ArenaBarrier("LeftGate", 8, 6, 1, 2), new ArenaBarrier("RightGate", 11, 6, 1, 2)]))));
        });

        runner.Case("arenas: biomes without arenas keep profile and extensions unchanged", () =>
        {
            using var p = new TestProject();
            var biome = p.MinimalBiome();
            Fixtures.Clean(biome.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            foreach (string path in new[] { "game/biome.json", "mods/environment/biome.json", "mods/playable/biome.json" })
            {
                using var profile = JsonDocument.Parse(compiled.Files![path]);
                Check.False(profile.RootElement.TryGetProperty("arenas", out _), "no arenas key in " + path);
            }
            using (var plan = JsonDocument.Parse(compiled.Files!["plan/biome-plan.json"]))
                Check.False(plan.RootElement.TryGetProperty("extensions", out _), "no plan extensions when arenas unused");
            using (var generation = JsonDocument.Parse(compiled.Files!["generation.json"]))
                Check.False(generation.RootElement.TryGetProperty("extensions", out _), "no generation extensions when arenas unused");
        });

        runner.Case("arenas: validation rejects invalid names, rooms, bosses, barriers, boss cells and limits", () =>
        {
            using var p = new TestProject();

            // Arena names.
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(name: "bad name"))), ArenaValidationCodes.InvalidDefinition, "invalid");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(name: "1bad"))), ArenaValidationCodes.InvalidDefinition, "invalid");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(name: new string('a', 33)))), ArenaValidationCodes.InvalidDefinition, "32");
            var duplicateArena = Validate(p, b =>
            {
                b.AddBossArena(ValidArena(name: "Same"));
                b.AddBossArena(ValidArena(name: "Same", column: 6));
            });
            Fixtures.HasError(duplicateArena, ArenaValidationCodes.InvalidDefinition, "more than once");
            Check.Equal(1, duplicateArena.Issues.Count, "single duplicate arena error: " + duplicateArena.Format());

            // Rooms.
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(room: "Missing"))), ArenaValidationCodes.UnknownRoom, "Missing");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(room: ""))), ArenaValidationCodes.UnknownRoom, "not defined");

            ValidationReport Generated(Action<Biome> add)
            {
                var biome = p.BaseBiome();
                biome.AddRoom("A", "rooms/a.json").AddProceduralRoom("Proc", new RoomGeneration { Variants = 2 });
                biome.AddPool("p", "A", "Proc");
                biome.AddWay("p");
                biome.ConnectFrom("PrisonStart");
                biome.ConnectTo("T_Courtyard");
                biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
                add(biome);
                return biome.Validate(p.Root);
            }

            var logicalGenerated = Generated(b => b.AddBossArena(ValidArena(room: "Proc")));
            Fixtures.HasError(logicalGenerated, ArenaValidationCodes.GeneratedRoomUnsupported, "authored");
            Fixtures.HasError(logicalGenerated, ArenaValidationCodes.GeneratedRoomUnsupported, "variant");
            Fixtures.HasError(logicalGenerated, ArenaValidationCodes.GeneratedRoomUnsupported, "Proc");
            Check.False(logicalGenerated.Issues.Any(i => i.Code == ArenaValidationCodes.UnknownRoom), "logical generated room is not reported as unknown");
            var concreteVariant = Generated(b => b.AddBossArena(ValidArena(room: "Proc__v1")));
            Check.False(concreteVariant.Issues.Any(i => i.Code is ArenaValidationCodes.GeneratedRoomUnsupported or ArenaValidationCodes.UnknownRoom),
                "concrete generated variant room name is accepted: " + concreteVariant.Format());

            // Boss ids.
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(boss: ""))), ArenaValidationCodes.InvalidBoss, "boss");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(boss: "bad boss"))), ArenaValidationCodes.InvalidBoss, "invalid");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(boss: "1Boss"))), ArenaValidationCodes.InvalidBoss, "invalid");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(boss: new string('b', 65)))), ArenaValidationCodes.InvalidBoss, "64");

            // Barriers.
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: []))), ArenaValidationCodes.InvalidBarrier, "at least one");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(new BossArenaDefinition
            {
                Name = "NullBarriers", Room = "A", Boss = "Behemoth", BossColumn = 4, BossRow = 8, Barriers = null!,
            })), ArenaValidationCodes.InvalidBarrier, "at least one");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("bad name", 8, 6, 2, 2)]))), ArenaValidationCodes.InvalidBarrier, "invalid");
            var duplicateBarrier = Validate(p, b => b.AddBossArena(ValidArena(barriers:
                [new ArenaBarrier("Gate", 8, 6, 2, 2), new ArenaBarrier("Gate", 10, 6, 2, 2)])));
            Fixtures.HasError(duplicateBarrier, ArenaValidationCodes.InvalidBarrier, "more than once");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 8, 6, 0, 2)]))), ArenaValidationCodes.InvalidBarrier, "at least 1");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 8, 6, 2, 0)]))), ArenaValidationCodes.InvalidBarrier, "at least 1");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 19, 6, 2, 2)]))), ArenaValidationCodes.InvalidBarrier, "must fit inside");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", -1, 6, 2, 2)]))), ArenaValidationCodes.InvalidBarrier, "must fit inside");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 8, 15, 2, 2)]))), ArenaValidationCodes.InvalidBarrier, "must fit inside");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 0, 8, 2, 1)]))), ArenaValidationCodes.BarrierCellSolid, "(0,8)");
            // First offending cell in row-major order is reported for a barrier that reaches into stone.
            var solidBarrier = Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 0, 7, 2, 2)])));
            Fixtures.HasError(solidBarrier, ArenaValidationCodes.BarrierCellSolid, "(0,8)");
            Check.Equal(1, solidBarrier.Issues.Count, "single first-offending-cell error: " + solidBarrier.Format());

            // Boss cells.
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(column: 20, row: 8))), ArenaValidationCodes.InvalidBossCell, "inside room");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(column: -1, row: 8))), ArenaValidationCodes.InvalidBossCell, "inside room");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(row: 0))), ArenaValidationCodes.InvalidBossCell, "BossRow");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(row: 16))), ArenaValidationCodes.InvalidBossCell, "inside room");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(column: 4, row: 9))), ArenaValidationCodes.InvalidBossCell, "spawn cell");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(column: 4, row: 7))), ArenaValidationCodes.InvalidBossCell, "floor cell");
            Fixtures.HasError(Validate(p, b => b.AddBossArena(ValidArena(barriers: [new ArenaBarrier("Gate", 4, 6, 1, 2)]))), ArenaValidationCodes.InvalidBossCell, "inside barrier");

            // Limits.
            Fixtures.Clean(Validate(p, b =>
            {
                for (int i = 0; i < 8; i++)
                    b.AddBossArena(ValidArena(name: "Arena" + i, column: 3 + (i % 3)));
            }));
            Fixtures.Clean(Validate(p, b => b.AddBossArena(ValidArena(barriers:
                [.. Enumerable.Range(0, 8).Select(i => new ArenaBarrier("B" + i, i, 0, 1, 1))]))));

            var tooManyArenas = Validate(p, b =>
            {
                for (int i = 0; i < 9; i++)
                    b.AddBossArena(ValidArena(name: "Arena" + i, column: 3 + (i % 3)));
            });
            Fixtures.HasError(tooManyArenas, ArenaValidationCodes.LimitExceeded, "8");
            Check.Equal(1, tooManyArenas.Issues.Count, "only the arena limit error: " + tooManyArenas.Format());

            var tooManyBarriers = Validate(p, b => b.AddBossArena(ValidArena(barriers:
                [.. Enumerable.Range(0, 9).Select(i => new ArenaBarrier("B" + i, i, 0, 1, 1))])));
            Fixtures.HasError(tooManyBarriers, ArenaValidationCodes.LimitExceeded, "8");
            Check.Equal(1, tooManyBarriers.Issues.Count, "only the barrier limit error: " + tooManyBarriers.Format());
        });
    }
}
