using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework.Tests;

public static class RouteTests
{
    private sealed class RouteFixture : IDisposable
    {
        public TestProject Project { get; } = new();

        public Biome Create(int combatCount = 8)
        {
            var b = Project.BaseBiome();
            b.AddRoom("Entrance", "rooms/a.json");
            for (int i = 1; i <= combatCount; i++) b.AddRoom("C" + i, "rooms/a.json");
            b.AddRoom("Landmark", "rooms/a.json");
            b.AddRoom("Treasure", "rooms/a.json");
            b.AddRoom("Exit", "rooms/a.json");
            b.AddRoom("VaultExit", "rooms/a.json");
            b.AddRoom("Secret", "rooms/a.json");
            b.AddRoom("Shortcut", "rooms/a.json");

            b.AddPool("start", "Entrance");
            b.AddPool("combat", [.. Enumerable.Range(1, combatCount).Select(i => "C" + i)]);
            b.AddPool("landmark", "Landmark");
            b.AddPool("treasure", "Treasure");
            b.AddPool("end", "Exit");
            b.AddPool("vault", "VaultExit");
            b.AddPool("secret", "Secret");
            b.AddPool("shortcut", "Shortcut");

            // Core validation still requires at least one legacy pool way; it also keeps every pool in use.
            b.AddWay("start", "combat", "landmark", "treasure", "end", "vault", "secret", "shortcut");
            b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            b.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            return b;
        }

        public Biome WithExampleRoute(int combatCount = 8, double routeWeight = 1000)
        {
            var b = Create(combatCount);
            b.AddRoute("main", routeWeight, route => route
                .Entrance("Entrance")
                .Pool("combat", 4, 7)
                .OptionalBranch("treasure", 0.25, branch => branch.Room("Treasure", RouteNodeRole.Treasure))
                .Landmark("Landmark")
                .Exit("Exit"));
            return b;
        }

        public void Dispose() => Project.Dispose();
    }

    private static string Strip(Biome biome, string id) =>
        id.StartsWith(biome.RoomPrefix, StringComparison.Ordinal) ? id[biome.RoomPrefix.Length..] : id;

    private static bool IsRouteSelection(SelectionPlan selection) =>
        selection.Way.Any(p => p.StartsWith("route:", StringComparison.Ordinal));

    private static SelectionPlan LegacyReference(WayTable table, int seed, string prefix)
    {
        if (table.Ways.Length == 0) throw new InvalidDataException("way.json has no ways");
        var rng = new DeterministicRandom(seed);
        var way = table.Ways[rng.Next(table.Ways.Length)];
        var left = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
        foreach (var (name, rooms) in table.Pools.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var mixed = (string[])rooms.Clone();
            rng.Shuffle(mixed);
            left[name] = new Queue<string>(mixed);
        }
        var chosen = new string[way.Length];
        for (int i = 0; i < way.Length; i++)
        {
            if (!left.TryGetValue(way[i], out var pool) || pool.Count == 0)
                throw new InvalidDataException("way.json asks pool '" + way[i] + "' for more rooms than it holds");
            chosen[i] = prefix + pool.Dequeue();
        }
        return new(way, chosen);
    }

    private sealed record LegacyWayShape(Dictionary<string, string[]> Pools, string[][] Ways);

    private static void Approx(double expected, double actual, double tolerance, string message)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException($"{message}: expected {expected} +/- {tolerance}, got {actual}");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("routes: feature is registered and a no-route biome is a strict no-op", () =>
        {
            Check.True(BiomeFeatures.All.Any(f => f.Name == "routes"), "routes feature registered");

            using var f = new RouteFixture();
            var biome = f.Create();
            Check.False(biome.HasRouteConfiguration, "fresh fixture has no route configuration");
            var report = biome.Validate(f.Project.Root);
            Fixtures.Clean(report);
            Check.False(report.Issues.Any(i => i.Code.StartsWith("BF54", StringComparison.Ordinal)), "no route issues on legacy biome");

            var legacy = biome.BuildWayTable();
            var routeTable = biome.BuildRouteWayTable();
            Check.SequenceEqual(legacy.Pools.Keys, routeTable.Pools.Keys, "pool keys unchanged");
            foreach (var key in legacy.Pools.Keys)
                Check.SequenceEqual(legacy.Pools[key], routeTable.Pools[key], "pool rooms unchanged: " + key);
            Check.SequenceEqual(legacy.Ways.Select(w => string.Join("|", w)), routeTable.Ways.Select(w => string.Join("|", w)), "ways unchanged");
            Check.True(routeTable.PoolWeights is null, "no pool weights added");
            Check.True(routeTable.WayWeights is null, "no way weights added");

            for (int seed = 0; seed < 60; seed++)
            {
                var legacyPlan = biome.Select(seed);
                var plan = RoutePlanner.Plan(biome, seed);
                Check.SequenceEqual(legacyPlan.Way, plan.Way, "same way seed " + seed);
                Check.SequenceEqual(legacyPlan.Rooms, plan.Rooms, "same rooms seed " + seed);
                Check.True(plan.RouteId is null && plan.ExitBranchId is null && plan.IncludedBranchIds.Count == 0, "legacy plan has no route metadata");
                Check.Equal(plan.Rooms.Length, plan.Steps.Count, "legacy steps cover all rooms");
                for (int i = 0; i < plan.Rooms.Length; i++)
                {
                    Check.Equal(Strip(biome, plan.Rooms[i]), plan.RoomNames[i], "legacy room name");
                    Check.Equal(plan.Way[i], plan.Steps[i].Pool, "legacy step pool");
                    Check.Equal(RouteNodeRole.Main, plan.Steps[i].Role, "legacy role");
                }
                Check.Equal(biome.Select(seed).Rooms.SequenceEqual(GraphPlanBuilder.Build(routeTable, seed, biome.RoomPrefix).Rooms), true, "GraphPlanBuilder matches legacy");
            }

            // Pin the exact original uniform algorithm for tables without weights.
            for (int seed = 0; seed < 150; seed++)
            {
                var expected = LegacyReference(legacy, seed, biome.RoomPrefix);
                var actual = GraphPlanBuilder.Build(routeTable, seed, biome.RoomPrefix);
                Check.SequenceEqual(expected.Way, actual.Way, "pinned way selection seed " + seed);
                Check.SequenceEqual(expected.Rooms, actual.Rooms, "pinned room selection seed " + seed);
            }

            // Example biome output remains untouched by the route feature (existing byte-level tests cover content too).
            Check.True(RoutePlanner.BuildPlanExtension(biome) is null, "no plan extension without routes");
            Check.True(RoutePlanner.BuildGenerationExtension(biome) is null, "no generation extension without routes");
            var noRouteFiles = BiomeCompiler.CreateFiles(biome, f.Project.Root).Files!;
            var noRoutePlan = JsonNode.Parse(noRouteFiles["plan/biome-plan.json"])!.AsObject();
            var noRouteGen = JsonNode.Parse(noRouteFiles["generation.json"])!.AsObject();
            Check.True(noRoutePlan["extensions"] is null, "no route artifact contributed for a no-route biome");
            Check.True(noRouteGen["extensions"] is null, "no route generation extension for a no-route biome");

            // Old way.json shape still parses with null weight maps.
            var parsedOld = WayTable.ParseWayJson("""{"pools":{"p":["A","B"]},"ways":[["p"]]}""");
            Check.True(parsedOld.PoolWeights is null && parsedOld.WayWeights is null, "old json has no weights");
            for (int seed = 0; seed < 40; seed++)
                Check.SequenceEqual(LegacyReference(parsedOld, seed, "").Rooms, GraphPlanBuilder.Build(parsedOld, seed, "").Rooms, "old table deterministic seed " + seed);
        });

        runner.Case("routes: weighted pool selection, weighted shuffle without replacement and JSON round-trip", () =>
        {
            using var p = new TestProject();
            var biome = p.BaseBiome();
            biome.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/a.json").AddRoom("C", "rooms/a.json").AddRoom("D", "rooms/a.json")
                .AddPool("p", "A", "B", "C", "D")
                .AddWay("p")
                .ConnectFrom("PrisonStart").ConnectTo("T_Courtyard")
                .AddEnemy("Zombie", minCombatRoomsBefore: 0);
            biome.SetRoomWeights("p", ("A", 4), ("B", 2), ("C", 1), ("D", 1));
            Check.Equal(4.0, biome.GetRoomWeights("p")!["A"], "GetRoomWeights snapshot");
            Check.Equal(4, biome.RoomWeights["p"].Count, "RoomWeights snapshot count");
            Fixtures.Clean(biome.Validate(p.Root));

            var table = RoutePlanner.BuildWayTable(biome);
            Check.True(table.WayWeights is null, "no way weights without route declarations");
            Check.True(table.PoolWeights is not null && table.PoolWeights.ContainsKey("p"), "pool weights emitted");
            Check.SequenceEqual(new[] { "A", "B", "C", "D" }, table.Pools["p"], "pool order preserved");
            Check.SequenceEqual(new[] { "p" }, table.Ways[0], "existing way preserved");

            // Statistical: first weighted shuffle pick is proportional to weights 4:2:1:1.
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int seed = 0; seed < 20000; seed++)
            {
                string room = Strip(biome, GraphPlanBuilder.Build(table, seed, biome.RoomPrefix).Rooms[0]);
                counts[room] = counts.GetValueOrDefault(room) + 1;
            }
            double freqA = counts.GetValueOrDefault("A") / 20000.0;
            double freqB = counts.GetValueOrDefault("B") / 20000.0;
            double freqC = counts.GetValueOrDefault("C") / 20000.0;
            double freqD = counts.GetValueOrDefault("D") / 20000.0;
            Check.True(freqA is > 0.46 and < 0.54, "A weighted ~50%: " + freqA);
            Check.True(freqB is > 0.21 and < 0.29, "B weighted ~25%: " + freqB);
            Check.True(freqC is > 0.09 and < 0.16, "C weighted ~12.5%: " + freqC);
            Check.True(freqD is > 0.09 and < 0.16, "D weighted ~12.5%: " + freqD);
            Check.Equal(20000, counts.Values.Sum(), "all draws counted");

            // Weighted shuffle without replacement: drawing the whole pool yields each room exactly once.
            var full = new Biome("BF_RouteWeightedFull")
            {
                DisplayName = "Weighted Full", FloorPattern = "assets/floor.png", Background = "assets/bg.png", EnemyCatalog = "data/enemies.json",
            };
            full.AddRoom("A", "rooms/a.json").AddRoom("B", "rooms/a.json").AddRoom("C", "rooms/a.json").AddRoom("D", "rooms/a.json")
                .AddPool("p", "A", "B", "C", "D").AddWay("p", "p", "p", "p")
                .ConnectFrom("PrisonStart").ConnectTo("T_Courtyard").AddEnemy("Zombie", minCombatRoomsBefore: 0)
                .SetRoomWeights("p", ("A", 4), ("B", 2), ("C", 1), ("D", 1));
            Fixtures.Clean(full.Validate(p.Root));
            var fullTable = RoutePlanner.BuildWayTable(full);
            for (int seed = 0; seed < 300; seed++)
            {
                var rooms = GraphPlanBuilder.Build(fullTable, seed, full.RoomPrefix).Rooms;
                Check.Equal(4, rooms.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms in weighted shuffle seed " + seed);
                Check.SequenceEqual(new[] { "A", "B", "C", "D" }, rooms.Select(r => Strip(full, r)).OrderBy(r => r, StringComparer.Ordinal), "all rooms once seed " + seed);
            }

            // Deterministic direct weighted index and argument validation.
            var rng = new DeterministicRandom(0);
            Check.Equal(0, rng.WeightedIndex([1.0, 0.0]), "zero weight never picked");
            Check.Equal(1, rng.WeightedIndex([0.0, 1.0]), "only positive weight picked");
            Check.Throws<ArgumentException>(() => new DeterministicRandom(1).WeightedIndex([]));
            Check.Throws<ArgumentException>(() => new DeterministicRandom(1).WeightedIndex([1.0, -1.0]));
            Check.Throws<ArgumentException>(() => new DeterministicRandom(1).WeightedIndex([0.0, 0.0]));
            Check.Throws<ArgumentException>(() => new DeterministicRandom(1).WeightedIndex([double.NaN]));

            // Additive JSON round-trip: ParseWayJson + GraphPlanBuilder match the in-memory table.
            string json = RoutePlanner.SerializeWayTable(table);
            Check.Contains(json, "\"poolWeights\"");
            Check.NotContains(json, "\"wayWeights\"");
            var parsed = WayTable.ParseWayJson(json);
            Check.True(parsed.PoolWeights is not null && parsed.WayWeights is null, "round-trip keeps only pool weights");
            Check.SequenceEqual(table.Pools["p"], parsed.Pools["p"], "round-trip pool rooms");
            Check.SequenceEqual(table.Ways[0], parsed.Ways[0], "round-trip ways");
            for (int seed = 0; seed < 120; seed++)
                Check.SequenceEqual(GraphPlanBuilder.Build(table, seed, biome.RoomPrefix).Rooms, GraphPlanBuilder.Build(parsed, seed, biome.RoomPrefix).Rooms, "round-trip selection seed " + seed);

            // Older parsers ignore unknown properties (additive schema compatibility).
            var legacyShape = JsonSerializer.Deserialize<LegacyWayShape>(json, WayTable.JsonOptions);
            Check.True(legacyShape is not null && legacyShape.Pools.ContainsKey("p") && legacyShape.Ways.Length == 1, "legacy JSON shape ignores weight keys");

            // Direct System.Text.Json serialization uses lowercase additive keys and omits null weights.
            var stjNode = JsonNode.Parse(JsonSerializer.Serialize(table, WayTable.JsonOptions))!.AsObject();
            Check.True(stjNode.ContainsKey("pools") && stjNode.ContainsKey("ways") && stjNode.ContainsKey("poolWeights"), "STJ serialization keys");
            Check.False(stjNode.ContainsKey("wayWeights"), "null wayWeights omitted");

            // RoutePlanner.Plan and Biome.BuildRouteWayTable follow the weighted table too.
            Check.SequenceEqual(table.Pools["p"], biome.BuildRouteWayTable().Pools["p"], "Biome.BuildRouteWayTable weighted table");
            for (int seed = 0; seed < 80; seed++)
            {
                var plan = RoutePlanner.Plan(biome, seed);
                var selection = GraphPlanBuilder.Build(table, seed, biome.RoomPrefix);
                Check.SequenceEqual(selection.Way, plan.Way, "weighted plan way seed " + seed);
                Check.SequenceEqual(selection.Rooms, plan.Rooms, "weighted plan rooms seed " + seed);
            }

            // Invalid weights and invalid weight references are caught.
            Check.Throws<ArgumentException>(() => biome.SetRoomWeight("p", "A", 0), "Room weight must be finite and greater than 0");
            Check.Throws<ArgumentException>(() => biome.SetRoomWeight("p", "A", double.NaN));
            var badPool = p.MinimalBiome().SetRoomWeight("nope", "A", 2);
            Fixtures.HasError(badPool.Validate(p.Root), RouteValidationCodes.InvalidPoolWeight, "unknown pool");
            var badRoom = p.MinimalBiome().SetRoomWeight("p", "NotInPool", 2);
            Fixtures.HasError(badRoom.Validate(p.Root), RouteValidationCodes.InvalidPoolWeight, "not in pool");
        });

        runner.Case("routes: explicit room weights compile into synthetic pool weights", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create(2);
            b.AddRoute("main", 1000, route => route
                .Entrance("Entrance")
                .Rooms(["C1", "C2"], weights: new Dictionary<string, double> { ["C1"] = 3, ["C2"] = 1 })
                .Landmark("Landmark")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(f.Project.Root));
            var table = b.BuildRouteWayTable();
            Check.True(table.PoolWeights is not null, "explicit step weights emitted");
            KeyValuePair<string, Dictionary<string, double>>? stepWeights = table.PoolWeights!.FirstOrDefault(kv => kv.Value.ContainsKey("C1") && kv.Value.ContainsKey("C2"));
            Check.True(stepWeights is not null && stepWeights.Value.Key.StartsWith("route:main:step:", StringComparison.Ordinal), "synthetic step pool carries weights");
            Check.Equal(3.0, stepWeights!.Value.Value["C1"]);
            Check.Equal(1.0, stepWeights.Value.Value["C2"]);

            int c1 = 0, c2 = 0, total = 0;
            for (int seed = 0; seed < 12000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                if (!IsRouteSelection(selection)) continue; // skip rare legacy way
                var rooms = selection.Rooms.Select(r => Strip(b, r)).ToArray();
                total++;
                string pick = rooms[1];
                if (pick == "C1") c1++; else if (pick == "C2") c2++;
            }
            Check.True(total > 11000, "route selected most seeds: " + total);
            double ratio = (double)c1 / Math.Max(1, c1 + c2);
            Check.True(ratio is > 0.70 and < 0.80, "C1 weight 3:1 ratio ~75%: " + ratio);

            // Full route table JSON round-trip preserves pools, ways, poolWeights and wayWeights.
            string json = RoutePlanner.SerializeWayTable(table);
            Check.Contains(json, "\"poolWeights\"");
            Check.Contains(json, "\"wayWeights\"");
            var parsed = WayTable.ParseWayJson(json);
            Check.True(parsed.PoolWeights is not null && parsed.WayWeights is not null, "round-trip route table keeps both weight maps");
            Check.Equal(table.WayWeights!.Length, parsed.WayWeights!.Length, "wayWeights length");
            for (int i = 0; i < table.WayWeights.Length; i++) Approx(table.WayWeights[i], parsed.WayWeights[i], 1e-12, "way weight " + i);
            for (int seed = 0; seed < 150; seed++)
            {
                var expected = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                var actual = GraphPlanBuilder.Build(parsed, seed, b.RoomPrefix);
                Check.SequenceEqual(expected.Way, actual.Way, "route round-trip way seed " + seed);
                Check.SequenceEqual(expected.Rooms, actual.Rooms, "route round-trip rooms seed " + seed);
            }
            var legacyShape = JsonSerializer.Deserialize<LegacyWayShape>(json, WayTable.JsonOptions);
            Check.True(legacyShape is not null && legacyShape.Pools.ContainsKey("combat") && legacyShape.Ways.Length == table.Ways.Length, "legacy JSON shape ignores route weight maps");
        });

        runner.Case("routes: mandatory room inside a shared pool is reserved and excluded from random draws", () =>
        {
            using var p = new TestProject();
            var b = p.BaseBiome();
            b.AddRoom("Entrance", "rooms/a.json").AddRoom("X", "rooms/a.json").AddRoom("Y", "rooms/a.json")
                .AddRoom("L", "rooms/a.json").AddRoom("Exit", "rooms/a.json");
            b.AddPool("start", "Entrance").AddPool("combat", "X", "Y", "L").AddPool("end", "Exit");
            b.AddWay("start", "combat", "end");
            b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard").AddEnemy("Zombie", minCombatRoomsBefore: 0);
            b.AddRoute("main", 1000, route => route
                .Entrance("Entrance")
                .Pool("combat", 2, 2)
                .Landmark("L")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(p.Root));
            var table = b.BuildRouteWayTable();
            Check.SequenceEqual(new[] { "X", "Y" }, table.Pools["route:main:pool:combat"], "shared-pool landmark reserved from derived pool");
            Check.SequenceEqual(new[] { "L" }, table.Pools.Values.Single(v => v.Length == 1 && v[0] == "L"), "landmark has its own singleton pool");
            int seen = 0;
            for (int seed = 0; seed < 400; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                if (plan.RouteId != "main") continue;
                seen++;
                Check.SequenceEqual(new[] { "Entrance", "X", "Y", "L", "Exit" }, plan.RoomNames.OrderBy(n => n == "Entrance" ? 0 : n == "X" ? 1 : n == "Y" ? 2 : n == "L" ? 3 : 4), "runtime order");
                Check.Equal(plan.RoomNames.Length, plan.RoomNames.Distinct(StringComparer.Ordinal).Count(), "landmark never drawn twice seed " + seed);
                Check.Equal(1, plan.RoomNames.Count(n => n == "L"), "mandatory landmark once seed " + seed);
            }
            Check.True(seen > 300, "route selected most seeds: " + seen);
        });

        runner.Case("routes: broad declaration compiles variable counts, mandatory landmark and optional branch", () =>
        {
            using var f = new RouteFixture();
            var biome = f.WithExampleRoute();
            Fixtures.Clean(biome.Validate(f.Project.Root));

            var table = biome.BuildRouteWayTable();
            Check.SequenceEqual(biome.Ways[0], table.Ways[0], "existing way stays first and unchanged");
            Check.Equal(9, table.Ways.Length, "1 legacy + 4 counts x 2 branch states = 9 ways");
            Check.True(table.WayWeights is not null && table.WayWeights.Length == 9, "way weights parallel ways");
            Check.Equal(1.0, table.WayWeights![0], "legacy way weight 1");
            Approx(1000.0, table.WayWeights.Skip(1).Sum(), 1e-6, "route way weights sum to route weight");
            Check.True(table.Pools.ContainsKey("route:main:pool:combat"), "derived pool for combat");
            Check.SequenceEqual(Enumerable.Range(1, 8).Select(i => "C" + i), table.Pools["route:main:pool:combat"], "derived combat pool preserved");
            Check.Equal(table.WayWeights.Skip(1).Distinct().Count() > 1, true, "branch probability yields distinct way weights");

            var countHistogram = new Dictionary<int, int>();
            int branchIncluded = 0, routePlans = 0, legacyPlans = 0;
            for (int seed = 0; seed < 20000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, biome.RoomPrefix);
                var names = selection.Rooms.Select(r => Strip(biome, r)).ToArray();
                Check.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms seed " + seed);
                bool isLegacy = !IsRouteSelection(selection);
                if (isLegacy) { legacyPlans++; continue; }
                routePlans++;
                Check.Equal("Entrance", names[0], "route starts at Entrance");
                Check.Equal("Exit", names[^1], "route ends at Exit");
                Check.Equal(1, names.Count(n => n == "Landmark"), "mandatory landmark present once");
                int combatCount = selection.Way.Count(p => p == "route:main:pool:combat");
                countHistogram[combatCount] = countHistogram.GetValueOrDefault(combatCount) + 1;
                bool hasTreasure = names.Contains("Treasure");
                if (hasTreasure)
                {
                    branchIncluded++;
                    Check.True(Array.IndexOf(names, "Treasure") < Array.IndexOf(names, "Landmark"), "treasure detour runs before Landmark");
                }
                Check.False(names.Contains("VaultExit") || names.Contains("Secret") || names.Contains("Shortcut"), "no non-route rooms in route way");
            }
            Check.Equal(20000, routePlans + legacyPlans, "all seeds accounted for");
            Check.True(routePlans > 19000, "route dominates with weight 1000: " + routePlans);
            foreach (int count in new[] { 4, 5, 6, 7 })
            {
                Check.True(countHistogram.ContainsKey(count), "count observed: " + count);
                double frequency = countHistogram[count] / (double)routePlans;
                Check.True(frequency is > 0.19 and < 0.31, $"count {count} uniformly distributed: {frequency}");
            }
            Check.True(countHistogram.Keys.All(k => k is >= 4 and <= 7), "counts stay within 4..7");
            double branchRate = branchIncluded / (double)routePlans;
            Check.True(branchRate is > 0.22 and < 0.28, "optional treasure branch ~25%: " + branchRate);

            // Determinism, runtime compatibility with GraphPlanBuilder and step metadata.
            for (int seed = 0; seed < 120; seed++)
            {
                var a = RoutePlanner.Plan(biome, seed);
                var b = RoutePlanner.Plan(biome, seed);
                var c = biome.PlanRoute(seed);
                Check.SequenceEqual(a.Way, b.Way, "plan deterministic way seed " + seed);
                Check.SequenceEqual(a.Rooms, b.Rooms, "plan deterministic rooms seed " + seed);
                Check.SequenceEqual(a.Way, c.Way, "Biome.PlanRoute way seed " + seed);
                Check.SequenceEqual(a.Rooms, c.Rooms, "Biome.PlanRoute rooms seed " + seed);
                var selection = GraphPlanBuilder.Build(table, seed, biome.RoomPrefix);
                Check.SequenceEqual(selection.Way, a.Way, "plan matches runtime way seed " + seed);
                Check.SequenceEqual(selection.Rooms, a.Rooms, "plan matches runtime rooms seed " + seed);
                Check.Equal(a.Rooms.Length, a.Steps.Count, "steps align with rooms");
                Check.Contains(a.Describe(), "seed " + seed);
                if (a.RouteId is null) continue;
                Check.Equal("main", a.RouteId);
                Check.Equal(RouteNodeRole.Entrance, a.Steps[0].Role);
                Check.Equal("Entrance", a.Steps[0].RoomName);
                var landmarkStep = a.Steps.Single(s => s.Role == RouteNodeRole.Landmark);
                Check.Equal("Landmark", landmarkStep.RoomName);
                Check.True(landmarkStep.SourcePool is null && landmarkStep.Pool.StartsWith("route:main:step:", StringComparison.Ordinal), "landmark uses explicit synthetic pool");
                Check.Equal(RouteNodeRole.Exit, a.Steps[^1].Role);
                var combatSteps = a.Steps.Where(s => s.SourcePool == "combat").ToArray();
                Check.True(combatSteps.Length is >= 4 and <= 7, "combat step count range");
                Check.SequenceEqual(Enumerable.Range(1, combatSteps.Length), combatSteps.Select(s => s.Occurrence), "occurrence numbers");
                Check.True(combatSteps.All(s => s.Role == RouteNodeRole.Main && s.BranchId is null), "combat metadata");
                bool treasure = a.RoomNames.Contains("Treasure");
                Check.Equal(treasure, a.IncludedBranchIds.Contains("treasure"), "included branch matches room");
                Check.Equal(treasure, a.Steps.Any(s => s.BranchId == "treasure" && s.Role == RouteNodeRole.Treasure), "branch step metadata");
                Check.Equal(0, a.OfflineBranches.Count, "no offline branches");
            }
        });

        runner.Case("routes: optional rooms, alternate exits and multiple exits compile to weighted ways", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create();
            b.AddRoute("main", 1000, route => route
                .Entrance("Entrance")
                .Pool("combat", 4, 4)
                .OptionalRoom("Secret", 0.4, RouteNodeRole.Secret)
                .Landmark("Landmark")
                .AlternateExitBranch("vault", 0.1, branch => branch
                    .Room("Treasure", RouteNodeRole.Treasure)
                    .Room("VaultExit", RouteNodeRole.Exit))
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(f.Project.Root));
            var table = b.BuildRouteWayTable();
            Check.Equal(5, table.Ways.Length, "1 legacy + 2 secret states + 2 alternate-exit states");
            Approx(1000.0, table.WayWeights!.Skip(1).Sum(), 1e-6, "route weights sum to route weight");

            int routeWays = 0, altExit = 0, secret = 0, altAndSecret = 0;
            for (int seed = 0; seed < 20000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                var names = selection.Rooms.Select(r => Strip(b, r)).ToArray();
                Check.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms seed " + seed);
                if (!IsRouteSelection(selection)) continue; // legacy way
                routeWays++;
                bool isAlt = names.Contains("VaultExit");
                bool hasSecret = names.Contains("Secret");
                if (isAlt)
                {
                    altExit++;
                    Check.Equal("VaultExit", names[^1], "alternate exit ends the chain");
                    Check.False(names.Contains("Exit"), "main Exit absent on alternate exit way");
                    Check.True(selection.Way[^1].Contains(":branch:vault:step:", StringComparison.Ordinal), "synthetic alternate pool used");
                    Check.True(selection.Way[^1].Contains(":branch:vault:step:", StringComparison.Ordinal), "last slot is alternate branch exit");
                }
                else
                {
                    Check.Equal("Exit", names[^1], "main route ends at Exit");
                    Check.False(names.Contains("Treasure") || names.Contains("VaultExit"), "alternate branch absent on main way");
                }
                if (hasSecret) secret++;
                if (isAlt && hasSecret) altAndSecret++;
            }
            Check.True(routeWays > 19000, "route selected most seeds: " + routeWays);
            double altRate = altExit / (double)routeWays;
            double secretRate = secret / (double)routeWays;
            double bothRate = altAndSecret / (double)routeWays;
            Check.True(altRate is > 0.08 and < 0.12, "alternate exit ~10%: " + altRate);
            Check.True(secretRate is > 0.36 and < 0.44, "optional room ~40%: " + secretRate);
            Check.True(bothRate is > 0.025 and < 0.055, "independent choices ~4%: " + bothRate);

            // Plan metadata for both exit modes.
            bool sawMain = false, sawAlt = false;
            for (int seed = 0; seed < 400 && !(sawMain && sawAlt); seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                if (plan.RouteId != "main") continue;
                if (plan.ExitBranchId == "vault")
                {
                    sawAlt = true;
                    Check.Equal("VaultExit", plan.RoomNames[^1]);
                    Check.True(plan.IncludedBranchIds.Contains("vault"), "alternate branch included");
                    Check.Equal(RouteNodeRole.Exit, plan.Steps[^1].Role);
                    Check.Equal("vault", plan.Steps[^1].BranchId);
                }
                else
                {
                    sawMain = true;
                    Check.True(plan.ExitBranchId is null, "main exit has no exit branch");
                    Check.Equal("Exit", plan.RoomNames[^1]);
                    Check.False(plan.IncludedBranchIds.Contains("vault"), "alternate branch not included");
                }
                var secretStep = plan.Steps.FirstOrDefault(s => s.RoomName == "Secret");
                if (secretStep is not null)
                {
                    Check.Equal(RouteNodeRole.Secret, secretStep.Role);
                    Check.Equal("Secret", secretStep.RoomName);
                }
                Check.Equal(plan.RoomNames.Contains("Secret"), plan.RoomNames.Count(n => n == "Secret") == 1, "secret at most once");
            }
            Check.True(sawMain && sawAlt, "both main and alternate exit ways observed");

            // Graph exposes main exit plus the alternate exit node.
            var graph = RoutePlanner.BuildGraph(b);
            Check.Equal(2, graph.Exits.Count, "main exit and alternate exit in graph");
            Check.True(graph.Branches.Any(br => br.BranchId == "vault" && br.Kind == RouteBranchKind.AlternateExit && br.RuntimeCompiled && !br.OfflineOnly), "alternate exit branch metadata");
            var extBranch = RoutePlanner.BuildPlanExtension(b)!["graph"]!["branches"]!.AsArray()
                .Single(n => n!["id"]!.GetValue<string>() == "vault")!;
            Check.True(extBranch["runtimeCompiled"]!.GetValue<bool>(), "alternate exit marked runtime-compiled as linear way");
            Check.False(extBranch["offlineOnly"]!.GetValue<bool>(), "alternate exit is not offline-only");
            Check.Contains(RoutePlanner.BuildPlanExtension(b)!["note"]!.GetValue<string>(), "deterministic alternative linear ways");
            var altBranchNodeIds = graph.Nodes.Where(n => n.BranchId == "vault").Select(n => n.Id).ToArray();
            Check.Equal(2, altBranchNodeIds.Length, "two alternate branch nodes");
            Check.True(graph.Exits.Contains(altBranchNodeIds[^1]), "alternate exit node listed in exits");
            Check.True(graph.Edges.Any(e => e.Kind == RouteGraphEdgeKind.BranchEntry && e.BranchId == "vault" && e.To == altBranchNodeIds[0]), "alternate exit branch entry edge");
            Check.False(graph.Edges.Any(e => e.Kind == RouteGraphEdgeKind.BranchRejoin && e.BranchId == "vault"), "alternate exit does not rejoin main");
        });

        runner.Case("routes: dead-end and reconnect topology stay offline and are emitted in graph and extensions", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create();
            b.AddRoute("main", 1000, route => route
                .Entrance("Entrance")
                .ReconnectBranch("shortcut", 2, branch => branch.Room("Shortcut", RouteNodeRole.Main))
                .Pool("combat", 4, 4)
                .DeadEndBranch("cellar", branch => branch.Room("Secret", RouteNodeRole.Secret))
                .Landmark("Landmark")
                .Exit("Exit"));
            var report = b.Validate(f.Project.Root);
            Check.True(report.IsValid, report.Format());
            Fixtures.HasWarning(report, RouteValidationCodes.OfflineOnlyBranch);
            Check.Equal(2, report.Issues.Count(i => i.Code == RouteValidationCodes.OfflineOnlyBranch), "one warning per offline-only branch");
            var offlineWarnings = report.Issues.Where(i => i.Code == RouteValidationCodes.OfflineOnlyBranch).ToArray();
            Check.True(offlineWarnings.All(i => i.Message.Contains("offline/plan metadata only", StringComparison.Ordinal) &&
                i.Message.Contains("not compiled into runtime ways", StringComparison.Ordinal)), "offline branch warnings are explicit");
            Fixtures.HasWarning(RoutePlanner.Validate(b), RouteValidationCodes.OfflineOnlyBranch);

            var graph = RoutePlanner.BuildGraph(b);
            Check.Equal(2, graph.Branches.Count, "both offline branches modeled in graph");
            var dead = graph.Branches.Single(br => br.BranchId == "cellar");
            var reconn = graph.Branches.Single(br => br.BranchId == "shortcut");
            Check.True(dead.Kind == RouteBranchKind.DeadEnd && dead.OfflineOnly && !dead.RuntimeCompiled, "dead-end offline flags");
            Check.True(reconn.Kind == RouteBranchKind.Reconnect && reconn.OfflineOnly && !reconn.RuntimeCompiled, "reconnect offline flags");
            Check.Contains(string.Join(",", graph.OfflineFeatures), "dead-end:main:cellar");
            Check.Contains(string.Join(",", graph.OfflineFeatures), "reconnect:main:shortcut");
            var secretNode = graph.Nodes.Single(n => n.StepId is not null && n.Rooms.Contains("Secret"));
            var shortcutNode = graph.Nodes.Single(n => n.StepId is not null && n.Rooms.Contains("Shortcut"));
            Check.True(secretNode.OfflineOnly && !secretNode.RuntimeCompiled, "secret node offline");
            Check.True(shortcutNode.OfflineOnly && !shortcutNode.RuntimeCompiled, "shortcut node offline");
            Check.False(graph.Edges.Any(e => e.From == secretNode.Id), "dead end has no outgoing edge");
            Check.False(graph.Exits.Contains(secretNode.Id) || graph.Exits.Contains(shortcutNode.Id), "offline nodes are not exits");
            var mainNodeIds = graph.Routes.Single().MainNodeIds;
            Check.True(graph.Edges.Any(e => e.From == shortcutNode.Id && e.To == mainNodeIds[2] && e.Kind == RouteGraphEdgeKind.BranchRejoin && e.BranchId == "shortcut"), "reconnect edge targets RejoinStep node");
            Check.True(graph.Edges.Any(e => e.To == shortcutNode.Id && e.Kind == RouteGraphEdgeKind.BranchEntry && e.From == mainNodeIds[0]), "reconnect attaches after Entrance");

            var table = b.BuildRouteWayTable();
            Check.Equal(2, table.Ways.Length, "only 1 legacy + 1 runtime route way");
            Check.False(table.Pools.Keys.Any(k => k.StartsWith("route:", StringComparison.Ordinal) && (k.Contains("cellar", StringComparison.Ordinal) || k.Contains("shortcut", StringComparison.Ordinal))), "offline branch has no synthetic pool");
            Check.False(table.Pools.Where(kv => kv.Key.StartsWith("route:", StringComparison.Ordinal)).Any(kv => kv.Value.Contains("Secret") || kv.Value.Contains("Shortcut")), "offline branch rooms never become compiled pool candidates");
            int offlineRouteSeeds = 0;
            for (int seed = 0; seed < 500; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                Check.Equal(plan.RoomNames.Distinct(StringComparer.Ordinal).Count(), plan.RoomNames.Length, "no duplicate rooms seed " + seed);
                if (plan.RouteId == "main")
                {
                    offlineRouteSeeds++;
                    Check.False(plan.RoomNames.Contains("Secret") || plan.RoomNames.Contains("Shortcut"), "offline branch rooms never execute seed " + seed);
                    Check.SequenceEqual(new[] { "shortcut", "cellar" }, plan.OfflineBranches.Select(o => o.BranchId).ToArray(), "plan reports offline branches");
                    Check.True(plan.OfflineBranches.All(o => o.OfflineOnly && !o.RuntimeCompiled), "offline branch flags in plan");
                }
            }
            Check.True(offlineRouteSeeds > 400, "route selected most seeds: " + offlineRouteSeeds);

            string summary = RoutePlanner.Summarize(b);
            Check.Contains(summary, "offline-only");
            Check.Contains(summary, "not executed by linear runtime");
            Check.Contains(summary, "cellar(dead-end)");
            Check.Contains(summary, "shortcut(reconnect)");

            var compiled = BiomeCompiler.CreateFiles(b, f.Project.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, "warning-only route config still compiles");
            var files = compiled.Files!;
            var planExt = JsonNode.Parse(files["plan/biome-plan.json"])!["extensions"]!["routes"]!.AsObject();
            Check.Equal("bf-routes-plan/1", planExt["schema"]!.GetValue<string>());
            Check.Contains(planExt["note"]!.GetValue<string>(), "offline/plan metadata only");
            Check.Contains(planExt["note"]!.GetValue<string>(), "not executed by the native linear runtime");
            var extGraph = planExt["graph"]!.AsObject();
            Check.Contains(extGraph["offlineFeatures"]!.ToJsonString(), "dead-end:main:cellar");
            Check.Contains(extGraph["offlineFeatures"]!.ToJsonString(), "reconnect:main:shortcut");
            Check.True(extGraph["nodes"]!.AsArray().Any(n => n!["offlineOnly"]!.GetValue<bool>() && n["rooms"]?.ToJsonString().Contains("Secret") == true), "plan extension marks offline node");
            Check.True(extGraph["branches"]!.AsArray().Any(n => n!["kind"]!.GetValue<string>() == "dead-end" && n!["offlineOnly"]!.GetValue<bool>() && !n["runtimeCompiled"]!.GetValue<bool>()), "plan extension dead-end branch");
            var genExt = JsonNode.Parse(files["generation.json"])!["extensions"]!["routes"]!.AsObject();
            Check.Equal("bf-routes/1", genExt["schema"]!.GetValue<string>());
            Check.Equal(false, genExt["nativeBranchingSupported"]!.GetValue<bool>());
            Check.Contains(genExt["note"]!.GetValue<string>(), "plan metadata only");
            Check.Contains(genExt["offlineFeatures"]!.ToJsonString(), "reconnect:main:shortcut");
            Check.Contains(genExt["routes"]![0]!["offlineBranches"]!.ToJsonString(), "cellar");
            Check.Equal(5, genExt["sampleRuns"]!.AsArray().Count, "five sample runs");
            foreach (var sample in genExt["sampleRuns"]!.AsArray())
            {
                if (sample!["routeId"]?.GetValue<string>() != "main") continue;
                Check.False(sample["roomNames"]!.ToJsonString().Contains("Secret"), "offline dead-end room absent from sample");
                Check.False(sample["roomNames"]!.ToJsonString().Contains("Shortcut"), "offline reconnect room absent from sample");
            }
        });

        runner.Case("routes: multiple weighted routes, legacy coexistence and graph inspection metadata", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create();
            b.AddRoute("long", 3, route => route
                .Entrance("Entrance")
                .Pool("combat", 2, 3, region: 0, connection: RouteConnection.Horizontal)
                .Landmark("Landmark", region: 1, connection: RouteConnection.Vertical)
                .Exit("Exit", region: 2));
            b.AddRoute("short", 1, route => route
                .Entrance("Entrance")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(f.Project.Root));
            Check.Equal(2, b.Routes.Count, "two declared routes");
            var table = b.BuildRouteWayTable();
            Check.Equal(1 + 2 + 1, table.Ways.Length, "legacy + 2 long variants + 1 short");
            Check.SequenceEqual(new[] { 1.0, 1.5, 1.5, 1.0 }, table.WayWeights!.Select(w => Math.Round(w, 9)), "route weights normalize across variants");

            var wayCounts = new int[table.Ways.Length];
            for (int seed = 0; seed < 20000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                int index = Array.FindIndex(table.Ways, w => ReferenceEquals(w, selection.Way));
                Check.True(index >= 0, "selected way found");
                wayCounts[index]++;
                var names = selection.Rooms.Select(r => Strip(b, r)).ToArray();
                Check.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms seed " + seed);
            }
            // Expected probabilities: legacy 1/5, long 3/5 (split evenly), short 1/5.
            double[] expected = [0.2, 0.3, 0.3, 0.2];
            for (int i = 0; i < expected.Length; i++)
            {
                double actual = wayCounts[i] / 20000.0;
                Check.True(Math.Abs(actual - expected[i]) < 0.02, $"way {i} distribution {actual} ~ {expected[i]}");
            }

            // Plan metadata: region, connection and role come from the selected route.
            bool sawLong = false, sawShort = false, sawLegacy = false;
            for (int seed = 0; seed < 400 && !(sawLong && sawShort && sawLegacy); seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                var landmark = plan.Steps.FirstOrDefault(s => s.RoomName == "Landmark");
                if (plan.RouteId == "long")
                {
                    sawLong = true;
                    Check.True(landmark is not null, "long plan has Landmark");
                    Check.Equal(1, landmark!.Region);
                    Check.Equal(RouteConnection.Vertical, landmark.Connection);
                    Check.Equal(RouteNodeRole.Landmark, landmark.Role);
                    Check.True(plan.Steps.Where(s => s.SourcePool == "combat").All(s => s.Connection == RouteConnection.Horizontal && s.Region == 0), "combat metadata");
                    Check.Equal(2, plan.Steps[^1].Region);
                }
                else if (plan.RouteId == "short")
                {
                    sawShort = true;
                    Check.Equal(2, plan.RoomNames.Length, "short route has entrance and exit only");
                    Check.Equal("Entrance", plan.RoomNames[0]);
                    Check.Equal("Exit", plan.RoomNames[1]);
                }
                else
                {
                    sawLegacy = true;
                    Check.True(plan.RouteId is null, "legacy plan has no route id");
                }
            }
            Check.True(sawLong && sawShort && sawLegacy, "all route/legacy selections observed");
            Check.SequenceEqual(RoutePlanner.Plan(b, 7).Way, RoutePlanner.Plan(b, 7).Way, "deterministic");

            var graph = RoutePlanner.BuildGraph(b);
            Check.Equal(2, graph.Routes.Count, "two graph routes");
            var longRoute = graph.Routes.Single(r => r.RouteId == "long");
            Check.Equal(4, longRoute.MainNodeIds.Count, "long route has 4 main step nodes");
            var longNodes = graph.Nodes.Where(n => n.RouteId == "long").ToArray();
            Check.Equal(5, longNodes.Length, "entry + Entrance + combat + Landmark + Exit");
            var poolNode = longNodes.Single(n => n.Pool == "combat");
            Check.Equal(RouteGraphNodeKind.Step, poolNode.Kind);
            Check.Equal(0, poolNode.Region);
            Check.Equal(RouteConnection.Horizontal, poolNode.Connection);
            var landmarkNode = longNodes.Single(n => n.Role == RouteNodeRole.Landmark);
            Check.Equal(1, landmarkNode.Region);
            Check.Equal(RouteConnection.Vertical, landmarkNode.Connection);
            var exitNode = longNodes.Single(n => n.Kind == RouteGraphNodeKind.Exit);
            Check.Equal(2, exitNode.Region);
            Check.Equal(2, graph.Exits.Count, "each route contributes its main exit");
            Check.Equal(2, graph.Exits.Distinct(StringComparer.Ordinal).Count(), "exits are distinct per route");
            Check.Equal(graph.Routes.Sum(r => r.MainNodeIds.Count), graph.Edges.Count, "entry edge + sequence edges per route");
            bool Reachable(RouteGraph g, string from, string to)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal) { from };
                var queue = new Queue<string>();
                queue.Enqueue(from);
                while (queue.Count > 0)
                {
                    string at = queue.Dequeue();
                    if (at == to) return true;
                    foreach (var edge in g.Edges.Where(e => e.From == at))
                        if (seen.Add(edge.To)) queue.Enqueue(edge.To);
                }
                return false;
            }
            foreach (var route in graph.Routes)
                foreach (var exitId in route.ExitNodeIds)
                    Check.True(Reachable(graph, route.EntryNodeId, exitId), $"exit {exitId} reachable from entry of {route.RouteId}");
            Check.True(graph.Nodes.Where(n => !n.OfflineOnly).All(n => Reachable(graph, n.RouteId + ":@entry", n.Id)), "every runtime graph node reachable from entry");

            // Rejoin branch graph edges (separate example route): returns to the next main step.
            using var f2 = new RouteFixture();
            var rejoinBiome = f2.WithExampleRoute();
            var rejoinGraph = RoutePlanner.BuildGraph(rejoinBiome);
            var mainIds = rejoinGraph.Routes.Single().MainNodeIds;
            var branchNodes = rejoinGraph.Nodes.Where(n => n.BranchId == "treasure").ToArray();
            Check.Equal(1, branchNodes.Length, "one branch node");
            Check.True(rejoinGraph.Edges.Any(e => e.Kind == RouteGraphEdgeKind.BranchEntry && e.BranchId == "treasure" && e.From == mainIds[1] && e.To == branchNodes[0].Id), "branch entry from combat step");
            Check.True(rejoinGraph.Edges.Any(e => e.Kind == RouteGraphEdgeKind.BranchRejoin && e.BranchId == "treasure" && e.From == branchNodes[0].Id && e.To == mainIds[2]), "branch rejoins Landmark step");
            Check.False(branchNodes[0].OfflineOnly, "rejoin branch runtime compiled");

            string summary = RoutePlanner.Summarize(b);
            Check.Contains(summary, "Routes: 2 declared, 3 compiled route way(s) + 1 existing way(s) = 4 way(s)");
            Check.Contains(summary, "Route 'long' weight 3");
            Check.Contains(summary, "Route 'short' weight 1");
            Check.Contains(summary, "Plan-only metadata");
            Check.Contains(summary, "not executed by the native linear runtime");
            var planExt = RoutePlanner.BuildPlanExtension(b)!;
            Check.Contains(planExt["note"]!.GetValue<string>(), "offline/plan metadata only");
            Check.Contains(planExt["note"]!.GetValue<string>(), "not executed by the native linear runtime");
            var described = RoutePlanner.DescribePlan(RoutePlanner.Plan(b, 0));
            Check.Contains(described, "seed 0");
            Check.Contains(described, "way #");
        });

        runner.Case("routes: invalid route configurations fail validation with BF54xx codes", () =>
        {
            using var f = new RouteFixture();
            ValidationReport V(Action<Biome> routeConfig)
            {
                var b = f.Create();
                routeConfig(b);
                return b.Validate(f.Project.Root);
            }
            void Expect(string code, Action<Biome> routeConfig, string? messageContains = null)
            {
                var report = V(routeConfig);
                Check.False(report.IsValid, "invalid route config should fail: " + code + "\n" + report.Format());
                Fixtures.HasError(report, code, messageContains);
            }
            void ExpectValidRoute(Action<Biome> routeConfig)
            {
                var report = V(routeConfig);
                Check.True(report.IsValid, "expected valid:\n" + report.Format());
            }

            // Structural API misuse throws immediately.
            var dup = f.Create();
            dup.AddRoute("main", route => route.Entrance("Entrance").Exit("Exit"));
            Check.Throws<ArgumentException>(() => dup.AddRoute("main", route => route.Entrance("Entrance").Exit("Exit")), "already defined");
            Check.Throws<ArgumentException>(() => dup.AddRoute("bad id", route => route.Entrance("Entrance").Exit("Exit")), "Invalid route id");
            Check.Throws<ArgumentException>(() => dup.AddRoute("other", 0, route => route.Entrance("Entrance").Exit("Exit")), "Route weight");
            Check.Throws<InvalidOperationException>(() => dup.AddRoute("other", route => route.Entrance("Entrance").OptionalBranch("outer", 0.2, branch => branch.OptionalBranch("inner", 0.2, _ => { }))), "Nested branches");

            // Route-level validity.
            Expect(RouteValidationCodes.InvalidRoute, b => b.AddRoute("main", _ => { }), "no steps");
            var badWeight = f.Create();
            badWeight.AddRoute(new RouteDefinition
            {
                Id = "main",
                Weight = 0,
                Steps = [new RouteNodeDefinition { Id = "s1", Rooms = ["Entrance"], Role = RouteNodeRole.Entrance }, new RouteNodeDefinition { Id = "s2", Rooms = ["Exit"], Role = RouteNodeRole.Exit }],
            });
            Fixtures.HasError(badWeight.Validate(f.Project.Root), RouteValidationCodes.InvalidWeight, "Route weight");

            // Step source and references.
            Expect(RouteValidationCodes.UnknownPool, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("nope").Exit("Exit")), "nope");
            Expect(RouteValidationCodes.UnknownRoom, b => b.AddRoute("main", route => route.Entrance("Entrance").Room("Missing").Exit("Exit")), "Missing");
            var both = f.Create();
            both.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [new RouteNodeDefinition { Id = "s1", Pool = "combat", Rooms = ["C1"] }, new RouteNodeDefinition { Id = "s2", Rooms = ["Exit"], Role = RouteNodeRole.Exit }],
            });
            Fixtures.HasError(both.Validate(f.Project.Root), RouteValidationCodes.InvalidStepSource, "both");
            var neither = f.Create();
            neither.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [new RouteNodeDefinition { Id = "s1" }, new RouteNodeDefinition { Id = "s2", Rooms = ["Exit"], Role = RouteNodeRole.Exit }],
            });
            Fixtures.HasError(neither.Validate(f.Project.Root), RouteValidationCodes.InvalidStepSource);

            // Counts.
            Expect(RouteValidationCodes.InvalidCountRange, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 0, 4).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidCountRange, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 5, 4).Exit("Exit")));

            // Probabilities.
            Expect(RouteValidationCodes.InvalidProbability, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalRoom("Secret", 1.0).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidProbability, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalRoom("Secret", 0).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidProbability, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("b", 0, _ => { }).Exit("Exit")));
            var reqProb = f.Create();
            reqProb.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [
                    new RouteNodeDefinition { Id = "s1", Rooms = ["Entrance"], Role = RouteNodeRole.Entrance },
                    new RouteNodeDefinition { Id = "s2", Rooms = ["Secret"], Required = true, Probability = 0.5 },
                    new RouteNodeDefinition { Id = "s3", Rooms = ["Exit"], Role = RouteNodeRole.Exit }]
            });
            Fixtures.HasError(reqProb.Validate(f.Project.Root), RouteValidationCodes.InvalidProbability);

            // Weights.
            Expect(RouteValidationCodes.InvalidWeight, b => b.AddRoute("main", route => route
                .Entrance("Entrance").Rooms(["C1", "C2"], weights: new Dictionary<string, double> { ["C1"] = 0 }).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidWeight, b => b.AddRoute("main", route => route
                .Entrance("Entrance").Rooms(["C1", "C2"], weights: new Dictionary<string, double> { ["C9"] = 2 }).Exit("Exit")));
            var poolStepWeights = f.Create();
            poolStepWeights.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [
                    new RouteNodeDefinition { Id = "s1", Pool = "combat", Weights = new Dictionary<string, double> { ["C1"] = 2 } },
                    new RouteNodeDefinition { Id = "s2", Rooms = ["Exit"], Role = RouteNodeRole.Exit }]
            });
            Fixtures.HasError(poolStepWeights.Validate(f.Project.Root), RouteValidationCodes.InvalidWeight, "SetRoomWeight");

            // Duplicate explicit rooms and overlap.
            Expect(RouteValidationCodes.DuplicateRoom, b => b.AddRoute("main", route => route.Room("C1").Room("C1").Exit("Exit")));
            Expect(RouteValidationCodes.DuplicateRoom, b => b.AddRoute("main", route => route.Rooms(["C1", "C1"]).Exit("Exit")));
            // Valid step ids and duplicates via direct records.
            var dupStepId = f.Create();
            dupStepId.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [
                    new RouteNodeDefinition { Id = "same", Rooms = ["Entrance"], Role = RouteNodeRole.Entrance },
                    new RouteNodeDefinition { Id = "same", Rooms = ["Exit"], Role = RouteNodeRole.Exit }]
            });
            Fixtures.HasError(dupStepId.Validate(f.Project.Root), RouteValidationCodes.InvalidStepId, "more than once");
            var badStepId = f.Create();
            badStepId.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [
                    new RouteNodeDefinition { Id = "bad id", Rooms = ["Entrance"], Role = RouteNodeRole.Entrance },
                    new RouteNodeDefinition { Id = "e", Rooms = ["Exit"], Role = RouteNodeRole.Exit }]
            });
            Fixtures.HasError(badStepId.Validate(f.Project.Root), RouteValidationCodes.InvalidStepId, "invalid");

            // Roles.
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 4, 4)), "Exit");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").Exit("Exit").Landmark("Landmark")));
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").Exit("Exit").Exit("VaultExit")), "only one Exit");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Landmark("Landmark").Entrance("Entrance").Exit("Exit")), "first main step");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Pool("start", role: RouteNodeRole.Entrance).Exit("Exit")), "fixed room");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalRoom("Landmark", 0.5, RouteNodeRole.Landmark).Exit("Exit")), "Landmark");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalRoom("VaultExit", 0.5, RouteNodeRole.Exit).Exit("Exit")), "Exit");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("bad", 0.2, br => br.Room("Exit", RouteNodeRole.Exit)).Exit("Exit")), "Rejoin branch");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").AlternateExitBranch("bad", 0.2, br => br.Room("Treasure")).Exit("Exit")), "exactly one Exit");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").AlternateExitBranch("bad", 0.2, br => br.Room("VaultExit", RouteNodeRole.Exit).Room("Treasure")).Exit("Exit")), "must end");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.Entrance("Entrance").DeadEndBranch("d", br => br.Room("VaultExit", RouteNodeRole.Exit)).Exit("Exit")), "DeadEnd");
            Expect(RouteValidationCodes.InvalidRole, b => b.AddRoute("main", route => route.DeadEndBranch("d", br => br.Landmark("Landmark")).Entrance("Entrance").Exit("Exit")), "Landmark");

            // Branches.
            Expect(RouteValidationCodes.InvalidBranch, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("empty", 0.2, _ => { }).Exit("Exit")), "no steps");
            Expect(RouteValidationCodes.InvalidBranch, b => b.AddRoute("main", route => route.Entrance("Entrance").Exit("Exit").OptionalBranch("late", 0.2, br => br.Room("Treasure"))), "afterStep");
            Expect(RouteValidationCodes.InvalidBranch, b => b.AddRoute("main", route => route.Entrance("Entrance").Branch("r", 0.2, br => br.Room("Treasure"), RouteBranchKind.Rejoin, rejoinStep: 2).Exit("Exit")), "RejoinStep");
            Expect(RouteValidationCodes.InvalidBranch, b => b.AddRoute("main", route => route.Entrance("Entrance").ReconnectBranch("r", 1, br => br.Room("Shortcut")).Exit("Exit")), "RejoinStep");
            var reconnectNoTarget = f.Create();
            reconnectNoTarget.AddRoute(new RouteDefinition
            {
                Id = "main",
                Steps = [new RouteNodeDefinition { Id = "s1", Rooms = ["Entrance"], Role = RouteNodeRole.Entrance }, new RouteNodeDefinition { Id = "s2", Rooms = ["Exit"], Role = RouteNodeRole.Exit }],
                Branches = [new RouteBranch { Id = "r", Kind = RouteBranchKind.Reconnect, Probability = 1, AfterStep = 1, Steps = [new RouteNodeDefinition { Id = "b1", Rooms = ["Shortcut"] }] }],
            });
            Fixtures.HasError(reconnectNoTarget.Validate(f.Project.Root), RouteValidationCodes.InvalidBranch, "requires RejoinStep");
            var altSum = f.Create();
            altSum.AddRoute("main", route => route
                .Entrance("Entrance")
                .AlternateExitBranch("a", 0.6, br => br.Room("VaultExit", RouteNodeRole.Exit))
                .AlternateExitBranch("b", 0.5, br => br.Room("Secret", RouteNodeRole.Exit))
                .Exit("Exit"));
            Fixtures.HasError(altSum.Validate(f.Project.Root), RouteValidationCodes.AlternateExitSum, "sum");
            Expect(RouteValidationCodes.InvalidStepId, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("bad id", 0.2, br => br.Room("Treasure")).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidStepId, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("dup", 0.2, br => br.Room("Treasure")).OptionalBranch("dup", 0.3, br => br.Room("Secret")).Exit("Exit")));
            Expect(RouteValidationCodes.UnknownRoom, b => b.AddRoute("main", route => route.Entrance("Entrance").OptionalBranch("b", 0.2, br => br.Room("Missing")).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidMetadata, b => b.AddRoute("main", route => route.Entrance("Entrance", region: -1).Exit("Exit")), "non-negative");
            Expect(RouteValidationCodes.InvalidMetadata, b => b.AddRoute("main", route => route.Entrance("Entrance").Room("Landmark", (RouteNodeRole)99).Exit("Exit")));
            Expect(RouteValidationCodes.InvalidMetadata, b => b.AddRoute("main", route => route.Entrance("Entrance").Room("Landmark", connection: (RouteConnection)99).Exit("Exit")));

            // Capacity.
            Expect(RouteValidationCodes.PoolCapacity, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 4, 9).Exit("Exit")), "pool 'combat'");
            Expect(RouteValidationCodes.PoolCapacity, b => b.AddRoute("main", route => route.Entrance("Entrance").Room("C1").Pool("combat", 8, 8).Exit("Exit")), "only 7");
            Expect(RouteValidationCodes.PoolCapacity, b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("landmark", 1, 2).Exit("Exit")), "landmark");

            // Budget.
            var budget = f.Create(40);
            budget.AddRoute("main", route => route.Pool("combat", 1, 20).Pool("combat", 1, 20).Exit("Exit"));
            var budgetReport = budget.Validate(f.Project.Root);
            Fixtures.HasError(budgetReport, RouteValidationCodes.WayBudgetExceeded, "MaxWays");
            using var fSmall = new RouteFixture();
            var standard = fSmall.WithExampleRoute();
            Check.True(RoutePlanner.Validate(standard).IsValid, "default options valid");
            var smallReport = RoutePlanner.Validate(standard, new RouteCompileOptions { MaxWays = 2 });
            Fixtures.HasError(smallReport, RouteValidationCodes.WayBudgetExceeded, "MaxWays");
            var ex = Check.Throws<RouteCompileException>(() => RoutePlanner.BuildWayTable(standard, new RouteCompileOptions { MaxWays = 2 }), "MaxWays");
            Check.True(ex.Issues.Any(i => i.Code == RouteValidationCodes.WayBudgetExceeded), "compile exception carries issues");
            Check.Throws<RouteCompileException>(() => RoutePlanner.Plan(standard, 0, new RouteCompileOptions { MaxWays = 2 }), "MaxWays");

            // Regional progression.
            Expect(RouteValidationCodes.Progression, b => b.AddRoute("main", route => route
                .Entrance("Entrance", region: 1).Landmark("Landmark", region: 0).Exit("Exit", region: 2)));
            Expect(RouteValidationCodes.Progression, b => b.AddRoute("main", route => route
                .Entrance("Entrance", region: 1).OptionalBranch("b", 0.2, br => br.Room("Treasure", region: 0)).Exit("Exit", region: 1)));
            Expect(RouteValidationCodes.Progression, b => b.AddRoute("main", route => route
                .Entrance("Entrance", region: 0).OptionalBranch("b", 0.2, br => br.Room("Treasure", region: 2)).Landmark("Landmark", region: 1).Exit("Exit", region: 1)));

            // Invalid configs also fail compiler creation and artifact emission.
            var bad = f.Create();
            bad.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 4, 9).Exit("Exit"));
            var badCompiled = BiomeCompiler.CreateFiles(bad, f.Project.Root);
            Check.False(badCompiled.Report.IsValid, "invalid route config fails CreateFiles");
            Check.True(badCompiled.Files is null, "no files for invalid route config");
            Fixtures.HasError(badCompiled.Report, RouteValidationCodes.PoolCapacity);
            ExpectValidRoute(b => b.AddRoute("main", route => route.Entrance("Entrance").Pool("combat", 1, 2).Exit("Exit")));
        });

        runner.Case("routes: artifact extensions are deterministic and absent without routes", () =>
        {
            using var f = new RouteFixture();
            var biome = f.WithExampleRoute();
            var first = BiomeCompiler.CreateFiles(biome, f.Project.Root);
            Check.True(first.Report.IsValid && first.Files is not null, "valid route biome compiles");
            var second = BiomeCompiler.CreateFiles(biome, f.Project.Root);
            Check.SequenceEqual(first.Files!["plan/biome-plan.json"], second.Files!["plan/biome-plan.json"], "plan bytes deterministic");
            Check.SequenceEqual(first.Files["generation.json"], second.Files["generation.json"], "generation bytes deterministic");

            var plan = JsonNode.Parse(first.Files["plan/biome-plan.json"])!.AsObject();
            var planExt = plan["extensions"]!["routes"]!.AsObject();
            Check.Equal("bf-routes-plan/1", planExt["schema"]!.GetValue<string>());
            Check.Equal("linear-way-table", planExt["runtimeModel"]!.GetValue<string>());
            Check.Contains(planExt["note"]!.GetValue<string>(), "deterministic alternative linear ways");
            var treasureBranchJson = planExt["routes"]![0]!["branches"]!.AsArray().Single(n => n!["id"]!.GetValue<string>() == "treasure")!;
            Check.True(treasureBranchJson["runtimeCompiled"]!.GetValue<bool>() && !treasureBranchJson["offlineOnly"]!.GetValue<bool>(), "rejoin branch is runtime-compiled linear alternative");
            Check.Equal("main", planExt["routes"]![0]!["id"]!.GetValue<string>());
            Check.Equal(8, planExt["routes"]![0]!["compiledWays"]!.GetValue<int>());
            Check.Equal(1, planExt["compiled"]!["existingWays"]!.GetValue<int>());
            Check.Equal(8, planExt["compiled"]!["routeWays"]!.GetValue<int>());
            Check.Equal(9, planExt["compiled"]!["totalWays"]!.GetValue<int>());
            Check.Equal(9, planExt["compiled"]!["wayWeights"]!.AsArray().Count);
            Check.Equal(1, planExt["graph"]!["routes"]!.AsArray().Count, "graph has route");
            Check.True(planExt["graph"]!["nodes"]!.AsArray().Count >= 5, "graph nodes emitted");
            Check.True(planExt["graph"]!["edges"]!.AsArray().Count >= 4, "graph edges emitted");

            var gen = JsonNode.Parse(first.Files["generation.json"])!.AsObject();
            var genExt = gen["extensions"]!["routes"]!.AsObject();
            Check.Equal("bf-routes/1", genExt["schema"]!.GetValue<string>());
            Check.Equal("linear-way-table", genExt["runtimeModel"]!.GetValue<string>());
            Check.Equal(false, genExt["nativeBranchingSupported"]!.GetValue<bool>());
            Check.Contains(genExt["note"]!.GetValue<string>(), "plan metadata only");
            Check.Equal(1, genExt["routeCount"]!.GetValue<int>());
            Check.Equal(8, genExt["compiledRouteWays"]!.GetValue<int>());
            Check.Equal(9, genExt["totalWays"]!.GetValue<int>());
            Check.Contains(genExt["summary"]!.GetValue<string>(), "Route 'main' weight 1000");
            var samples = genExt["sampleRuns"]!.AsArray();
            Check.Equal(5, samples.Count, "seeds 0..4");
            for (int seed = 0; seed <= 4; seed++)
            {
                Check.Equal(seed, samples[seed]!["seed"]!.GetValue<int>());
                var planForSeed = RoutePlanner.Plan(biome, seed);
                Check.Equal(planForSeed.WayIndex, samples[seed]!["wayIndex"]!.GetValue<int>());
                Check.SequenceEqual(planForSeed.Way, samples[seed]!["way"]!.AsArray().Select(n => n!.GetValue<string>()));
                Check.SequenceEqual(planForSeed.Rooms, samples[seed]!["rooms"]!.AsArray().Select(n => n!.GetValue<string>()));
                Check.SequenceEqual(planForSeed.RoomNames, samples[seed]!["roomNames"]!.AsArray().Select(n => n!.GetValue<string>()));
                Check.Equal(planForSeed.RouteId, samples[seed]!["routeId"]?.GetValue<string>());
                Check.SequenceEqual(planForSeed.IncludedBranchIds, samples[seed]!["includedBranches"]!.AsArray().Select(n => n!.GetValue<string>()));
            }

            var planExt2 = RoutePlanner.BuildPlanExtension(biome);
            var genExt2 = RoutePlanner.BuildGenerationExtension(biome);
            Check.Equal(planExt.ToJsonString(), planExt2!.ToJsonString(), "plan extension deterministic");
            Check.Equal(genExt.ToJsonString(), genExt2!.ToJsonString(), "generation extension deterministic");

            // Legacy biome output has no route extensions at all.
            using var legacy = new TestProject();
            var legacyBiome = legacy.MinimalBiome();
            var legacyCompiled = BiomeCompiler.CreateFiles(legacyBiome, legacy.Root);
            Check.True(legacyCompiled.Report.IsValid && legacyCompiled.Files is not null, "legacy compiles");
            var legacyPlan = JsonNode.Parse(legacyCompiled.Files!["plan/biome-plan.json"])!.AsObject();
            var legacyGen = JsonNode.Parse(legacyCompiled.Files["generation.json"])!.AsObject();
            Check.True(legacyPlan["extensions"] is null, "no plan extension for legacy");
            Check.True(legacyGen["extensions"] is null, "no generation extension for legacy");
            Check.True(RoutePlanner.BuildPlanExtension(legacyBiome) is null && RoutePlanner.BuildGenerationExtension(legacyBiome) is null, "extension builders no-op for legacy");
        });

        runner.Case("routes: emitted way.json compiles optional rejoin branches as traversable alternative linear ways", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create();
            b.AddRoute("main", 100, route => route
                .Entrance("Entrance")
                .Pool("combat", 1, 1)
                .OptionalBranch("treasure", 0.3, branch => branch
                    .Room("Treasure", RouteNodeRole.Treasure)
                    .Room("Secret", RouteNodeRole.Secret))
                .Landmark("Landmark")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(f.Project.Root));

            var compiled = BiomeCompiler.CreateFiles(b, f.Project.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            string wayJson = Encoding.UTF8.GetString(compiled.Files!["mods/playable/way.json"]);
            var table = WayTable.ParseWayJson(wayJson);
            Check.Equal(3, table.Ways.Length, "1 legacy + 2 branch states in emitted way.json");
            Check.True(table.WayWeights is not null && table.WayWeights.Length == 3, "emitted wayWeights parallel ways");
            Approx(1.0, table.WayWeights![0], 1e-9, "legacy way weight 1");
            Approx(100.0, table.WayWeights.Skip(1).Sum(), 1e-6, "route alternatives sum to route weight");

            string branchMarker = "route:main:branch:treasure:";
            int branchWayIndex = Array.FindIndex(table.Ways, w => w.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)));
            int mainRouteWayIndex = Array.FindIndex(table.Ways, w => w.Any(pool => pool.StartsWith("route:", StringComparison.Ordinal)) &&
                !w.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)));
            Check.True(branchWayIndex > 0 && mainRouteWayIndex > 0, "both branch and main route ways emitted");
            var branchWay = table.Ways[branchWayIndex];
            var mainWay = table.Ways[mainRouteWayIndex];

            Check.Equal(6, branchWay.Length, "entrance, combat, two branch rooms, landmark, exit");
            Check.Equal("Entrance", Strip(b, table.Pools[branchWay[0]].Single()), "branch way starts at entrance");
            Check.Equal("route:main:pool:combat", branchWay[1], "combat step precedes branch");
            Check.SequenceEqual(new[] { "Treasure" }, table.Pools[branchWay[2]], "branch room 1 first");
            Check.SequenceEqual(new[] { "Secret" }, table.Pools[branchWay[3]], "branch room 2 second");
            Check.SequenceEqual(new[] { "Landmark" }, table.Pools[branchWay[4]], "branch returns to main continuation");
            Check.SequenceEqual(new[] { "Exit" }, table.Pools[branchWay[5]], "branch way ends at main exit");
            Check.Equal(4, mainWay.Length, "main way skips branch rooms");
            Check.False(mainWay.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)), "main way has no branch pools");
            Check.SequenceEqual(new[] { "Landmark" }, table.Pools[mainWay[2]], "main way keeps landmark");
            Check.SequenceEqual(new[] { "Exit" }, table.Pools[mainWay[3]], "main way keeps main exit");
            Approx(0.3, table.WayWeights![branchWayIndex] / (table.WayWeights[branchWayIndex] + table.WayWeights[mainRouteWayIndex]), 1e-9,
                "branch way weight ratio equals branch probability");

            int routeSeen = 0, branchSeen = 0;
            for (int seed = 0; seed < 3000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                bool isRoute = IsRouteSelection(selection);
                bool hasBranch = selection.Way.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal));
                if (isRoute) routeSeen++;
                if (hasBranch) branchSeen++;
                if (!isRoute) continue;
                var names = selection.Rooms.Select(r => Strip(b, r)).ToArray();
                Check.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms seed " + seed);
                if (hasBranch)
                {
                    int treasure = Array.IndexOf(names, "Treasure");
                    int secret = Array.IndexOf(names, "Secret");
                    int landmark = Array.IndexOf(names, "Landmark");
                    Check.True(treasure > 0 && secret == treasure + 1 && landmark == secret + 1, "branch rooms traversed in order before main continuation seed " + seed);
                    Check.Equal("Exit", names[^1], "rejoin way still ends at main exit seed " + seed);
                }
                else
                {
                    Check.False(names.Contains("Treasure") || names.Contains("Secret"), "main way skips branch rooms seed " + seed);
                    Check.Equal("Landmark", names[^2], "main continuation follows combat seed " + seed);
                    Check.Equal("Exit", names[^1], "main way ends at exit seed " + seed);
                }
            }
            Check.True(routeSeen > 2800, "route selected most seeds: " + routeSeen);
            Check.True(branchSeen == 0 || branchSeen / (double)routeSeen is > 0.27 and < 0.33, "branch way selected ~30%: " + branchSeen + "/" + routeSeen);
            Check.True(branchSeen > 0, "branch way observed across seeds");

            for (int seed = 0; seed < 80; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                Check.SequenceEqual(selection.Way, plan.Way, "plan matches emitted table way seed " + seed);
                Check.SequenceEqual(selection.Rooms, plan.Rooms, "plan matches emitted table rooms seed " + seed);
                bool branch = selection.Way.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal));
                Check.Equal(branch, plan.IncludedBranchIds.Contains("treasure"), "plan branch metadata matches way seed " + seed);
                if (branch)
                {
                    Check.Equal(RouteNodeRole.Treasure, plan.Steps.Single(s => s.RoomName == "Treasure").Role);
                    Check.Equal("treasure", plan.Steps.Single(s => s.RoomName == "Secret").BranchId);
                    Check.Equal("Landmark", plan.RoomNames[Array.IndexOf(plan.RoomNames, "Secret") + 1], "plan continues to main landmark");
                }
            }
        });

        runner.Case("routes: emitted way.json compiles alternate exit branches as weighted alternative linear chains", () =>
        {
            using var f = new RouteFixture();
            var b = f.Create();
            b.AddRoute("main", 100, route => route
                .Entrance("Entrance")
                .Pool("combat", 1, 1)
                .AlternateExitBranch("vault", 0.2, branch => branch
                    .Room("Treasure", RouteNodeRole.Treasure)
                    .Room("VaultExit", RouteNodeRole.Exit))
                .Landmark("Landmark")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(f.Project.Root));

            var compiled = BiomeCompiler.CreateFiles(b, f.Project.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            var table = WayTable.ParseWayJson(Encoding.UTF8.GetString(compiled.Files!["mods/playable/way.json"]));
            Check.Equal(3, table.Ways.Length, "1 legacy + main way + alternate exit way");
            Check.True(table.WayWeights is not null && table.WayWeights.Length == 3, "emitted wayWeights parallel ways");
            Approx(100.0, table.WayWeights!.Skip(1).Sum(), 1e-6, "route alternatives sum to route weight");

            string branchMarker = "route:main:branch:vault:";
            int altIndex = Array.FindIndex(table.Ways, w => w.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)));
            int mainIndex = Array.FindIndex(table.Ways, w => w.Any(pool => pool.StartsWith("route:", StringComparison.Ordinal)) &&
                !w.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)));
            Check.True(altIndex > 0 && mainIndex > 0, "main and alternate exit ways emitted");
            var altWay = table.Ways[altIndex];
            var mainWay = table.Ways[mainIndex];
            Check.Equal(4, altWay.Length, "alternate exit chain has entrance, combat, treasure and branch exit");
            Check.Equal("Entrance", Strip(b, table.Pools[altWay[0]].Single()), "alternate chain starts at entrance");
            Check.Equal("route:main:pool:combat", altWay[1], "alternate chain keeps shared prefix combat");
            Check.SequenceEqual(new[] { "Treasure" }, table.Pools[altWay[2]], "alternate branch step 1");
            Check.SequenceEqual(new[] { "VaultExit" }, table.Pools[altWay[3]], "alternate chain ends in branch exit");
            Check.False(altWay.Any(pool => table.Pools[pool].Contains("Landmark")), "alternate exit replaces main tail landmark");
            Check.False(altWay.Any(pool => table.Pools[pool].Contains("Exit")), "alternate exit replaces main exit");
            Check.Equal(4, mainWay.Length, "main way has entrance, combat, landmark, exit");
            Check.False(mainWay.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal)), "main way has no alternate branch");
            Check.SequenceEqual(new[] { "Landmark" }, table.Pools[mainWay[2]], "main way keeps landmark");
            Check.SequenceEqual(new[] { "Exit" }, table.Pools[mainWay[3]], "main way keeps main exit");
            Approx(0.2, table.WayWeights![altIndex] / (table.WayWeights[altIndex] + table.WayWeights[mainIndex]), 1e-9,
                "alternate exit way weight ratio equals branch probability");

            int routeSeen = 0, altSeen = 0;
            for (int seed = 0; seed < 3000; seed++)
            {
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                bool isRoute = IsRouteSelection(selection);
                bool isAlt = selection.Way.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal));
                if (isRoute) routeSeen++;
                if (isAlt) altSeen++;
                if (!isRoute) continue;
                var names = selection.Rooms.Select(r => Strip(b, r)).ToArray();
                Check.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count(), "no duplicate rooms seed " + seed);
                if (isAlt)
                {
                    Check.Equal("Treasure", names[^2], "alternate chain visits treasure before exit seed " + seed);
                    Check.Equal("VaultExit", names[^1], "alternate chain ends at branch exit seed " + seed);
                    Check.False(names.Contains("Landmark") || names.Contains("Exit"), "alternate chain omits main tail seed " + seed);
                }
                else
                {
                    Check.False(names.Contains("Treasure") || names.Contains("VaultExit"), "main way omits alternate branch seed " + seed);
                    Check.Equal("Landmark", names[^2], "main way keeps landmark seed " + seed);
                    Check.Equal("Exit", names[^1], "main way keeps main exit seed " + seed);
                }
            }
            Check.True(routeSeen > 2800, "route selected most seeds: " + routeSeen);
            Check.True(altSeen > 0 && altSeen / (double)routeSeen is > 0.17 and < 0.23, "alternate exit selected ~20%: " + altSeen + "/" + routeSeen);

            for (int seed = 0; seed < 80; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                var selection = GraphPlanBuilder.Build(table, seed, b.RoomPrefix);
                Check.SequenceEqual(selection.Way, plan.Way, "plan matches emitted table way seed " + seed);
                Check.SequenceEqual(selection.Rooms, plan.Rooms, "plan matches emitted table rooms seed " + seed);
                bool isAlt = selection.Way.Any(pool => pool.Contains(branchMarker, StringComparison.Ordinal));
                if (isAlt)
                {
                    Check.Equal("vault", plan.ExitBranchId);
                    Check.True(plan.IncludedBranchIds.Contains("vault"), "alternate branch included in plan");
                    Check.Equal("VaultExit", plan.RoomNames[^1]);
                    Check.Equal(RouteNodeRole.Exit, plan.Steps[^1].Role);
                    Check.Equal("vault", plan.Steps[^1].BranchId);
                }
                else
                {
                    Check.True(plan.ExitBranchId is null, "main exit has no exit branch");
                    Check.False(plan.IncludedBranchIds.Contains("vault"), "alternate branch excluded from main plan");
                    Check.Equal("Exit", plan.RoomNames[^1]);
                }
            }
        });

        runner.Case("routes: logical procedural and hybrid rooms resolve to deterministic concrete variants across plan, select and runtime", () =>
        {
            using var p = new TestProject();
            p.WriteText("rooms/hybrid.json", Fixtures.RoomJson());
            var b = p.BaseBiome();
            b.AddRoom("Entrance", "rooms/a.json");
            b.AddRoom("Landmark", "rooms/a.json");
            b.AddRoom("Exit", "rooms/a.json");
            b.AddProceduralRoom("ProcCombat", new RoomGeneration { Variants = 3, Salt = "route-proc" });
            b.AddHybridRoom("HybridShop", "rooms/hybrid.json", new HybridRoomGeneration { Variation = 0, Variants = 2, Salt = "route-hybrid" });
            b.AddPool("start", "Entrance");
            b.AddPool("combat", "ProcCombat", "HybridShop");
            b.AddPool("landmark", "Landmark");
            b.AddPool("end", "Exit");
            b.AddWay("start", "combat", "landmark", "end");
            b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            b.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            b.AddRoute("main", 9, route => route
                .Entrance("Entrance")
                .Room("ProcCombat", RouteNodeRole.Encounter)
                .Pool("combat", 1, 1)
                .Landmark("Landmark")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(p.Root));

            var compiled = BiomeCompiler.CreateFiles(b, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            var files = compiled.Files!;
            var resolved = compiled.Resolved!;
            var variants = RoomVariants.Parse(Encoding.UTF8.GetString(files["mods/playable/room-variants.json"]));
            string procLogical = b.RoomPrefix + "ProcCombat";
            string hybridLogical = b.RoomPrefix + "HybridShop";
            var procVariants = variants.Rooms[procLogical];
            var hybridVariants = variants.Rooms[hybridLogical];
            Check.Equal(3, procVariants.Length, "procedural variant map has three rows");
            Check.Equal(2, hybridVariants.Length, "hybrid variant map has two rows");
            Check.SequenceEqual(resolved.RoomVariants[procLogical], procVariants, "compiled variant map matches resolved variants");
            var table = WayTable.ParseWayJson(Encoding.UTF8.GetString(files["mods/playable/way.json"]));
            Check.Equal(2, table.Ways.Length, "legacy way + fixed route way");
            Check.True(table.Pools.Values.Any(v => v.SequenceEqual(new[] { "ProcCombat" })), "way.json route explicit pool stores logical generated room name");
            Check.True(table.Pools.Values.Any(v => v.SequenceEqual(new[] { "HybridShop" })), "derived route pool stores logical generated room name");
            Check.Equal(10.0, table.WayWeights!.Sum(), "route weight 9 plus legacy way weight 1");

            int routeSeen = 0, legacySeen = 0;
            var seenProc = new HashSet<string>(StringComparer.Ordinal);
            var seenHybrid = new HashSet<string>(StringComparer.Ordinal);
            for (int seed = 0; seed < 150; seed++)
            {
                var logical = b.Select(seed);
                var plan = RoutePlanner.Plan(b, seed);
                var viaBiome = b.PlanRoute(seed);
                var withVariants = b.SelectWithVariants(seed);
                var shared = GraphPlanBuilder.BuildWithVariants(table, seed, b.RoomPrefix, variants);
                var runtime = BiomeFramework.Playable.GraphPlan.Build(seed, table, variants, b.RoomPrefix).MainChain;
                Check.SequenceEqual(logical.Way, plan.Way, "plan way matches Biome.Select seed " + seed);
                Check.SequenceEqual(plan.Way, viaBiome.Way, "PlanRoute way matches RoutePlanner.Plan seed " + seed);
                Check.SequenceEqual(plan.Way, withVariants.Way, "plan way matches SelectWithVariants seed " + seed);
                Check.SequenceEqual(plan.Way, shared.Way, "plan way matches shared builder seed " + seed);
                Check.SequenceEqual(plan.Rooms, viaBiome.Rooms, "PlanRoute rooms match seed " + seed);
                Check.SequenceEqual(plan.Rooms, withVariants.Rooms, "plan rooms match SelectWithVariants seed " + seed);
                Check.SequenceEqual(plan.Rooms, shared.Rooms, "plan rooms match shared builder seed " + seed);
                Check.SequenceEqual(plan.Rooms, GraphPlanBuilder.SelectVariants(logical.Rooms, seed, variants), "plan rooms match SelectVariants seed " + seed);
                Check.SequenceEqual(plan.Rooms, runtime, "plan rooms match runtime GraphPlan seed " + seed);
                Check.Equal(plan.Rooms.Length, plan.Steps.Count, "steps align with resolved rooms seed " + seed);
                for (int i = 0; i < plan.Rooms.Length; i++)
                {
                    Check.Equal(plan.Rooms[i], plan.Steps[i].RoomId, "step room id seed " + seed);
                    Check.Equal(Strip(b, plan.Rooms[i]), plan.Steps[i].RoomName, "step room name seed " + seed);
                    Check.Equal(Strip(b, plan.Rooms[i]), plan.RoomNames[i], "plan room name seed " + seed);
                }
                if (plan.RouteId == "main")
                {
                    routeSeen++;
                    Check.True(procVariants.Contains(plan.Rooms[1]), "explicit procedural logical room resolved to concrete variant row seed " + seed);
                    Check.True(hybridVariants.Contains(plan.Rooms[2]), "pool hybrid logical room resolved to concrete variant row seed " + seed);
                    Check.Equal(RouteNodeRole.Encounter, plan.Steps[1].Role, "explicit generated step role");
                    Check.True(plan.Steps[1].SourcePool is null && plan.Steps[1].Pool.StartsWith("route:main:step:", StringComparison.Ordinal), "explicit generated step pool");
                    Check.Equal(RouteNodeRole.Main, plan.Steps[2].Role, "pool generated step role");
                    Check.Equal("combat", plan.Steps[2].SourcePool, "pool generated step source pool");
                    Check.Equal(RouteNodeRole.Landmark, plan.Steps[3].Role, "landmark after generated steps");
                    Check.Equal(RouteNodeRole.Exit, plan.Steps[4].Role, "exit last");
                    seenProc.Add(plan.Rooms[1]);
                    seenHybrid.Add(plan.Rooms[2]);
                }
                else
                {
                    legacySeen++;
                    Check.True(plan.RouteId is null, "legacy plan has no route id seed " + seed);
                }
            }
            Check.True(routeSeen > 0 && legacySeen > 0, "route and legacy selections both observed");
            Check.True(seenProc.Count >= 2, "multiple procedural variants selected across seeds: " + seenProc.Count);
            Check.True(seenHybrid.Count == 2, "both hybrid variants selected across seeds: " + seenHybrid.Count);

            var genExt = JsonNode.Parse(files["generation.json"])!["extensions"]!["routes"]!.AsObject();
            var samples = genExt["sampleRuns"]!.AsArray();
            Check.Equal(5, samples.Count, "five sample runs");
            for (int seed = 0; seed <= 4; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                Check.SequenceEqual(plan.Rooms, samples[seed]!["rooms"]!.AsArray().Select(n => n!.GetValue<string>()), "generation sample rooms are resolved variants seed " + seed);
                Check.SequenceEqual(plan.RoomNames, samples[seed]!["roomNames"]!.AsArray().Select(n => n!.GetValue<string>()), "generation sample room names seed " + seed);
            }
        });

        runner.Case("routes: route and pool weights remain deterministic with generated variants and route-aware variety", () =>
        {
            using var p = new TestProject();
            var b = p.BaseBiome();
            b.AddRoom("Entrance", "rooms/a.json");
            b.AddRoom("Landmark", "rooms/a.json");
            b.AddRoom("Exit", "rooms/a.json");
            b.AddProceduralRoom("ProcA", new RoomGeneration { Variants = 3, Salt = "route-a" });
            b.AddProceduralRoom("ProcB", new RoomGeneration { Variants = 2, Salt = "route-b" });
            b.AddProceduralRoom("ProcC", new RoomGeneration { Variants = 1, Salt = "route-c" });
            b.AddPool("start", "Entrance");
            b.AddPool("combat", "ProcA", "ProcB", "ProcC");
            b.AddPool("landmark", "Landmark");
            b.AddPool("end", "Exit");
            b.AddWay("start", "combat", "landmark", "end");
            b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            b.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            b.SetRoomWeights("combat", ("ProcA", 4), ("ProcB", 2), ("ProcC", 1));
            b.AddRoute("main", 9, route => route
                .Entrance("Entrance")
                .Pool("combat", 1, 1)
                .Landmark("Landmark")
                .Exit("Exit"));
            Fixtures.Clean(b.Validate(p.Root));

            var compiled = BiomeCompiler.CreateFiles(b, p.Root);
            Check.True(compiled.Report.IsValid && compiled.Files is not null, compiled.Report.Format());
            var files = compiled.Files!;
            var variants = RoomVariants.Parse(Encoding.UTF8.GetString(files["mods/playable/room-variants.json"]));
            var table = WayTable.ParseWayJson(Encoding.UTF8.GetString(files["mods/playable/way.json"]));
            Check.Equal(2, table.Ways.Length, "legacy way + fixed route way");
            Check.True(table.PoolWeights is not null && table.PoolWeights.ContainsKey("combat") &&
                table.PoolWeights.ContainsKey("route:main:pool:combat"), "weights emitted for legacy and derived route pools");
            Check.Equal(4.0, table.PoolWeights!["route:main:pool:combat"]["ProcA"]);
            Check.Equal(2.0, table.PoolWeights["route:main:pool:combat"]["ProcB"]);
            Check.Equal(1.0, table.PoolWeights["route:main:pool:combat"]["ProcC"]);
            Check.Equal(4.0, table.PoolWeights["combat"]["ProcA"], "legacy pool weights preserved");
            Check.True(table.WayWeights is not null && table.WayWeights.Length == 2, "wayWeights parallel ways");
            Approx(9.0, table.WayWeights![1], 1e-9, "route way weight equals route weight");
            Approx(1.0, table.WayWeights[0], 1e-9, "legacy way weight 1");

            const int seeds = 14000;
            int routeCount = 0, legacyCount = 0;
            var pickCounts = new Dictionary<string, int>(StringComparer.Ordinal) { ["ProcA"] = 0, ["ProcB"] = 0, ["ProcC"] = 0 };
            var variantSeen = new HashSet<string>(StringComparer.Ordinal);
            for (int seed = 0; seed < seeds; seed++)
            {
                var selection = GraphPlanBuilder.BuildWithVariants(table, seed, b.RoomPrefix, variants);
                bool route = IsRouteSelection(selection);
                if (route) routeCount++; else legacyCount++;
                string roomId = selection.Rooms[1];
                string? logical = null;
                foreach (var (key, list) in variants.Rooms)
                    if (list.Contains(roomId)) { logical = key[b.RoomPrefix.Length..]; break; }
                Check.True(logical is "ProcA" or "ProcB" or "ProcC", "combat selection resolves to a declared generated variant seed " + seed);
                pickCounts[logical!]++;
                variantSeen.Add(roomId);
            }
            Check.Equal(seeds, routeCount + legacyCount);
            Check.True(routeCount / (double)seeds is > 0.88 and < 0.92, "route weight 9 vs legacy 1 ~90%: " + routeCount + "/" + seeds);
            Check.True(legacyCount > 0, "legacy way still selected sometimes");
            double freqA = pickCounts["ProcA"] / (double)seeds;
            double freqB = pickCounts["ProcB"] / (double)seeds;
            double freqC = pickCounts["ProcC"] / (double)seeds;
            Check.True(freqA is > 0.54 and < 0.60, "ProcA weighted 4/7 ~57%: " + freqA);
            Check.True(freqB is > 0.26 and < 0.31, "ProcB weighted 2/7 ~29%: " + freqB);
            Check.True(freqC is > 0.12 and < 0.17, "ProcC weighted 1/7 ~14%: " + freqC);
            Check.Equal(3, variantSeen.Count(id => variants.Rooms[b.RoomPrefix + "ProcA"].Contains(id)), "all three ProcA variants observed");
            Check.Equal(2, variantSeen.Count(id => variants.Rooms[b.RoomPrefix + "ProcB"].Contains(id)), "both ProcB variants observed");
            Check.True(variantSeen.Contains(b.RoomPrefix + "ProcC"), "ProcC variant observed");

            var legacyTable = new WayTable(
                b.Pools.ToDictionary(pool => pool.Name, pool => pool.Rooms.ToArray(), StringComparer.Ordinal),
                b.Ways.Select(way => way.ToArray()).ToArray());
            long legacyVariety = GraphPlanBuilder.Variety(legacyTable);
            long routeVariety = GraphPlanBuilder.Variety(table);
            Check.Equal(3, legacyVariety, "legacy way offers three logical room choices");
            Check.Equal(6, routeVariety, "legacy + route way pool combinations");
            Check.Equal(routeVariety, b.Variety(), "Biome.Variety uses compiled route table");
            Check.True(b.Variety() > legacyVariety, "route declarations increase reported variety");

            for (int seed = 0; seed < 40; seed++)
            {
                var plan = RoutePlanner.Plan(b, seed);
                var fromFile = GraphPlanBuilder.BuildWithVariants(table, seed, b.RoomPrefix, variants);
                var logical = b.Select(seed);
                var withVariants = b.SelectWithVariants(seed);
                Check.SequenceEqual(logical.Way, plan.Way, "weighted plan way matches Biome.Select seed " + seed);
                Check.SequenceEqual(fromFile.Way, plan.Way, "weighted plan way matches shared builder seed " + seed);
                Check.SequenceEqual(withVariants.Rooms, plan.Rooms, "weighted plan rooms match SelectWithVariants seed " + seed);
                Check.SequenceEqual(fromFile.Rooms, plan.Rooms, "weighted plan rooms match shared variant builder seed " + seed);
                Check.SequenceEqual(plan.Rooms, GraphPlanBuilder.SelectVariants(logical.Rooms, seed, variants), "weighted plan rooms match SelectVariants seed " + seed);
                Check.SequenceEqual(plan.Rooms, BiomeFramework.Playable.GraphPlan.Build(seed, table, variants, b.RoomPrefix).MainChain, "weighted plan rooms match runtime GraphPlan seed " + seed);
            }
        });
    }
}
