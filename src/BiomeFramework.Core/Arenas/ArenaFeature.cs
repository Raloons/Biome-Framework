using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

public sealed class ArenaFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public const int MaxArenas = 8;
    public const int MaxBarriersPerArena = 8;

    public string Name => "arenas";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (!biome.HasArenaConfiguration) return;
        var report = context.Report;

        if (biome.Arenas.Count > MaxArenas)
            report.Error(ArenaValidationCodes.LimitExceeded, "arenas",
                $"At most {MaxArenas} boss arenas are supported per biome (got {biome.Arenas.Count}).");

        var arenaNames = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < biome.Arenas.Count; i++)
        {
            var arena = biome.Arenas[i];
            string path = "arenas:" + (arena is null || string.IsNullOrWhiteSpace(arena.Name) ? "definition[" + i + "]" : arena.Name);
            if (arena is null)
            {
                report.Error(ArenaValidationCodes.InvalidDefinition, path, "Boss arena definition is null.");
                continue;
            }

            if (string.IsNullOrEmpty(arena.Name) || !PathRules.IsIdentifier(arena.Name, 1, 32))
                report.Error(ArenaValidationCodes.InvalidDefinition, path,
                    $"Arena name '{arena.Name}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
            else if (!arenaNames.Add(arena.Name))
                report.Error(ArenaValidationCodes.InvalidDefinition, path,
                    $"Arena name '{arena.Name}' is used more than once.");

            ResolvedRoom? room = null;
            if (!string.IsNullOrEmpty(arena.Room) && biome.IsGeneratedRoom(arena.Room))
            {
                report.Error(ArenaValidationCodes.GeneratedRoomUnsupported, path + ".Room",
                    $"Arena '{arena.Name}' targets logical generated room '{arena.Room}'. Target an authored room or a concrete generated variant room name (for example '{arena.Room}__v1') instead.");
            }
            else if (string.IsNullOrEmpty(arena.Room) || !context.RoomByName.TryGetValue(arena.Room, out room))
            {
                report.Error(ArenaValidationCodes.UnknownRoom, path + ".Room",
                    $"Arena '{arena.Name}' refers to room '{arena.Room}', which is not defined in this biome.");
            }

            if (string.IsNullOrEmpty(arena.Boss) || !PathRules.IsIdentifier(arena.Boss, 1, 64, allowDot: true, allowHyphen: true))
                report.Error(ArenaValidationCodes.InvalidBoss, path + ".Boss",
                    $"Arena '{arena.Name}' boss '{arena.Boss}' is invalid: use 1-64 letters, digits, '_', '.' or '-', starting with a letter. Native mob ids and external boss ids (registered by a mod hooking the native mob factory) are accepted.");

            var barriers = arena.Barriers;
            if (barriers is null)
            {
                report.Error(ArenaValidationCodes.InvalidBarrier, path + ".Barriers",
                    $"Arena '{arena.Name}' must define at least one barrier (Barriers must be a list, not null).");
            }
            else
            {
                if (barriers.Count == 0)
                    report.Error(ArenaValidationCodes.InvalidBarrier, path + ".Barriers",
                        $"Arena '{arena.Name}' must define at least one barrier.");
                if (barriers.Count > MaxBarriersPerArena)
                    report.Error(ArenaValidationCodes.LimitExceeded, path + ".Barriers",
                        $"Arena '{arena.Name}' may define at most {MaxBarriersPerArena} barriers (got {barriers.Count}).");

                var barrierNames = new HashSet<string>(StringComparer.Ordinal);
                for (int bi = 0; bi < barriers.Count; bi++)
                {
                    var barrier = barriers[bi];
                    string barrierPath = path + ".Barriers[" + bi + "]";
                    if (barrier is null)
                    {
                        report.Error(ArenaValidationCodes.InvalidBarrier, barrierPath, "Arena barrier definition is null.");
                        continue;
                    }

                    if (string.IsNullOrEmpty(barrier.Name) || !PathRules.IsIdentifier(barrier.Name, 1, 32))
                        report.Error(ArenaValidationCodes.InvalidBarrier, barrierPath + ".Name",
                            $"Barrier name '{barrier.Name}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
                    else if (!barrierNames.Add(barrier.Name))
                        report.Error(ArenaValidationCodes.InvalidBarrier, barrierPath + ".Name",
                            $"Barrier name '{barrier.Name}' is used more than once in arena '{arena.Name}'.");

                    if (barrier.Width < 1 || barrier.Height < 1)
                    {
                        report.Error(ArenaValidationCodes.InvalidBarrier, barrierPath,
                            $"Barrier '{barrier.Name}' in arena '{arena.Name}' must have width and height of at least 1 cell (got {barrier.Width} x {barrier.Height}).");
                        continue;
                    }
                    if (room is null) continue;
                    if (barrier.X < 0 || barrier.Y < 0 ||
                        (long)barrier.X + barrier.Width > room.Width ||
                        (long)barrier.Y + barrier.Height > room.Height)
                    {
                        report.Error(ArenaValidationCodes.InvalidBarrier, barrierPath,
                            $"Barrier '{barrier.Name}' at ({barrier.X},{barrier.Y}) size {barrier.Width} x {barrier.Height} must fit inside room '{arena.Room}' ({room.Width} x {room.Height} cells).");
                        continue;
                    }
                    if (FindSolidCell(room, barrier) is { } cell)
                        report.Error(ArenaValidationCodes.BarrierCellSolid, barrierPath,
                            $"Barrier '{barrier.Name}' in arena '{arena.Name}' covers solid cell ({cell.X},{cell.Y}) of room '{arena.Room}' (collision {room.At(cell.X, cell.Y)}); barrier cells must be passable air (collision 0) so the runtime locks a real doorway or path.");
                }
            }

            if (room is null) continue;

            if (arena.BossColumn < 0 || arena.BossColumn >= room.Width ||
                arena.BossRow < 1 || arena.BossRow >= room.Height)
            {
                report.Error(ArenaValidationCodes.InvalidBossCell, path + ".BossCell",
                    $"Boss cell column {arena.BossColumn}, floor row {arena.BossRow} of arena '{arena.Name}' must fit inside room '{arena.Room}' ({room.Width} x {room.Height} cells) with BossRow >= 1.");
                continue;
            }

            int spawnX = arena.BossColumn;
            int spawnY = arena.BossRow - 1;
            int floorY = arena.BossRow;
            int spawnCollision = room.At(spawnX, spawnY);
            int floorCollision = room.At(spawnX, floorY);
            bool spawnAir = spawnCollision == 0;
            bool floorSolid = floorCollision != 0;
            if (!spawnAir || !floorSolid)
            {
                var problems = new List<string>(2);
                if (!spawnAir)
                    problems.Add($"boss spawn cell ({spawnX},{spawnY}) must be air (collision 0, got {spawnCollision})");
                if (!floorSolid)
                    problems.Add($"boss floor cell ({spawnX},{floorY}) must be solid (non-air, got {floorCollision})");
                report.Error(ArenaValidationCodes.InvalidBossCell, path + ".BossCell",
                    $"Arena '{arena.Name}' in room '{arena.Room}' has invalid boss cells: {string.Join("; ", problems)}.");
            }

            if (barriers is not null)
            {
                ArenaBarrier? blocker = null;
                foreach (var barrier in barriers)
                {
                    if (barrier is null || barrier.Width < 1 || barrier.Height < 1) continue;
                    if (ContainsCell(barrier, spawnX, spawnY)) { blocker = barrier; break; }
                }
                if (blocker is not null)
                    report.Error(ArenaValidationCodes.InvalidBossCell, path + ".BossCell",
                        $"Boss spawn cell ({spawnX},{spawnY}) of arena '{arena.Name}' lies inside barrier '{blocker.Name}'; barriers must not cover the boss spawn cell.");
            }
        }
    }

    private static (int X, int Y)? FindSolidCell(ResolvedRoom room, ArenaBarrier barrier)
    {
        for (int y = barrier.Y; y < barrier.Y + barrier.Height; y++)
            for (int x = barrier.X; x < barrier.X + barrier.Width; x++)
                if (room.At(x, y) != 0) return (x, y);
        return null;
    }

    private static bool ContainsCell(ArenaBarrier barrier, int x, int y) =>
        x >= barrier.X && y >= barrier.Y &&
        (long)x < (long)barrier.X + barrier.Width &&
        (long)y < (long)barrier.Y + barrier.Height;

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var resolved = context.Resolved;
        var biome = resolved.Biome;
        if (!biome.HasArenaConfiguration) return;

        var arenas = new JsonArray();
        foreach (var arena in biome.Arenas)
        {
            var barriers = new JsonArray();
            foreach (var barrier in arena.Barriers)
                barriers.Add(new JsonObject
                {
                    ["name"] = barrier.Name,
                    ["x"] = barrier.X,
                    ["y"] = barrier.Y,
                    ["width"] = barrier.Width,
                    ["height"] = barrier.Height,
                });
            arenas.Add(new JsonObject
            {
                ["name"] = arena.Name,
                ["room"] = resolved.RoomByName[arena.Room].Id,
                ["roomName"] = arena.Room,
                ["boss"] = arena.Boss,
                ["bossColumn"] = arena.BossColumn,
                ["bossRow"] = arena.BossRow,
                ["barriers"] = barriers,
            });
        }

        var extension = new JsonObject
        {
            ["schema"] = "bf-arenas/1",
            ["mode"] = "native-boss-arena",
            ["nativeWired"] = true,
            ["runtimeModel"] = "native-boss-collision-barriers",
            ["arenas"] = arenas,
        };
        context.AddPlanExtension("arenas", extension);
        context.AddGenerationExtension("arenas", extension.DeepClone());
    }

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Register() => BiomeFeatures.Register(new ArenaFeature());
#pragma warning restore CA2255
}
