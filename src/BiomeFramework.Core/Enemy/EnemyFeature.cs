using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

internal static class EnemyCatalogSupport
{
    public static EnemyCatalogFile? TryLoad(Biome biome, string projectRoot, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(biome.EnemyCatalog)) return null;
        if (!PathRules.TryResolveFile(projectRoot, biome.EnemyCatalog, out string relative, out string full, out string pathError))
        {
            error = $"Enemy catalog path '{biome.EnemyCatalog}' is not allowed: {pathError}.";
            return null;
        }
        if (!File.Exists(full))
        {
            error = $"Enemy catalog file '{relative}' was not found under the project root.";
            return null;
        }
        try
        {
            string json = File.ReadAllText(full);
            if (!EnemyCatalogLoader.TryParse(json, out var catalog, out string parseError) || catalog is null)
            {
                error = $"Enemy catalog '{relative}': {parseError}.";
                return null;
            }
            return catalog;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Enemy catalog '{relative}' could not be read: {ex.Message}";
            return null;
        }
    }
}

internal sealed class EnemyBiomeFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public string Name => "enemies";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (!biome.HasExpandedEnemyConfig) return;
        var report = context.Report;
        var catalog = EnemyCatalogSupport.TryLoad(biome, context.ProjectRoot, out string? catalogError);
        if (catalogError is not null)
            report.Error(Bf.InvalidEnemyReference, "enemy:catalog", catalogError);
        var knownRoomNames = EnemyTargets.KnownNames(biome);
        var poolNames = new HashSet<string>(biome.Pools.Select(p => p.Name), StringComparer.Ordinal);
        var resolvedRooms = context.RoomByName;
        var resolvedRoomList = context.Rooms;
        var allTargetRooms = EnemyTargets.ExpandTargets(biome, resolvedRoomList, resolvedRooms, null, null);

        ResolvedEnemyType? CheckMob(string mob, string path, bool nativeRow)
        {
            if (string.IsNullOrWhiteSpace(mob))
            {
                report.Error(Bf.InvalidRule, path, "Enemy mob name is empty.");
                return null;
            }
            if (!PathRules.IsIdentifier(mob, 1, 64, allowDot: true, allowHyphen: true))
            {
                report.Error(Bf.InvalidRule, path, $"Enemy mob name '{mob}' is not a valid identifier.");
                return null;
            }
            var info = EnemyTypeResolver.Resolve(mob, catalog);
            if (info is null)
            {
                report.Error(Bf.InvalidEnemyReference, path,
                    string.IsNullOrWhiteSpace(biome.EnemyCatalog)
                        ? $"Enemy '{mob}' is not registered by an enemy extension provider and no biome.EnemyCatalog is supplied."
                        : $"Enemy '{mob}' is not present in the supplied enemy catalog or a registered enemy extension provider.");
                return null;
            }
            if (!info.Active)
                report.Error(Bf.InactiveOrDlcEnemy, path, $"Enemy '{mob}' is marked inactive and cannot be selected.");
            if (info.Dlc)
                report.Error(Bf.InactiveOrDlcEnemy, path, $"Enemy '{mob}' is marked as DLC and is not available to every player.");
            if (nativeRow && info.External && !info.NativeWired)
                report.Error(Bf.ExternalEnemyConflict, path,
                    $"External enemy '{mob}' from provider '{info.Provider}' is planning-only (NativeWired=false); set the pool NativeMobs=false or register the provider type as NativeWired=true.");
            return info;
        }

        void CheckDifficultyRange(int min, int? max, string path, string what)
        {
            if (min is < 0 or > 5)
                report.Error(Bf.InvalidDifficulty, path, $"{what} minDifficulty must be between 0 and 5 (got {min}).");
            if (max is { } m && (m is < 0 or > 5 || m < min))
                report.Error(Bf.InvalidDifficulty, path, $"{what} maxDifficulty must be between 0 and 5 and at least minDifficulty (got {m}).");
        }

        void CheckArrayRooms(string[]? rooms, string[]? roomPools, string path, bool requireTarget = false)
        {
            if (requireTarget && (rooms is null || rooms.Length == 0) && (roomPools is null || roomPools.Length == 0))
            {
                report.Error(Bf.UnknownRoomReference, path, "Rule must name at least one room or room pool.");
                return;
            }
            if (rooms is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string room in rooms)
                {
                    if (!knownRoomNames.Contains(room))
                        report.Error(Bf.UnknownRoomReference, path, $"Rule refers to room '{room}', which is not defined.");
                    else if (!seen.Add(room))
                        report.Error(Bf.DuplicateEntry, path, $"Rule lists room '{room}' more than once.");
                }
            }
            if (roomPools is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string pool in roomPools)
                {
                    if (!poolNames.Contains(pool))
                        report.Error(Bf.UnknownRoomPoolReference, path, $"Rule refers to room pool '{pool}', which is not defined.");
                    else if (!seen.Add(pool))
                        report.Error(Bf.DuplicateEntry, path, $"Rule lists room pool '{pool}' more than once.");
                }
            }
        }

        List<ResolvedRoom> DeclaredTargets(string[]? rooms, string[]? roomPools) =>
            EnemyTargets.ExpandTargets(biome, resolvedRoomList, resolvedRooms, rooms, roomPools);

        int CellCountOnSurface(IEnumerable<ResolvedRoom> targetRooms, EnemySurface surface)
        {
            int total = 0;
            foreach (var room in targetRooms)
                total += EnemyPlacementGeometry.Cells(room, surface, EnemyTargets.ExcludedFor(room, biome.ExcludedEnemyRegions)).Count;
            return total;
        }

        bool HasPossibleWayPosition(string[]? targetRooms, string[]? targetPools, int minBefore, int? maxBefore)
        {
            if (biome.Ways.Count == 0) return true;
            bool hasRooms = targetRooms is { Length: > 0 };
            bool hasPools = targetPools is { Length: > 0 };
            HashSet<string>? logicalTargets = hasRooms
                ? new HashSet<string>(targetRooms!.Select(r => EnemyTargets.LogicalName(biome, r)), StringComparer.Ordinal)
                : null;
            foreach (var way in biome.Ways)
            {
                for (int pos = 0; pos < way.Length; pos++)
                {
                    if (pos < minBefore) continue;
                    if (maxBefore is { } max && pos > max) continue;
                    var pool = biome.Pools.FirstOrDefault(p => string.Equals(p.Name, way[pos], StringComparison.Ordinal));
                    if (pool is null) continue;
                    foreach (string room in pool.Rooms)
                    {
                        if (!resolvedRooms.ContainsKey(room)) continue;
                        if (!hasRooms && !hasPools) return true;
                        if (hasRooms && logicalTargets!.Contains(room)) return true;
                        if (hasPools && targetPools!.Contains(pool.Name, StringComparer.Ordinal)) return true;
                    }
                }
            }
            return false;
        }

        void CheckEntry(EnemyPoolEntry? entry, string path, int poolMinDiff, int? poolMaxDiff, bool nativeRow)
        {
            if (entry is null)
            {
                report.Error(Bf.InvalidRule, path, "Pool contains a null enemy entry.");
                return;
            }
            CheckMob(entry.Mob, path, nativeRow);
            if (!double.IsFinite(entry.Weight) || entry.Weight <= 0 || entry.Weight > 100)
                report.Error(Bf.InvalidWeight, path, "Enemy weight must be greater than 0 and at most 100 (it is also written as native quantityFactor when mapped).");
            CheckDifficultyRange(entry.MinDifficulty, entry.MaxDifficulty, path, "Enemy entry");
            int effectiveMin = Math.Max(poolMinDiff, entry.MinDifficulty);
            int effectiveMax = poolMaxDiff is null ? entry.MaxDifficulty ?? 5
                : entry.MaxDifficulty is null ? poolMaxDiff.Value : Math.Min(poolMaxDiff.Value, entry.MaxDifficulty.Value);
            if (poolMinDiff is >= 0 and <= 5 && (poolMaxDiff is null || poolMaxDiff is >= 0 and <= 5) &&
                entry.MinDifficulty is >= 0 and <= 5 && (entry.MaxDifficulty is null || entry.MaxDifficulty is >= 0 and <= 5 && entry.MaxDifficulty >= entry.MinDifficulty) &&
                effectiveMin > effectiveMax)
                report.Error(Bf.InvalidDifficulty, path, $"Enemy entry difficulty range is empty inside the pool range (effective min {effectiveMin} > max {effectiveMax}).");
            if (entry.MinCombatRoomsBefore is < 0 or > 32)
                report.Error(Bf.InvalidBounds, path, "minCombatRoomsBefore must be between 0 and 32.");
            if (entry.MaxCombatRoomsBefore is { } maxRooms && (maxRooms < entry.MinCombatRoomsBefore || maxRooms > 64))
                report.Error(Bf.InvalidBounds, path, "maxCombatRoomsBefore must be at least minCombatRoomsBefore and at most 64.");
            if (entry.PackSize is { } pack && (pack.Length != 2 || pack[0] < 1 || pack[1] < pack[0] || pack[1] > 20))
                report.Error(Bf.InvalidPackOrCompanion, path, "packSize must be [least, most] with 1 <= least <= most <= 20.");
            if (!Enum.IsDefined(typeof(EnemySurface), entry.Surface))
                report.Error(Bf.InvalidSurface, path, $"Unknown spawn surface value '{entry.Surface}'.");
            if (entry.Companions is not null)
            {
                foreach (var companion in entry.Companions)
                {
                    if (companion is null)
                    {
                        report.Error(Bf.InvalidPackOrCompanion, path, "Companion entry is null.");
                        continue;
                    }
                    CheckMob(companion.Mob, path + "/companion", nativeRow);
                    if (companion.Min < 0 || companion.Max < companion.Min || companion.Max > 20)
                        report.Error(Bf.InvalidPackOrCompanion, path, $"Companion '{companion.Mob}' numbers must satisfy 0 <= min <= max <= 20.");
                }
            }
            var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
            if (entry.Elite && info is not null && !info.EliteCapable)
                report.Error(Bf.ExternalEnemyConflict, path, $"Enemy '{entry.Mob}' is not elite-capable according to its registered provider.");
        }

        var poolRuleNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pool in biome.EnemyPools)
        {
            string label = string.IsNullOrWhiteSpace(pool.Name) ? "<unnamed>" : pool.Name;
            string path = "enemy:pool/" + label;
            if (string.IsNullOrWhiteSpace(pool.Name) || !PathRules.IsIdentifier(pool.Name, 1, 48, allowDot: true, allowHyphen: true))
                report.Error(Bf.InvalidRule, path, "Enemy pool name must be a valid identifier (1-48 letters, digits, '_', '.', '-').");
            else if (!poolRuleNames.Add(pool.Name))
                report.Error(Bf.DuplicateEnemyRule, path, $"Enemy pool name '{pool.Name}' is defined more than once.");
            var entries = pool.Entries ?? [];
            if (entries.Count == 0)
                report.Error(Bf.InvalidRule, path, "Enemy pool has no entries.");
            if (pool.MinPopulation is < 0 or > 64)
                report.Error(Bf.InvalidBounds, path, "MinPopulation must be between 0 and 64.");
            if (pool.MaxPopulation is < 0 or > 64 || pool.MaxPopulation < pool.MinPopulation)
                report.Error(Bf.InvalidBounds, path, "MaxPopulation must be at least MinPopulation and at most 64.");
            CheckDifficultyRange(pool.MinDifficulty, pool.MaxDifficulty, path, "Enemy pool");
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                CheckEntry(entry, $"{path}/{entry?.Mob ?? "null"}[{i}]", pool.MinDifficulty, pool.MaxDifficulty, pool.NativeMobs);
            }
            ValidatePoolPlacement(pool, entries, path, CellCountOnSurface);
        }

        void ValidatePoolPlacement(EnemyPoolRule pool, IReadOnlyList<EnemyPoolEntry> entries, string path, Func<IEnumerable<ResolvedRoom>, EnemySurface, int> cellCount)
        {
            if (entries.Count == 0) return;
            bool anyOptionalWarning = false;
            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                if (!EnemyPoolPlanner.DifficultyMatches(difficulty, pool.MinDifficulty, pool.MaxDifficulty)) continue;
                var eligible = entries.Where(e => e is not null && EnemyPoolPlanner.DifficultyMatches(difficulty, e.MinDifficulty, e.MaxDifficulty)).ToList();
                if (eligible.Count == 0)
                {
                    if (pool.MinPopulation > 0)
                        report.Error(Bf.InvalidDifficulty, path, $"Pool has no enemy eligible at difficulty {difficulty} but MinPopulation is {pool.MinPopulation}.");
                    continue;
                }
                int maxCells = 0;
                var feasible = eligible.Where(e => HasPossibleWayPosition(null, null, e.MinCombatRoomsBefore, e.MaxCombatRoomsBefore)).ToList();
                foreach (var entry in feasible)
                {
                    var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
                    var surface = entry.Surface != EnemySurface.Any ? entry.Surface : info?.Surface ?? EnemySurface.Any;
                    maxCells = Math.Max(maxCells, cellCount(allTargetRooms, surface));
                }
                if (pool.MinPopulation > 0 && (feasible.Count == 0 || maxCells < pool.MinPopulation))
                {
                    report.Error(Bf.ImpossibleMandatorySpawn, path,
                        $"Pool requires at least {pool.MinPopulation} spawn(s) at difficulty {difficulty} but only {maxCells} valid spawn cell(s) remain after surface, combat-room position and exclusion constraints.");
                }
                else if (pool.MinPopulation == 0 && maxCells == 0 && pool.MaxPopulation > 0)
                {
                    anyOptionalWarning = true;
                }
            }
            if (anyOptionalWarning)
                report.Warning(Bf.OptionalSpawnUnavailable, path, "Pool is optional (MinPopulation is 0) and has no valid spawn cells for at least one active difficulty; it will place nothing there.");
        }

        var roomPoolNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in biome.RoomEnemyPools)
        {
            string label = string.IsNullOrWhiteSpace(rule.Name) ? "<unnamed>" : rule.Name;
            string path = "enemy:roomPool/" + label;
            if (string.IsNullOrWhiteSpace(rule.Name) || !PathRules.IsIdentifier(rule.Name, 1, 48, allowDot: true, allowHyphen: true))
                report.Error(Bf.InvalidRule, path, "Room enemy pool name must be a valid identifier.");
            else if (poolRuleNames.Contains(rule.Name) || !roomPoolNames.Add(rule.Name))
                report.Error(Bf.DuplicateEnemyRule, path, $"Enemy pool name '{rule.Name}' is defined more than once.");
            var entries = rule.Entries ?? [];
            if (entries.Count == 0)
                report.Error(Bf.InvalidRule, path, "Room enemy pool has no entries.");
            if (rule.MinPopulation is < 0 or > 64)
                report.Error(Bf.InvalidBounds, path, "MinPopulation must be between 0 and 64.");
            if (rule.MaxPopulation is < 0 or > 64 || rule.MaxPopulation < rule.MinPopulation)
                report.Error(Bf.InvalidBounds, path, "MaxPopulation must be at least MinPopulation and at most 64.");
            CheckDifficultyRange(rule.MinDifficulty, rule.MaxDifficulty, path, "Room enemy pool");
            CheckArrayRooms(rule.Rooms, rule.RoomPools, path, requireTarget: true);
            for (int i = 0; i < entries.Count; i++)
                CheckEntry(entries[i], $"{path}/{entries[i]?.Mob ?? "null"}[{i}]", rule.MinDifficulty, rule.MaxDifficulty, nativeRow: false);
            var targets = DeclaredTargets(rule.Rooms, rule.RoomPools);
            for (int difficulty = 0; difficulty <= 5; difficulty++)
            {
                if (!EnemyPoolPlanner.DifficultyMatches(difficulty, rule.MinDifficulty, rule.MaxDifficulty)) continue;
                var eligible = entries.Where(e => e is not null && EnemyPoolPlanner.DifficultyMatches(difficulty, e.MinDifficulty, e.MaxDifficulty)).ToList();
                if (eligible.Count == 0)
                {
                    if (rule.MinPopulation > 0)
                        report.Error(Bf.InvalidDifficulty, path, $"Room pool has no enemy eligible at difficulty {difficulty} but MinPopulation is {rule.MinPopulation}.");
                    continue;
                }
                bool warned = false;
                foreach (var targetRoom in targets)
                {
                    string roomName = targetRoom.Name;
                    int maxCells = 0;
                    var feasible = eligible.Where(e => HasPossibleWayPosition([EnemyTargets.WayRoomName(targetRoom)], null, e.MinCombatRoomsBefore, e.MaxCombatRoomsBefore)).ToList();
                    foreach (var entry in feasible)
                    {
                        var info = EnemyTypeResolver.Resolve(entry.Mob, catalog);
                        var surface = entry.Surface != EnemySurface.Any ? entry.Surface : info?.Surface ?? EnemySurface.Any;
                        maxCells = Math.Max(maxCells, CellCountOnSurface([targetRoom], surface));
                    }
                    if (rule.MinPopulation > 0 && (feasible.Count == 0 || maxCells < rule.MinPopulation))
                        report.Error(Bf.ImpossibleMandatorySpawn, path,
                            $"Room pool requires at least {rule.MinPopulation} spawn(s) in room '{roomName}' at difficulty {difficulty} but only {maxCells} valid cell(s) remain after surface, position and exclusion constraints.");
                    else if (rule.MinPopulation == 0 && maxCells == 0 && rule.MaxPopulation > 0 && !warned)
                    {
                        warned = true;
                        report.Warning(Bf.OptionalSpawnUnavailable, path, $"Room pool is optional and has no valid spawn cells in room '{roomName}' at difficulty {difficulty}.");
                    }
                }
            }
        }

        var placementCells = new HashSet<(string Room, int X, int Y)>();
        var expandedPlacementCells = new HashSet<(string RoomId, int X, int Y)>();
        foreach (var placement in biome.EnemyPlacements)
        {
            string path = $"enemy:placement/{placement.Mob}@{placement.Room}";
            var info = CheckMob(placement.Mob, path, nativeRow: false);
            if (!knownRoomNames.Contains(placement.Room))
            {
                report.Error(Bf.UnknownRoomReference, path, $"Placement refers to room '{placement.Room}', which is not defined.");
                continue;
            }
            CheckDifficultyRange(placement.MinDifficulty, placement.MaxDifficulty, path, "Placement");
            if (!Enum.IsDefined(typeof(EnemySurface), placement.Surface))
                report.Error(Bf.InvalidSurface, path, $"Unknown spawn surface value '{placement.Surface}'.");
            if (placement.Elite && info is not null && !info.EliteCapable)
                report.Error(Bf.ExternalEnemyConflict, path, $"Enemy '{placement.Mob}' is not elite-capable.");
            bool exactDuplicate = !placementCells.Add((placement.Room, placement.Column, placement.Row));
            if (exactDuplicate)
                report.Error(Bf.DuplicateEntry, path, $"Another explicit placement already targets room '{placement.Room}' cell ({placement.Column},{placement.Row}).");
            var targets = EnemyTargets.ExpandName(placement.Room, resolvedRoomList, resolvedRooms);
            if (!exactDuplicate)
            {
                foreach (var target in targets)
                {
                    if (!expandedPlacementCells.Add((target.Id, placement.Column, placement.Row)))
                        report.Error(Bf.DuplicateEntry, path, $"Another explicit placement already targets resolved room '{target.Id}' cell ({placement.Column},{placement.Row}).");
                }
            }
            if (targets.Count > 0)
            {
                var surface = placement.Surface != EnemySurface.Any ? placement.Surface : info?.Surface ?? EnemySurface.Any;
                if (targets.Count == 1)
                {
                    var room = targets[0];
                    if (!EnemyPlacementGeometry.ValidateExplicitCell(room, placement.Column, placement.Row, surface, out string? cellError))
                        report.Error(Bf.InvalidPlacement, path, "Explicit placement is invalid: " + cellError + ".");
                    var roomExclusions = EnemyTargets.ExcludedFor(room, biome.ExcludedEnemyRegions);
                    if (EnemyPlacementGeometry.InExcluded(placement.Column, placement.Row, roomExclusions))
                        report.Error(Bf.InvalidPlacement, path, $"Explicit placement ({placement.Column},{placement.Row}) lies inside an excluded enemy spawn region.");
                }
                else
                {
                    bool anyValid = false, anyCellValid = false;
                    string? firstError = null;
                    foreach (var room in targets)
                    {
                        bool cellOk = EnemyPlacementGeometry.ValidateExplicitCell(room, placement.Column, placement.Row, surface, out string? cellError);
                        if (!cellOk) { firstError ??= cellError; continue; }
                        anyCellValid = true;
                        var roomExclusions = EnemyTargets.ExcludedFor(room, biome.ExcludedEnemyRegions);
                        if (!EnemyPlacementGeometry.InExcluded(placement.Column, placement.Row, roomExclusions)) { anyValid = true; break; }
                        firstError ??= "lies inside an excluded enemy spawn region";
                    }
                    if (!anyValid)
                    {
                        string reason = anyCellValid ? "lies inside an excluded enemy spawn region in every variant" : firstError ?? "no variant accepts the cell";
                        report.Error(Bf.InvalidPlacement, path,
                            $"Explicit placement is invalid in every variant of generated room '{placement.Room}': {reason}.");
                    }
                }
            }
        }

        var namedRules = new HashSet<string>(StringComparer.Ordinal);
        void CheckRuleName(string? name, string path)
        {
            if (string.IsNullOrWhiteSpace(name) || !PathRules.IsIdentifier(name, 1, 48, allowDot: true, allowHyphen: true))
                report.Error(Bf.InvalidRule, path, "Enemy rule name must be a valid identifier (1-48 letters, digits, '_', '.', '-').");
            else if (!namedRules.Add(name))
                report.Error(Bf.DuplicateEnemyRule, path, $"Enemy rule name '{name}' is defined more than once.");
        }

        foreach (var rule in biome.EnemySpawnRules)
        {
            string label = string.IsNullOrWhiteSpace(rule.Name) ? "<unnamed>" : rule.Name;
            string path = "enemy:spawnRule/" + label;
            CheckRuleName(rule.Name, path);
            var info = CheckMob(rule.Mob, path, nativeRow: false);
            if (rule.MinCount is < 0 or > 64)
                report.Error(Bf.InvalidBounds, path, "MinCount must be between 0 and 64.");
            if (rule.MaxCount is < 0 or > 64 || rule.MaxCount < rule.MinCount)
                report.Error(Bf.InvalidBounds, path, "MaxCount must be at least MinCount and at most 64.");
            CheckDifficultyRange(rule.MinDifficulty, rule.MaxDifficulty, path, "Spawn rule");
            CheckArrayRooms(rule.Rooms, rule.RoomPools, path);
            if (!Enum.IsDefined(typeof(EnemySurface), rule.Surface))
                report.Error(Bf.InvalidSurface, path, $"Unknown spawn surface value '{rule.Surface}'.");
            if (rule.MinCombatRoomsBefore is < 0 or > 32)
                report.Error(Bf.InvalidBounds, path, "minCombatRoomsBefore must be between 0 and 32.");
            if (rule.Elite && info is not null && !info.EliteCapable)
                report.Error(Bf.ExternalEnemyConflict, path, $"Enemy '{rule.Mob}' is not elite-capable.");
            var targets = DeclaredTargets(rule.Rooms, rule.RoomPools);
            var surface = rule.Surface != EnemySurface.Any ? rule.Surface : info?.Surface ?? EnemySurface.Any;
            int cells = CellCountOnSurface(targets, surface);
            bool positionImpossible = !HasPossibleWayPosition(rule.Rooms, rule.RoomPools, rule.MinCombatRoomsBefore, null);
            bool activeAny = Enumerable.Range(0, 6).Any(d => EnemyPoolPlanner.DifficultyMatches(d, rule.MinDifficulty, rule.MaxDifficulty));
            if (activeAny && (cells == 0 || positionImpossible))
            {
                string why = positionImpossible ? $"minCombatRoomsBefore {rule.MinCombatRoomsBefore} exceeds every way length or available target room position" : $"no valid {surface} spawn cell remains in target rooms";
                if (rule.MinCount > 0)
                    report.Error(Bf.ImpossibleMandatorySpawn, path, $"Spawn rule requires at least {rule.MinCount} spawn(s) but {why}.");
                else if (rule.MaxCount > 0)
                    report.Warning(Bf.OptionalSpawnUnavailable, path, $"Optional spawn rule has no possible placement: {why}.");
            }
            else if (activeAny && cells < rule.MinCount)
                report.Error(Bf.ImpossibleMandatorySpawn, path, $"Spawn rule requires at least {rule.MinCount} spawn(s) but only {cells} valid {surface} cell(s) exist in target rooms.");
        }

        foreach (var rule in biome.EliteEncounters)
        {
            string label = string.IsNullOrWhiteSpace(rule.Name) ? "<unnamed>" : rule.Name;
            string path = "enemy:elite/" + label;
            CheckRuleName(rule.Name, path);
            var info = CheckMob(rule.Mob, path, nativeRow: false);
            if (rule.MinCount is < 0 or > 64)
                report.Error(Bf.InvalidBounds, path, "MinCount must be between 0 and 64.");
            if (rule.MaxCount is < 0 or > 64 || rule.MaxCount < rule.MinCount)
                report.Error(Bf.InvalidBounds, path, "MaxCount must be at least MinCount and at most 64.");
            if (!double.IsFinite(rule.Chance) || rule.Chance < 0 || rule.Chance > 1)
                report.Error(Bf.InvalidBounds, path, "Chance must be a finite number between 0 and 1.");
            CheckDifficultyRange(rule.MinDifficulty, rule.MaxDifficulty, path, "Elite encounter");
            CheckArrayRooms(rule.Rooms, rule.RoomPools, path);
            if (!Enum.IsDefined(typeof(EnemySurface), rule.Surface))
                report.Error(Bf.InvalidSurface, path, $"Unknown spawn surface value '{rule.Surface}'.");
            if (info is not null && !info.EliteCapable)
                report.Error(Bf.ExternalEnemyConflict, path, $"Enemy '{rule.Mob}' is not elite-capable.");
            var targets = DeclaredTargets(rule.Rooms, rule.RoomPools);
            var surface = rule.Surface != EnemySurface.Any ? rule.Surface : info?.Surface ?? EnemySurface.Any;
            int cells = CellCountOnSurface(targets, surface);
            bool activeAny = Enumerable.Range(0, 6).Any(d => EnemyPoolPlanner.DifficultyMatches(d, rule.MinDifficulty, rule.MaxDifficulty));
            if (!activeAny) continue;
            bool mandatory = rule.Chance >= 1 && rule.MinCount > 0;
            if (mandatory && cells < rule.MinCount)
                report.Error(Bf.ImpossibleMandatorySpawn, path,
                    $"Elite encounter is guaranteed (Chance=1, MinCount={rule.MinCount}) but only {cells} valid {surface} cell(s) exist in target rooms.");
            else if (!mandatory && rule.Chance > 0 && rule.MaxCount > 0 && cells == 0)
                report.Warning(Bf.OptionalSpawnUnavailable, path, $"Optional elite encounter has no valid {surface} spawn cell in target rooms.");
        }

        foreach (var rule in biome.GuaranteedEncounters)
        {
            string label = string.IsNullOrWhiteSpace(rule.Name) ? "<unnamed>" : rule.Name;
            string path = "enemy:guaranteed/" + label;
            CheckRuleName(rule.Name, path);
            var info = CheckMob(rule.Mob, path, nativeRow: false);
            if (rule.MinCount is < 1 or > 64)
                report.Error(Bf.InvalidBounds, path, "Guaranteed encounter MinCount must be between 1 and 64.");
            if (rule.MaxCount is < 0 or > 64 || rule.MaxCount < rule.MinCount)
                report.Error(Bf.InvalidBounds, path, "Guaranteed encounter MaxCount must be at least MinCount and at most 64.");
            CheckDifficultyRange(rule.MinDifficulty, rule.MaxDifficulty, path, "Guaranteed encounter");
            CheckArrayRooms(rule.Rooms, rule.RoomPools, path);
            if (!Enum.IsDefined(typeof(EnemySurface), rule.Surface))
                report.Error(Bf.InvalidSurface, path, $"Unknown spawn surface value '{rule.Surface}'.");
            if (rule.Elite && info is not null && !info.EliteCapable)
                report.Error(Bf.ExternalEnemyConflict, path, $"Enemy '{rule.Mob}' is not elite-capable.");
            var targets = DeclaredTargets(rule.Rooms, rule.RoomPools);
            var surface = rule.Surface != EnemySurface.Any ? rule.Surface : info?.Surface ?? EnemySurface.Any;
            int cells = CellCountOnSurface(targets, surface);
            bool activeAny = Enumerable.Range(0, 6).Any(d => EnemyPoolPlanner.DifficultyMatches(d, rule.MinDifficulty, rule.MaxDifficulty));
            if (activeAny && rule.MinCount >= 1 && cells < rule.MinCount)
                report.Error(Bf.ImpossibleMandatorySpawn, path,
                    $"Guaranteed encounter requires {rule.MinCount} spawn(s) but only {cells} valid {surface} cell(s) exist in target rooms.");
        }

        foreach (var region in biome.ExcludedEnemyRegions)
        {
            string path = $"enemy:exclude/{region.Room}@{region.X},{region.Y}";
            if (!knownRoomNames.Contains(region.Room))
            {
                report.Error(Bf.UnknownRoomReference, path, $"Excluded spawn region refers to room '{region.Room}', which is not defined.");
                continue;
            }
            if (region.Width < 1 || region.Height < 1)
                report.Error(Bf.InvalidExcludedRegion, path, "Excluded spawn region width and height must be at least 1 cell.");
            if (region.X < 0 || region.Y < 0)
                report.Error(Bf.InvalidExcludedRegion, path, "Excluded spawn region origin must be non-negative.");
            foreach (var room in EnemyTargets.ExpandName(region.Room, resolvedRoomList, resolvedRooms))
            {
                if (region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 ||
                    region.X + region.Width > room.Width || region.Y + region.Height > room.Height)
                {
                    report.Error(Bf.InvalidExcludedRegion, path,
                        $"Excluded spawn region ({region.X},{region.Y}) {region.Width}x{region.Height} is outside room '{room.Name}' ({room.Width} x {room.Height} cells).");
                    break;
                }
            }
            if (region.Reason is { Length: > 160 } || (region.Reason is not null && region.Reason.Any(char.IsControl)))
                report.Error(Bf.InvalidExcludedRegion, path, "Excluded spawn region reason must be at most 160 printable characters.");
        }

        var compositionNames = new HashSet<string>(StringComparer.Ordinal);
        var compositionPools = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in biome.EnemyCompositions)
        {
            string label = string.IsNullOrWhiteSpace(rule.Name) ? "<unnamed>" : rule.Name;
            string path = "enemy:composition/" + label;
            if (string.IsNullOrWhiteSpace(rule.Name) || !PathRules.IsIdentifier(rule.Name, 1, 48, allowDot: true, allowHyphen: true))
                report.Error(Bf.InvalidComposition, path, "Composition name must be a valid identifier.");
            else if (!compositionNames.Add(rule.Name))
                report.Error(Bf.DuplicateEnemyRule, path, $"Composition name '{rule.Name}' is defined more than once.");
            EnemyPoolRule? pool = null;
            if (string.IsNullOrWhiteSpace(rule.Pool))
                report.Error(Bf.InvalidComposition, path, "Composition rule must name an EnemyPoolRule via Pool.");
            else
            {
                pool = biome.EnemyPools.FirstOrDefault(p => string.Equals(p.Name, rule.Pool, StringComparison.Ordinal));
                if (pool is null)
                    report.Error(Bf.InvalidComposition, path, $"Composition rule refers to pool '{rule.Pool}', which is not a biome EnemyPoolRule.");
                else if (!compositionPools.Add(rule.Pool))
                    report.Error(Bf.InvalidComposition, path, $"Pool '{rule.Pool}' already has a composition rule.");
            }
            var members = rule.Members ?? [];
            if (members.Count == 0)
            {
                report.Error(Bf.InvalidComposition, path, "Composition rule has no members.");
                continue;
            }
            var seenMobs = new HashSet<string>(StringComparer.Ordinal);
            double minSum = 0, maxSum = 0;
            foreach (var member in members)
            {
                if (member is null)
                {
                    report.Error(Bf.InvalidComposition, path, "Composition contains a null member.");
                    continue;
                }
                CheckMob(member.Mob, path + "/" + member.Mob, nativeRow: false);
                if (!seenMobs.Add(member.Mob))
                    report.Error(Bf.InvalidComposition, path, $"Composition lists mob '{member.Mob}' more than once.");
                if (!double.IsFinite(member.MinShare) || !double.IsFinite(member.MaxShare) ||
                    member.MinShare < 0 || member.MaxShare > 1 || member.MinShare > member.MaxShare)
                    report.Error(Bf.InvalidComposition, path, $"Member '{member.Mob}' shares must satisfy 0 <= MinShare <= MaxShare <= 1.");
                minSum += member.MinShare;
                maxSum += member.MaxShare;
                if (pool is not null && !(pool.Entries ?? []).Any(e => string.Equals(e?.Mob, member.Mob, StringComparison.Ordinal)))
                    report.Error(Bf.InvalidComposition, path, $"Member '{member.Mob}' is not present in pool '{pool.Name}' entries.");
            }
            if (minSum > 1 + 1e-9)
                report.Error(Bf.InvalidComposition, path, $"Composition MinShare values sum to {minSum:0.###}, which exceeds 1.");
            if (maxSum < 1 - 1e-9)
                report.Error(Bf.InvalidComposition, path, $"Composition MaxShare values sum to {maxSum:0.###}, which is below 1.");
            if (pool is not null)
            {
                foreach (var entry in pool.Entries ?? [])
                {
                    if (entry is not null && !string.IsNullOrWhiteSpace(entry.Mob) && !seenMobs.Contains(entry.Mob))
                        report.Error(Bf.InvalidComposition, path, $"Pool '{pool.Name}' entry '{entry.Mob}' is not covered by composition rule '{rule.Name}'.");
                }
                for (int difficulty = 0; difficulty <= 5; difficulty++)
                {
                    if (!EnemyPoolPlanner.DifficultyMatches(difficulty, pool.MinDifficulty, pool.MaxDifficulty)) continue;
                    bool missing = false;
                    foreach (var member in members)
                    {
                        if (member is null || member.MinShare <= 0) continue;
                        if (!(pool.Entries ?? []).Any(e => e is not null && string.Equals(e.Mob, member.Mob, StringComparison.Ordinal) &&
                                                           EnemyPoolPlanner.DifficultyMatches(difficulty, e.MinDifficulty, e.MaxDifficulty)))
                            missing = true;
                    }
                    if (missing)
                    {
                        report.Error(Bf.InvalidComposition, path, $"Composition member with positive MinShare has no eligible pool entry at difficulty {difficulty}.");
                        break;
                    }
                }
            }
        }

        var nativeRows = new List<(string Mob, int Min, int Max, string Source)>();
        foreach (var spawn in biome.Enemies)
            nativeRows.Add((spawn.Mob, spawn.MinDifficulty, spawn.MaxDifficulty ?? 5, "AddEnemy/pool"));
        var mirroredEntries = new HashSet<EnemyPoolEntry>(ReferenceEqualityComparer.Instance);
        foreach (var spawn in biome.Enemies)
            if (biome.TryGetMirroredPoolEntry(spawn, out _, out var entry)) mirroredEntries.Add(entry);
        foreach (var pool in biome.EnemyPools)
        {
            if (!pool.NativeMobs) continue;
            foreach (var entry in pool.Entries ?? [])
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.Mob) || mirroredEntries.Contains(entry)) continue;
                int min = Math.Max(pool.MinDifficulty, entry.MinDifficulty);
                int max = pool.MaxDifficulty is null ? entry.MaxDifficulty ?? 5
                    : entry.MaxDifficulty is null ? pool.MaxDifficulty.Value : Math.Min(pool.MaxDifficulty.Value, entry.MaxDifficulty.Value);
                if (min > max) continue;
                nativeRows.Add((entry.Mob, min, max, "pool " + pool.Name));
            }
        }
        for (int i = 0; i < nativeRows.Count; i++)
        {
            for (int j = i + 1; j < nativeRows.Count; j++)
            {
                if (!string.Equals(nativeRows[i].Mob, nativeRows[j].Mob, StringComparison.Ordinal)) continue;
                int lo = Math.Max(nativeRows[i].Min, nativeRows[j].Min);
                int hi = Math.Min(nativeRows[i].Max, nativeRows[j].Max);
                if (lo <= hi)
                    report.Error(Bf.DuplicateNativeMobRow, "enemy:native/" + nativeRows[i].Mob,
                        $"Native mob rows for '{nativeRows[i].Mob}' overlap at difficulty {lo}..{hi} ({nativeRows[i].Source} and {nativeRows[j].Source}); native rows for the same mob must have disjoint difficulty ranges.");
            }
        }
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (!biome.HasExpandedEnemyConfig) return;
        var catalog = context.Resolved.EnemyCatalog ?? EnemyCatalogSupport.TryLoad(biome, context.Resolved.ProjectRoot, out _);
        bool nativeMobs = EnemyNativeMobBuilder.HasNativePoolRows(biome);
        if (nativeMobs)
            context.AddLevelField("mobs", EnemyNativeMobBuilder.BuildMobs(biome));
        var runtime = EnemyRuntimePlanBuilder.Build(biome, context.Resolved, catalog);
        if (runtime is not null)
            context.PutText(EnemyRuntimePlanBuilder.ArtifactPath, runtime.Json);
        bool runtimeWired = runtime is not null;
        bool Section(string name) => runtime?.Sections.Contains(name) == true;

        var plans = EnemyPoolPlanner.SamplePlans(biome, context.Resolved.Rooms, catalog);
        var nativeSections = new JsonObject
        {
            ["mobs"] = nativeMobs,
            ["perRoomPools"] = Section("perRoomPools"),
            ["explicitPlacements"] = Section("explicitPlacements"),
            ["eliteEncounters"] = Section("eliteEncounters"),
            ["guaranteedEncounters"] = Section("guaranteedEncounters"),
            ["spawnRules"] = Section("spawnRules"),
            ["compositions"] = false,
            ["excludedRegions"] = runtimeWired && biome.ExcludedEnemyRegions.Count > 0,
        };
        var nativeFields = new JsonArray();
        if (nativeMobs) nativeFields.Add("mobs");

        var planRoot = new JsonObject
        {
            ["schema"] = "bf-enemies-plan/1",
            ["planningModel"] = true,
            ["nativeWired"] = nativeMobs || runtimeWired,
            ["nativeWiredBySection"] = nativeSections.DeepClone(),
            ["nativeFields"] = nativeFields.DeepClone(),
            ["runtimeWired"] = runtimeWired,
            ["runtime"] = RuntimeMetadata(runtime),
            ["stability"] = "deterministic: same biome/seed/difficulty produces identical placements",
            ["pools"] = new JsonArray([.. biome.EnemyPools.Select(p => (JsonNode)new JsonObject
            {
                ["name"] = p.Name,
                ["entries"] = p.Entries?.Count ?? 0,
                ["minPopulation"] = p.MinPopulation,
                ["maxPopulation"] = p.MaxPopulation,
                ["minDifficulty"] = p.MinDifficulty,
                ["maxDifficulty"] = p.MaxDifficulty,
                ["nativeMobs"] = p.NativeMobs,
            })]),
            ["roomPools"] = new JsonArray([.. biome.RoomEnemyPools.Select((p, index) => (JsonNode)new JsonObject
            {
                ["name"] = p.Name,
                ["entries"] = p.Entries?.Count ?? 0,
                ["rooms"] = new JsonArray([.. (p.Rooms ?? []).Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["roomPools"] = new JsonArray([.. (p.RoomPools ?? []).Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["minPopulation"] = p.MinPopulation,
                ["maxPopulation"] = p.MaxPopulation,
                ["nativeWired"] = runtime?.WiredRoomPools.Contains(index) == true,
            })]),
            ["explicitPlacements"] = new JsonArray([.. biome.EnemyPlacements.Select((p, index) => (JsonNode)new JsonObject
            {
                ["mob"] = p.Mob,
                ["room"] = p.Room,
                ["column"] = p.Column,
                ["row"] = p.Row,
                ["surface"] = p.Surface.ToString(),
                ["elite"] = p.Elite,
                ["minDifficulty"] = p.MinDifficulty,
                ["maxDifficulty"] = p.MaxDifficulty,
                ["nativeWired"] = runtime?.WiredExplicitPlacements.Contains(index) == true,
            })]),
            ["spawnRules"] = new JsonArray([.. biome.EnemySpawnRules.Select((r, index) => (JsonNode)new JsonObject
            {
                ["name"] = r.Name,
                ["mob"] = r.Mob,
                ["minCount"] = r.MinCount,
                ["maxCount"] = r.MaxCount,
                ["surface"] = r.Surface.ToString(),
                ["minDifficulty"] = r.MinDifficulty,
                ["maxDifficulty"] = r.MaxDifficulty,
                ["elite"] = r.Elite,
                ["nativeWired"] = runtime?.WiredSpawnRules.Contains(index) == true,
            })]),
            ["eliteEncounters"] = new JsonArray([.. biome.EliteEncounters.Select((r, index) => (JsonNode)new JsonObject
            {
                ["name"] = r.Name,
                ["mob"] = r.Mob,
                ["minCount"] = r.MinCount,
                ["maxCount"] = r.MaxCount,
                ["chance"] = r.Chance,
                ["surface"] = r.Surface.ToString(),
                ["nativeWired"] = runtime?.WiredEliteEncounters.Contains(index) == true,
            })]),
            ["guaranteedEncounters"] = new JsonArray([.. biome.GuaranteedEncounters.Select((r, index) => (JsonNode)new JsonObject
            {
                ["name"] = r.Name,
                ["mob"] = r.Mob,
                ["minCount"] = r.MinCount,
                ["maxCount"] = r.MaxCount,
                ["surface"] = r.Surface.ToString(),
                ["elite"] = r.Elite,
                ["nativeWired"] = runtime?.WiredGuaranteedEncounters.Contains(index) == true,
            })]),
            ["compositions"] = new JsonArray([.. biome.EnemyCompositions.Select(c => (JsonNode)new JsonObject
            {
                ["name"] = c.Name,
                ["pool"] = c.Pool,
                ["members"] = new JsonArray([.. (c.Members ?? []).Select(m => (JsonNode?)new JsonObject
                {
                    ["mob"] = m.Mob,
                    ["minShare"] = m.MinShare,
                    ["maxShare"] = m.MaxShare,
                })]),
                ["nativeWired"] = false,
            })]),
            ["excludedRegions"] = new JsonArray([.. biome.ExcludedEnemyRegions.Select(e => (JsonNode)new JsonObject
            {
                ["room"] = e.Room,
                ["x"] = e.X,
                ["y"] = e.Y,
                ["width"] = e.Width,
                ["height"] = e.Height,
                ["reason"] = e.Reason,
                ["nativeWired"] = runtimeWired,
            })]),
            ["samples"] = BuildSamples(plans),
        };
        context.AddPlanExtension("enemies", planRoot);

        var byMob = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byRoom = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int minTotal = int.MaxValue, maxTotal = 0;
        double totalSum = 0;
        foreach (var plan in plans)
        {
            int count = plan.Spawns.Count;
            minTotal = Math.Min(minTotal, count);
            maxTotal = Math.Max(maxTotal, count);
            totalSum += count;
            foreach (var spawn in plan.Spawns)
            {
                byMob[spawn.Mob] = byMob.GetValueOrDefault(spawn.Mob) + 1;
                byRoom[spawn.Room] = byRoom.GetValueOrDefault(spawn.Room) + 1;
            }
        }
        if (plans.Count == 0) minTotal = 0;
        var byMobJson = new JsonObject();
        foreach (var (mob, count) in byMob) byMobJson[mob] = count;
        var byRoomJson = new JsonObject();
        foreach (var (room, count) in byRoom) byRoomJson[room] = count;

        var generation = new JsonObject
        {
            ["schema"] = "bf-generation-enemies/1",
            ["planningModel"] = true,
            ["nativeWired"] = nativeMobs || runtimeWired,
            ["nativeWiredBySection"] = nativeSections.DeepClone(),
            ["nativeFields"] = nativeFields.DeepClone(),
            ["runtimeWired"] = runtimeWired,
            ["runtime"] = RuntimeMetadata(runtime),
            ["plansSimulated"] = plans.Count,
            ["seeds"] = new JsonArray([.. (plans.Select(p => p.Seed).Distinct().OrderBy(s => s))]),
            ["difficulties"] = new JsonArray(0, 1, 2, 3, 4, 5),
            ["minTotal"] = minTotal,
            ["maxTotal"] = maxTotal,
            ["meanTotal"] = plans.Count == 0 ? 0 : Math.Round(totalSum / plans.Count, 2),
            ["countsByMob"] = byMobJson,
            ["countsByRoom"] = byRoomJson,
            ["ruleCounts"] = new JsonObject
            {
                ["pools"] = biome.EnemyPools.Count,
                ["roomPools"] = biome.RoomEnemyPools.Count,
                ["explicitPlacements"] = biome.EnemyPlacements.Count,
                ["spawnRules"] = biome.EnemySpawnRules.Count,
                ["eliteEncounters"] = biome.EliteEncounters.Count,
                ["guaranteedEncounters"] = biome.GuaranteedEncounters.Count,
                ["compositions"] = biome.EnemyCompositions.Count,
                ["excludedRegions"] = biome.ExcludedEnemyRegions.Count,
            },
            ["externalProviders"] = BuildExternalProviderList(biome, catalog),
        };
        context.AddGenerationExtension("enemies", generation);
    }

    private static JsonObject RuntimeMetadata(EnemyRuntimePlanResult? runtime)
    {
        var notes = new JsonArray();
        if (runtime is not null)
            foreach (string note in runtime.Notes) notes.Add(note);
        return new JsonObject
        {
            ["schema"] = EnemyRuntimePlanBuilder.SchemaName,
            ["wired"] = runtime is not null,
            ["artifact"] = runtime is null ? null : EnemyRuntimePlanBuilder.ArtifactPath,
            ["instructions"] = runtime?.InstructionCount ?? 0,
            ["rooms"] = runtime?.RoomCount ?? 0,
            ["notes"] = notes,
        };
    }

    private static JsonArray BuildSamples(IReadOnlyList<EnemyPlan> plans)
    {
        var samples = new JsonArray();
        foreach (var plan in plans)
        {
            var spawns = new JsonArray();
            foreach (var spawn in plan.Spawns)
            {
                var obj = new JsonObject
                {
                    ["mob"] = spawn.Mob,
                    ["room"] = spawn.Room,
                    ["column"] = spawn.Column,
                    ["row"] = spawn.Row,
                    ["surface"] = spawn.Surface.ToString(),
                    ["elite"] = spawn.Elite,
                    ["source"] = spawn.Source,
                };
                if (spawn.Rule is not null) obj["rule"] = spawn.Rule;
                if (spawn.CompanionOf is not null) obj["companionOf"] = spawn.CompanionOf;
                if (spawn.External) obj["external"] = true;
                spawns.Add(obj);
            }
            var sample = new JsonObject
            {
                ["seed"] = plan.Seed,
                ["difficulty"] = plan.Difficulty,
                ["rooms"] = new JsonArray([.. plan.Rooms.Select(r => (JsonNode?)JsonValue.Create(r))]),
                ["spawns"] = spawns,
                ["notes"] = new JsonArray([.. plan.Notes.Select(n => (JsonNode?)JsonValue.Create(n))]),
            };
            samples.Add(sample);
        }
        return samples;
    }

    private static JsonArray BuildExternalProviderList(Biome biome, EnemyCatalogFile? catalog)
    {
        var providers = new SortedSet<string>(StringComparer.Ordinal);
        void Consider(string? mob)
        {
            if (string.IsNullOrWhiteSpace(mob)) return;
            if (catalog is not null && catalog.Enemies.ContainsKey(mob)) return;
            if (EnemyExtensionRegistry.TryResolve(mob, out var registered)) providers.Add(registered.Provider);
        }
        foreach (var pool in biome.EnemyPools)
            foreach (var entry in pool.Entries ?? [])
            {
                Consider(entry?.Mob);
                foreach (var companion in entry?.Companions ?? []) Consider(companion?.Mob);
            }
        foreach (var pool in biome.RoomEnemyPools)
            foreach (var entry in pool.Entries ?? [])
            {
                Consider(entry?.Mob);
                foreach (var companion in entry?.Companions ?? []) Consider(companion?.Mob);
            }
        foreach (var placement in biome.EnemyPlacements) Consider(placement.Mob);
        foreach (var rule in biome.EnemySpawnRules) Consider(rule.Mob);
        foreach (var rule in biome.EliteEncounters) Consider(rule.Mob);
        foreach (var rule in biome.GuaranteedEncounters) Consider(rule.Mob);
        return new JsonArray([.. providers.Select(p => (JsonNode?)JsonValue.Create(p))]);
    }

#pragma warning disable CA2255 // Feature self-registration is the documented SDK pipeline contract.
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new EnemyBiomeFeature());
#pragma warning restore CA2255
}

public static class EnemyValidationCodes
{
    public const string InvalidRule = "BF5601";
    public const string DuplicateRule = "BF5602";
    public const string InvalidWeight = "BF5603";
    public const string InvalidDifficulty = "BF5604";
    public const string InvalidBounds = "BF5605";
    public const string UnknownRoom = "BF5606";
    public const string UnknownRoomPool = "BF5607";
    public const string DuplicateEntry = "BF5608";
    public const string InvalidPackOrCompanion = "BF5609";
    public const string UnknownEnemy = "BF5610";
    public const string InactiveOrDlc = "BF5611";
    public const string InvalidPlacement = "BF5612";
    public const string InvalidExcludedRegion = "BF5613";
    public const string ImpossibleMandatorySpawn = "BF5614";
    public const string OptionalSpawnUnavailable = "BF5615";
    public const string InvalidComposition = "BF5616";
    public const string DuplicateNativeMobRow = "BF5617";
    public const string ExternalEnemyConflict = "BF5618";
    public const string InvalidSurface = "BF5619";
}

internal static class Bf
{
    public const string InvalidRule = EnemyValidationCodes.InvalidRule;
    public const string DuplicateEnemyRule = EnemyValidationCodes.DuplicateRule;
    public const string InvalidWeight = EnemyValidationCodes.InvalidWeight;
    public const string InvalidDifficulty = EnemyValidationCodes.InvalidDifficulty;
    public const string InvalidBounds = EnemyValidationCodes.InvalidBounds;
    public const string UnknownRoomReference = EnemyValidationCodes.UnknownRoom;
    public const string UnknownRoomPoolReference = EnemyValidationCodes.UnknownRoomPool;
    public const string DuplicateEntry = EnemyValidationCodes.DuplicateEntry;
    public const string InvalidPackOrCompanion = EnemyValidationCodes.InvalidPackOrCompanion;
    public const string InvalidEnemyReference = EnemyValidationCodes.UnknownEnemy;
    public const string InactiveOrDlcEnemy = EnemyValidationCodes.InactiveOrDlc;
    public const string InvalidPlacement = EnemyValidationCodes.InvalidPlacement;
    public const string InvalidExcludedRegion = EnemyValidationCodes.InvalidExcludedRegion;
    public const string ImpossibleMandatorySpawn = EnemyValidationCodes.ImpossibleMandatorySpawn;
    public const string OptionalSpawnUnavailable = EnemyValidationCodes.OptionalSpawnUnavailable;
    public const string InvalidComposition = EnemyValidationCodes.InvalidComposition;
    public const string DuplicateNativeMobRow = EnemyValidationCodes.DuplicateNativeMobRow;
    public const string ExternalEnemyConflict = EnemyValidationCodes.ExternalEnemyConflict;
    public const string InvalidSurface = EnemyValidationCodes.InvalidSurface;
}
