using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework;

internal sealed record NativeRewardSpawnResult(
    JsonObject Root,
    int SpawnCount,
    IReadOnlyList<string> WiredKinds,
    IReadOnlyList<string> LimitedKinds,
    IReadOnlyList<string> PlanningOnlyKinds);

internal static class NativeRewardSpawnPlanner
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private sealed record KindSpec(
        string Status,
        string? NativeEntity,
        string? NativeItem,
        string? ContentsNote,
        bool Limited,
        bool Experimental,
        string Note);

    private static readonly KindSpec[] Specs =
    [
        new("native", "dc.en.inter.UpgradeShrine", "AnyUp", null, false, false,
            "Native full-scroll pedestal. Native pr/Level.hx creates UpgradeShrine for AnyUp; RunicShrine is only the QuarterUp quarter-scroll shrine (neededRunes 3/4)."),
        new("native", "dc.en.inter.UpgradeShrine", "BTUp|BSUp|TSUp", null, false, false,
            "Native dual-stat scroll pedestal. One of BTUp/BSUp/TSUp is selected deterministically per spawn."),
        new("limited", "dc.en.inter.TreasureChest", null, "Cell", true, false,
            "Native treasure chest with fixed Cell content; full randomized chest loot generation is not invoked."),
        new("limited", "dc.en.inter.CursedChest", null, "AnyUp,SmallGem", true, false,
            "Native cursed chest with fixed AnyUp + SmallGem contents; full cursed loot generation is not invoked."),
        new("limited", "dc.en.inter.ItemDrop", "StartSword", null, true, false,
            "Native item drop carrying fixed StartSword equipment; random equipment generation is not invoked."),
        new("limited", "dc.en.inter.ItemDrop", "SmallMeat", null, true, false,
            "Native item drop carrying fixed SmallMeat food consumable."),
        new("limited", "dc.en.loot.HealDrop", null, null, true, false,
            "Native HealDrop orb with fixed 10% heal fraction."),
        new("limited", "dc.en.loot.GoldOre", null, null, true, false,
            "Native GoldOre pickup with fixed 100 gold value."),
        new("limited", "dc.en.loot.GenericCell", null, null, true, false,
            "Native GenericCell pickup carrying one cell."),
    ];

    private static readonly RewardKind[] SpecialKinds =
    [
        RewardKind.TreasureRoom, RewardKind.Shop, RewardKind.LoreRoom, RewardKind.ChallengeRoom, RewardKind.OptionalBranch,
    ];

    public static NativeRewardSpawnResult Build(Biome biome, ResolvedBiome resolved)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(resolved);
        var notes = new SortedSet<string>(StringComparer.Ordinal)
        {
            "Static spawn layout computed offline by RewardPlanner for seed 0 across every resolved concrete room; runtime spawns once per level for level.game.user.br_getDifficulty().",
            "Runtime API wiring is based on GameProxy signatures and v35 decompilation; no game session was launched (gameplayVerified=false).",
            "Full scroll pedestals use dc.en.inter.UpgradeShrine; dc.en.inter.RunicShrine is only the QuarterUp quarter-scroll shrine.",
            "Special room roles are planning-only metadata and are not emitted as native spawns.",
        };
        var spawns = new JsonArray();
        var roomById = resolved.Rooms.ToDictionary(r => r.Name, r => r, StringComparer.Ordinal);
        var variantGroups = resolved.Rooms
            .Where(r => r.LogicalRoomName is not null)
            .GroupBy(r => r.LogicalRoomName!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.VariantIndex).ToList(), StringComparer.Ordinal);

        for (int difficulty = 0; difficulty <= 5; difficulty++)
        {
            var plan = RewardPlanner.PlanExpanded(biome, resolved.Rooms, seed: 0, difficulty);
            foreach (string note in plan.Notes) notes.Add(note);
            var used = new HashSet<(string Room, int Column, int Row)>();
            var rng = new DeterministicRandom(StableSeeds.Derive(biome.Id, "native-reward-spawns", difficulty, "cells"));
            foreach (var reward in plan.Rewards)
            {
                if (RewardKinds.IsSpecialRoom(reward.Kind)) continue;
                if (!TrySpec(reward.Kind, out var spec)) continue;
                if (!roomById.TryGetValue(reward.Room, out var source)) continue;
                var targets = new List<ResolvedRoom>();
                if (reward.ExpandGeneratedVariants && source.LogicalRoomName is not null &&
                    variantGroups.TryGetValue(source.LogicalRoomName, out var variants))
                    targets.AddRange(variants);
                else
                    targets.Add(source);
                foreach (var target in targets)
                {
                    int? column = null;
                    int? row = null;
                    if (reward.Column is { } plannedColumn && reward.Row is { } plannedRow &&
                        (reward.CoordinateFixed
                            ? IsAirCell(target, plannedColumn, plannedRow)
                            : IsGroundedCell(target, plannedColumn, plannedRow)))
                    {
                        bool free = !used.Contains((target.Name, plannedColumn, plannedRow));
                        if (reward.CoordinateFixed || free)
                        {
                            column = plannedColumn;
                            row = plannedRow;
                        }
                    }
                    if (column is null || row is null)
                    {
                        var cell = PickFloorCell(target, used, rng);
                        if (cell is null)
                        {
                            notes.Add($"native spawn skipped for {reward.Kind} in room '{target.Name}': no floor cell");
                            continue;
                        }
                        column = cell.Value.Column;
                        row = cell.Value.Row;
                    }
                    used.Add((target.Name, column.Value, row.Value));
                    spawns.Add(SpawnObject(biome, difficulty, reward, target, column.Value, row.Value, spec));
                }
            }
        }

        var wired = new JsonArray();
        var limited = new JsonArray();
        var planningOnly = new JsonArray();
        var kinds = new JsonObject();
        foreach (RewardKind kind in Enum.GetValues<RewardKind>())
        {
            if (RewardKinds.IsSpecialRoom(kind))
            {
                planningOnly.Add(kind.ToString());
                var obj = new JsonObject
                {
                    ["status"] = "planning-only",
                    ["planningOnly"] = true,
                    ["limited"] = false,
                    ["experimental"] = false,
                    ["note"] = "Special room role metadata only; skipped by the native reward runtime.",
                };
                kinds[kind.ToString()] = obj;
                continue;
            }
            if (!TrySpec(kind, out var spec)) continue;
            if (spec.Limited) limited.Add(kind.ToString()); else wired.Add(kind.ToString());
            var info = new JsonObject
            {
                ["status"] = spec.Status,
                ["planningOnly"] = false,
                ["limited"] = spec.Limited,
                ["experimental"] = spec.Experimental,
                ["nativeEntity"] = spec.NativeEntity,
                ["note"] = spec.Note,
            };
            if (spec.NativeItem is not null) info["nativeItem"] = spec.NativeItem;
            kinds[kind.ToString()] = info;
        }

        var rooms = new JsonArray();
        foreach (var room in resolved.Rooms.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var roomObj = new JsonObject { ["room"] = room.Name, ["roomId"] = room.Id };
            if (room.LogicalRoomName is not null) roomObj["logicalRoom"] = room.LogicalRoomName;
            if (room.VariantIndex >= 0) roomObj["variantIndex"] = room.VariantIndex;
            rooms.Add(roomObj);
        }

        var root = new JsonObject
        {
            ["schema"] = "bf-reward-spawns/1",
            ["nativeWired"] = true,
            ["runtime"] = "BiomeFramework.Playable.NativeRewardRuntime",
            ["gameplayVerified"] = false,
            ["seed"] = 0,
            ["difficultyMode"] = "level.game.user.br_getDifficulty()",
            ["difficultyMin"] = 0,
            ["difficultyMax"] = 5,
            ["spawnCount"] = spawns.Count,
            ["wiredKinds"] = wired,
            ["limitedKinds"] = limited,
            ["planningOnlyKinds"] = planningOnly,
            ["kinds"] = kinds,
            ["rooms"] = rooms,
            ["spawns"] = spawns,
            ["notes"] = new JsonArray([.. notes.Select(n => (JsonNode?)JsonValue.Create(n))]),
        };
        return new NativeRewardSpawnResult(root, spawns.Count, [.. wired.Select(v => v!.GetValue<string>())],
            [.. limited.Select(v => v!.GetValue<string>())], [.. planningOnly.Select(v => v!.GetValue<string>())]);
    }

    public static string Serialize(JsonObject root) =>
        JsonSerializer.Serialize(root, PrettyOptions).Replace("\r\n", "\n") + "\n";

    private static bool TrySpec(RewardKind kind, out KindSpec spec)
    {
        int index = kind switch
        {
            RewardKind.PowerScroll => 0,
            RewardKind.DualStatScroll => 1,
            RewardKind.Chest => 2,
            RewardKind.CursedChest => 3,
            RewardKind.Equipment => 4,
            RewardKind.Food => 5,
            RewardKind.Healing => 6,
            RewardKind.Gold => 7,
            RewardKind.Cells => 8,
            _ => -1,
        };
        if (index < 0 || index >= Specs.Length)
        {
            spec = null!;
            return false;
        }
        spec = Specs[index];
        return true;
    }

    private static bool IsAirCell(ResolvedRoom room, int column, int row) =>
        column >= 0 && column < room.Width && row >= 0 && row < room.Height && room.At(column, row) == 0;

    private static bool IsGroundedCell(ResolvedRoom room, int column, int row) =>
        column >= 2 && column < room.Width - 2 && row >= 0 && row < room.Height - 1 &&
        room.At(column, row) == 0 && room.At(column, row + 1) is 1 or 2;

    private static GridCell? PickFloorCell(ResolvedRoom room, HashSet<(string Room, int Column, int Row)> used,
        DeterministicRandom rng)
    {
        var cells = EnemyPlacementGeometry.GroundedCells(room, []);
        if (cells.Count == 0) return null;
        var available = new List<GridCell>(cells.Count);
        foreach (var cell in cells)
            if (!used.Contains((room.Name, cell.Column, cell.Row))) available.Add(cell);
        if (available.Count == 0) available = cells;
        return available[rng.Next(available.Count)];
    }

    private static JsonObject SpawnObject(Biome biome, int difficulty, PlannedReward reward, ResolvedRoom room,
        int column, int row, KindSpec spec)
    {
        var obj = new JsonObject
        {
            ["difficulty"] = difficulty,
            ["kind"] = reward.Kind.ToString(),
            ["room"] = room.Name,
            ["roomId"] = room.Id,
            ["column"] = column,
            ["row"] = row,
            ["source"] = reward.Source,
            ["default"] = reward.Default,
            ["nativeEntity"] = spec.NativeEntity,
            ["limited"] = spec.Limited,
            ["experimental"] = spec.Experimental,
        };
        if (room.LogicalRoomName is not null) obj["logicalRoom"] = room.LogicalRoomName;
        if (room.VariantIndex >= 0) obj["variantIndex"] = room.VariantIndex;
        if (reward.Variant is not null) obj["variant"] = reward.Variant;
        switch (reward.Kind)
        {
            case RewardKind.PowerScroll:
                obj["nativeItem"] = "AnyUp";
                break;
            case RewardKind.DualStatScroll:
                obj["nativeItem"] = DualScrollItem(biome, room.Name, column, row, difficulty);
                break;
            case RewardKind.Chest:
                obj["contents"] = new JsonArray([JsonValue.Create("Cell")]);
                break;
            case RewardKind.CursedChest:
                obj["contents"] = new JsonArray([JsonValue.Create("AnyUp"), JsonValue.Create("SmallGem")]);
                break;
            case RewardKind.Equipment:
                obj["nativeItem"] = "StartSword";
                break;
            case RewardKind.Food:
                obj["nativeItem"] = "SmallMeat";
                break;
            case RewardKind.Healing:
                obj["healPct"] = 0.1;
                break;
            case RewardKind.Gold:
                obj["goldValue"] = 100;
                break;
            case RewardKind.Cells:
                break;
        }
        return obj;
    }

    private static string DualScrollItem(Biome biome, string roomName, int column, int row, int difficulty)
    {
        int seed = StableSeeds.Derive(biome.Id, roomName, column * 131 + row * 17 + difficulty, "dual-stat-scroll");
        string[] choices = ["BTUp", "BSUp", "TSUp"];
        return choices[(uint)seed % (uint)choices.Length];
    }
}
