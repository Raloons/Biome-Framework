using System.Text.Json.Nodes;
using BiomeFramework.Building;

namespace BiomeFramework.Tests;

public static class GeneratedRoomTargetingTests
{
    private static Biome GeneratedBiome(TestProject p, Action<Biome> configure, int variants = 3, bool procedural = true)
    {
        var biome = p.BaseBiome();
        if (procedural)
            biome.AddProceduralRoom("Combat", new RoomGeneration { Variants = variants });
        else
            biome.AddHybridRoom("Hall", "rooms/hall.json", new HybridRoomGeneration
            {
                Variants = variants,
                Variation = 0,
                MinFeatures = 0,
                MaxFeatures = 0,
            });
        biome.AddPool("p", procedural ? "Combat" : "Hall");
        biome.AddWay("p");
        biome.ConnectFrom("PrisonStart").ConnectTo("T_Courtyard");
        biome.AddEnemy("Zombie", minCombatRoomsBefore: 0);
        configure(biome);
        return biome;
    }

    private static void WriteHallBase(TestProject p) =>
        p.WriteText("rooms/hall.json", Fixtures.RoomJson(width: 30, height: 20, west: 12, east: 12));

    private static JsonObject Extension(CompileFilesResult compiled, string file, string key)
    {
        var root = JsonNode.Parse(compiled.Files![file])!.AsObject();
        return root["extensions"]![key]!.AsObject();
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("generated targeting: hazard rules on a logical room expand to every procedural variant deterministically", () =>
        {
            using var p = new TestProject();
            var biome = GeneratedBiome(p, b => b.AddHazardRule(new HazardRule
            {
                Room = "Combat", Type = HazardType.Spikes, Mandatory = true, MinCount = 1, MaxCount = 1,
                MinWidth = 1, MaxWidth = 1,
            }));
            Fixtures.Clean(biome.Validate(p.Root));
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());

            string[] names = ["Combat", "Combat__v1", "Combat__v2"];
            string[] ids = ["BF_TestBiome_Combat", "BF_TestBiome_Combat__v1", "BF_TestBiome_Combat__v2"];
            var planHazards = Extension(first, "plan/biome-plan.json", "hazards");
            var generationHazards = Extension(first, "generation.json", "hazards");
            var planRooms = planHazards["rooms"]!.AsObject();
            Check.Equal(3, planRooms.Count, "every expanded variant has hazard metadata");
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                var markers = first.Resolved!.RoomByName[name].Markers.Where(m => m.Type == "Spikes").ToList();
                Check.Equal(1, markers.Count, "rule placed one Spikes marker in " + name);
                var roomInfo = planRooms[name]!.AsObject();
                Check.Equal(ids[i], roomInfo["id"]!.GetValue<string>(), "variant row id for " + name);
                var placements = roomInfo["placements"]!.AsArray();
                Check.Equal(1, placements.Count, "one placement recorded for " + name);
                Check.Equal("rule", placements[0]!["source"]!.GetValue<string>(), "rule source for " + name);
                Check.Equal(0, placements[0]!["ruleIndex"]!.GetValue<int>(), "rule index recorded for " + name);
                var rules = roomInfo["rules"]!.AsArray();
                Check.Equal(1, rules.Count, "one rule summary for " + name);
                Check.Equal(0, rules[0]!["index"]!.GetValue<int>(), "rule summary index for " + name);
                Check.Equal(1, rules[0]!["placed"]!.GetValue<int>(), "rule placed count for " + name);
                Check.Equal(1, rules[0]!["required"]!.GetValue<int>(), "rule required count for " + name);
            }

            Check.Equal(3, generationHazards["total"]!.GetValue<int>(), "generation total covers variants");
            Check.Equal(3, generationHazards["rules"]!.GetValue<int>(), "generation counts expanded rule applications");
            Check.Equal(3, generationHazards["byType"]!["Spikes"]!.GetValue<int>(), "generation type total");
            var byRoom = generationHazards["byRoom"]!.AsObject();
            Check.Equal(3, byRoom.Count, "generation byRoom covers variants");
            foreach (string name in names)
                Check.Equal(1, byRoom[name]!.GetValue<int>(), "generation byRoom count for " + name);

            Check.Equal(Extension(first, "plan/biome-plan.json", "hazards").ToJsonString(),
                Extension(second, "plan/biome-plan.json", "hazards").ToJsonString(), "plan hazards deterministic");
            Check.Equal(Extension(first, "generation.json", "hazards").ToJsonString(),
                Extension(second, "generation.json", "hazards").ToJsonString(), "generation hazards deterministic");
        });

        runner.Case("generated targeting: hazard concrete variants work; coordinate bounds and logical/concrete duplicates are rejected", () =>
        {
            using var p = new TestProject();
            var concrete = GeneratedBiome(p, b => b.AddHazardRule(new HazardRule
            {
                Room = "Combat__v1", Type = HazardType.Spikes, Mandatory = true, MinCount = 1, MaxCount = 1,
                MinWidth = 1, MaxWidth = 1,
            }));
            Fixtures.Clean(concrete.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(concrete, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            Check.Equal(1, compiled.Resolved!.RoomByName["Combat__v1"].Markers.Count(m => m.Type == "Spikes"), "concrete variant gets the marker");
            Check.Equal(0, compiled.Resolved.RoomByName["Combat"].Markers.Count(m => m.Type == "Spikes"), "variant 0 is untouched");
            Check.Equal(0, compiled.Resolved.RoomByName["Combat__v2"].Markers.Count(m => m.Type == "Spikes"), "variant 2 is untouched");
            var planRooms = Extension(compiled, "plan/biome-plan.json", "hazards")["rooms"]!.AsObject();
            Check.SequenceEqual(["Combat__v1"], planRooms.Select(kv => kv.Key), "only the concrete variant has hazard metadata");
            var generation = Extension(compiled, "generation.json", "hazards");
            Check.Equal(1, generation["total"]!.GetValue<int>(), "one placement total");
            Check.SequenceEqual(["Combat__v1"], generation["byRoom"]!.AsObject().Select(kv => kv.Key), "generation byRoom targets only the concrete variant");
            Check.Equal(1, generation["rules"]!.GetValue<int>(), "one rule application");

            var bounded = GeneratedBiome(p, b => b.AddHazardRule(new HazardRule
            {
                Room = "Combat", Type = HazardType.Spikes, Mandatory = true, MinCount = 1, MaxCount = 1,
                Bounds = new HazardRegion(9, 0, 4, 12),
            }));
            var boundedReport = bounded.Validate(p.Root);
            Check.False(boundedReport.IsValid, "coordinate Bounds on a logical generated room must be rejected");
            Fixtures.HasError(boundedReport, HazardValidationCodes.RuleInvalid, "logical generated room 'Combat'");
            Fixtures.HasError(boundedReport, HazardValidationCodes.RuleInvalid, "concrete variant name");
            Fixtures.HasError(boundedReport, HazardValidationCodes.RuleInvalid, "authored room");

            var regionRule = GeneratedBiome(p, b => b.AddHazardRule(new HazardRule
            {
                Room = "Combat", Type = HazardType.Spikes, Regions = [new HazardRegion(0, 0, 2, 2)],
            }));
            var regionReport = regionRule.Validate(p.Root);
            Fixtures.HasError(regionReport, HazardValidationCodes.RuleInvalid, "Regions");
            Fixtures.HasError(regionReport, HazardValidationCodes.RuleInvalid, "logical generated room 'Combat'");

            var overlap = GeneratedBiome(p, b =>
            {
                b.AddHazardRule(new HazardRule { Room = "Combat", Type = HazardType.Spikes, MinCount = 0, MaxCount = 1 });
                b.AddHazardRule(new HazardRule { Room = "Combat__v1", Type = HazardType.Spikes, MinCount = 0, MaxCount = 1 });
            });
            var overlapReport = overlap.Validate(p.Root);
            Fixtures.HasError(overlapReport, HazardValidationCodes.Duplicate, "duplicates an earlier hazard rule");
        });

        runner.Case("generated targeting: explicit hazards reject logical generated rooms and accept concrete variant names", () =>
        {
            using var p = new TestProject();
            var logical = GeneratedBiome(p, b => b.AddHazard("Combat", HazardType.Spikes, 12, 11));
            var logicalReport = logical.Validate(p.Root);
            Check.False(logicalReport.IsValid, "explicit hazard on a logical generated room must be rejected");
            Fixtures.HasError(logicalReport, ProceduralCodes.PlacementTargetGeneratedRoom, "logical generated room 'Combat'");
            Fixtures.HasError(logicalReport, ProceduralCodes.PlacementTargetGeneratedRoom, "concrete variant name");
            Fixtures.HasError(logicalReport, ProceduralCodes.PlacementTargetGeneratedRoom, "authored room");
            Check.False(logicalReport.Issues.Any(i => i.Code == HazardValidationCodes.UnknownRoom), "logical generated room is known, not reported as unknown");

            WriteHallBase(p);
            var hybrid = GeneratedBiome(p, b => b.AddHazard("Hall__v1", HazardType.Spikes, 12, 11), procedural: false);
            Fixtures.Clean(hybrid.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(hybrid, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var markers = compiled.Resolved!.RoomByName["Hall__v1"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(1, markers.Count, "concrete variant receives the explicit marker");
            Check.Equal(12, markers[0].X, "explicit marker x");
            Check.Equal(11, markers[0].Y, "explicit marker y");
            Check.Equal(0, compiled.Resolved.RoomByName["Hall"].Markers.Length, "variant 0 is untouched");
            Check.Equal(0, compiled.Resolved.RoomByName["Hall__v2"].Markers.Length, "variant 2 is untouched");
            var planRooms = Extension(compiled, "plan/biome-plan.json", "hazards")["rooms"]!.AsObject();
            Check.SequenceEqual(["Hall__v1"], planRooms.Select(kv => kv.Key), "only the concrete variant has explicit hazard metadata");
            Check.Equal("BF_TestBiome_Hall__v1", planRooms["Hall__v1"]!["id"]!.GetValue<string>());
            var placement = planRooms["Hall__v1"]!["placements"]![0]!;
            Check.Equal("Spikes", placement["type"]!.GetValue<string>());
            Check.Equal("explicit", placement["source"]!.GetValue<string>());
            Check.Equal(12, placement["x"]!.GetValue<int>());
            Check.Equal(11, placement["y"]!.GetValue<int>());
            var generation = Extension(compiled, "generation.json", "hazards");
            Check.Equal(1, generation["total"]!.GetValue<int>(), "one explicit marker total");
            Check.SequenceEqual(["Hall__v1"], generation["byRoom"]!.AsObject().Select(kv => kv.Key), "generation byRoom has the concrete variant");
        });

        runner.Case("generated targeting: encounters expand logical generated roles to all variants and accept concrete variants", () =>
        {
            using var p = new TestProject();
            var biome = GeneratedBiome(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "Warden",
                RoomRoles =
                [
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "Combat" },
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Entry, Room = "Combat__v2" },
                ],
            }));
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(0, report.ErrorCount, "valid generated encounter targeting has no errors");
            Fixtures.HasWarning(report, EncounterCodes.ExtensionOnly);
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());

            var planEncounters = Extension(first, "plan/biome-plan.json", "encounters");
            var roles = planEncounters["encounters"]![0]!["roomRoles"]!.AsArray();
            Check.Equal(4, roles.Count, "logical Arena expands to three variants plus concrete Entry");
            (string Role, string Id, string Name)[] expected =
            [
                ("Arena", "BF_TestBiome_Combat", "Combat"),
                ("Arena", "BF_TestBiome_Combat__v1", "Combat__v1"),
                ("Arena", "BF_TestBiome_Combat__v2", "Combat__v2"),
                ("Entry", "BF_TestBiome_Combat__v2", "Combat__v2"),
            ];
            for (int i = 0; i < expected.Length; i++)
            {
                Check.Equal(expected[i].Role, roles[i]!["role"]!.GetValue<string>(), "role " + i);
                Check.Equal(expected[i].Id, roles[i]!["room"]!.GetValue<string>(), "room id " + i);
                Check.Equal(expected[i].Name, roles[i]!["roomName"]!.GetValue<string>(), "room name " + i);
            }
            var generationEncounters = Extension(first, "generation.json", "encounters");
            Check.True(JsonNode.DeepEquals(planEncounters, generationEncounters), "generation carries the same expanded encounter metadata");
            Check.Equal(planEncounters.ToJsonString(), Extension(second, "plan/biome-plan.json", "encounters").ToJsonString(), "encounter expansion deterministic");

            var duplicate = GeneratedBiome(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "Duplicate",
                RoomRoles =
                [
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "Combat__v1" },
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Entry, Room = "Combat" },
                    new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Entry, Room = "Combat__v2" },
                ],
            }));
            var duplicateReport = duplicate.Validate(p.Root);
            Fixtures.HasError(duplicateReport, EncounterCodes.InvalidDefinition, "Combat__v2");
            Fixtures.HasError(duplicateReport, EncounterCodes.InvalidDefinition, "more than once");

            var unknown = GeneratedBiome(p, b => b.AddEncounter(new EncounterDefinition
            {
                Name = "Unknown",
                RoomRoles = [new EncounterRoomRoleAssignment { Role = EncounterRoomRole.Arena, Room = "Combat__v9" }],
            }));
            Fixtures.HasError(unknown.Validate(p.Root), EncounterCodes.UnknownRoom, "Combat__v9");
        });

        runner.Case("generated targeting: gameplay regions reject logical generated rooms and accept concrete variant names", () =>
        {
            using var p = new TestProject();
            WriteHallBase(p);
            var biome = GeneratedBiome(p, b => b.AddGameplay(new GameplayProperties
            {
                GravityScale = 0.75,
                MovementSpeedScale = 1.2,
                JumpScale = 0.9,
                FrictionScale = 0.5,
                DamagePerSecond = 2.5,
                Effects = ["chill"],
                Regions =
                [
                    new GameplayRegion
                    {
                        Name = "IceV1", Room = "Hall__v1", X = 2, Y = 8, Width = 4, Height = 2,
                        GravityScale = 1.5, MovementSpeedScale = 0.7, FrictionScale = 0.2,
                        Surface = GameplaySurfaceKind.Ice, DamagePerSecond = 5, DamageType = "cold",
                        Effects = ["slip"], Triggers = ["bell"],
                    },
                ],
            }), procedural: false);
            var report = biome.Validate(p.Root);
            Check.True(report.IsValid, report.Format());
            Check.Equal(0, report.ErrorCount, "concrete generated variant region validates");
            Fixtures.HasWarning(report, GameplayCodes.ExtensionOnly);
            var first = BiomeCompiler.CreateFiles(biome, p.Root);
            var second = BiomeCompiler.CreateFiles(biome, p.Root);
            Check.True(first.Report.IsValid, first.Report.Format());

            var gameplay = Extension(first, "plan/biome-plan.json", "gameplay");
            Check.Equal(0.75, gameplay["biome"]!["gravityScale"]!.GetValue<double>(), "biome-wide properties unaffected");
            Check.SequenceEqual(["chill"], gameplay["biome"]!["effects"]!.AsArray().Select(n => n!.GetValue<string>()), "biome-wide effects unaffected");
            var regions = gameplay["regions"]!.AsArray();
            Check.Equal(1, regions.Count, "one concrete variant region");
            Check.Equal("IceV1", regions[0]!["name"]!.GetValue<string>());
            Check.Equal("BF_TestBiome_Hall__v1", regions[0]!["room"]!.GetValue<string>(), "concrete variant row id recorded");
            Check.Equal(2, regions[0]!["x"]!.GetValue<int>());
            Check.Equal(8, regions[0]!["y"]!.GetValue<int>());
            Check.Equal(4, regions[0]!["width"]!.GetValue<int>());
            Check.Equal(2, regions[0]!["height"]!.GetValue<int>());
            Check.Equal("Ice", regions[0]!["surface"]!.GetValue<string>());
            Check.Equal(5, regions[0]!["damagePerSecond"]!.GetValue<double>());
            var generation = Extension(first, "generation.json", "gameplay");
            Check.Equal(1, generation["regions"]!.GetValue<int>(), "generation region count");
            Check.Equal(1, generation["biomeEffects"]!.GetValue<int>(), "generation biome effect count");
            Check.Equal(gameplay.ToJsonString(), Extension(second, "plan/biome-plan.json", "gameplay").ToJsonString(), "gameplay extension deterministic");

            var logical = GeneratedBiome(p, b => b.AddGameplay(new GameplayProperties
            {
                Regions = [new GameplayRegion { Name = "Bad", Room = "Hall", X = 2, Y = 8, Width = 2, Height = 1 }],
            }), procedural: false);
            var logicalReport = logical.Validate(p.Root);
            Check.False(logicalReport.IsValid, "coordinate region on a logical generated room must be rejected");
            Fixtures.HasError(logicalReport, GameplayCodes.InvalidRegion, "logical generated room 'Hall'");
            Fixtures.HasError(logicalReport, GameplayCodes.InvalidRegion, "concrete variant name");
            Fixtures.HasError(logicalReport, GameplayCodes.InvalidRegion, "authored room");

            var outside = GeneratedBiome(p, b => b.AddGameplay(new GameplayProperties
            {
                Regions = [new GameplayRegion { Name = "Outside", Room = "Hall__v1", X = 29, Y = 8, Width = 2, Height = 1 }],
            }), procedural: false);
            Fixtures.HasError(outside.Validate(p.Root), GameplayCodes.InvalidRegion, "must fit inside room 'Hall__v1'");

            var unknown = GeneratedBiome(p, b => b.AddGameplay(new GameplayProperties
            {
                Regions = [new GameplayRegion { Name = "Missing", Room = "Hall__v9", X = 2, Y = 8, Width = 2, Height = 1 }],
            }), procedural: false);
            Fixtures.HasError(unknown.Validate(p.Root), GameplayCodes.InvalidRegion, "not defined");

            var wideOnly = GeneratedBiome(p, b => b.AddGameplay(new GameplayProperties
            {
                GravityScale = 0.6, MovementSpeedScale = 1.1, Regions = [],
            }), procedural: false);
            var wideReport = wideOnly.Validate(p.Root);
            Check.True(wideReport.IsValid, wideReport.Format());
            Fixtures.HasWarning(wideReport, GameplayCodes.ExtensionOnly);
            var wideCompiled = BiomeCompiler.CreateFiles(wideOnly, p.Root);
            var wideGameplay = Extension(wideCompiled, "plan/biome-plan.json", "gameplay");
            Check.Equal(0.6, wideGameplay["biome"]!["gravityScale"]!.GetValue<double>(), "biome-wide properties work without room regions");
            Check.Equal(0, wideGameplay["regions"]!.AsArray().Count, "no regions emitted");
        });

        runner.Case("generated targeting: concrete-variant hazard bounds work and logical expansion capacity is per variant", () =>
        {
            using var p = new TestProject();
            WriteHallBase(p);
            var bounded = GeneratedBiome(p, b => b.AddHazardRule(new HazardRule
            {
                Room = "Hall__v1", Type = HazardType.Spikes, Mandatory = true, MinCount = 1, MaxCount = 1,
                MinWidth = 1, MaxWidth = 1,
                Bounds = new HazardRegion(9, 10, 6, 2),
                Regions = [new HazardRegion(10, 10, 3, 2)],
            }), procedural: false);
            Fixtures.Clean(bounded.Validate(p.Root));
            var compiled = BiomeCompiler.CreateFiles(bounded, p.Root);
            Check.True(compiled.Report.IsValid, compiled.Report.Format());
            var markers = compiled.Resolved!.RoomByName["Hall__v1"].Markers.Where(m => m.Type == "Spikes").ToList();
            Check.Equal(1, markers.Count, "bounded concrete-variant rule places one marker");
            Check.True(markers[0].Y == 11 && markers[0].X is >= 10 and <= 12, "placement honours concrete variant bounds/regions");
            Check.Equal(0, compiled.Resolved.RoomByName["Hall"].Markers.Length, "variant 0 untouched by concrete-variant bounds rule");
            Check.Equal(0, compiled.Resolved.RoomByName["Hall__v2"].Markers.Length, "variant 2 untouched by concrete-variant bounds rule");
            var planRooms = Extension(compiled, "plan/biome-plan.json", "hazards")["rooms"]!.AsObject();
            Check.SequenceEqual(["Hall__v1"], planRooms.Select(kv => kv.Key), "bounded rule metadata only on concrete variant");
            Check.Equal(3, planRooms["Hall__v1"]!["rules"]![0]!["candidates"]!.GetValue<int>(), "three bounded single-cell candidates");

            var capacity = GeneratedBiome(p, b =>
            {
                b.AddHazard("Hall__v1", HazardType.Spikes, 12, 11);
                b.AddHazardRule(new HazardRule
                {
                    Room = "Hall", Type = HazardType.Spikes, MinCount = 0, MaxCount = 32,
                });
            }, procedural: false);
            var capacityReport = capacity.Validate(p.Root);
            Check.False(capacityReport.IsValid, "logical expansion plus explicit placement over one variant cap is rejected");
            Check.True(capacityReport.Issues.Any(i =>
                i.Code == HazardValidationCodes.LimitExceeded && i.Path == "hazard:limit@Hall__v1"),
                "per-variant cap error names the over-capacity variant:\n" + capacityReport.Format());
            Check.False(capacityReport.Issues.Any(i =>
                i.Code == HazardValidationCodes.LimitExceeded && (i.Path == "hazard:limit@Hall" || i.Path == "hazard:limit@Hall__v2")),
                "other variants stay within their own cap");
        });
    }
}
