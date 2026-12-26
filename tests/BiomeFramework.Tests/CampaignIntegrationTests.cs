using System.Text.Json.Nodes;
using BiomeFramework.Building;
using BiomeFramework.Routing;
using BiomeFramework.Selection;

namespace BiomeFramework.Tests;

public static class CampaignIntegrationTests
{
    public static void Register(TestRunner runner)
    {
        runner.Case("campaign integration: route configuration compiles into way.json and selection uses it", () =>
        {
            using var p = new TestProject();
            var b = p.BaseBiome();
            b.AddRoom("Entrance", "rooms/a.json");
            for (int i = 1; i <= 6; i++) b.AddRoom("C" + i, "rooms/a.json");
            b.AddRoom("Landmark", "rooms/a.json");
            b.AddRoom("Treasure", "rooms/a.json");
            b.AddRoom("Exit", "rooms/a.json");
            b.AddPool("start", "Entrance");
            b.AddPool("combat", ["C1", "C2", "C3", "C4", "C5", "C6"]);
            b.AddPool("landmark", "Landmark");
            b.AddPool("treasure", "Treasure");
            b.AddPool("end", "Exit");
            // Legacy scaffold satisfies the base graph rules; route alternatives are additive.
            b.AddWay("start", "combat", "landmark", "treasure", "end");
            b.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
            b.AddEnemy("Zombie", minCombatRoomsBefore: 0);
            b.AddRoute("main", 100, route => route
                .Entrance("Entrance")
                .Pool("combat", 4, 6)
                .OptionalBranch("treasure", 0.3, branch => branch.Room("Treasure", RouteNodeRole.Treasure))
                .Landmark("Landmark")
                .Exit("Exit"));

            var compiled = BiomeCompiler.CreateFiles(b, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            Check.True(compiled.Files is not null, "files built");
            string wayText = System.Text.Encoding.UTF8.GetString(compiled.Files!["mods/playable/way.json"]);
            var table = WayTable.ParseWayJson(wayText);
            Check.True(table.WayWeights is { Length: > 1 }, "compiled way table carries way weights");
            Check.True(table.Ways.Any(w => w.Any(pool => pool.StartsWith("route:", StringComparison.Ordinal))), "route alternative ways present");
            var selected = b.Select(7);
            var fromFile = GraphPlanBuilder.Build(table, 7, b.RoomPrefix);
            Check.SequenceEqual(selected.Way, fromFile.Way, "Biome.Select matches compiled way table");
            Check.SequenceEqual(selected.Rooms, fromFile.Rooms, "room selection matches compiled way table");
            Check.True(selected.Way.Any(pool => pool.StartsWith("route:", StringComparison.Ordinal)), "route table selected for seed 7");

            using var plan = System.Text.Json.JsonDocument.Parse(compiled.Files["plan/biome-plan.json"]);
            Check.True(plan.RootElement.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("routes", out _), "plan records routes extension");
            using var generation = System.Text.Json.JsonDocument.Parse(compiled.Files["generation.json"]);
            Check.True(generation.RootElement.TryGetProperty("extensions", out var gext) && gext.TryGetProperty("routes", out _), "generation records routes extension");

            // Deterministic route plan matches the same compiled selection (PlanRoute returns logical room names).
            var planned = b.PlanRoute(7);
            string stripPrefix(string id) => id.StartsWith(b.RoomPrefix, StringComparison.Ordinal) ? id[b.RoomPrefix.Length..] : id;
            Check.SequenceEqual(planned.RoomNames, fromFile.Rooms.Select(stripPrefix), "PlanRoute matches compiled selection");
        });
    }
}
