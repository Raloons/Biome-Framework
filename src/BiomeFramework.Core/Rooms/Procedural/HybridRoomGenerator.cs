using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework;

/// <summary>
/// Deterministic generator for hybrid rooms. The authored base template, its markers, indoors/mass
/// metadata and every protected region are immutable; generated geometry is only ever added to
/// eligible base-air cells inside procedural regions. Each candidate addition must pass the same
/// shared room validator (structure and walk/return-route proof) before it is kept.
/// </summary>
public static class HybridRoomGenerator
{
    private static readonly (int X, int FloorRow, int X0, int X1, int Top, int Bottom)[] NoPlateCalls = [];

    public static int VariantSeed(string biomeId, string roomName, int variantIndex, string? salt = null) =>
        StableSeeds.Derive(biomeId, roomName, variantIndex, salt);

    public static ProceduralGenerationOutcome Generate(string biomeId, string roomName, RoomTemplate baseTemplate, HybridRoomGeneration generation, int variantIndex)
    {
        string path = "room:" + roomName;
        var report = new ValidationReport();
        if (generation is null || !RoomGenerationRules.Validate(generation, path, report))
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        if (variantIndex < 0 || variantIndex >= generation.Variants)
        {
            report.Error(ProceduralCodes.InvalidRule, path, $"Variant index {variantIndex} is outside 0..{generation.Variants - 1}.");
            return new ProceduralGenerationOutcome(false, null, report, 0, 0);
        }
        int seed = VariantSeed(biomeId, roomName, variantIndex, generation.Salt);
        if (baseTemplate is null)
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, path, $"Hybrid room '{roomName}' has no base template.");
            return new ProceduralGenerationOutcome(false, null, report, 0, seed);
        }
        var result = GenerateWithSeed(roomName, baseTemplate, generation, variantIndex, seed, report, out int attempts);
        return new ProceduralGenerationOutcome(result is not null, result, report, attempts, seed);
    }

    internal static GeneratedRoomResult? GenerateWithSeed(
        string roomName, RoomTemplate baseTemplate, HybridRoomGeneration generation, int variantIndex, int seed,
        ValidationReport report, out int attempts)
    {
        string path = "room:" + roomName;
        attempts = 0;
        if (!RoomGrid.TryParse(baseTemplate, out int w, out int h, out int[] baseGrid, out string baseError))
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, path, $"Hybrid base template for room '{roomName}' is invalid: {baseError}.");
            return null;
        }

        string? regionError = ValidateRegions(generation, baseGrid, w, h);
        if (regionError is not null)
        {
            report.Error(ProceduralCodes.HybridRegionInvalid, path, $"Hybrid room '{roomName}': {regionError}");
            return null;
        }

        var texts = ProceduralRoomGenerator.DummyTexts(baseTemplate);
        var baseCheck = new ValidationReport();
        RoomTemplateValidator.Resolve(
            baseTemplate, roomName, roomName, "<hybrid-base>", texts,
            new HashSet<string>(StringComparer.Ordinal), baseCheck, validateWalk: true);
        if (!baseCheck.IsValid)
        {
            report.Error(ProceduralCodes.HybridBaseInvalid, path,
                $"Hybrid base template for room '{roomName}' is not a valid room: {ProceduralRoomGenerator.Describe(baseCheck)}.");
            return null;
        }

        bool[] protectedCells = BuildProtectedMask(baseTemplate, generation, baseGrid, w, h);
        var eligible = new bool[w * h];
        int eligibleCount = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (baseGrid[idx] != RoomGrid.Air || protectedCells[idx]) continue;
                if (generation.Procedural.Count > 0 && !RoomRegionRules.ContainsAny(generation.Procedural, x, y)) continue;
                eligible[idx] = true;
                eligibleCount++;
            }
        if (eligibleCount == 0 && (generation.MinFeatures > 0 || generation.Variation > 0 || generation.Procedural.Count > 0))
        {
            report.Error(ProceduralCodes.HybridRegionInvalid, path,
                $"Hybrid room '{roomName}' has no eligible procedural cells: procedural cells must be base air outside authored/protected/excluded/reserved regions, doors and indoor boxes.");
            return null;
        }

        int target = (int)Math.Round(generation.Variation * generation.MaxFeatures, MidpointRounding.AwayFromZero);
        target = Math.Clamp(target, generation.MinFeatures, generation.MaxFeatures);
        string? lastReason = null;
        bool lastAccess = false;
        for (int attempt = 1; attempt <= generation.MaxAttempts; attempt++)
        {
            attempts = attempt;
            var rng = new DeterministicRandom(StableSeeds.AttemptSeed(seed, attempt));
            int featureTarget = target;
            if (featureTarget > 0 && generation.MaxFeatures > generation.MinFeatures)
                featureTarget = Math.Clamp(featureTarget + rng.Range(0, 2) - 1, generation.MinFeatures, generation.MaxFeatures);

            var built = BuildVariant(
                rng, baseTemplate, baseGrid, eligible, w, h, generation, featureTarget, texts,
                roomName, out string? failure, out bool accessFailure);
            if (built is null)
            {
                lastReason = failure;
                lastAccess = accessFailure;
                continue;
            }
            return new GeneratedRoomResult
            {
                Template = built,
                VariantIndex = variantIndex,
                Seed = seed,
                Attempts = attempt,
                ObjectPlacementRegions = [.. generation.CandidateObjectPlacement],
            };
        }
        report.Error(lastAccess ? ProceduralCodes.HybridAccessUnreachable : ProceduralCodes.GenerationFailed, path,
            $"Could not generate hybrid room '{roomName}' variant {variantIndex} after {generation.MaxAttempts} attempt(s)" +
            (string.IsNullOrEmpty(lastReason) ? "." : $": {lastReason}."));
        return null;
    }

    private static string? ValidateRegions(HybridRoomGeneration gen, int[] baseGrid, int w, int h)
    {
        string? Check(RoomRegion region, string list)
        {
            if (!RoomRegionRules.Valid(region, w, h))
                return $"{list} region ({region.X},{region.Y} {region.Width}x{region.Height}) is outside the {w} x {h} base room or has a non-positive size.";
            return null;
        }
        foreach (var (regions, list) in new[]
                 {
                     (gen.FixedGeometry, "FixedGeometry"), (gen.ReservedEmpty, "ReservedEmpty"),
                     (gen.Procedural, "Procedural"), (gen.ProtectedLandmarks, "ProtectedLandmarks"),
                     (gen.MandatoryAccessPoints, "MandatoryAccessPoints"), (gen.CandidateObjectPlacement, "CandidateObjectPlacement"),
                     (gen.Excluded, "Excluded"),
                 })
        {
            if (regions is null) return $"{list} region list is null.";
            for (int i = 0; i < regions.Count; i++)
                if (Check(regions[i], $"{list}[{i}]") is { } error) return error;
        }
        foreach (var (regions, list) in new[] { (gen.ReservedEmpty, "ReservedEmpty") })
            for (int i = 0; i < regions.Count; i++)
            {
                var r = regions[i];
                for (int y = r.Y; y <= r.Bottom; y++)
                    for (int x = r.X; x <= r.Right; x++)
                        if (baseGrid[y * w + x] != RoomGrid.Air)
                            return $"{list}[{i}] ({r.X},{r.Y} {r.Width}x{r.Height}) contains authored non-air cell ({x},{y}); it must be empty in the base template.";
            }
        return null;
    }

    private static bool[] BuildProtectedMask(RoomTemplate baseTemplate, HybridRoomGeneration generation, int[] grid, int w, int h)
    {
        var mask = new bool[w * h];
        void Mark(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w - 1, x1); y1 = Math.Min(h - 1, y1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) mask[y * w + x] = true;
        }
        void MarkRegion(RoomRegion r) => Mark(r.X, r.Y, r.Right, r.Bottom);

        for (int i = 0; i < grid.Length; i++) if (grid[i] != RoomGrid.Air) mask[i] = true;

        Mark(0, baseTemplate.West - 5, 7, h - 1);
        Mark(w - 8, baseTemplate.East - 5, w - 1, h - 1);

        if (baseTemplate.Indoors is not null)
            foreach (var box in baseTemplate.Indoors)
                if (box is { Length: 4 }) Mark(box[0], box[1], box[2], box[3]);

        foreach (var marker in baseTemplate.Markers ?? [])
        {
            switch (marker.Type)
            {
                case "Examinable":
                case "MultiPressurePlate":
                    Mark(marker.X - 1, marker.Y - 1, marker.X + 1, marker.Y + 2);
                    break;
                case "UnstablePF":
                    Mark(marker.X - 1, marker.Y - 1, marker.X + marker.W, marker.Y + 2);
                    break;
                case "Elevator":
                    Mark(marker.X - 1, 0, marker.X + marker.W, h - 1);
                    break;
                default:
                    Mark(marker.X - 1, marker.Y - 1, marker.X + marker.W, marker.Y + marker.H);
                    break;
            }
        }

        var visited = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int v = grid[y * w + x];
                if (v is not (RoomGrid.StairRight or RoomGrid.StairLeft) || visited[y * w + x]) continue;
                int d = v == RoomGrid.StairRight ? 1 : -1;
                int py = y + 1, px = x - d;
                if (py < h && px >= 0 && px < w && grid[py * w + px] == v) continue;
                int cx = x, cy = y, n = 0;
                while (cx >= 0 && cx < w && cy >= 0 && cy < h && grid[cy * w + cx] == v)
                {
                    visited[cy * w + cx] = true;
                    n++;
                    cx += d;
                    cy -= 1;
                }
                int headX = x + d * (n - 1), headY = y - (n - 1);
                Mark(Math.Min(x, headX) - 2, headY - 4, Math.Max(x, headX) + 2, y + 1);
            }

        for (int x = 0; x < w; x++)
        {
            int y = 0;
            while (y < h)
            {
                if (grid[y * w + x] != RoomGrid.Ladder) { y++; continue; }
                int top = y;
                while (y < h && grid[y * w + x] == RoomGrid.Ladder) y++;
                Mark(x - 1, top - 2, x + 1, y + 1);
            }
        }

        foreach (var r in generation.FixedGeometry) MarkRegion(r);
        foreach (var r in generation.ReservedEmpty) MarkRegion(r);
        foreach (var r in generation.ProtectedLandmarks) MarkRegion(r);
        foreach (var r in generation.MandatoryAccessPoints) MarkRegion(r);
        foreach (var r in generation.CandidateObjectPlacement) MarkRegion(r);
        foreach (var r in generation.Excluded) MarkRegion(r);
        return mask;
    }

    private static RoomTemplate? BuildVariant(
        DeterministicRandom rng, RoomTemplate baseTemplate, int[] baseGrid, bool[] eligible, int w, int h,
        HybridRoomGeneration gen, int featureTarget, Dictionary<string, BiomeText> texts, string roomName,
        out string? failure, out bool accessFailure)
    {
        failure = null;
        accessFailure = false;
        var grid = (int[])baseGrid.Clone();
        int placed = 0;

        for (int i = 0; i < featureTarget; i++)
        {
            bool platform = gen.AllowPlatforms && (!gen.AllowFloorBumps || rng.Next(2) == 0);
            bool bump = gen.AllowFloorBumps && !platform;
            if (!platform && !bump) break;
            bool added = platform
                ? TryAddPlatform(rng, grid, eligible, w, h, gen, baseTemplate, texts)
                : TryAddBump(rng, grid, baseGrid, eligible, w, h, gen, baseTemplate, texts);
            if (added) placed++;
        }

        if (placed < gen.MinFeatures)
        {
            failure = $"placed {placed} generated feature(s) but MinFeatures is {gen.MinFeatures}";
            return null;
        }
        if (featureTarget > 0 && placed == 0)
        {
            failure = $"no generated feature could be placed for Variation {gen.Variation:0.##} within the eligible procedural regions (features must fit inside procedural air within floor/jump reach of base geometry)";
            return null;
        }

        var template = ToTemplate(grid, w, h, baseTemplate);
        var check = new ValidationReport();
        RoomTemplateValidator.Resolve(
            template, roomName, roomName, "<hybrid>", texts,
            new HashSet<string>(StringComparer.Ordinal), check, validateWalk: true);
        if (!check.IsValid)
        {
            failure = ProceduralRoomGenerator.Describe(check) ?? "generated room failed validation";
            return null;
        }

        if (gen.MandatoryAccessPoints.Count > 0)
        {
            var walk = RoomRules.RoomWalk.Build(w, h, grid, planks: false, new List<ResolvedMarker>(), NoPlateCalls);
            var reachable = walk.Reach((4, baseTemplate.West));
            for (int i = 0; i < gen.MandatoryAccessPoints.Count; i++)
            {
                var region = gen.MandatoryAccessPoints[i];
                bool found = false;
                for (int y = region.Y; y <= region.Bottom && !found; y++)
                    for (int x = region.X; x <= region.Right; x++)
                        if (walk.Nodes.Contains((x, y)) && reachable.Contains((x, y))) { found = true; break; }
                if (!found)
                {
                    accessFailure = true;
                    failure = $"mandatory access point region ({region.X},{region.Y} {region.Width}x{region.Height}) has no reachable standing cell";
                    return null;
                }
            }
        }
        return template;
    }

    private static RoomTemplate ToTemplate(int[] grid, int w, int h, RoomTemplate baseTemplate) =>
        RoomGrid.ToTemplate(
            grid, w, h, baseTemplate.West, baseTemplate.East,
            baseTemplate.Markers, baseTemplate.Mass, baseTemplate.Indoors, baseTemplate.AllowUnreachablePlatforms);

    private static bool ValidateCandidate(
        int[] grid, int w, int h, RoomTemplate baseTemplate, Dictionary<string, BiomeText> texts)
    {
        var template = ToTemplate(grid, w, h, baseTemplate);
        var check = new ValidationReport();
        RoomTemplateValidator.Resolve(
            template, "candidate", "candidate", "<hybrid-candidate>", texts,
            new HashSet<string>(StringComparer.Ordinal), check, validateWalk: true);
        return check.IsValid;
    }

    private static (int X, int Y)[] AnchorNodes(int[] grid, int w, int h)
    {
        var walk = RoomRules.RoomWalk.Build(w, h, grid, planks: false, new List<ResolvedMarker>(), NoPlateCalls);
        return [.. walk.Nodes.OrderBy(n => n.Y).ThenBy(n => n.X)];
    }

    private static bool TryAddPlatform(
        DeterministicRandom rng, int[] grid, bool[] eligible, int w, int h,
        HybridRoomGeneration gen, RoomTemplate baseTemplate, Dictionary<string, BiomeText> texts)
    {
        var anchors = AnchorNodes(grid, w, h);
        if (anchors.Length == 0) return false;
        int maxLen = Math.Min(gen.MaxPlatformLength, w);
        int minLen = Math.Min(gen.MinPlatformLength, maxLen);
        if (minLen < 1) return false;
        for (int trial = 0; trial < 8; trial++)
        {
            var anchor = anchors[rng.Next(anchors.Length)];
            int row = anchor.Y - rng.Range(2, 4);
            if (row < 2) continue;
            int len = rng.Range(minLen, maxLen);
            int lo = Math.Max(0, anchor.X - len + 1);
            int hi = Math.Min(anchor.X, w - len);
            if (lo > hi) continue;
            int start = rng.Range(lo, hi);
            bool ok = true;
            for (int x = start; x < start + len && ok; x++)
            {
                int idx = row * w + x;
                if (!eligible[idx] || grid[idx] != RoomGrid.Air) ok = false;
                else if (grid[(row - 1) * w + x] != RoomGrid.Air || grid[(row - 2) * w + x] != RoomGrid.Air) ok = false;
                else if (grid[(row + 1) * w + x] == RoomGrid.Stone) ok = false;
            }
            if (!ok) continue;
            for (int x = start; x < start + len; x++) grid[row * w + x] = RoomGrid.ThinFloor;
            if (ValidateCandidate(grid, w, h, baseTemplate, texts)) return true;
            for (int x = start; x < start + len; x++) grid[row * w + x] = RoomGrid.Air;
        }
        return false;
    }

    private static bool TryAddBump(
        DeterministicRandom rng, int[] grid, int[] baseGrid, bool[] eligible, int w, int h,
        HybridRoomGeneration gen, RoomTemplate baseTemplate, Dictionary<string, BiomeText> texts)
    {
        var anchors = AnchorNodes(grid, w, h);
        if (anchors.Length == 0) return false;
        int maxLen = Math.Min(4, w);
        if (maxLen < 2) return false;
        for (int trial = 0; trial < 8; trial++)
        {
            var anchor = anchors[rng.Next(anchors.Length)];
            if (baseGrid[anchor.Y * w + anchor.X] != RoomGrid.Stone) continue;
            if (grid[anchor.Y * w + anchor.X] != RoomGrid.Stone) continue;
            int height = rng.Range(1, 2);
            int top = anchor.Y - height;
            if (top - 2 < 0) continue;
            int len = rng.Range(2, maxLen);
            int lo = Math.Max(0, anchor.X - len + 1);
            int hi = Math.Min(anchor.X, w - len);
            if (lo > hi) continue;
            int start = rng.Range(lo, hi);
            bool ok = true;
            for (int x = start; x < start + len && ok; x++)
            {
                if (baseGrid[anchor.Y * w + x] != RoomGrid.Stone || grid[anchor.Y * w + x] != RoomGrid.Stone) { ok = false; break; }
                for (int y = top; y < anchor.Y; y++)
                    if (!eligible[y * w + x] || grid[y * w + x] != RoomGrid.Air) { ok = false; break; }
                if (!ok) break;
                if (grid[(top - 1) * w + x] != RoomGrid.Air || grid[(top - 2) * w + x] != RoomGrid.Air) ok = false;
            }
            if (!ok) continue;
            for (int x = start; x < start + len; x++)
                for (int y = top; y < anchor.Y; y++) grid[y * w + x] = RoomGrid.Stone;
            if (ValidateCandidate(grid, w, h, baseTemplate, texts)) return true;
            for (int x = start; x < start + len; x++)
                for (int y = top; y < anchor.Y; y++) grid[y * w + x] = RoomGrid.Air;
        }
        return false;
    }
}
