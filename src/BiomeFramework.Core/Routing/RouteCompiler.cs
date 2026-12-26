using BiomeFramework.Selection;

namespace BiomeFramework.Routing;

internal sealed class PreparedStep
{
    public required RouteNodeDefinition Node { get; init; }
    public required string PoolKey { get; init; }
    public required bool RuntimeCompiled { get; init; }
    public string? BranchId { get; init; }
}

internal sealed class PreparedBranch
{
    public required RouteBranch Branch { get; init; }
    public required PreparedStep[] Steps { get; init; }
    public required bool RuntimeCompiled { get; init; }
}

internal sealed class PreparedRoute
{
    public required RouteDefinition Route { get; init; }
    public required PreparedStep[] MainSteps { get; init; }
    public required PreparedBranch[] Branches { get; init; }
    public required CompiledPool[] Pools { get; init; }
}

internal sealed class CompiledPool
{
    public required string Name { get; init; }
    public required string[] Rooms { get; init; }
    public Dictionary<string, double>? Weights { get; init; }
    public required string RouteId { get; init; }
    public string? SourcePool { get; init; }
}

internal sealed record CompiledSlot(
    string Pool,
    string? SourcePool,
    string StepId,
    string? BranchId,
    RouteNodeRole Role,
    int Region,
    RouteConnection Connection,
    int Occurrence);

internal sealed class CompiledWay
{
    public required string[] Pools { get; init; }
    public required CompiledSlot[] Slots { get; init; }
    public required double Weight { get; init; }
    public required string[] IncludedBranches { get; init; }
    public string? ExitBranchId { get; init; }
    public required string RouteId { get; init; }
}

internal sealed class CompiledRoute
{
    public required RouteDefinition Definition { get; init; }
    public required int FirstWayIndex { get; init; }
    public required int WayCount { get; init; }
}

internal sealed class RouteCompilation
{
    public required WayTable Table { get; init; }
    public required IReadOnlyList<CompiledWay?> WayMetadata { get; init; }
    public required IReadOnlyList<CompiledRoute> Routes { get; init; }
    public required IReadOnlyDictionary<string, CompiledPool> Pools { get; init; }
    public required IReadOnlyList<CompiledPool> PoolList { get; init; }
    public required int ExistingWayCount { get; init; }
}

internal sealed class RouteAnalysis
{
    public required ValidationReport Report { get; init; }
    public required RouteCompilation? Compilation { get; init; }
}

internal static class RouteCompiler
{
    private sealed class EnumerationAbort : Exception
    {
        public ValidationIssue Issue { get; }
        public EnumerationAbort(string code, string path, string message)
            : base(message) => Issue = new ValidationIssue(IssueSeverity.Error, code, path, message);
    }

    public static RouteAnalysis Analyze(Biome biome, RouteCompileOptions options)
    {
        ArgumentNullException.ThrowIfNull(biome);
        ArgumentNullException.ThrowIfNull(options);
        var report = new ValidationReport();
        if (options.MaxWays < 1)
        {
            report.Error(RouteValidationCodes.CompileFailed, "route:options", "RouteCompileOptions.MaxWays must be at least 1.");
            return new RouteAnalysis { Report = report, Compilation = null };
        }

        var poolByName = new Dictionary<string, PoolDefinition>(StringComparer.Ordinal);
        foreach (var pool in biome.Pools)
        {
            if (pool.Name is null || poolByName.ContainsKey(pool.Name)) continue;
            poolByName[pool.Name] = pool;
        }
        var declaredRooms = new HashSet<string>(biome.Rooms.Select(r => r.Name), StringComparer.Ordinal);
        foreach (var generated in biome.ProceduralRooms) declaredRooms.Add(generated.Name);
        foreach (var generated in biome.HybridRooms) declaredRooms.Add(generated.Name);

        ValidatePoolWeights(biome, poolByName, report);

        var preparedRoutes = new List<PreparedRoute>();
        var routeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in biome.Routes)
        {
            if (route is null)
            {
                report.Error(RouteValidationCodes.InvalidRoute, "route:?", "Route entry cannot be null.");
                continue;
            }
            var prepared = PrepareRoute(biome, route, poolByName, declaredRooms, routeIds, report);
            if (prepared is not null) preparedRoutes.Add(prepared);
        }

        if (!report.IsValid) return new RouteAnalysis { Report = report, Compilation = null };

        try
        {
            var compilation = Compile(biome, preparedRoutes, options);
            return new RouteAnalysis { Report = report, Compilation = compilation };
        }
        catch (RouteCompileException ex)
        {
            foreach (var issue in ex.Issues) report.Add(issue);
            return new RouteAnalysis { Report = report, Compilation = null };
        }
    }

    private static void ValidatePoolWeights(Biome biome, Dictionary<string, PoolDefinition> poolByName, ValidationReport report)
    {
        foreach (var (poolName, weights) in biome.RoomWeightMap)
        {
            string path = "route-pool:" + poolName;
            if (!poolByName.TryGetValue(poolName, out var pool))
            {
                report.Error(RouteValidationCodes.InvalidPoolWeight, path, $"Room weights reference unknown pool '{poolName}'.");
                continue;
            }
            var members = new HashSet<string>(pool.Rooms ?? Array.Empty<string>(), StringComparer.Ordinal);
            foreach (var (room, weight) in weights)
            {
                if (!members.Contains(room))
                    report.Error(RouteValidationCodes.InvalidPoolWeight, path, $"Room weight references room '{room}', which is not in pool '{poolName}'.");
                if (!double.IsFinite(weight) || weight <= 0)
                    report.Error(RouteValidationCodes.InvalidWeight, path, $"Weight for room '{room}' in pool '{poolName}' must be finite and greater than 0.");
            }
        }
    }

    private static PreparedRoute? PrepareRoute(
        Biome biome,
        RouteDefinition route,
        Dictionary<string, PoolDefinition> poolByName,
        HashSet<string> declaredRooms,
        HashSet<string> routeIds,
        ValidationReport report)
    {
        string routeId = route.Id ?? "";
        string basePath = "route:" + (routeId.Length == 0 ? "?" : routeId);
        int errorStart = report.ErrorCount;

        void Error(string code, string path, string message) => report.Error(code, path, message);
        void Warning(string code, string path, string message) => report.Warning(code, path, message);

        if (!PathRules.IsIdentifier(routeId, 1, 32))
            Error(RouteValidationCodes.InvalidRoute, basePath, $"Route id '{routeId}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
        else if (!routeIds.Add(routeId))
            Error(RouteValidationCodes.InvalidRoute, basePath, $"Route id '{routeId}' is defined more than once.");
        if (!double.IsFinite(route.Weight) || route.Weight <= 0)
            Error(RouteValidationCodes.InvalidWeight, basePath, $"Route weight must be finite and greater than 0 (got {route.Weight}).");

        var mainRaw = route.Steps ?? Array.Empty<RouteNodeDefinition>();
        if (mainRaw.Any(s => s is null))
        {
            Error(RouteValidationCodes.InvalidStepSource, basePath, "Route steps cannot contain null entries.");
            return null;
        }
        var mainNodes = mainRaw.ToArray();
        var branchesRaw = route.Branches ?? Array.Empty<RouteBranch>();
        if (branchesRaw.Any(b => b is null))
        {
            Error(RouteValidationCodes.InvalidBranch, basePath, "Route branches cannot contain null entries.");
            return null;
        }

        if (mainNodes.Length == 0)
            Error(RouteValidationCodes.InvalidRoute, basePath, "Route has no steps. Declare at least an entrance/combat step and an Exit step.");
        if (mainNodes.Length > 64)
            Error(RouteValidationCodes.InvalidRoute, basePath, $"Route has {mainNodes.Length} main steps; at most 64 are supported per route.");
        if (branchesRaw.Count > 32)
            Error(RouteValidationCodes.InvalidRoute, basePath, $"Route has {branchesRaw.Count} branches; at most 32 are supported per route.");

        ValidateStepIds(mainNodes, basePath, report);
        foreach (var step in mainNodes) ValidateStepBasics(step, StepPath(basePath, null, step), poolByName, declaredRooms, report);

        var branchIds = new HashSet<string>(StringComparer.Ordinal);
        double alternateExitSum = 0;
        foreach (var branch in branchesRaw)
        {
            string branchId = branch.Id ?? "";
            string bpath = basePath + "/branch:" + (branchId.Length == 0 ? "?" : branchId);
            if (!PathRules.IsIdentifier(branchId, 1, 32))
                Error(RouteValidationCodes.InvalidStepId, bpath, $"Branch id '{branchId}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
            else if (!branchIds.Add(branchId))
                Error(RouteValidationCodes.InvalidStepId, bpath, $"Branch id '{branchId}' is used more than once in route '{routeId}'.");
            if (!Enum.IsDefined(branch.Kind))
                Error(RouteValidationCodes.InvalidBranch, bpath, $"Branch kind '{branch.Kind}' is not supported.");
            if (!Enum.IsDefined(branch.Connection))
                Error(RouteValidationCodes.InvalidMetadata, bpath, $"Branch connection '{branch.Connection}' is not supported.");
            if (branch.Region < 0)
                Error(RouteValidationCodes.InvalidMetadata, bpath, $"Branch region {branch.Region} must be non-negative.");
            if (branch.AfterStep < 0 || branch.AfterStep >= mainNodes.Length)
                Error(RouteValidationCodes.InvalidBranch, bpath,
                    $"Branch afterStep {branch.AfterStep} is out of range; a branch must attach at 0..{mainNodes.Length - 1} main steps and be declared before the route's Exit step.");
            if (!double.IsFinite(branch.Probability) || branch.Probability <= 0 || branch.Probability > 1)
                Error(RouteValidationCodes.InvalidProbability, bpath, $"Branch probability must be greater than 0 and at most 1 (got {branch.Probability}).");

            var branchStepsRaw = branch.Steps ?? Array.Empty<RouteNodeDefinition>();
            if (branchStepsRaw.Any(s => s is null))
            {
                Error(RouteValidationCodes.InvalidStepSource, bpath, "Branch steps cannot contain null entries.");
                continue;
            }
            var branchSteps = branchStepsRaw.ToArray();
            if (branchSteps.Length == 0)
                Error(RouteValidationCodes.InvalidBranch, bpath, "Branch has no steps.");
            if (branchSteps.Length > 64)
                Error(RouteValidationCodes.InvalidBranch, bpath, $"Branch has {branchSteps.Length} steps; at most 64 are supported per branch.");
            ValidateStepIds(branchSteps, bpath, report);
            foreach (var step in branchSteps) ValidateStepBasics(step, StepPath(bpath, null, step), poolByName, declaredRooms, report);

            bool exitRoleInside = branchSteps.Any(s => s.Role == RouteNodeRole.Exit);
            bool entranceRoleInside = branchSteps.Any(s => s.Role == RouteNodeRole.Entrance);
            foreach (var step in branchSteps)
            {
                string spath = StepPath(bpath, null, step);
                if (step.Role == RouteNodeRole.Exit) ValidateExitStepRules(step, spath, Error);
                if (step.Role == RouteNodeRole.Landmark)
                {
                    if (!step.Required) Error(RouteValidationCodes.InvalidRole, spath, "Landmark steps must be required so the landmark is guaranteed in every generated run.");
                    if (branch.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect)
                        Error(RouteValidationCodes.InvalidRole, spath, "A Landmark step cannot live in an offline-only branch because it would not be guaranteed in generated runs.");
                }
            }
            if (entranceRoleInside)
                Error(RouteValidationCodes.InvalidRole, bpath, "An Entrance step must be the first main step; branches cannot contain an Entrance step.");

            switch (branch.Kind)
            {
                case RouteBranchKind.Rejoin:
                    if (branch.RejoinStep is not null)
                        Error(RouteValidationCodes.InvalidBranch, bpath, "RejoinStep is only valid for Reconnect branches.");
                    if (exitRoleInside)
                        Error(RouteValidationCodes.InvalidRole, bpath, "A Rejoin branch must return to the main route and cannot contain an Exit step; use AlternateExitBranch for branches that end the run.");
                    break;

                case RouteBranchKind.AlternateExit:
                    if (branch.RejoinStep is not null)
                        Error(RouteValidationCodes.InvalidBranch, bpath, "RejoinStep is only valid for Reconnect branches.");
                    int exitCount = branchSteps.Count(s => s.Role == RouteNodeRole.Exit);
                    if (exitCount != 1)
                        Error(RouteValidationCodes.InvalidRole, bpath, $"An AlternateExit branch must contain exactly one Exit step (found {exitCount}).");
                    else if (branchSteps[^1].Role != RouteNodeRole.Exit)
                        Error(RouteValidationCodes.InvalidRole, bpath, "An AlternateExit branch must end with its Exit step.");
                    if (double.IsFinite(branch.Probability) && branch.Probability > 0) alternateExitSum += branch.Probability;
                    break;

                case RouteBranchKind.DeadEnd:
                    if (branch.RejoinStep is not null)
                        Error(RouteValidationCodes.InvalidBranch, bpath, "RejoinStep is only valid for Reconnect branches.");
                    if (exitRoleInside)
                        Error(RouteValidationCodes.InvalidRole, bpath, "A DeadEnd branch cannot contain an Exit step; use AlternateExitBranch for branches that exit.");
                    Warning(RouteValidationCodes.OfflineOnlyBranch, bpath,
                        $"Branch '{branchId}' is a dead-end topology declaration and is offline/plan metadata only: it is emitted in the route graph/plan extension and is not compiled into runtime ways (the native runtime is a single linear chain).");
                    break;

                case RouteBranchKind.Reconnect:
                    if (branch.RejoinStep is null)
                        Error(RouteValidationCodes.InvalidBranch, bpath, "A Reconnect branch requires RejoinStep.");
                    else if (branch.RejoinStep <= branch.AfterStep || branch.RejoinStep > mainNodes.Length)
                        Error(RouteValidationCodes.InvalidBranch, bpath,
                            $"Reconnect RejoinStep {branch.RejoinStep} must be greater than afterStep {branch.AfterStep} and at most {mainNodes.Length}.");
                    if (exitRoleInside)
                        Error(RouteValidationCodes.InvalidRole, bpath, "A Reconnect branch cannot contain an Exit step.");
                    Warning(RouteValidationCodes.OfflineOnlyBranch, bpath,
                        $"Branch '{branchId}' is a reconnecting-path topology declaration and is offline/plan metadata only: it is emitted in the route graph/plan extension and is not compiled into runtime ways (the native runtime is a single linear chain).");
                    break;

                default:
                    Error(RouteValidationCodes.InvalidBranch, bpath, $"Branch kind '{branch.Kind}' is not supported.");
                    break;
            }
        }
        if (alternateExitSum >= 1.0 - 1e-9)
            Error(RouteValidationCodes.AlternateExitSum, basePath,
                $"Alternate exit branch probabilities sum to {alternateExitSum:0.###}; they must sum to less than 1 so the main Exit step remains reachable.");

        int mainExitCount = 0, mainExitIndex = -1;
        for (int i = 0; i < mainNodes.Length; i++)
        {
            var step = mainNodes[i];
            string spath = StepPath(basePath, null, step);
            if (step.Role == RouteNodeRole.Exit)
            {
                mainExitCount++;
                mainExitIndex = i;
                ValidateExitStepRules(step, spath, Error);
            }
            else if (step.Role == RouteNodeRole.Entrance)
            {
                if (i != 0)
                    Error(RouteValidationCodes.InvalidRole, spath, "The Entrance step must be the first main step.");
                ValidateEntranceStepRules(step, spath, Error);
            }
            else if (step.Role == RouteNodeRole.Landmark && !step.Required)
            {
                Error(RouteValidationCodes.InvalidRole, spath, "Landmark steps must be required so the landmark is guaranteed in every generated run.");
            }
        }
        if (mainExitCount == 0)
            Error(RouteValidationCodes.InvalidRole, basePath, "Route must end with an Exit step (Role.Exit).");
        else if (mainExitCount > 1)
            Error(RouteValidationCodes.InvalidRole, basePath, "The main route may contain only one Exit step; model additional endings as AlternateExitBranch declarations.");
        else if (mainExitIndex != mainNodes.Length - 1)
            Error(RouteValidationCodes.InvalidRole, StepPath(basePath, null, mainNodes[mainExitIndex]), "The main route Exit step must be the last step.");

        for (int i = 1; i < mainNodes.Length; i++)
            if (mainNodes[i].Region < mainNodes[i - 1].Region)
                Error(RouteValidationCodes.Progression, StepPath(basePath, null, mainNodes[i]),
                    $"Region {mainNodes[i].Region} is lower than the previous step's region {mainNodes[i - 1].Region}; regions must not decrease along a route.");
        foreach (var branch in branchesRaw)
        {
            string bpath = basePath + "/branch:" + branch.Id;
            var branchSteps = branch.Steps ?? Array.Empty<RouteNodeDefinition>();
            for (int i = 1; i < branchSteps.Count; i++)
                if (branchSteps[i] is not null && branchSteps[i - 1] is not null && branchSteps[i].Region < branchSteps[i - 1].Region)
                    Error(RouteValidationCodes.Progression, bpath,
                        $"Region {branchSteps[i].Region} is lower than the previous branch step's region {branchSteps[i - 1].Region}.");
            if (branchSteps.Count == 0 || branchSteps.Any(s => s is null)) continue;
            int anchorRegion = branch.AfterStep <= 0 || branch.AfterStep - 1 >= mainNodes.Length ? 0 : mainNodes[branch.AfterStep - 1].Region;
            if (branchSteps[0].Region < anchorRegion)
                Error(RouteValidationCodes.Progression, bpath,
                    $"Branch starts at region {branchSteps[0].Region}, before its attachment point region {anchorRegion}.");
            int lastRegion = branchSteps[^1].Region;
            if (branch.Kind == RouteBranchKind.Rejoin && branch.AfterStep >= 0 && branch.AfterStep < mainNodes.Length && lastRegion > mainNodes[branch.AfterStep].Region)
                Error(RouteValidationCodes.Progression, bpath,
                    $"Rejoin branch ends at region {lastRegion}, after the next main step region {mainNodes[branch.AfterStep].Region}.");
            if (branch.Kind == RouteBranchKind.Reconnect && branch.RejoinStep is { } rejoin && rejoin >= 0 && rejoin <= mainNodes.Length && mainNodes.Length > 0)
            {
                int targetRegion = rejoin < mainNodes.Length ? mainNodes[rejoin].Region : mainNodes[^1].Region;
                if (lastRegion > targetRegion)
                    Error(RouteValidationCodes.Progression, bpath,
                        $"Reconnect branch ends at region {lastRegion}, after its rejoin region {targetRegion}.");
            }
        }

        var explicitOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        var referencedPools = new List<string>();
        var referencedPoolSet = new HashSet<string>(StringComparer.Ordinal);

        void CollectRuntimeStep(RouteNodeDefinition step, string spath)
        {
            if (step.Pool is not null)
            {
                if (referencedPoolSet.Add(step.Pool)) referencedPools.Add(step.Pool);
                return;
            }
            foreach (string room in step.Rooms ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(room)) continue;
                if (explicitOwners.TryGetValue(room, out string? firstPath))
                {
                    if (firstPath != spath)
                        Error(RouteValidationCodes.DuplicateRoom, spath,
                            $"Room '{room}' is offered by more than one step (also at {firstPath}); a single linear chain cannot repeat rooms.");
                }
                else
                {
                    explicitOwners[room] = spath;
                }
            }
        }

        for (int i = 0; i < mainNodes.Length; i++)
            CollectRuntimeStep(mainNodes[i], StepPath(basePath, null, mainNodes[i]));
        foreach (var branch in branchesRaw)
        {
            if (branch.Kind is not (RouteBranchKind.Rejoin or RouteBranchKind.AlternateExit)) continue;
            string bpath = basePath + "/branch:" + branch.Id;
            foreach (var step in branch.Steps ?? Array.Empty<RouteNodeDefinition>())
                if (step is not null) CollectRuntimeStep(step, StepPath(bpath, null, step));
        }

        var poolRoomOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string poolName in referencedPools)
        {
            if (!poolByName.TryGetValue(poolName, out var pool)) continue;
            foreach (string room in (pool.Rooms ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal))
            {
                if (poolRoomOwner.TryGetValue(room, out string? otherPool))
                {
                    if (otherPool != poolName)
                        Error(RouteValidationCodes.DuplicateRoom, basePath,
                            $"Pools '{otherPool}' and '{poolName}' both offer room '{room}'; a route cannot draw without replacement across overlapping pools.");
                }
                else
                {
                    poolRoomOwner[room] = poolName;
                }
            }
        }

        if (report.ErrorCount > errorStart) return null;

        var explicitRuntimeRooms = new HashSet<string>(explicitOwners.Keys, StringComparer.Ordinal);
        var compiledPools = new List<CompiledPool>();
        var derivedPools = new Dictionary<string, CompiledPool>(StringComparer.Ordinal);

        CompiledPool PoolForStep(RouteNodeDefinition step, string? branchId, string stepPath)
        {
            if (step.Pool is not null)
            {
                if (derivedPools.TryGetValue(step.Pool, out var existing)) return existing;
                var source = poolByName[step.Pool];
                string key = $"route:{routeId}:pool:{step.Pool}";
                var rooms = (source.Rooms ?? Array.Empty<string>())
                    .Where(r => !explicitRuntimeRooms.Contains(r))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                Dictionary<string, double>? weights = null;
                if (biome.RoomWeightMap.TryGetValue(step.Pool, out var configured) && configured.Count > 0)
                {
                    var keep = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach (string room in rooms)
                        if (configured.TryGetValue(room, out double w)) keep[room] = w;
                    if (keep.Count > 0) weights = keep;
                }
                var created = new CompiledPool { Name = key, Rooms = rooms, Weights = weights, RouteId = routeId, SourcePool = step.Pool };
                derivedPools[step.Pool] = created;
                compiledPools.Add(created);
                return created;
            }

            string stepKey = branchId is null
                ? $"route:{routeId}:step:{step.Id}"
                : $"route:{routeId}:branch:{branchId}:step:{step.Id}";
            var explicitRooms = (step.Rooms ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
            Dictionary<string, double>? stepWeights = step.Weights is { Count: > 0 }
                ? new Dictionary<string, double>(step.Weights, StringComparer.Ordinal)
                : null;
            var pool = new CompiledPool { Name = stepKey, Rooms = explicitRooms, Weights = stepWeights, RouteId = routeId, SourcePool = null };
            compiledPools.Add(pool);
            return pool;
        }

        var mainPrepared = new PreparedStep[mainNodes.Length];
        for (int i = 0; i < mainNodes.Length; i++)
        {
            var step = mainNodes[i];
            var pool = PoolForStep(step, null, StepPath(basePath, null, step));
            mainPrepared[i] = new PreparedStep { Node = step, PoolKey = pool.Name, RuntimeCompiled = true, BranchId = null };
        }

        var preparedBranches = new List<PreparedBranch>();
        foreach (var branch in branchesRaw)
        {
            bool runtime = branch.Kind is RouteBranchKind.Rejoin or RouteBranchKind.AlternateExit;
            var bsteps = (branch.Steps ?? Array.Empty<RouteNodeDefinition>()).ToArray();
            var preparedSteps = new PreparedStep[bsteps.Length];
            for (int i = 0; i < bsteps.Length; i++)
            {
                var step = bsteps[i];
                string poolKey = "";
                if (runtime)
                {
                    var pool = PoolForStep(step, branch.Id, StepPath(basePath + "/branch:" + branch.Id, null, step));
                    poolKey = pool.Name;
                }
                preparedSteps[i] = new PreparedStep { Node = step, PoolKey = poolKey, RuntimeCompiled = runtime, BranchId = branch.Id };
            }
            preparedBranches.Add(new PreparedBranch { Branch = branch, Steps = preparedSteps, RuntimeCompiled = runtime });
        }

        // Defensive: every compiled runtime pool in this route must be disjoint so no chain can repeat a room.
        var roomToPool = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pool in compiledPools)
        {
            foreach (string room in pool.Rooms)
            {
                if (roomToPool.TryGetValue(room, out string? other))
                {
                    Error(RouteValidationCodes.DuplicateRoom, basePath,
                        $"Compiled route pools '{other}' and '{pool.Name}' share room '{room}'; a route chain must use distinct rooms.");
                    break;
                }
                roomToPool[room] = pool.Name;
            }
        }

        if (report.ErrorCount > errorStart) return null;
        return new PreparedRoute
        {
            Route = route,
            MainSteps = mainPrepared,
            Branches = preparedBranches.ToArray(),
            Pools = compiledPools.ToArray(),
        };
    }

    private static string StepPath(string scopePath, string? branchId, RouteNodeDefinition step) =>
        scopePath + "/step:" + (string.IsNullOrEmpty(step.Id) ? "?" : step.Id);

    private static void ValidateStepIds(RouteNodeDefinition[] steps, string scopePath, ValidationReport report)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            string id = step.Id ?? "";
            if (!PathRules.IsIdentifier(id, 1, 32))
            {
                report.Error(RouteValidationCodes.InvalidStepId, scopePath, $"Step id '{id}' is invalid: use 1-32 letters, digits or '_', starting with a letter.");
                continue;
            }
            if (!seen.Add(id))
                report.Error(RouteValidationCodes.InvalidStepId, scopePath, $"Step id '{id}' is used more than once in the same route/branch scope.");
        }
    }

    private static void ValidateStepBasics(
        RouteNodeDefinition step,
        string path,
        Dictionary<string, PoolDefinition> poolByName,
        HashSet<string> declaredRooms,
        ValidationReport report)
    {
        void Error(string code, string message) => report.Error(code, path, message);

        if (!Enum.IsDefined(step.Role)) Error(RouteValidationCodes.InvalidMetadata, $"Step role '{step.Role}' is not supported.");
        if (!Enum.IsDefined(step.Connection)) Error(RouteValidationCodes.InvalidMetadata, $"Connection metadata '{step.Connection}' is not supported.");
        if (step.Region < 0) Error(RouteValidationCodes.InvalidMetadata, $"Region {step.Region} must be non-negative.");

        bool hasPool = step.Pool is not null;
        var rooms = step.Rooms ?? Array.Empty<string>();
        bool hasRooms = rooms.Count > 0;
        if (!hasPool && !hasRooms)
            Error(RouteValidationCodes.InvalidStepSource, "Step needs either a Pool or at least one explicit room.");
        else if (hasPool && hasRooms)
            Error(RouteValidationCodes.InvalidStepSource, "Step cannot set both Pool and Rooms.");
        else if (hasPool)
        {
            if (step.Weights is not null)
                Error(RouteValidationCodes.InvalidWeight, $"Weights for pool step '{step.Pool}' must be declared on the pool with Biome.SetRoomWeight, not on the step.");
            if (!poolByName.TryGetValue(step.Pool!, out var pool))
                Error(RouteValidationCodes.UnknownPool, $"Step refers to unknown pool '{step.Pool}'.");
            else if (pool.Rooms is null || pool.Rooms.Count == 0)
                Error(RouteValidationCodes.PoolCapacity, $"Pool '{step.Pool}' has no rooms.");
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string room in rooms)
            {
                if (string.IsNullOrEmpty(room) || !declaredRooms.Contains(room))
                    Error(RouteValidationCodes.UnknownRoom, $"Step refers to room '{room}', which is not defined.");
                if (!string.IsNullOrEmpty(room) && !seen.Add(room))
                    Error(RouteValidationCodes.DuplicateRoom, $"Step lists room '{room}' more than once.");
            }
            if (step.Weights is not null)
            {
                foreach (var (room, weight) in step.Weights)
                {
                    if (!seen.Contains(room))
                        Error(RouteValidationCodes.InvalidWeight, $"Weight is configured for room '{room}', which this step does not offer.");
                    if (!double.IsFinite(weight) || weight <= 0)
                        Error(RouteValidationCodes.InvalidWeight, $"Weight for room '{room}' must be finite and greater than 0 (got {weight}).");
                }
            }
        }

        if (step.Min < 1) Error(RouteValidationCodes.InvalidCountRange, $"Step minimum count must be at least 1 (got {step.Min}).");
        if (step.Max < step.Min) Error(RouteValidationCodes.InvalidCountRange, $"Step maximum count {step.Max} must be at least its minimum {step.Min}.");
        if (step.Max > 200) Error(RouteValidationCodes.InvalidCountRange, $"Step maximum count {step.Max} is too large; at most 200 rooms can be selected.");

        if (step.Required)
        {
            if (!double.IsFinite(step.Probability) || step.Probability != 1.0)
                Error(RouteValidationCodes.InvalidProbability, $"Required step probability must be 1 (got {step.Probability}); use Required=false for optional steps.");
        }
        else
        {
            if (!double.IsFinite(step.Probability) || step.Probability <= 0 || step.Probability >= 1)
                Error(RouteValidationCodes.InvalidProbability, $"Optional step probability must be greater than 0 and less than 1 (got {step.Probability}); use a required step for probability 1.");
        }
    }

    private static void ValidateExitStepRules(RouteNodeDefinition step, string path, Action<string, string, string> error)
    {
        if (!step.Required) error(RouteValidationCodes.InvalidRole, path, "An Exit step must be required.");
        if (step.Min != 1 || step.Max != 1) error(RouteValidationCodes.InvalidRole, path, "An Exit step must select exactly one room.");
        if (step.Pool is not null || (step.Rooms?.Count ?? 0) != 1)
            error(RouteValidationCodes.InvalidRole, path, "An Exit step must name exactly one fixed room (Role.Exit), not a pool or multiple rooms.");
    }

    private static void ValidateEntranceStepRules(RouteNodeDefinition step, string path, Action<string, string, string> error)
    {
        if (!step.Required) error(RouteValidationCodes.InvalidRole, path, "An Entrance step must be required.");
        if (step.Min != 1 || step.Max != 1) error(RouteValidationCodes.InvalidRole, path, "An Entrance step must select exactly one room.");
        if (step.Pool is not null || (step.Rooms?.Count ?? 0) != 1)
            error(RouteValidationCodes.InvalidRole, path, "An Entrance step must name exactly one fixed room (Role.Entrance), not a pool or multiple rooms.");
    }

    private static RouteCompilation Compile(Biome biome, List<PreparedRoute> preparedRoutes, RouteCompileOptions options)
    {
        var poolsOut = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var pool in biome.Pools)
        {
            if (pool.Name is null || poolsOut.ContainsKey(pool.Name)) continue;
            poolsOut[pool.Name] = (pool.Rooms ?? Array.Empty<string>()).ToArray();
        }
        var ways = new List<string[]>();
        foreach (var way in biome.Ways) ways.Add((way ?? Array.Empty<string>()).ToArray());
        int existingWayCount = ways.Count;
        var waysMeta = new List<CompiledWay?>();
        for (int i = 0; i < existingWayCount; i++) waysMeta.Add(null);

        bool hasRoutes = preparedRoutes.Count > 0;
        var weightsList = new List<double>();
        for (int i = 0; i < existingWayCount; i++) weightsList.Add(1.0);

        var poolWeightsOut = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var pool in biome.Pools)
        {
            if (pool.Name is null || !poolsOut.ContainsKey(pool.Name) || poolWeightsOut.ContainsKey(pool.Name)) continue;
            if (!biome.RoomWeightMap.TryGetValue(pool.Name, out var configured) || configured.Count == 0) continue;
            var keep = new Dictionary<string, double>(StringComparer.Ordinal);
            var members = new HashSet<string>(poolsOut[pool.Name], StringComparer.Ordinal);
            foreach (var (room, weight) in configured)
                if (members.Contains(room)) keep[room] = weight;
            if (keep.Count > 0) poolWeightsOut[pool.Name] = keep;
        }

        foreach (var route in preparedRoutes)
        {
            foreach (var pool in route.Pools)
            {
                poolsOut[pool.Name] = pool.Rooms;
                if (pool.Weights is { Count: > 0 })
                    poolWeightsOut[pool.Name] = new Dictionary<string, double>(pool.Weights, StringComparer.Ordinal);
            }
        }

        var compiledRoutes = new List<CompiledRoute>();
        int routeWaysUsed = 0;
        foreach (var prepared in preparedRoutes)
        {
            string routeId = prepared.Route.Id;
            int remaining = options.MaxWays - routeWaysUsed;
            if (remaining <= 0)
            {
                throw new RouteCompileException([new ValidationIssue(IssueSeverity.Error, RouteValidationCodes.WayBudgetExceeded, "route:" + routeId,
                    $"Route '{routeId}' cannot be compiled because MaxWays ({options.MaxWays}) is already exhausted by earlier routes; split the routes or raise RouteCompileOptions.MaxWays.")]);
            }

            List<CompiledWay> routeWays;
            try
            {
                routeWays = EnumerateRouteWays(prepared, remaining, options);
            }
            catch (EnumerationAbort abort)
            {
                throw new RouteCompileException([abort.Issue]);
            }
            if (routeWays.Count == 0)
            {
                throw new RouteCompileException([new ValidationIssue(IssueSeverity.Error, RouteValidationCodes.CompileFailed, "route:" + routeId,
                    $"Route '{routeId}' produced no alternative ways.")]);
            }
            double rawSum = 0;
            foreach (var w in routeWays) rawSum += w.Weight;
            if (!double.IsFinite(rawSum) || rawSum <= 0)
            {
                throw new RouteCompileException([new ValidationIssue(IssueSeverity.Error, RouteValidationCodes.CompileFailed, "route:" + routeId,
                    $"Route '{routeId}' produced non-positive or non-finite alternative weights.")]);
            }
            double scale = prepared.Route.Weight / rawSum;
            int firstWayIndex = ways.Count;
            foreach (var w in routeWays)
            {
                double normalized = w.Weight * scale;
                if (!double.IsFinite(normalized) || normalized <= 0)
                {
                    throw new RouteCompileException([new ValidationIssue(IssueSeverity.Error, RouteValidationCodes.CompileFailed, "route:" + routeId,
                        $"Route '{routeId}' produced an invalid normalized way weight.")]);
                }
                var finalWay = new CompiledWay
                {
                    Pools = w.Pools,
                    Slots = w.Slots,
                    Weight = normalized,
                    IncludedBranches = w.IncludedBranches,
                    ExitBranchId = w.ExitBranchId,
                    RouteId = w.RouteId,
                };
                ways.Add(finalWay.Pools);
                waysMeta.Add(finalWay);
                weightsList.Add(normalized);
            }
            compiledRoutes.Add(new CompiledRoute
            {
                Definition = prepared.Route,
                FirstWayIndex = firstWayIndex,
                WayCount = routeWays.Count,
            });
            routeWaysUsed += routeWays.Count;
        }

        var allPools = new List<CompiledPool>();
        var poolMap = new Dictionary<string, CompiledPool>(StringComparer.Ordinal);
        foreach (var route in preparedRoutes)
            foreach (var pool in route.Pools)
            {
                allPools.Add(pool);
                poolMap[pool.Name] = pool;
            }

        if (weightsList.Count != ways.Count)
            throw new RouteCompileException([new ValidationIssue(IssueSeverity.Error, RouteValidationCodes.CompileFailed, "route:?", "Internal route compilation weight/way mismatch.")]);

        var table = new WayTable(
            poolsOut,
            ways.ToArray(),
            poolWeightsOut.Count > 0 ? poolWeightsOut : null,
            hasRoutes ? weightsList.ToArray() : null);
        return new RouteCompilation
        {
            Table = table,
            WayMetadata = waysMeta,
            Routes = compiledRoutes,
            Pools = poolMap,
            PoolList = allPools,
            ExistingWayCount = existingWayCount,
        };
    }

    private static List<CompiledWay> EnumerateRouteWays(PreparedRoute prepared, int remainingBudget, RouteCompileOptions options)
    {
        string routeId = prepared.Route.Id;
        string routePath = "route:" + routeId;
        var routeWays = new List<CompiledWay>();
        var pools = new List<string>();
        var slots = new List<CompiledSlot>();
        var included = new List<string>();
        double weight = 1;
        string? exitBranchId = null;

        var capacities = new Dictionary<string, CompiledPool>(StringComparer.Ordinal);
        foreach (var pool in prepared.Pools) capacities[pool.Name] = pool;

        void Emit()
        {
            if (routeWays.Count >= remainingBudget)
                throw new EnumerationAbort(RouteValidationCodes.WayBudgetExceeded, routePath,
                    $"Route '{routeId}' expands to more alternative ways than the remaining MaxWays budget ({options.MaxWays}); narrow count ranges, reduce optional branches/steps, split the route, or raise RouteCompileOptions.MaxWays.");
            var usage = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string key in pools) usage[key] = usage.GetValueOrDefault(key) + 1;
            foreach (var (key, count) in usage)
            {
                var pool = capacities[key];
                if (count > pool.Rooms.Length)
                {
                    string source = pool.SourcePool is null ? "its explicit room list" : $"pool '{pool.SourcePool}'";
                    throw new EnumerationAbort(RouteValidationCodes.PoolCapacity, routePath,
                        $"Route '{routeId}' needs {count} room(s) from {source} (compiled pool '{key}') but only {pool.Rooms.Length} distinct room(s) are available; lower Max or stop reserving those rooms in other steps.");
                }
            }
            routeWays.Add(new CompiledWay
            {
                Pools = pools.ToArray(),
                Slots = slots.ToArray(),
                Weight = weight,
                IncludedBranches = included.ToArray(),
                ExitBranchId = exitBranchId,
                RouteId = routeId,
            });
        }

        void Push(PreparedStep step, int count)
        {
            for (int k = 1; k <= count; k++)
            {
                pools.Add(step.PoolKey);
                slots.Add(new CompiledSlot(step.PoolKey, step.Node.Pool, step.Node.Id, step.BranchId,
                    step.Node.Role, step.Node.Region, step.Node.Connection, k));
            }
        }

        void Pop(int count)
        {
            pools.RemoveRange(pools.Count - count, count);
            slots.RemoveRange(slots.Count - count, count);
        }

        void WalkStep(PreparedStep step, Action next)
        {
            var node = step.Node;
            int variants = node.Max - node.Min + 1;
            if (node.Required)
            {
                for (int count = node.Min; count <= node.Max; count++)
                {
                    double saved = weight;
                    weight = saved / variants;
                    Push(step, count);
                    next();
                    Pop(count);
                    weight = saved;
                }
            }
            else
            {
                double saved = weight;
                weight = saved * (1 - node.Probability);
                next();
                weight = saved;
                for (int count = node.Min; count <= node.Max; count++)
                {
                    double savedIncl = weight;
                    weight = savedIncl * node.Probability / variants;
                    Push(step, count);
                    next();
                    Pop(count);
                    weight = savedIncl;
                }
            }
        }

        void WalkSequence(IReadOnlyList<PreparedStep> sequence, int index, Action next)
        {
            if (index >= sequence.Count) { next(); return; }
            WalkStep(sequence[index], () => WalkSequence(sequence, index + 1, next));
        }

        void WalkElements(IReadOnlyList<(PreparedStep? Step, PreparedBranch? Branch)> elements, int index)
        {
            if (index >= elements.Count) { Emit(); return; }
            var (step, branch) = elements[index];
            if (step is not null)
            {
                WalkStep(step, () => WalkElements(elements, index + 1));
                return;
            }
            var br = branch!;
            double p = br.Branch.Probability;
            if (p < 1.0)
            {
                double saved = weight;
                weight = saved * (1 - p);
                WalkElements(elements, index + 1);
                weight = saved;
            }
            double savedIncl = weight;
            weight = savedIncl * p;
            included.Add(br.Branch.Id);
            WalkSequence(br.Steps, 0, () => WalkElements(elements, index + 1));
            included.RemoveAt(included.Count - 1);
            weight = savedIncl;
        }

        var rejoin = new List<PreparedBranch>();
        var alternate = new List<PreparedBranch>();
        double altSum = 0;
        foreach (var branch in prepared.Branches)
        {
            if (branch.Branch.Kind == RouteBranchKind.Rejoin) rejoin.Add(branch);
            else if (branch.Branch.Kind == RouteBranchKind.AlternateExit)
            {
                alternate.Add(branch);
                altSum += branch.Branch.Probability;
            }
        }

        List<(PreparedStep? Step, PreparedBranch? Branch)> BuildElements(int cut, PreparedBranch? altBranch)
        {
            var elements = new List<(PreparedStep?, PreparedBranch?)>();
            for (int pos = 0; pos <= cut; pos++)
            {
                foreach (var b in rejoin)
                    if (b.Branch.AfterStep == pos) elements.Add((null, b));
                if (pos < cut) elements.Add((prepared.MainSteps[pos], null));
            }
            if (altBranch is not null)
                foreach (var step in altBranch.Steps) elements.Add((step, null));
            return elements;
        }

        weight = Math.Max(0, 1 - altSum);
        exitBranchId = null;
        included.Clear(); pools.Clear(); slots.Clear();
        WalkElements(BuildElements(prepared.MainSteps.Length, null), 0);

        foreach (var alt in alternate)
        {
            weight = alt.Branch.Probability;
            exitBranchId = alt.Branch.Id;
            included.Clear(); included.Add(alt.Branch.Id);
            pools.Clear(); slots.Clear();
            WalkElements(BuildElements(alt.Branch.AfterStep, alt), 0);
        }

        return routeWays;
    }
}
