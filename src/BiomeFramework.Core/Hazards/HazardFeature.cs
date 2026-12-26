using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

internal sealed class HazardFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    private sealed class RuleState
    {
        public required int Index { get; init; }
        public required HazardRule Rule { get; init; }
        public required bool Valid { get; init; }
        public required string RoomName { get; init; }
        public required GeneratedRoomResolutionKind TargetKind { get; init; }
        public required IReadOnlyList<ResolvedRoom> Targets { get; init; }
        public required int MinWidth { get; init; }
        public required int MaxWidth { get; init; }
    }

    public string Name => "hazards";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (biome.Hazards.Count == 0 && biome.HazardRules.Count == 0)
        {
            biome.ResolvedHazards = null;
            return;
        }

        var report = context.Report;
        var resolution = new HazardResolution();
        var roomInfos = new Dictionary<string, HazardRoomInfo>(StringComparer.Ordinal);
        foreach (var room in context.Rooms)
            roomInfos[room.Name] = HazardPlanner.BuildRoomInfo(room);

        var ruleStates = new List<RuleState>();
        var ruleSignatures = new HashSet<string>(StringComparer.Ordinal);
        if (biome.HazardRules.Count > HazardPlanner.MaxHazardRules)
            report.Error(HazardValidationCodes.LimitExceeded, "hazard:rules",
                $"At most {HazardPlanner.MaxHazardRules} hazard rules are supported (got {biome.HazardRules.Count}).");

        for (int idx = 0; idx < biome.HazardRules.Count; idx++)
        {
            var rule = biome.HazardRules[idx];
            string roomName = rule.Room ?? "";
            string typeText = HazardPlanner.TypeName(rule.Type);
            string path = $"hazard:{typeText}@{roomName}";
            bool valid = true;
            void Error(string code, string message)
            {
                report.Error(code, path, $"Hazard rule #{idx}: {message}");
                valid = false;
            }

            if (!HazardPlanner.IsSupportedType(rule.Type))
                Error(HazardValidationCodes.TypeUnsupported, $"unknown hazard type '{rule.Type}'.");
            else if (!HazardPlanner.RuleSurfacesAllowed(rule.Type, rule.Surfaces))
                Error(HazardValidationCodes.SurfaceUnsupported,
                    $"surfaces '{HazardPlanner.SurfaceText(rule.Surfaces)}' are not eligible for {typeText} (supported: {HazardPlanner.SurfaceText(HazardPlanner.SupportedSurfaces(rule.Type))}).");

            var target = GeneratedRoomExpansion.Resolve(context, roomName);
            ResolvedRoom? room = target.SingleRoom;
            bool coordinateFixed = rule.Bounds is not null || rule.Regions is { Count: > 0 };
            if (string.IsNullOrWhiteSpace(roomName))
                Error(HazardValidationCodes.RuleInvalid, "rule needs a room name.");
            else if (target.Kind == GeneratedRoomResolutionKind.Unknown)
                Error(HazardValidationCodes.UnknownRoom, $"room '{roomName}' is not defined.");
            else if (target.IsLogicalGenerated && coordinateFixed)
                Error(HazardValidationCodes.RuleInvalid,
                    GeneratedRoomExpansion.UnsupportedCoordinateMessage($"Hazard rule #{idx} Bounds/Regions", target));

            if (rule.MinCount < 0)
                Error(HazardValidationCodes.RuleInvalid, $"MinCount must be at least 0 (got {rule.MinCount}).");
            if (rule.MaxCount < 1 || rule.MaxCount > HazardPlanner.MaxHazardsPerRoom)
                Error(HazardValidationCodes.RuleInvalid, $"MaxCount must be between 1 and {HazardPlanner.MaxHazardsPerRoom} (got {rule.MaxCount}).");
            if (rule.MinCount > rule.MaxCount)
                Error(HazardValidationCodes.RuleInvalid, $"MinCount ({rule.MinCount}) is greater than MaxCount ({rule.MaxCount}).");
            if (rule.Density is { } density && (!double.IsFinite(density) || density <= 0 || density > 1000))
                Error(HazardValidationCodes.RuleInvalid, $"Density must be finite and greater than 0 (and at most 1000; got {density.ToString(CultureInfo.InvariantCulture)}).");
            if (rule.MinSpacing < 0 || rule.MinSpacing > 1000)
                Error(HazardValidationCodes.RuleInvalid, $"MinSpacing must be between 0 and 1000 (got {rule.MinSpacing}).");

            int effectiveMin = HazardPlanner.EffectiveMinWidth(rule);
            int effectiveMax = HazardPlanner.EffectiveMaxWidth(rule);
            if (effectiveMin < 1 || effectiveMax < 1 || effectiveMin > effectiveMax || effectiveMax > 32)
                Error(HazardValidationCodes.RuleInvalid,
                    $"width limits MinWidth={effectiveMin}, MaxWidth={effectiveMax} must satisfy 1 <= MinWidth <= MaxWidth <= 32.");
            else if (rule.Type == HazardType.LightningWall && (effectiveMin != 1 || effectiveMax != 1))
                Error(HazardValidationCodes.RuleInvalid,
                    "LightningWall markers are 1 x 1 cells; use MinWidth=1 and MaxWidth=1 (or leave defaults).");

            if (rule.Bounds is { } bounds && !HazardPlanner.ValidRegion(bounds, room, out string boundsReason))
                Error(HazardValidationCodes.RuleInvalid, $"Bounds is invalid: {boundsReason}.");

            if (rule.Regions is { } regions)
            {
                if (regions.Count == 0)
                    Error(HazardValidationCodes.RuleInvalid, "Regions must contain at least one region when supplied.");
                for (int r = 0; r < regions.Count; r++)
                {
                    var region = regions[r];
                    if (region is null)
                    {
                        Error(HazardValidationCodes.RuleInvalid, $"Regions[{r}] is null.");
                        continue;
                    }
                    if (!HazardPlanner.ValidRegion(region, room, out string regionReason))
                    {
                        Error(HazardValidationCodes.RuleInvalid, $"Regions[{r}] is invalid: {regionReason}.");
                        continue;
                    }
                    if (rule.Bounds is { } outer && !HazardPlanner.RegionInside(region, outer))
                        Error(HazardValidationCodes.RuleInvalid, $"Regions[{r}] is not contained in Bounds.");
                }
            }

            // Duplicate detection compares the configured rule against every resolved target it
            // covers, so a logical rule and a concrete variant rule with the same configuration
            // cannot double-place hazards in the shared variant.
            bool duplicate = false;
            IEnumerable<string> signatureRooms = target.IsKnown && target.Rooms.Count > 0
                ? target.Rooms.Select(resolved => resolved.Name)
                : [roomName];
            foreach (string signatureRoom in signatureRooms)
            {
                string signature = HazardPlanner.RuleSignature(rule with { Room = signatureRoom }, effectiveMin, effectiveMax);
                if (!ruleSignatures.Add(signature))
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate)
                Error(HazardValidationCodes.Duplicate,
                    "duplicates an earlier hazard rule with the same room, type, surfaces, counts, spacing, width limits and region configuration.");

            if (valid && target.IsKnown && target.Rooms.Count == 0)
                valid = false;

            ruleStates.Add(new RuleState
            {
                Index = idx,
                Rule = rule,
                Valid = valid,
                RoomName = roomName,
                TargetKind = target.Kind,
                Targets = target.Rooms,
                MinWidth = effectiveMin,
                MaxWidth = effectiveMax,
            });
        }

        var explicitCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var placement in biome.Hazards)
        {
            var target = GeneratedRoomExpansion.Resolve(context, placement.Room ?? "");
            if (!target.IsSingleResolvedRoom || target.Rooms.Count != 1) continue;
            string placementRoom = target.Rooms[0].Name;
            explicitCounts[placementRoom] = explicitCounts.GetValueOrDefault(placementRoom) + 1;
        }
        var overCapacity = new HashSet<string>(StringComparer.Ordinal);
        foreach (var room in context.Rooms)
        {
            int explicitCount = explicitCounts.GetValueOrDefault(room.Name);
            long total = explicitCount;
            foreach (var state in ruleStates)
                if (state.Valid && state.Targets.Any(target => string.Equals(target.Name, room.Name, StringComparison.Ordinal)))
                    total += Math.Max(0, state.Rule.MaxCount);
            if (total > HazardPlanner.MaxHazardsPerRoom)
            {
                report.Error(HazardValidationCodes.LimitExceeded, $"hazard:limit@{room.Name}",
                    $"Room '{room.Name}' configures up to {total} hazard marker(s) (explicit {explicitCount} + rule maxima); the per-room limit is {HazardPlanner.MaxHazardsPerRoom}.");
                overCapacity.Add(room.Name);
            }
        }

        var occupancy = new Dictionary<string, List<HazardBox>>(StringComparer.Ordinal);
        var featureCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var room in context.Rooms)
        {
            occupancy[room.Name] = roomInfos.TryGetValue(room.Name, out var info) && info.CoreHazards.Count > 0
                ? [.. info.CoreHazards]
                : [];
            featureCounts[room.Name] = 0;
        }

        var explicitKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < biome.Hazards.Count; i++)
        {
            var placement = biome.Hazards[i];
            string roomName = placement.Room ?? "";
            string typeText = HazardPlanner.TypeName(placement.Type);
            string path = $"hazard:{typeText}@{roomName}";

            if (!HazardPlanner.IsSupportedType(placement.Type))
            {
                report.Error(HazardValidationCodes.TypeUnsupported, path, $"Explicit hazard #{i}: unknown hazard type '{placement.Type}'.");
                continue;
            }
            if (!HazardPlanner.ExplicitSurfaceAllowed(placement.Type, placement.Surface))
            {
                report.Error(HazardValidationCodes.SurfaceUnsupported, path,
                    $"Explicit hazard #{i} ({typeText}) surface '{HazardPlanner.SurfaceText(placement.Surface)}' is not eligible (choose one of: {HazardPlanner.SurfaceText(HazardPlanner.SupportedSurfaces(placement.Type))}).");
                continue;
            }
            var target = GeneratedRoomExpansion.Resolve(context, roomName);
            if (string.IsNullOrWhiteSpace(roomName) || target.Kind == GeneratedRoomResolutionKind.Unknown)
            {
                report.Error(HazardValidationCodes.UnknownRoom, path, $"Explicit hazard #{i} refers to room '{roomName}', which is not defined.");
                continue;
            }
            if (target.IsLogicalGenerated)
            {
                report.Error(ProceduralCodes.PlacementTargetGeneratedRoom, path,
                    GeneratedRoomExpansion.UnsupportedCoordinateMessage($"Explicit hazard #{i} ({typeText})", target));
                continue;
            }
            if (!target.IsSingleResolvedRoom) continue;
            var room = target.Rooms[0];
            roomName = room.Name;
            if (!roomInfos.TryGetValue(room.Name, out var info))
                continue;
            string key = $"{roomName}|{(int)placement.Type}|{placement.X}|{placement.Y}|{placement.Width}|{placement.Height}";
            if (!explicitKeys.Add(key))
            {
                report.Error(HazardValidationCodes.Duplicate, path,
                    $"Explicit hazard #{i} ({typeText}) at ({placement.X},{placement.Y}) size {placement.Width}x{placement.Height} duplicates an earlier explicit placement.");
                continue;
            }
            if (placement.Width < 1 || placement.Height < 1 || placement.X < 0 || placement.Y < 0 ||
                (long)placement.X + placement.Width > room.Width || (long)placement.Y + placement.Height > room.Height)
            {
                report.Error(HazardValidationCodes.PlacementBounds, path,
                    $"Explicit hazard #{i} ({typeText}) at ({placement.X},{placement.Y}) size {placement.Width}x{placement.Height} is outside room '{roomName}' ({room.Width}x{room.Height}).");
                continue;
            }
            if (!HazardPlanner.FootprintEligible(placement.Type, room, placement.X, placement.Y, placement.Width, placement.Height, out string reason))
            {
                report.Error(HazardValidationCodes.PlacementIneligible, path, $"Explicit hazard #{i} ({typeText}) at ({placement.X},{placement.Y}): {reason}.");
                continue;
            }
            var box = HazardPlanner.FootprintBox(placement.Type, placement.X, placement.Y, placement.Width);
            if (HazardPlanner.OverlapsProtected(info, box, out var hit))
            {
                report.Error(HazardValidationCodes.PlacementOverlap, path,
                    $"Explicit hazard #{i} ({typeText}) at ({placement.X},{placement.Y}) overlaps a protected access/interaction/door/terrain cell at ({hit.X},{hit.Y}).");
                continue;
            }
            if (occupancy[roomName].Any(existing => existing.Overlaps(box)))
            {
                report.Error(HazardValidationCodes.PlacementOverlap, path,
                    $"Explicit hazard #{i} ({typeText}) at ({placement.X},{placement.Y}) overlaps another hazard in room '{roomName}'.");
                continue;
            }
            if (placement.Type == HazardType.UnstablePF)
            {
                var candidateMarker = HazardPlanner.MakeMarker(placement.Type, placement.X, placement.Y, placement.Width);
                if (!HazardPlanner.PlankDeltaSafe(room, candidateMarker, out string walkReason))
                {
                    report.Error(HazardValidationCodes.RouteUnsafe, path,
                        $"Explicit hazard #{i} (UnstablePF) at ({placement.X},{placement.Y}) would make the room unwalkable: {walkReason}.");
                    continue;
                }
            }
            if (overCapacity.Contains(roomName)) continue;

            room.Markers = [.. room.Markers, HazardPlanner.MakeMarker(placement.Type, placement.X, placement.Y, placement.Width)];
            occupancy[roomName].Add(box);
            featureCounts[roomName] = featureCounts.GetValueOrDefault(roomName) + 1;
            resolution.Placements.Add(new ResolvedHazard
            {
                Room = room.Name,
                RoomId = room.Id,
                Type = placement.Type,
                MarkerType = HazardPlanner.MarkerType(placement.Type),
                X = placement.X,
                Y = placement.Y,
                Width = placement.Width,
                Height = 1,
                Surface = placement.Surface,
                Source = "explicit",
                RuleIndex = null,
            });
        }

        foreach (var state in ruleStates)
        {
            if (!state.Valid || state.Targets.Count == 0) continue;
            bool logicalExpansion = state.TargetKind == GeneratedRoomResolutionKind.GeneratedLogical;
            var rule = state.Rule;
            string typeText = HazardPlanner.TypeName(rule.Type);

            foreach (var room in state.Targets)
            {
                if (!roomInfos.TryGetValue(room.Name, out var info)) continue;
                if (overCapacity.Contains(room.Name)) continue;

                int remaining = HazardPlanner.MaxHazardsPerRoom - featureCounts.GetValueOrDefault(room.Name);
                var outcome = HazardPlanner.PlaceRule(
                    biome.Id, state.Index, room, info, occupancy[room.Name], rule,
                    state.MinWidth, state.MaxWidth, remaining);
                featureCounts[room.Name] = featureCounts.GetValueOrDefault(room.Name) + outcome.Added.Count;
                resolution.Placements.AddRange(outcome.Added);
                resolution.Rules.Add(new ResolvedHazardRule
                {
                    Room = room.Name,
                    Index = state.Index,
                    Rule = rule,
                    RequiredCount = outcome.Required,
                    RequestedCount = outcome.Requested,
                    PlacedCount = outcome.Placed,
                    EligibleCells = outcome.EligibleCells,
                    CandidateCount = outcome.RawCandidates,
                });

                string path = $"hazard:{typeText}@{(logicalExpansion ? room.Name : state.RoomName)}";
                string subject = logicalExpansion && !string.Equals(room.Name, state.RoomName, StringComparison.Ordinal)
                    ? $"Hazard rule #{state.Index} ({typeText}@{state.RoomName} variant '{room.Name}')"
                    : $"Hazard rule #{state.Index} ({typeText}@{state.RoomName})";
                if (outcome.Placed < outcome.Required)
                {
                    if (outcome.RawCandidates == 0 || outcome.RawCandidates < outcome.Required)
                        report.Error(HazardValidationCodes.InsufficientEligible, path,
                            $"{subject} requires at least {outcome.Required} placement(s) but found {outcome.RawCandidates} eligible candidate(s) (placed {outcome.Placed}). Check Surfaces, width limits, Bounds/Regions and protected/occupied cells.");
                    else if (outcome.SpacingBlocked || outcome.OverlapBlocked)
                        report.Error(HazardValidationCodes.SpacingImpossible, path,
                            $"{subject} could not place the required {outcome.Required} hazard(s) with MinSpacing={rule.MinSpacing} (placed {outcome.Placed} of {outcome.RawCandidates} candidates; separation/overlap constraints).");
                    else
                        report.Error(HazardValidationCodes.InsufficientEligible, path,
                            $"{subject} placed {outcome.Placed} of the required {outcome.Required} hazard(s) after clearance/walk checks{(outcome.FailureDetail is null ? "" : ": " + outcome.FailureDetail)}.");
                }
                else if (outcome.Placed == 0)
                {
                    string why = outcome.RawCandidates == 0
                        ? "no eligible candidates"
                        : rule.Density is { } d
                            ? $"target count is 0 for Density={d.ToString(CultureInfo.InvariantCulture)} over {outcome.EligibleCells} eligible cell(s)"
                            : "no placement could be accepted";
                    report.Warning(HazardValidationCodes.NoCandidates, path,
                        $"{subject} is optional and placed 0 hazards: {why}.");
                }
            }
        }

        biome.ResolvedHazards = resolution;
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var biome = context.Resolved.Biome;
        if (biome.Hazards.Count == 0 && biome.HazardRules.Count == 0) return;
        var resolution = biome.ResolvedHazards
            ?? throw new InvalidOperationException("Hazard configuration was not resolved during validation.");

        var roomsObject = new JsonObject();
        foreach (var room in context.Resolved.Rooms)
        {
            var roomPlacements = resolution.Placements.Where(h => h.Room == room.Name).ToList();
            var roomRules = resolution.Rules.Where(r => r.Room == room.Name).OrderBy(r => r.Index).ToList();
            if (roomPlacements.Count == 0 && roomRules.Count == 0) continue;

            var placements = new JsonArray();
            foreach (var hazard in roomPlacements)
            {
                placements.Add(new JsonObject
                {
                    ["type"] = hazard.Type.ToString(),
                    ["marker"] = hazard.MarkerType,
                    ["x"] = hazard.X,
                    ["y"] = hazard.Y,
                    ["w"] = hazard.Width,
                    ["h"] = hazard.Height,
                    ["surface"] = HazardPlanner.SurfaceText(hazard.Surface),
                    ["source"] = hazard.Source,
                    ["ruleIndex"] = hazard.RuleIndex is int ruleIndex ? JsonValue.Create(ruleIndex) : null,
                });
            }

            var rules = new JsonArray();
            foreach (var rule in roomRules)
            {
                rules.Add(new JsonObject
                {
                    ["index"] = rule.Index,
                    ["type"] = rule.Rule.Type.ToString(),
                    ["mandatory"] = rule.Rule.Mandatory,
                    ["required"] = rule.RequiredCount,
                    ["requested"] = rule.RequestedCount,
                    ["placed"] = rule.PlacedCount,
                    ["eligibleCells"] = rule.EligibleCells,
                    ["candidates"] = rule.CandidateCount,
                    ["minSpacing"] = rule.Rule.MinSpacing,
                    ["surfaces"] = HazardPlanner.SurfaceText(rule.Rule.Surfaces),
                });
            }

            roomsObject[room.Name] = new JsonObject
            {
                ["id"] = room.Id,
                ["placements"] = placements,
                ["rules"] = rules,
            };
        }

        context.AddPlanExtension("hazards", new JsonObject
        {
            ["schema"] = "bf-hazards/1",
            ["total"] = resolution.Placements.Count,
            ["rooms"] = roomsObject,
        });

        var byType = new JsonObject();
        foreach (var group in resolution.Placements.GroupBy(p => p.Type.ToString()).OrderBy(g => g.Key, StringComparer.Ordinal))
            byType[group.Key] = group.Count();
        var byRoom = new JsonObject();
        foreach (var room in context.Resolved.Rooms)
        {
            int placed = resolution.Placements.Count(p => p.Room == room.Name);
            bool hasRules = resolution.Rules.Any(r => r.Room == room.Name);
            if (placed > 0 || hasRules) byRoom[room.Name] = placed;
        }
        context.AddGenerationExtension("hazards", new JsonObject
        {
            ["schema"] = "bf-hazards/1",
            ["total"] = resolution.Placements.Count,
            ["byType"] = byType,
            ["byRoom"] = byRoom,
            ["rules"] = resolution.Rules.Count,
        });
    }

#pragma warning disable CA2255 // Feature registration uses the documented [ModuleInitializer] contract.
    [ModuleInitializer]
    internal static void RegisterFeature() => BiomeFeatures.Register(new HazardFeature());
#pragma warning restore CA2255
}
