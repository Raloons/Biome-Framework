using System.Text;
using BiomeFramework.Game;

namespace BiomeFramework.Tests;

public static class ArenaRuntimeTests
{
    private const string Sample = """
    {
      "level": "BF_ExampleBossArena",
      "passage": "T_BF_ExampleBossArena",
      "roomPrefix": "BF_ExampleBossArena_",
      "arenas": [
        {
          "name": "GateArena",
          "room": "BF_ExampleBossArena_Arena",
          "boss": "Behemoth",
          "column": 5,
          "row": 14,
          "unknownArenaField": true,
          "barriers": [
            { "name": "left", "x": 0, "y": 1, "width": 1, "height": 12 },
            { "name": "right", "x": 19, "y": 1, "width": 1, "height": 12 }
          ]
        },
        {
          "name": "Second_Arena2",
          "room": "Other_Arena",
          "boss": "Concierge",
          "column": 0,
          "row": 1,
          "barriers": [
            { "name": "top", "x": 0, "y": 0, "width": 4, "height": 1 }
          ]
        }
      ],
      "unrelated": { "kept": "ignored" }
    }
    """;

    private static string Archive(string arenasJson, string extraRoot = "") =>
        "{\"level\":\"BF_Test\"" + (extraRoot.Length == 0 ? "" : "," + extraRoot) + ",\"arenas\":" + arenasJson + "}";

    private static string SingleArena(string extraFields = "", string barriers = """[{"name":"wall","x":0,"y":0,"width":1,"height":1}]""") =>
        Archive("[{\"name\":\"A\",\"room\":\"R\",\"boss\":\"Behemoth\",\"column\":1,\"row\":2" +
                (extraFields.Length == 0 ? "" : "," + extraFields) + ",\"barriers\":" + barriers + "}]");

    private static void Invalid(string json, string label)
    {
        try
        {
            _ = ArenaPlan.Parse(json);
        }
        catch (InvalidDataException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new AssertionException(label + ": expected InvalidDataException, got " + ex.GetType().Name + ": " + ex.Message);
        }
        throw new AssertionException(label + ": expected InvalidDataException, but nothing was thrown");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("arena: parses biome.json arenas, barriers and order from string and stream", () =>
        {
            var arenas = ArenaPlan.Parse(Sample);
            Check.Equal(2, arenas.Length, "arena count");
            var first = arenas[0];
            Check.Equal("GateArena", first.Name);
            Check.Equal("BF_ExampleBossArena_Arena", first.Room);
            Check.Equal("Behemoth", first.Boss);
            Check.Equal(5, first.Column);
            Check.Equal(14, first.Row);
            Check.Equal(5, first.BossColumn, "BossColumn alias");
            Check.Equal(14, first.BossRow, "BossRow alias");
            Check.Equal(2, first.Barriers.Length);
            Check.Equal(new BarrierSpec("left", 0, 1, 1, 12), first.Barriers[0]);
            Check.Equal(new BarrierSpec("right", 19, 1, 1, 12), first.Barriers[1]);
            var second = arenas[1];
            Check.Equal("Second_Arena2", second.Name);
            Check.Equal("Other_Arena", second.Room);
            Check.Equal("Concierge", second.Boss);
            Check.Equal(0, second.Column);
            Check.Equal(1, second.Row);
            Check.Equal(new BarrierSpec("top", 0, 0, 4, 1), second.Barriers[0]);

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Sample));
            var fromStream = ArenaPlan.Parse(stream);
            Check.Equal(arenas.Length, fromStream.Length);
            for (int i = 0; i < arenas.Length; i++)
            {
                Check.Equal(arenas[i].Name, fromStream[i].Name);
                Check.Equal(arenas[i].Room, fromStream[i].Room);
                Check.Equal(arenas[i].Boss, fromStream[i].Boss);
                Check.Equal(arenas[i].Column, fromStream[i].Column);
                Check.Equal(arenas[i].Row, fromStream[i].Row);
                Check.SequenceEqual(arenas[i].Barriers, fromStream[i].Barriers);
            }
        });

        runner.Case("arena: missing or empty arenas yields an empty plan", () =>
        {
            Check.Equal(0, ArenaPlan.Parse("{}").Length, "empty root");
            Check.Equal(0, ArenaPlan.Parse("{\"level\":\"BF_Test\",\"roomPrefix\":\"BF_Test_\"}").Length, "no arenas key");
            Check.Equal(0, ArenaPlan.Parse("{\"arenas\":[]}").Length, "empty arenas array");
            Check.Equal(0, ArenaPlan.Parse("{\"Arenas\":[]}").Length, "case-insensitive key");
        });

        runner.Case("arena: malformed JSON and non-object roots throw InvalidDataException", () =>
        {
            Invalid("", "empty text");
            Invalid("{", "truncated object");
            Invalid("{\"arenas\":[}", "malformed array");
            Invalid("[]", "array root");
            Invalid("\"biome\"", "string root");
            Invalid("42", "number root");
            Invalid("null", "null root");
            Invalid("{}{}", "trailing content");
            Check.Throws<InvalidDataException>(() => ArenaPlan.Parse(new MemoryStream(Encoding.UTF8.GetBytes("{bad"))));
            Check.Throws<ArgumentNullException>(() => ArenaPlan.Parse((string)null!));
            Check.Throws<ArgumentNullException>(() => ArenaPlan.Parse((Stream)null!));
        });

        runner.Case("arena: invalid arena entries throw InvalidDataException", () =>
        {
            Invalid("{\"arenas\":null}", "null arenas");
            Invalid("{\"arenas\":{}}", "object arenas");
            Invalid("{\"arenas\":\"none\"}", "string arenas");
            Invalid("{\"arenas\":[null]}", "null entry");
            Invalid("{\"arenas\":[[]]}", "array entry");
            Invalid(SingleArena().Replace("\"name\":\"A\",", ""), "missing name");
            Invalid(SingleArena().Replace("\"name\":\"A\"", "\"name\":\"  \""), "blank name");
            Invalid(SingleArena().Replace("\"name\":\"A\"", "\"name\":7"), "non-string name");
            Invalid(SingleArena().Replace("\"room\":\"R\",", ""), "missing room");
            Invalid(SingleArena().Replace("\"room\":\"R\"", "\"room\":null"), "null room");
            Invalid(SingleArena().Replace("\"boss\":\"Behemoth\",", ""), "missing boss");
            Invalid(SingleArena().Replace("\"boss\":\"Behemoth\"", "\"boss\":\" \""), "blank boss");
            Invalid(SingleArena().Replace(",\"column\":1", ""), "missing column");
            Invalid(SingleArena().Replace("\"column\":1", "\"column\":-1"), "negative column");
            Invalid(SingleArena().Replace("\"column\":1", "\"column\":\"1\""), "string column");
            Invalid(SingleArena().Replace("\"column\":1", "\"column\":1.5"), "fractional column");
            Invalid(SingleArena().Replace(",\"row\":2", ""), "missing row");
            Invalid(SingleArena().Replace("\"row\":2", "\"row\":0"), "row zero");
            Invalid(SingleArena().Replace("\"row\":2", "\"row\":-3"), "negative row");
            Invalid(SingleArena().Replace("\"row\":2", "\"row\":true"), "boolean row");
        });

        runner.Case("arena: invalid barrier entries throw InvalidDataException", () =>
        {
            Invalid(SingleArena().Replace(",\"barriers\":[{\"name\":\"wall\",\"x\":0,\"y\":0,\"width\":1,\"height\":1}]", ""), "missing barriers");
            Invalid(SingleArena(barriers: "null"), "null barriers");
            Invalid(SingleArena(barriers: "{}"), "object barriers");
            Invalid(SingleArena(barriers: "[]"), "empty barriers");
            Invalid(SingleArena(barriers: "[null]"), "null barrier");
            Invalid(SingleArena(barriers: "[[]]"), "array barrier");
            string wall = "{\"name\":\"wall\",\"x\":0,\"y\":0,\"width\":1,\"height\":1}";
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"name\":\"wall\",", "") + "]"), "missing barrier name");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"name\":\"wall\"", "\"name\":\"\"") + "]"), "blank barrier name");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"name\":\"wall\"", "\"name\":9") + "]"), "non-string barrier name");
            Invalid(SingleArena(barriers: "[" + wall.Replace(",\"x\":0", "") + "]"), "missing x");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"x\":0", "\"x\":-1") + "]"), "negative x");
            Invalid(SingleArena(barriers: "[" + wall.Replace(",\"y\":0", "") + "]"), "missing y");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"y\":0", "\"y\":-1") + "]"), "negative y");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"width\":1", "\"width\":0") + "]"), "zero width");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"width\":1", "\"width\":-1") + "]"), "negative width");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"width\":1", "\"width\":\"1\"") + "]"), "string width");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"height\":1", "\"height\":0") + "]"), "zero height");
            Invalid(SingleArena(barriers: "[" + wall.Replace("\"height\":1", "\"height\":-2") + "]"), "negative height");
            Invalid(SingleArena(barriers: "[" + wall.Replace(",\"height\":1", "") + "]"), "missing height");
        });

        runner.Case("arena: room bounds are inclusive and reject invalid or out-of-bounds cells", () =>
        {
            var room = ArenaPlan.Bounds(10, 20, 5, 4);
            Check.True(room.IsValid, "valid room");
            Check.Equal(14L, room.Right);
            Check.Equal(23L, room.Bottom);
            Check.True(room.Contains(10, 20), "top-left inclusive");
            Check.True(room.Contains(14, 23), "bottom-right inclusive");
            Check.True(room.Contains(12, 22), "inside");
            Check.False(room.Contains(9, 20), "left outside");
            Check.False(room.Contains(15, 20), "right outside");
            Check.False(room.Contains(10, 19), "top outside");
            Check.False(room.Contains(10, 24), "bottom outside");
            foreach (var invalid in new[] { new RoomBounds(0, 0, 0, 4), new RoomBounds(0, 0, 4, 0), new RoomBounds(0, 0, -1, 4), new RoomBounds(0, 0, 4, -1), new RoomBounds(int.MaxValue, 0, 2, 1) })
            {
                Check.False(invalid.IsValid, "invalid bounds " + invalid);
                Check.False(invalid.Contains(invalid.X, invalid.Y), "invalid bounds contain nothing");
            }
        });

        runner.Case("arena: barrier cells are enumerated in row-major order and clipped to room bounds", () =>
        {
            var room = ArenaPlan.Bounds(100, 50, 8, 6);
            var inside = ArenaPlan.BarrierCells(room, new BarrierSpec("wall", 1, 2, 3, 2)).ToArray();
            Check.SequenceEqual(new[] { (101, 52), (102, 52), (103, 52), (101, 53), (102, 53), (103, 53) }, inside, "full barrier");
            Check.SequenceEqual(inside, ArenaPlan.BarrierCells(room, new BarrierSpec("wall", 1, 2, 3, 2)).ToArray(), "repeatable enumeration");

            var clippedTopLeft = ArenaPlan.BarrierCells(room, new BarrierSpec("corner", -2, -1, 4, 3)).ToArray();
            Check.SequenceEqual(new[] { (100, 50), (101, 50), (100, 51), (101, 51) }, clippedTopLeft, "top-left clip");

            var tight = ArenaPlan.Bounds(10, 10, 5, 5);
            var clippedBottomRight = ArenaPlan.BarrierCells(tight, new BarrierSpec("corner", 3, 3, 4, 4)).ToArray();
            Check.SequenceEqual(new[] { (13, 13), (14, 13), (13, 14), (14, 14) }, clippedBottomRight, "bottom-right clip");

            Check.Equal(0, ArenaPlan.BarrierCells(room, new BarrierSpec("left", -10, 0, 5, 2)).Count(), "fully left outside");
            Check.Equal(0, ArenaPlan.BarrierCells(room, new BarrierSpec("right", 20, 0, 2, 2)).Count(), "fully right outside");
            Check.Equal(0, ArenaPlan.BarrierCells(room, new BarrierSpec("below", 0, 60, 2, 2)).Count(), "fully below outside");
            Check.Equal(0, ArenaPlan.BarrierCells(room, new BarrierSpec("empty", 0, 0, 0, 2)).Count(), "zero width");
            Check.Equal(0, ArenaPlan.BarrierCells(room, new BarrierSpec("negative", 0, 0, 2, -1)).Count(), "negative height");
            Check.Equal(0, ArenaPlan.BarrierCells(ArenaPlan.Bounds(0, 0, 0, 4), new BarrierSpec("wall", 0, 0, 1, 1)).Count(), "invalid room");
        });

        runner.Case("arena: arena cells deduplicate overlapping barriers in deterministic row-major order", () =>
        {
            var room = ArenaPlan.Bounds(0, 0, 10, 10);
            var arena = new ArenaSpec("A", "R", "Behemoth", 4, 8,
            [
                new BarrierSpec("right", 2, 1, 2, 2),
                new BarrierSpec("left", 0, 1, 3, 2),
                new BarrierSpec("spill", 8, 8, 5, 5),
            ]);
            var cells = ArenaPlan.ArenaCells(room, arena).ToArray();
            Check.SequenceEqual(new[] { (0, 1), (1, 1), (2, 1), (3, 1), (0, 2), (1, 2), (2, 2), (3, 2), (8, 8), (9, 8), (8, 9), (9, 9) }, cells, "union ordered by row then column");
            Check.Equal(12, cells.Distinct().Count(), "no duplicates");
            Check.Equal(cells.Length, ArenaPlan.ArenaCells(room, arena).Count(), "repeatable");
        });

        runner.Case("arena: spawn cell is room origin plus column and row - 1, and must fit the room", () =>
        {
            var arena = ArenaPlan.Parse(SingleArena().Replace("\"column\":1", "\"column\":4").Replace("\"row\":2", "\"row\":7")).Single();
            var room = ArenaPlan.Bounds(20, 30, 10, 8);
            Check.Equal((24, 36), ArenaPlan.SpawnCell(room, arena), "boss spawn cell");
            Check.Equal((24, 37), ArenaPlan.FloorCell(room, arena), "floor cell");
            Check.Equal((24, 36), ArenaPlan.SpawnCell(20, 30, 4, 7), "int overload");
            Check.True(ArenaPlan.SpawnInsideRoom(room, arena), "spawn inside");
            Check.True(ArenaPlan.FitsRoom(room, arena), "arena fits room");

            var top = ArenaPlan.Parse(SingleArena().Replace("\"column\":1", "\"column\":0").Replace("\"row\":2", "\"row\":1")).Single();
            Check.Equal((20, 30), ArenaPlan.SpawnCell(room, top), "row 1 spawns on top row");
            Check.Equal((20, 31), ArenaPlan.FloorCell(room, top), "row 1 floor row");
            Check.True(ArenaPlan.FitsRoom(room, top), "top-row arena fits");

            var columnOutside = arena with { Column = 10 };
            var rowTooLow = arena with { Row = 0 };
            var rowAtBottom = arena with { Row = 8 };
            var rowTooDeep = arena with { Row = 9 };
            Check.False(ArenaPlan.FitsRoom(room, columnOutside), "column outside room");
            Check.False(ArenaPlan.FitsRoom(room, rowTooLow), "row 0 invalid");
            Check.False(ArenaPlan.FitsRoom(room, rowAtBottom), "floor row on bottom edge invalid");
            Check.False(ArenaPlan.FitsRoom(room, rowTooDeep), "row below room");
            Check.False(ArenaPlan.FitsRoom(ArenaPlan.Bounds(0, 0, 0, 8), top), "invalid room fits nothing");
            Check.False(ArenaPlan.FitsRoom(room, null!), "null arena fits nothing");
            Check.Equal(83, ArenaPlan.CellIndex(3, 4, 20), "cell index x + y * width");
        });

        runner.Case("arena: spawn-in-barrier overlap and barrier containment use the row - 1 spawn cell", () =>
        {
            var arena = ArenaPlan.Parse(SingleArena(barriers: "[{\"name\":\"block\",\"x\":2,\"y\":3,\"width\":2,\"height\":2}]")).Single();
            Check.Equal(1, arena.Column);
            Check.Equal(2, arena.Row);
            // Spawn cell is (1, 1); make a barrier that covers it.
            var coveringSpawn = arena with { Barriers = [new BarrierSpec("spawn", 1, 0, 2, 2)] };
            Check.True(ArenaPlan.IsSpawnInBarrier(coveringSpawn), "barrier covers spawn cell (1,1)");
            var coveringFloorOnly = arena with { Barriers = [new BarrierSpec("floor", 1, 2, 1, 1)] };
            Check.False(ArenaPlan.IsSpawnInBarrier(coveringFloorOnly), "floor cell barrier does not overlap spawn");
            var adjacent = arena with { Barriers = [new BarrierSpec("adjacent", 0, 1, 1, 1)] };
            Check.False(ArenaPlan.IsSpawnInBarrier(adjacent), "adjacent cell does not overlap spawn");
            var edgeTouch = new BarrierSpec("edge", 1, 1, 1, 1);
            Check.True(edgeTouch.Contains(1, 1), "barrier contains top-left cell");
            Check.False(edgeTouch.Contains(2, 1), "width edge is exclusive");
            Check.False(edgeTouch.Contains(1, 2), "height edge is exclusive");
            Check.False(ArenaPlan.IsSpawnInBarrier(null!), "null arena has no overlap");
        });

        runner.Case("arena: room matching accepts exact ids, template names and prefix-stripped names", () =>
        {
            var arenas = ArenaPlan.Parse(Sample);
            var first = arenas[0];
            const string prefix = "BF_ExampleBossArena_";
            Check.True(ArenaPlan.RoomMatches(first, "BF_ExampleBossArena_Arena", prefix), "exact room id");
            Check.True(ArenaPlan.RoomMatches(first, "Arena", prefix), "stripped template name");
            Check.True(ArenaPlan.RoomMatches(first, "BF_ExampleBossArena_Arena", null), "exact match without prefix");
            Check.False(ArenaPlan.RoomMatches(first, "Arena", null), "stripped name needs prefix");
            Check.False(ArenaPlan.RoomMatches(first, "BF_ExampleBossArena_Other", prefix), "other room");
            Check.False(ArenaPlan.RoomMatches(first, null, prefix), "null template");
            Check.False(ArenaPlan.RoomMatches(first, "", prefix), "empty template");
            Check.False(ArenaPlan.RoomMatches(null!, "Arena", prefix), "null arena");

            var unprefixed = new ArenaSpec("Bare", "Arena", "Behemoth", 0, 1, [new BarrierSpec("w", 0, 0, 1, 1)]);
            Check.True(ArenaPlan.RoomMatches(unprefixed, "BF_ExampleBossArena_Arena", prefix), "template with prefix matches bare room");
            Check.True(ArenaPlan.RoomMatches(unprefixed, prefix + "Arena", prefix), "string concatenation match");
            Check.False(ArenaPlan.RoomMatches(unprefixed, "Arena2", prefix), "different bare name");

            Check.Equal("GateArena", ArenaPlan.FindByRoom(arenas, "Arena", prefix)?.Name, "find first by stripped name");
            Check.Equal("Second_Arena2", ArenaPlan.FindByRoom(arenas, "Other_Arena", prefix)?.Name, "find second by exact name");
            Check.True(ArenaPlan.FindByRoom(arenas, "Missing", prefix) is null, "missing room");
            Check.True(ArenaPlan.FindByRoom(arenas, null, prefix) is null, "null room name");
        });
    }
}
