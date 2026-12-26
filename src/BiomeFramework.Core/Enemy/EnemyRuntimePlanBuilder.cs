using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Selection;

namespace BiomeFramework;

internal sealed record EnemyRuntimePlanResult(
    string Json,
    int InstructionCount,
    int RoomCount,
    IReadOnlySet<string> Sections,
    IReadOnlySet<int> WiredExplicitPlacements,
    IReadOnlySet<int> WiredGuaranteedEncounters,
    IReadOnlySet<int> WiredRoomPools,
    IReadOnlySet<int> WiredSpawnRules,
    IReadOnlySet<int> WiredEliteEncounters,
    IReadOnlyList<string> Notes);

/// <summary>
/// Builds the deterministic runtime enemy-spawn resource from the expanded enemy configuration.
/// Only per-room, coordinate-bearing instructions are emitted; native biome-level <c>mobs</c> rows
/// are left to <see cref="EnemyNativeMobBuilder"/> and are never duplicated here.
/// </summary>
internal static class EnemyRuntimePlanBuilder
{
    public const string SchemaName = "bf-enemy-spawns/1";
    public const string ArtifactPath = "mods/playable/enemy-spawns.json";
    public const string ResourceName = "enemy-spawns.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class RoomBucket(ResolvedRoom room)
    {
        public ResolvedRoom Room { get; } = room;
        public HashSet<GridCell> Occupied { get; } = [];
        public List<RuntimeSpawn> Spawns { get; } = [];
    }

    private sealed record RuntimeSpawn(
        string Mob,
        int Column,
        int Row,
        EnemySurface Surface,
        bool Elite,
        int MinDifficulty,
        int MaxDifficulty,
        string Source,
        string? Rule,
        string? Group,
        string? CompanionOf,
        int MinCombatRoomsBefore,
        int? MaxCombatRoomsBefore);

    private sealed record EligibleEntry(EnemyPoolEntry Entry, ResolvedEnemyType Info, int MinDifficulty, int MaxDifficulty);

    public static EnemyRuntimePlanResult? Build(Biome biome, ResolvedBiome resolved, EnemyCatalogFile? catalog)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(resolved);
        if (!biome.HasExpandedEnemyConfig) return null;
        var effectiveCatalog = catalog ?? resolved.EnemyCatalog ?? EnemyCatalogSupport.TryLoad(biome, resolved.ProjectRoot, out _);
        var notes = new List<string>
        {
            "runtime spawns are placed once per level on the first postUpdate; rooms are matched by room.tplName/rTemplate against resolved room row ids",
            "column/row are room-relative cells; runtime adds room.x/room.y before calling Mob.create",
            "minDifficulty/maxDifficulty filter runtime spawns against level.game.user.br_getDifficulty() (0..5); Mob.create receives level.map.mobDmgTier and level.map.mobLifeTier",
            "minCombatRoomsBefore/maxCombatRoomsBefore are carried as metadata; runtime places spawns in whichever target rooms are present in the level",
            "biome-level EnemyPools are not duplicated here: NativeMobs=true pools use native level.json mobs rows, while planning-only pools and compositions stay planning metadata",
            "optional rules with MinCount/MinPopulation 0 and elite encounters with Chance < 1 remain planning-only",
            "packSize and companion counts use deterministic build-time rolls within their configured ranges",
        };
        var buckets = new Dictionary<string, RoomBucket>(StringComparer.Ordinal);
        var groups = new Dictionary<string, (int Min, int Max)>(StringComparer.Ordinal);
        var sections = new HashSet<string>(StringComparer.Ordinal);
        var wiredExplicit = new HashSet<int>();
        var wiredGuaranteed = new HashSet<int>();
        var wiredRoomPools = new HashSet<int>();
        var wiredSpawnRules = new HashSet<int>();
        var wiredElite = new HashSet<int>();

        RoomBucket Bucket(ResolvedRoom room)
        {
            if (!buckets.TryGetValue(room.Id, out var bucket))
                buckets[room.Id] = bucket = new RoomBucket(room);
            return bucket;
        }

        bool CanRuntimeSpawn(string? mob, out ResolvedEnemyType? info)
        {
            info = EnemyTypeResolver.Resolve(mob, effectiveCatalog);
            if (info is null || !info.Active || info.Dlc) return false;
            if (info.External && !info.NativeWired) return false;
            return true;
        }

        static EnemySurface EffectiveSurface(EnemySurface hint, ResolvedEnemyType? info) =>
            hint != EnemySurface.Any ? hint : info?.Surface ?? EnemySurface.Any;

        static bool RangeValid(int min, int? max) => min is >= 0 and <= 5 && (max is null || (max is >= 0 and <= 5 && max >= min));

        bool TryPickCell(RoomBucket bucket, EnemySurface surface, string salt, out GridCell cell)
        {
            var excluded = EnemyTargets.ExcludedFor(bucket.Room, biome.ExcludedEnemyRegions);
            var cells = EnemyPlacementGeometry.Cells(bucket.Room, surface, excluded);
            var available = new List<GridCell>(cells.Count);
            foreach (var candidate in cells)
                if (!bucket.Occupied.Contains(candidate)) available.Add(candidate);
            if (available.Count == 0)
            {
                cell = default;
                return false;
            }
            int seed = StableSeeds.Derive(biome.Id, bucket.Room.Id, 0, "enemy-runtime/" + salt);
            cell = available[new DeterministicRandom(seed).Next(available.Count)];
            bucket.Occupied.Add(cell);
            return true;
        }

        void AddSpawn(RoomBucket bucket, string mob, int column, int row, EnemySurface surface, bool elite,
            int minDifficulty, int maxDifficulty, string source, string? rule, string? group, string? companionOf,
            int minCombatRoomsBefore, int? maxCombatRoomsBefore)
        {
            bucket.Spawns.Add(new RuntimeSpawn(mob, column, row, surface, elite, minDifficulty, maxDifficulty,
                source, rule, group, companionOf, minCombatRoomsBefore, maxCombatRoomsBefore));
        }

        for (int index = 0; index < biome.EnemyPlacements.Count; index++)
        {
            var placement = biome.EnemyPlacements[index];
            if (!CanRuntimeSpawn(placement.Mob, out var info))
            {
                notes.Add($"explicit placement '{placement.Mob}@{placement.Room}' is not runtime-wired (mob unavailable or external provider is NativeWired=false)");
                continue;
            }
            if (!RangeValid(placement.MinDifficulty, placement.MaxDifficulty)) continue;
            var surface = EffectiveSurface(placement.Surface, info);
            int min = placement.MinDifficulty, max = placement.MaxDifficulty ?? 5;
            var targets = EnemyTargets.ExpandName(placement.Room, resolved.Rooms, resolved.RoomByName);
            targets.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
            bool wired = false;
            foreach (var target in targets)
            {
                if (!EnemyPlacementGeometry.ValidateExplicitCell(target, placement.Column, placement.Row, surface, out _)) continue;
                if (EnemyPlacementGeometry.InExcluded(placement.Column, placement.Row, EnemyTargets.ExcludedFor(target, biome.ExcludedEnemyRegions))) continue;
                var bucket = Bucket(target);
                var cell = new GridCell(placement.Column, placement.Row);
                if (!bucket.Occupied.Add(cell)) continue;
                AddSpawn(bucket, placement.Mob, cell.Column, cell.Row, surface, placement.Elite,
                    min, max, "explicit", null, null, null, 0, null);
                wired = true;
            }
            if (wired)
            {
                wiredExplicit.Add(index);
                sections.Add("explicitPlacements");
            }
            else notes.Add($"explicit placement '{placement.Mob}@{placement.Room}' has no valid runtime variant/cell");
        }

        for (int index = 0; index < biome.GuaranteedEncounters.Count; index++)
        {
            var rule = biome.GuaranteedEncounters[index];
            if (!CanRuntimeSpawn(rule.Mob, out var info))
            {
                notes.Add($"guaranteed encounter '{rule.Name}': mob '{rule.Mob}' is not runtime-wired");
                continue;
            }
            if (!RangeValid(rule.MinDifficulty, rule.MaxDifficulty)) continue;
            int count = Math.Max(0, rule.MinCount);
            if (count == 0)
            {
                notes.Add($"guaranteed encounter '{rule.Name}': MinCount 0 is planning-only");
                continue;
            }
            int maxCount = Math.Max(count, rule.MaxCount);
            var surface = EffectiveSurface(rule.Surface, info);
            var targets = EnemyTargets.ExpandTargets(biome, resolved.Rooms, resolved.RoomByName, rule.Rooms, rule.RoomPools, sortById: true);
            if (targets.Count == 0)
            {
                notes.Add($"guaranteed encounter '{rule.Name}': no resolved target room");
                continue;
            }
            string groupId = "guaranteed/" + rule.Name;
            int added = 0;
            foreach (var target in targets)
            {
                for (int slot = 0; slot < count; slot++)
                {
                    if (!TryPickCell(Bucket(target), surface, $"guaranteed:{rule.Name}:{slot}", out var cell)) continue;
                    AddSpawn(Bucket(target), rule.Mob, cell.Column, cell.Row, surface, rule.Elite,
                        rule.MinDifficulty, rule.MaxDifficulty ?? 5, "guaranteed", rule.Name, groupId, null, 0, null);
                    added++;
                }
            }
            if (added > 0)
            {
                wiredGuaranteed.Add(index);
                sections.Add("guaranteedEncounters");
                groups[groupId] = (count, maxCount);
            }
            else notes.Add($"guaranteed encounter '{rule.Name}': no valid {surface} cell in target rooms");
        }

        for (int index = 0; index < biome.RoomEnemyPools.Count; index++)
        {
            var rule = biome.RoomEnemyPools[index];
            var targets = EnemyTargets.ExpandTargets(biome, resolved.Rooms, resolved.RoomByName, rule.Rooms, rule.RoomPools, sortById: true);
            int population = Math.Max(0, rule.MinPopulation);
            if (population == 0)
            {
                notes.Add($"room enemy pool '{rule.Name}': MinPopulation 0 is optional/planning-only");
                continue;
            }
            if (targets.Count == 0)
            {
                notes.Add($"room enemy pool '{rule.Name}': no resolved target room");
                continue;
            }
            var eligible = new List<EligibleEntry>();
            foreach (var entry in rule.Entries ?? [])
            {
                if (entry is null || !double.IsFinite(entry.Weight) || entry.Weight <= 0) continue;
                if (!CanRuntimeSpawn(entry.Mob, out var info)) continue;
                int min = Math.Max(rule.MinDifficulty, entry.MinDifficulty);
                int max = Math.Min(rule.MaxDifficulty ?? 5, entry.MaxDifficulty ?? 5);
                if (min > max || min is < 0 or > 5 || max is < 0 or > 5) continue;
                eligible.Add(new EligibleEntry(entry, info!, min, max));
            }
            if (eligible.Count == 0)
            {
                notes.Add($"room enemy pool '{rule.Name}': no entry is runtime-wired/eligible");
                continue;
            }
            var weights = new double[eligible.Count];
            for (int i = 0; i < eligible.Count; i++) weights[i] = eligible[i].Entry.Weight;
            bool wired = false;
            foreach (var target in targets)
            {
                var bucket = Bucket(target);
                for (int slot = 0; slot < population; slot++)
                {
                    int rollSeed = StableSeeds.Derive(biome.Id, rule.Name, slot, "roomPool/" + target.Id);
                    int chosenIndex = EnemyPoolPlanner.SelectWeightedIndex(weights, new DeterministicRandom(rollSeed).NextDouble());
                    var chosen = eligible[chosenIndex];
                    var entry = chosen.Entry;
                    var surface = EffectiveSurface(entry.Surface, chosen.Info);
                    int? maxCombat = entry.MaxCombatRoomsBefore;
                    int minCombat = entry.MinCombatRoomsBefore;
                    if (!TryPickCell(bucket, surface, $"roomPool:{rule.Name}:{slot}:primary:{target.Id}", out var primary))
                    {
                        notes.Add($"room enemy pool '{rule.Name}' in '{target.Name}': no valid {surface} cell for '{entry.Mob}' at slot {slot}");
                        continue;
                    }
                    AddSpawn(bucket, entry.Mob, primary.Column, primary.Row, surface, entry.Elite,
                        chosen.MinDifficulty, chosen.MaxDifficulty, "roomPool", rule.Name, null, null, minCombat, maxCombat);
                    wired = true;
                    int packCount = 1;
                    if (entry.PackSize is { Length: 2 } pack && pack[0] >= 1 && pack[1] >= pack[0])
                    {
                        int packSeed = StableSeeds.Derive(biome.Id, rule.Name, slot, "pack/" + target.Id);
                        packCount = new DeterministicRandom(packSeed).Range(pack[0], pack[1]);
                    }
                    for (int k = 1; k < packCount; k++)
                    {
                        if (!TryPickCell(bucket, surface, $"roomPool:{rule.Name}:{slot}:pack:{k}:{target.Id}", out var extra))
                        {
                            notes.Add($"room enemy pool '{rule.Name}' in '{target.Name}': pack for '{entry.Mob}' truncated at {k}");
                            break;
                        }
                        AddSpawn(bucket, entry.Mob, extra.Column, extra.Row, surface, entry.Elite,
                            chosen.MinDifficulty, chosen.MaxDifficulty, "roomPool", rule.Name, null, null, minCombat, maxCombat);
                    }
                    if (entry.Companions is not { Count: > 0 }) continue;
                    for (int companionIndex = 0; companionIndex < entry.Companions.Count; companionIndex++)
                    {
                        var companion = entry.Companions[companionIndex];
                        if (companion is null || string.IsNullOrWhiteSpace(companion.Mob)) continue;
                        if (!CanRuntimeSpawn(companion.Mob, out var companionInfo))
                        {
                            notes.Add($"room enemy pool '{rule.Name}': companion '{companion.Mob}' is not runtime-wired");
                            continue;
                        }
                        int companionMin = Math.Max(0, companion.Min);
                        int companionMax = Math.Max(companionMin, companion.Max);
                        int companionSeed = StableSeeds.Derive(biome.Id, rule.Name, slot, $"companion/{companionIndex}/{target.Id}");
                        int total = new DeterministicRandom(companionSeed).Range(companionMin, companionMax);
                        var companionSurface = companionInfo?.Surface is { } cs && cs != EnemySurface.Any ? cs : surface;
                        for (int c = 0; c < total; c++)
                        {
                            if (!TryPickCell(bucket, companionSurface, $"roomPool:{rule.Name}:{slot}:companion:{companionIndex}:{c}:{target.Id}", out var companionCell))
                            {
                                notes.Add($"room enemy pool '{rule.Name}' in '{target.Name}': companion '{companion.Mob}' could not be placed");
                                break;
                            }
                            AddSpawn(bucket, companion.Mob, companionCell.Column, companionCell.Row, companionSurface, false,
                                chosen.MinDifficulty, chosen.MaxDifficulty, "roomPool", rule.Name, null, entry.Mob, minCombat, maxCombat);
                        }
                    }
                }
            }
            if (wired)
            {
                wiredRoomPools.Add(index);
                sections.Add("perRoomPools");
            }
        }

        for (int index = 0; index < biome.EnemySpawnRules.Count; index++)
        {
            var rule = biome.EnemySpawnRules[index];
            if (!CanRuntimeSpawn(rule.Mob, out var info))
            {
                notes.Add($"spawn rule '{rule.Name}': mob '{rule.Mob}' is not runtime-wired");
                continue;
            }
            if (!RangeValid(rule.MinDifficulty, rule.MaxDifficulty)) continue;
            int count = Math.Max(0, rule.MinCount);
            if (count == 0)
            {
                notes.Add($"spawn rule '{rule.Name}': MinCount 0 is optional/planning-only");
                continue;
            }
            int maxCount = Math.Max(count, rule.MaxCount);
            var surface = EffectiveSurface(rule.Surface, info);
            var targets = EnemyTargets.ExpandTargets(biome, resolved.Rooms, resolved.RoomByName, rule.Rooms, rule.RoomPools, sortById: true);
            if (targets.Count == 0)
            {
                notes.Add($"spawn rule '{rule.Name}': no resolved target room");
                continue;
            }
            string groupId = "spawnRule/" + rule.Name;
            int added = 0;
            foreach (var target in targets)
            {
                for (int slot = 0; slot < count; slot++)
                {
                    if (!TryPickCell(Bucket(target), surface, $"spawnRule:{rule.Name}:{slot}:{target.Id}", out var cell)) continue;
                    AddSpawn(Bucket(target), rule.Mob, cell.Column, cell.Row, surface, rule.Elite,
                        rule.MinDifficulty, rule.MaxDifficulty ?? 5, "spawnRule", rule.Name, groupId, null,
                        rule.MinCombatRoomsBefore, null);
                    added++;
                }
            }
            if (added > 0)
            {
                wiredSpawnRules.Add(index);
                sections.Add("spawnRules");
                groups[groupId] = (count, maxCount);
            }
            else notes.Add($"spawn rule '{rule.Name}': no valid {surface} cell in target rooms");
        }

        for (int index = 0; index < biome.EliteEncounters.Count; index++)
        {
            var rule = biome.EliteEncounters[index];
            if (!(rule.Chance >= 1.0))
            {
                if (rule.Chance > 0)
                    notes.Add($"elite encounter '{rule.Name}': Chance {rule.Chance.ToString("0.###", CultureInfo.InvariantCulture)} < 1 is probabilistic and remains planning-only");
                continue;
            }
            if (!CanRuntimeSpawn(rule.Mob, out var info))
            {
                notes.Add($"elite encounter '{rule.Name}': mob '{rule.Mob}' is not runtime-wired");
                continue;
            }
            if (!RangeValid(rule.MinDifficulty, rule.MaxDifficulty)) continue;
            int count = Math.Max(0, rule.MinCount);
            if (count == 0)
            {
                notes.Add($"elite encounter '{rule.Name}': MinCount 0 is optional/planning-only");
                continue;
            }
            int maxCount = Math.Max(count, rule.MaxCount);
            var surface = EffectiveSurface(rule.Surface, info);
            var targets = EnemyTargets.ExpandTargets(biome, resolved.Rooms, resolved.RoomByName, rule.Rooms, rule.RoomPools, sortById: true);
            if (targets.Count == 0)
            {
                notes.Add($"elite encounter '{rule.Name}': no resolved target room");
                continue;
            }
            string groupId = "elite/" + rule.Name;
            int added = 0;
            foreach (var target in targets)
            {
                for (int slot = 0; slot < count; slot++)
                {
                    if (!TryPickCell(Bucket(target), surface, $"elite:{rule.Name}:{slot}:{target.Id}", out var cell)) continue;
                    AddSpawn(Bucket(target), rule.Mob, cell.Column, cell.Row, surface, true,
                        rule.MinDifficulty, rule.MaxDifficulty ?? 5, "elite", rule.Name, groupId, null, 0, null);
                    added++;
                }
            }
            if (added > 0)
            {
                wiredElite.Add(index);
                sections.Add("eliteEncounters");
                groups[groupId] = (count, maxCount);
            }
            else notes.Add($"elite encounter '{rule.Name}': no valid {surface} cell in target rooms");
        }

        int instructionCount = buckets.Values.Sum(b => b.Spawns.Count);
        if (instructionCount == 0) return null;

        bool excludedHonored = biome.ExcludedEnemyRegions.Count > 0;
        var sectionsJson = new JsonObject
        {
            ["explicitPlacements"] = sections.Contains("explicitPlacements"),
            ["guaranteedEncounters"] = sections.Contains("guaranteedEncounters"),
            ["perRoomPools"] = sections.Contains("perRoomPools"),
            ["spawnRules"] = sections.Contains("spawnRules"),
            ["eliteEncounters"] = sections.Contains("eliteEncounters"),
            ["excludedRegions"] = excludedHonored,
        };
        var notesJson = new JsonArray();
        foreach (string note in notes) notesJson.Add(note);

        var groupsJson = new JsonObject();
        foreach (var pair in groups.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            groupsJson[pair.Key] = new JsonObject
            {
                ["min"] = pair.Value.Min,
                ["max"] = pair.Value.Max,
            };
        }

        var roomsJson = new JsonObject();
        foreach (var pair in buckets.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (pair.Value.Spawns.Count == 0) continue;
            var spawnsJson = new JsonArray();
            int ordinal = 0;
            foreach (var spawn in pair.Value.Spawns)
            {
                var obj = new JsonObject
                {
                    ["id"] = pair.Key + "#" + ordinal.ToString(CultureInfo.InvariantCulture),
                    ["mob"] = spawn.Mob,
                    ["column"] = spawn.Column,
                    ["row"] = spawn.Row,
                    ["elite"] = spawn.Elite,
                    ["minDifficulty"] = spawn.MinDifficulty,
                    ["maxDifficulty"] = spawn.MaxDifficulty,
                    ["source"] = spawn.Source,
                    ["surface"] = spawn.Surface.ToString(),
                };
                if (spawn.Rule is not null) obj["rule"] = spawn.Rule;
                if (spawn.Group is not null) obj["group"] = spawn.Group;
                if (spawn.CompanionOf is not null) obj["companionOf"] = spawn.CompanionOf;
                if (spawn.MinCombatRoomsBefore > 0) obj["minCombatRoomsBefore"] = spawn.MinCombatRoomsBefore;
                if (spawn.MaxCombatRoomsBefore is { } maxCombat) obj["maxCombatRoomsBefore"] = maxCombat;
                spawnsJson.Add(obj);
                ordinal++;
            }
            roomsJson[pair.Key] = new JsonObject
            {
                ["name"] = pair.Value.Room.Name,
                ["spawns"] = spawnsJson,
            };
        }

        var root = new JsonObject
        {
            ["schema"] = SchemaName,
            ["level"] = biome.Id,
            ["stability"] = "deterministic: same biome/config produces identical runtime spawn instructions",
            ["difficultyModel"] = "minDifficulty/maxDifficulty filter runtime spawns by level.game.user.br_getDifficulty(); Mob.create receives map.mobDmgTier/map.mobLifeTier",
            ["sections"] = sectionsJson,
            ["notes"] = notesJson,
            ["groups"] = groupsJson,
            ["rooms"] = roomsJson,
        };
        string json = root.ToJsonString(JsonOptions).Replace("\r\n", "\n") + "\n";
        return new EnemyRuntimePlanResult(json, instructionCount, buckets.Count(b => b.Value.Spawns.Count > 0),
            sections, wiredExplicit, wiredGuaranteed, wiredRoomPools, wiredSpawnRules, wiredElite, notes);
    }
}
