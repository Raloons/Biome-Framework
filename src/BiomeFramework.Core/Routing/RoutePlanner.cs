using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Selection;

namespace BiomeFramework.Routing;

/// <summary>
/// Advanced route planning front-end: validates route declarations, compiles them into a
/// <see cref="WayTable"/> with additive weights, produces deterministic per-seed plans and exposes
/// the offline route graph/JSON extensions. Runtime execution still uses <see cref="GraphPlanBuilder"/>
/// on the compiled linear way table (branches are deterministic alternative ways).
/// </summary>
public static class RoutePlanner
{
    public static ValidationReport Validate(Biome biome, RouteCompileOptions? options = null) =>
        RouteCompiler.Analyze(biome, options ?? RouteCompileOptions.Default).Report;

    public static WayTable BuildWayTable(Biome biome, RouteCompileOptions? options = null)
    {
        var analysis = RequireCompilation(biome, options);
        return analysis.Compilation!.Table;
    }

    public static RoutePlan Plan(Biome biome, int seed, RouteCompileOptions? options = null)
    {
        var analysis = RequireCompilation(biome, options);
        return PlanFromCompilation(biome, analysis.Compilation!, seed);
    }

    public static RouteGraph BuildGraph(Biome biome)
    {
        ArgumentNullException.ThrowIfNull(biome);
        var nodes = new List<RouteGraphNode>();
        var edges = new List<RouteGraphEdge>();
        var branches = new List<RouteGraphBranch>();
        var exits = new List<string>();
        var offlineFeatures = new List<string>();
        var routes = new List<RouteGraphRoute>();

        foreach (var route in biome.Routes)
        {
            if (route is null) continue;
            string routeId = route.Id ?? "";
            string entryId = routeId + ":@entry";
            nodes.Add(new RouteGraphNode(entryId, routeId, null, null, RouteGraphNodeKind.Entry, RouteNodeRole.Main,
                0, RouteConnection.Any, false, true, null, Array.Empty<string>(), 1, true));

            var steps = (route.Steps ?? Array.Empty<RouteNodeDefinition>()).ToArray();
            var mainIds = new string[steps.Length];
            for (int i = 0; i < steps.Length; i++)
                mainIds[i] = $"{routeId}:main:{i}:{steps[i].Id}";
            for (int i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                nodes.Add(new RouteGraphNode(mainIds[i], routeId, null, step.Id,
                    step.Role == RouteNodeRole.Exit ? RouteGraphNodeKind.Exit : RouteGraphNodeKind.Step,
                    step.Role, step.Region, step.Connection, false, true, step.Pool,
                    (step.Rooms ?? Array.Empty<string>()).ToArray(), step.Probability, step.Required));
            }
            if (mainIds.Length > 0) edges.Add(new RouteGraphEdge(entryId, mainIds[0], RouteGraphEdgeKind.Sequence, routeId, null));
            for (int i = 1; i < mainIds.Length; i++)
                edges.Add(new RouteGraphEdge(mainIds[i - 1], mainIds[i], RouteGraphEdgeKind.Sequence, routeId, null));

            var routeExitIds = new List<string>();
            for (int i = 0; i < steps.Length; i++)
            {
                if (steps[i].Role == RouteNodeRole.Exit)
                {
                    routeExitIds.Add(mainIds[i]);
                    exits.Add(mainIds[i]);
                }
            }

            var offlineBranchIds = new List<string>();
            var routeBranches = (route.Branches ?? Array.Empty<RouteBranch>()).ToArray();
            for (int bi = 0; bi < routeBranches.Length; bi++)
            {
                var branch = routeBranches[bi];
                if (branch is null) continue;
                string branchId = branch.Id ?? "";
                bool offline = branch.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect;
                bool runtime = !offline && branch.Kind is RouteBranchKind.Rejoin or RouteBranchKind.AlternateExit;
                var bsteps = (branch.Steps ?? Array.Empty<RouteNodeDefinition>()).ToArray();
                var branchNodeIds = new List<string>();
                for (int i = 0; i < bsteps.Length; i++)
                {
                    var step = bsteps[i];
                    string nodeId = $"{routeId}:branch:{bi}:{branchId}:{i}:{step.Id}";
                    nodes.Add(new RouteGraphNode(nodeId, routeId, branchId, step.Id,
                        step.Role == RouteNodeRole.Exit ? RouteGraphNodeKind.Exit : RouteGraphNodeKind.Step,
                        step.Role, step.Region, step.Connection, offline, runtime, step.Pool,
                        (step.Rooms ?? Array.Empty<string>()).ToArray(), step.Probability, step.Required));
                    branchNodeIds.Add(nodeId);
                }
                branches.Add(new RouteGraphBranch(routeId, branchId, branch.Kind, branch.Probability, branch.AfterStep,
                    branch.RejoinStep, runtime, offline, branch.Connection, branch.Region));
                if (branchNodeIds.Count == 0) continue;

                string anchor;
                if (branch.AfterStep <= 0) anchor = entryId;
                else if (branch.AfterStep - 1 < mainIds.Length) anchor = mainIds[branch.AfterStep - 1];
                else anchor = mainIds.Length > 0 ? mainIds[^1] : entryId;
                edges.Add(new RouteGraphEdge(anchor, branchNodeIds[0], RouteGraphEdgeKind.BranchEntry, routeId, branchId));
                for (int i = 1; i < branchNodeIds.Count; i++)
                    edges.Add(new RouteGraphEdge(branchNodeIds[i - 1], branchNodeIds[i], RouteGraphEdgeKind.Sequence, routeId, branchId));

                string lastId = branchNodeIds[^1];
                if (branch.Kind == RouteBranchKind.Rejoin)
                {
                    string next = branch.AfterStep >= 0 && branch.AfterStep < mainIds.Length
                        ? mainIds[branch.AfterStep]
                        : (mainIds.Length > 0 ? mainIds[^1] : entryId);
                    edges.Add(new RouteGraphEdge(lastId, next, RouteGraphEdgeKind.BranchRejoin, routeId, branchId));
                }
                else if (branch.Kind == RouteBranchKind.AlternateExit)
                {
                    if (bsteps[^1].Role == RouteNodeRole.Exit)
                    {
                        routeExitIds.Add(lastId);
                        exits.Add(lastId);
                    }
                }
                else if (branch.Kind == RouteBranchKind.DeadEnd)
                {
                    offlineBranchIds.Add(branchId);
                    offlineFeatures.Add($"dead-end:{routeId}:{branchId}");
                }
                else if (branch.Kind == RouteBranchKind.Reconnect)
                {
                    offlineBranchIds.Add(branchId);
                    int rejoin = branch.RejoinStep ?? branch.AfterStep + 1;
                    string target = rejoin >= 0 && rejoin < mainIds.Length
                        ? mainIds[rejoin]
                        : (mainIds.Length > 0 ? mainIds[^1] : entryId);
                    edges.Add(new RouteGraphEdge(lastId, target, RouteGraphEdgeKind.BranchRejoin, routeId, branchId));
                    offlineFeatures.Add($"reconnect:{routeId}:{branchId}");
                }
            }

            routes.Add(new RouteGraphRoute(routeId, route.Weight, entryId, mainIds, routeExitIds, offlineBranchIds));
        }

        return new RouteGraph(biome.Id ?? "", routes, nodes, edges, branches, exits, offlineFeatures);
    }

    public static string Summarize(Biome biome, RouteCompileOptions? options = null)
    {
        var analysis = RequireCompilation(biome, options);
        return SummarizeCompilation(biome, analysis.Compilation!);
    }

    public static string DescribePlan(RoutePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string route = plan.RouteId ?? "(legacy)";
        string exit = plan.ExitBranchId is null ? "main" : "alternate:" + plan.ExitBranchId;
        string branches = plan.IncludedBranchIds.Count == 0 ? "none" : string.Join(",", plan.IncludedBranchIds);
        return $"seed {plan.Seed}: way #{plan.WayIndex} route {route} exit {exit} branches [{branches}] -> {string.Join(" -> ", plan.RoomNames)}";
    }

    public static string SerializeWayTable(WayTable table, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        var root = new JsonObject();
        var poolsNode = new JsonObject();
        foreach (var (name, rooms) in table.Pools)
        {
            var arr = new JsonArray();
            foreach (string room in rooms ?? Array.Empty<string>()) arr.Add(room);
            poolsNode[name] = arr;
        }
        root["pools"] = poolsNode;
        var waysNode = new JsonArray();
        foreach (var way in table.Ways)
        {
            var arr = new JsonArray();
            foreach (string pool in way ?? Array.Empty<string>()) arr.Add(pool);
            waysNode.Add(arr);
        }
        root["ways"] = waysNode;
        if (table.PoolWeights is { Count: > 0 })
        {
            var weightsNode = new JsonObject();
            foreach (var (poolName, weights) in table.PoolWeights)
            {
                var wnode = new JsonObject();
                foreach (var (room, weight) in weights) wnode[room] = JsonValue.Create(weight);
                weightsNode[poolName] = wnode;
            }
            root["poolWeights"] = weightsNode;
        }
        if (table.WayWeights is not null)
        {
            var arr = new JsonArray();
            foreach (double weight in table.WayWeights) arr.Add(JsonValue.Create(weight));
            root["wayWeights"] = arr;
        }
        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }).Replace("\r\n", "\n");
    }

    public static JsonObject? BuildPlanExtension(Biome biome, RouteCompileOptions? options = null)
    {
        if (!biome.HasRouteConfiguration) return null;
        var analysis = RequireCompilation(biome, options);
        var compilation = analysis.Compilation!;
        var graph = BuildGraph(biome);
        var routesNode = new JsonArray();
        foreach (var route in biome.Routes)
        {
            if (route is null) continue;
            routesNode.Add(RouteDefinitionJson(route, compilation));
        }
        var root = new JsonObject
        {
            ["schema"] = "bf-routes-plan/1",
            ["runtimeModel"] = "linear-way-table",
            ["note"] = "Rejoin/AlternateExit branches compile into deterministic alternative linear ways; DeadEnd/Reconnect branches, connection metadata and regional progression are offline/plan metadata only and are not executed by the native linear runtime.",
            ["routes"] = routesNode,
            ["graph"] = GraphJson(graph),
            ["offlineFeatures"] = JsonStringArray(graph.OfflineFeatures),
        };
        var compiled = new JsonObject
        {
            ["existingWays"] = compilation.ExistingWayCount,
            ["routeWays"] = compilation.Routes.Sum(r => r.WayCount),
            ["totalWays"] = compilation.Table.Ways.Length,
        };
        if (compilation.Table.WayWeights is not null) compiled["wayWeights"] = JsonDoubleArray(compilation.Table.WayWeights);
        root["compiled"] = compiled;
        return root;
    }

    public static JsonObject? BuildGenerationExtension(Biome biome, RouteCompileOptions? options = null)
    {
        if (!biome.HasRouteConfiguration) return null;
        var analysis = RequireCompilation(biome, options);
        var compilation = analysis.Compilation!;
        var graph = BuildGraph(biome);
        var routesNode = new JsonArray();
        foreach (var cr in compilation.Routes)
        {
            var offline = (cr.Definition.Branches ?? Array.Empty<RouteBranch>())
                .Where(b => b is not null && b.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect)
                .Select(b => b.Id)
                .ToArray();
            routesNode.Add(new JsonObject
            {
                ["id"] = cr.Definition.Id,
                ["weight"] = cr.Definition.Weight,
                ["compiledWays"] = cr.WayCount,
                ["offlineBranches"] = JsonStringArray(offline),
            });
        }
        var root = new JsonObject
        {
            ["schema"] = "bf-routes/1",
            ["runtimeModel"] = "linear-way-table",
            ["nativeBranchingSupported"] = false,
            ["note"] = "Routes select among linear ways in way.json; Rejoin/AlternateExit branches are compiled alternative linear ways, while DeadEnd/Reconnect branches and connection/region metadata are plan metadata only and are not executed by the native runtime.",
            ["routeCount"] = biome.Routes.Count,
            ["existingWays"] = compilation.ExistingWayCount,
            ["compiledRouteWays"] = compilation.Routes.Sum(r => r.WayCount),
            ["totalWays"] = compilation.Table.Ways.Length,
            ["routes"] = routesNode,
            ["offlineFeatures"] = JsonStringArray(graph.OfflineFeatures),
            ["summary"] = SummarizeCompilation(biome, compilation),
        };
        if (compilation.Table.WayWeights is not null) root["wayWeights"] = JsonDoubleArray(compilation.Table.WayWeights);

        var samples = new JsonArray();
        for (int seed = 0; seed <= 4; seed++)
        {
            var plan = PlanFromCompilation(biome, compilation, seed);
            samples.Add(new JsonObject
            {
                ["seed"] = seed,
                ["wayIndex"] = plan.WayIndex,
                ["way"] = JsonStringArray(plan.Way),
                ["rooms"] = JsonStringArray(plan.Rooms),
                ["roomNames"] = JsonStringArray(plan.RoomNames),
                ["routeId"] = plan.RouteId,
                ["exitBranch"] = plan.ExitBranchId,
                ["includedBranches"] = JsonStringArray(plan.IncludedBranchIds),
            });
        }
        root["sampleRuns"] = samples;
        return root;
    }


    private static RouteAnalysis RequireCompilation(Biome biome, RouteCompileOptions? options)
    {
        ArgumentNullException.ThrowIfNull(biome);
        var analysis = RouteCompiler.Analyze(biome, options ?? RouteCompileOptions.Default);
        if (analysis.Compilation is null)
        {
            var errors = analysis.Report.Issues.Where(i => i.Severity == IssueSeverity.Error).ToArray();
            throw new RouteCompileException(errors.Length > 0 ? errors : analysis.Report.Issues);
        }
        return analysis;
    }

    private static RoutePlan PlanFromCompilation(Biome biome, RouteCompilation compilation, int seed)
    {
        // Match runtime GraphPlan: select the linear way/pools deterministically, then resolve
        // procedural/hybrid logical rooms to concrete variant rows for this seed.
        var selection = GraphPlanBuilder.BuildWithVariants(compilation.Table, seed, biome.RoomPrefix, biome.BuildVariantMap());
        int wayIndex = -1;
        for (int i = 0; i < compilation.Table.Ways.Length; i++)
        {
            if (ReferenceEquals(compilation.Table.Ways[i], selection.Way)) { wayIndex = i; break; }
        }
        if (wayIndex < 0)
        {
            for (int i = 0; i < compilation.Table.Ways.Length; i++)
            {
                if (compilation.Table.Ways[i].SequenceEqual(selection.Way)) { wayIndex = i; break; }
            }
        }

        CompiledWay? meta = wayIndex >= 0 && wayIndex < compilation.WayMetadata.Count ? compilation.WayMetadata[wayIndex] : null;
        var roomNames = new string[selection.Rooms.Length];
        for (int i = 0; i < roomNames.Length; i++) roomNames[i] = StripPrefix(biome.RoomPrefix, selection.Rooms[i]);

        var steps = new List<RoutePlanStep>(selection.Rooms.Length);
        string? routeId;
        string? exitBranchId;
        IReadOnlyList<string> included;
        var offlineBranches = new List<RouteBranchInfo>();

        if (meta is not null)
        {
            for (int i = 0; i < selection.Rooms.Length; i++)
            {
                var slot = meta.Slots[i];
                steps.Add(new RoutePlanStep(
                    selection.Rooms[i], roomNames[i], slot.Pool, slot.SourcePool, meta.RouteId, slot.BranchId,
                    slot.StepId, slot.Role, slot.Region, slot.Connection, slot.Occurrence));
            }
            routeId = meta.RouteId;
            exitBranchId = meta.ExitBranchId;
            included = meta.IncludedBranches;
            var definition = biome.Routes.FirstOrDefault(r => r is not null && r.Id == meta.RouteId);
            if (definition is not null)
            {
                foreach (var branch in definition.Branches ?? Array.Empty<RouteBranch>())
                {
                    if (branch is null || branch.Kind is not (RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect)) continue;
                    offlineBranches.Add(BranchInfo(meta.RouteId, branch));
                }
            }
        }
        else
        {
            var occurrence = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < selection.Rooms.Length; i++)
            {
                string poolName = selection.Way[i];
                int occ = occurrence.GetValueOrDefault(poolName) + 1;
                occurrence[poolName] = occ;
                steps.Add(new RoutePlanStep(
                    selection.Rooms[i], roomNames[i], poolName, poolName, null, null, null,
                    RouteNodeRole.Main, 0, RouteConnection.Any, occ));
            }
            routeId = null;
            exitBranchId = null;
            included = Array.Empty<string>();
        }

        return new RoutePlan(seed, wayIndex, selection.Way, selection.Rooms, roomNames, routeId,
            exitBranchId, included, steps, offlineBranches);
    }

    private static string StripPrefix(string prefix, string value) =>
        prefix.Length > 0 && value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;

    internal static RouteBranchInfo BranchInfo(string routeId, RouteBranch branch) => new(
        routeId, branch.Id ?? "", branch.Kind, branch.Probability, branch.AfterStep, branch.RejoinStep,
        branch.Kind is RouteBranchKind.Rejoin or RouteBranchKind.AlternateExit,
        branch.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect,
        branch.Connection, branch.Region);

    private static string SummarizeCompilation(Biome biome, RouteCompilation compilation)
    {
        var sb = new StringBuilder();
        int routeCount = biome.Routes.Count;
        int compiledWays = compilation.Routes.Sum(r => r.WayCount);
        bool hasWeights = compilation.Table.PoolWeights is { Count: > 0 } || compilation.Table.WayWeights is not null;
        sb.Append($"Routes: {routeCount} declared, {compiledWays} compiled route way(s) + {compilation.ExistingWayCount} existing way(s) = {compilation.Table.Ways.Length} way(s); weights: {(hasWeights ? "present" : "none")}.\n");
        foreach (var cr in compilation.Routes)
        {
            var def = cr.Definition;
            var offline = (def.Branches ?? Array.Empty<RouteBranch>())
                .Where(b => b is not null && b.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect)
                .Select(b => $"{b.Id}({KindName(b.Kind)})")
                .ToArray();
            sb.Append($"Route '{def.Id}' weight {def.Weight}: {(def.Steps?.Count ?? 0)} step(s), {(def.Branches?.Count ?? 0)} branch(es), {cr.WayCount} compiled way(s)");
            if (offline.Length > 0) sb.Append($", offline-only: {string.Join(", ", offline)}");
            sb.Append('\n');
        }
        var graph = BuildGraph(biome);
        if (graph.OfflineFeatures.Count > 0)
            sb.Append($"Offline-only topology (modeled in route plan/graph extension, not executed by linear runtime): {string.Join(", ", graph.OfflineFeatures)}.\n");
        if (HasPlanOnlyMetadata(biome))
            sb.Append("Plan-only metadata (descriptive only; connection and regional progression are not executed by the native linear runtime).\n");
        return sb.ToString().TrimEnd('\n');
    }

    private static bool HasPlanOnlyMetadata(Biome biome)
    {
        static bool StepHas(RouteNodeDefinition? step) =>
            step is not null && (step.Connection != RouteConnection.Any || step.Region != 0);
        foreach (var route in biome.Routes)
        {
            if (route is null) continue;
            if ((route.Steps ?? Array.Empty<RouteNodeDefinition>()).Any(StepHas)) return true;
            foreach (var branch in route.Branches ?? Array.Empty<RouteBranch>())
            {
                if (branch is null) continue;
                if (branch.Connection != RouteConnection.Any || branch.Region != 0) return true;
                if ((branch.Steps ?? Array.Empty<RouteNodeDefinition>()).Any(StepHas)) return true;
            }
        }
        return false;
    }

    private static JsonObject RouteDefinitionJson(RouteDefinition route, RouteCompilation compilation)
    {
        var stepsNode = new JsonArray();
        foreach (var step in route.Steps ?? Array.Empty<RouteNodeDefinition>())
            if (step is not null) stepsNode.Add(StepJson(step));
        var branchesNode = new JsonArray();
        foreach (var branch in route.Branches ?? Array.Empty<RouteBranch>())
            if (branch is not null) branchesNode.Add(BranchJson(route.Id ?? "", branch));
        var compiled = compilation.Routes.FirstOrDefault(r => r.Definition.Id == route.Id);
        return new JsonObject
        {
            ["id"] = route.Id,
            ["weight"] = route.Weight,
            ["steps"] = stepsNode,
            ["branches"] = branchesNode,
            ["compiledWays"] = compiled?.WayCount ?? 0,
        };
    }

    private static JsonObject StepJson(RouteNodeDefinition step)
    {
        var obj = new JsonObject
        {
            ["id"] = step.Id,
            ["role"] = RoleName(step.Role),
            ["min"] = step.Min,
            ["max"] = step.Max,
            ["required"] = step.Required,
            ["probability"] = step.Probability,
            ["region"] = step.Region,
            ["connection"] = ConnectionName(step.Connection),
        };
        if (step.Pool is not null) obj["pool"] = step.Pool;
        else
        {
            obj["rooms"] = JsonStringArray(step.Rooms ?? Array.Empty<string>());
            if (step.Weights is { Count: > 0 })
            {
                var wn = new JsonObject();
                foreach (var (room, weight) in step.Weights) wn[room] = JsonValue.Create(weight);
                obj["weights"] = wn;
            }
        }
        return obj;
    }

    private static JsonObject BranchJson(string routeId, RouteBranch branch)
    {
        var obj = new JsonObject
        {
            ["id"] = branch.Id,
            ["kind"] = KindName(branch.Kind),
            ["probability"] = branch.Probability,
            ["afterStep"] = branch.AfterStep,
            ["runtimeCompiled"] = branch.Kind is RouteBranchKind.Rejoin or RouteBranchKind.AlternateExit,
            ["offlineOnly"] = branch.Kind is RouteBranchKind.DeadEnd or RouteBranchKind.Reconnect,
            ["connection"] = ConnectionName(branch.Connection),
            ["region"] = branch.Region,
        };
        if (branch.RejoinStep is { } rejoin) obj["rejoinStep"] = rejoin;
        var stepsNode = new JsonArray();
        foreach (var step in branch.Steps ?? Array.Empty<RouteNodeDefinition>())
            if (step is not null) stepsNode.Add(StepJson(step));
        obj["steps"] = stepsNode;
        return obj;
    }

    private static JsonObject GraphJson(RouteGraph graph)
    {
        var nodes = new JsonArray();
        foreach (var n in graph.Nodes)
        {
            var obj = new JsonObject
            {
                ["id"] = n.Id,
                ["route"] = n.RouteId,
                ["kind"] = NodeKindName(n.Kind),
                ["role"] = RoleName(n.Role),
                ["region"] = n.Region,
                ["connection"] = ConnectionName(n.Connection),
                ["offlineOnly"] = n.OfflineOnly,
                ["runtimeCompiled"] = n.RuntimeCompiled,
                ["probability"] = n.Probability,
                ["required"] = n.Required,
            };
            if (n.BranchId is not null) obj["branch"] = n.BranchId;
            if (n.StepId is not null) obj["step"] = n.StepId;
            if (n.Pool is not null) obj["pool"] = n.Pool;
            else obj["rooms"] = JsonStringArray(n.Rooms);
            nodes.Add(obj);
        }
        var edges = new JsonArray();
        foreach (var e in graph.Edges)
        {
            var obj = new JsonObject
            {
                ["from"] = e.From,
                ["to"] = e.To,
                ["kind"] = EdgeKindName(e.Kind),
                ["route"] = e.RouteId,
            };
            if (e.BranchId is not null) obj["branch"] = e.BranchId;
            edges.Add(obj);
        }
        var branches = new JsonArray();
        foreach (var b in graph.Branches)
        {
            var obj = new JsonObject
            {
                ["route"] = b.RouteId,
                ["id"] = b.BranchId,
                ["kind"] = KindName(b.Kind),
                ["probability"] = b.Probability,
                ["afterStep"] = b.AfterStep,
                ["runtimeCompiled"] = b.RuntimeCompiled,
                ["offlineOnly"] = b.OfflineOnly,
                ["connection"] = ConnectionName(b.Connection),
                ["region"] = b.Region,
            };
            if (b.RejoinStep is { } rejoin) obj["rejoinStep"] = rejoin;
            branches.Add(obj);
        }
        var routes = new JsonArray();
        foreach (var r in graph.Routes)
        {
            routes.Add(new JsonObject
            {
                ["id"] = r.RouteId,
                ["weight"] = r.Weight,
                ["entry"] = r.EntryNodeId,
                ["mainNodes"] = JsonStringArray(r.MainNodeIds),
                ["exitNodes"] = JsonStringArray(r.ExitNodeIds),
                ["offlineBranches"] = JsonStringArray(r.OfflineBranchIds),
            });
        }
        return new JsonObject
        {
            ["nodes"] = nodes,
            ["edges"] = edges,
            ["branches"] = branches,
            ["routes"] = routes,
            ["exits"] = JsonStringArray(graph.Exits),
            ["offlineFeatures"] = JsonStringArray(graph.OfflineFeatures),
        };
    }

    private static JsonArray JsonStringArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (string value in values) arr.Add(JsonValue.Create(value));
        return arr;
    }

    private static JsonArray JsonDoubleArray(IEnumerable<double> values)
    {
        var arr = new JsonArray();
        foreach (double value in values) arr.Add(JsonValue.Create(value));
        return arr;
    }

    private static string RoleName(RouteNodeRole role) => role switch
    {
        RouteNodeRole.Main => "main",
        RouteNodeRole.Entrance => "entrance",
        RouteNodeRole.Landmark => "landmark",
        RouteNodeRole.Treasure => "treasure",
        RouteNodeRole.Secret => "secret",
        RouteNodeRole.Encounter => "encounter",
        RouteNodeRole.Exit => "exit",
        _ => role.ToString().ToLowerInvariant(),
    };

    private static string ConnectionName(RouteConnection connection) => connection switch
    {
        RouteConnection.Any => "any",
        RouteConnection.Horizontal => "horizontal",
        RouteConnection.Vertical => "vertical",
        _ => connection.ToString().ToLowerInvariant(),
    };

    private static string KindName(RouteBranchKind kind) => kind switch
    {
        RouteBranchKind.Rejoin => "rejoin",
        RouteBranchKind.AlternateExit => "alternate-exit",
        RouteBranchKind.DeadEnd => "dead-end",
        RouteBranchKind.Reconnect => "reconnect",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static string NodeKindName(RouteGraphNodeKind kind) => kind switch
    {
        RouteGraphNodeKind.Entry => "entry",
        RouteGraphNodeKind.Step => "step",
        RouteGraphNodeKind.Exit => "exit",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static string EdgeKindName(RouteGraphEdgeKind kind) => kind switch
    {
        RouteGraphEdgeKind.Sequence => "sequence",
        RouteGraphEdgeKind.BranchEntry => "branch-entry",
        RouteGraphEdgeKind.BranchRejoin => "branch-rejoin",
        _ => kind.ToString().ToLowerInvariant(),
    };
}
