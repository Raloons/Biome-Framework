using BiomeFramework.Rooms;
using BiomeFramework.Selection;

namespace BiomeFramework;

public static class ProceduralRoomGenerator
{
    public static int VariantSeed(string biomeId, string roomName, int variantIndex, string? salt = null) =>
        StableSeeds.Derive(biomeId, roomName, variantIndex, salt);

    public static ProceduralGenerationOutcome Generate(string biomeId, string roomName, RoomGeneration generation, int variantIndex)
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
        var result = GenerateWithSeed(roomName, generation, variantIndex, seed, report, out int attempts);
        return new ProceduralGenerationOutcome(result is not null, result, report, attempts, seed);
    }

    internal static GeneratedRoomResult? GenerateWithSeed(
        string roomName, RoomGeneration generation, int variantIndex, int seed, ValidationReport report, out int attempts)
    {
        string path = "room:" + roomName;
        string? lastReason = null;
        attempts = 0;
        for (int attempt = 1; attempt <= generation.MaxAttempts; attempt++)
        {
            attempts = attempt;
            var rng = new DeterministicRandom(StableSeeds.AttemptSeed(seed, attempt));
            var built = ProceduralLayout.Build(rng, generation, out string? buildFailure);
            if (built is null)
            {
                lastReason = buildFailure ?? "layout could not be constructed";
                continue;
            }
            var template = RoomGrid.ToTemplate(built.Value.Grid, built.Value.Width, built.Value.Height, built.Value.West, built.Value.East);
            var check = ValidateInternal(template, roomName, validateWalk: generation.RequireReachableExit);
            if (!check.IsValid)
            {
                lastReason = Describe(check) ?? "generated room failed validation";
                continue;
            }
            return new GeneratedRoomResult
            {
                Template = template,
                VariantIndex = variantIndex,
                Seed = seed,
                Attempts = attempt,
            };
        }
        report.Error(ProceduralCodes.GenerationFailed, path,
            $"Could not generate procedural room '{roomName}' variant {variantIndex} after {generation.MaxAttempts} attempt(s)" +
            (string.IsNullOrEmpty(lastReason) ? "." : $": {lastReason}."));
        return null;
    }

    public static ValidationReport ValidateTemplate(RoomTemplate template, string roomName = "Preview")
    {
        var report = new ValidationReport();
        if (template is null)
        {
            report.Error(ProceduralCodes.InvalidRule, "room:" + roomName, "RoomTemplate is null.");
            return report;
        }
        return ValidateInternal(template, roomName, validateWalk: true, report);
    }

    public static string ToJson(RoomTemplate template) => RoomTemplateLoader.Serialize(template);

    public static bool TryParseJson(string json, out RoomTemplate? template, out string error) =>
        RoomTemplateLoader.TryParse(json, out template, out error);

    internal static ValidationReport ValidateInternal(RoomTemplate template, string roomName, bool validateWalk, ValidationReport? existing = null)
    {
        var report = existing ?? new ValidationReport();
        var texts = DummyTexts(template);
        RoomTemplateValidator.Resolve(
            template, roomName, roomName, "<generated>", texts,
            new HashSet<string>(StringComparer.Ordinal), report, validateWalk);
        return report;
    }

    internal static Dictionary<string, BiomeText> DummyTexts(RoomTemplate template)
    {
        var texts = new Dictionary<string, BiomeText>(StringComparer.Ordinal);
        if (template.Markers is null) return texts;
        foreach (var marker in template.Markers)
        {
            if (marker.Type == "Examinable" && marker.Properties is not null &&
                marker.Properties.TryGetValue("customId", out string? id) && !string.IsNullOrWhiteSpace(id))
                texts[id] = new BiomeText(id, "Placeholder", "Placeholder");
        }
        return texts;
    }

    internal static string? Describe(ValidationReport report)
    {
        var error = report.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error);
        return error is null ? null : $"{error.Code} {error.Message}";
    }
}

internal readonly record struct BuiltProceduralRoom(int[] Grid, int Width, int Height, int West, int East);

internal static class ProceduralLayout
{
    private readonly record struct Segment(int Start, int End, int Surface);
    private readonly record struct Platform(int Row, int Start, int End, int Surface);
    private readonly record struct LadderTower(int LadderX, int TopRow, int Left, int Right, int FloorRow);

    public static BuiltProceduralRoom? Build(DeterministicRandom rng, RoomGeneration gen, out string? failure)
    {
        failure = null;
        int maxCeilingRows = gen.CeilingMode == CeilingMode.OpenAir ? 0 : 1 + (int)Math.Round(gen.SolidDensity);
        bool enclosed = gen.CeilingMode switch
        {
            CeilingMode.OpenAir => false,
            CeilingMode.Enclosed => true,
            _ => rng.Next(2) == 0,
        };
        int ceilingRows = enclosed ? rng.Range(1, Math.Max(1, maxCeilingRows)) : 0;
        int minFloorWanted = Math.Max(5, Math.Max(gen.MinDoorFloorRow, ceilingRows + 6));
        int minHeight = Math.Max(gen.MinHeight, minFloorWanted + 2);
        if (minHeight > gen.MaxHeight)
        {
            failure = $"height range {gen.MinHeight}..{gen.MaxHeight} cannot fit floor row {minFloorWanted} with rows below";
            return null;
        }
        int h = rng.Range(minHeight, gen.MaxHeight);
        int w = rng.Range(gen.MinWidth, gen.MaxWidth);
        int minFloor = minFloorWanted;
        int maxFloor = Math.Min(gen.MaxDoorFloorRow, h - 2);
        if (maxFloor < minFloor)
        {
            failure = $"door floor row range does not fit room height {h}";
            return null;
        }

        int maxDelta = gen.AllowVerticalRoutes && gen.AllowStairs
            ? Math.Min(gen.MaxDoorElevationDelta, Math.Max(0, w - 16))
            : 0;
        int westFloor = rng.Range(minFloor, maxFloor);
        int delta = maxDelta > 0 ? rng.Range(-maxDelta, maxDelta) : 0;
        int eastFloor = Math.Clamp(westFloor + delta, minFloor, maxFloor);
        delta = eastFloor - westFloor;

        var grid = new int[w * h];
        if (ceilingRows > 0)
            RoomGrid.Fill(grid, w, h, 0, 0, w - 1, ceilingRows - 1, RoomGrid.Stone);

        int stairStart = -1, stairN = 0;
        if (delta == 0)
        {
            RoomGrid.Fill(grid, w, h, 0, westFloor, w - 1, h - 1, RoomGrid.Stone);
        }
        else
        {
            int leftFloor = westFloor, rightFloor = eastFloor;
            stairN = Math.Abs(leftFloor - rightFloor);
            stairStart = rng.Range(8, w - 8 - stairN);
            if (leftFloor > rightFloor)
            {
                for (int i = 0; i < stairN; i++)
                {
                    int x = stairStart + i, y = leftFloor - 1 - i;
                    grid[y * w + x] = RoomGrid.StairRight;
                    for (int yy = y + 1; yy < h; yy++) grid[yy * w + x] = RoomGrid.Stone;
                }
            }
            else
            {
                for (int i = 0; i < stairN; i++)
                {
                    int x = stairStart + i, y = leftFloor + i;
                    grid[y * w + x] = RoomGrid.StairLeft;
                    for (int yy = y + 1; yy < h; yy++) grid[yy * w + x] = RoomGrid.Stone;
                }
            }
            for (int x = 0; x < stairStart; x++)
                for (int y = leftFloor; y < h; y++) grid[y * w + x] = RoomGrid.Stone;
            for (int x = stairStart + stairN; x < w; x++)
                for (int y = rightFloor; y < h; y++) grid[y * w + x] = RoomGrid.Stone;
        }

        int SurfaceAt(int x)
        {
            if (stairN == 0) return westFloor;
            if (x < stairStart) return westFloor;
            if (x >= stairStart + stairN) return eastFloor;
            return -1;
        }

        int featLeft = 8, featRight = w - 9;

        var fixedCols = new bool[w];
        if (stairN > 0)
            for (int x = stairStart - 2; x <= stairStart + stairN + 1; x++)
                if (x >= 0 && x < w) fixedCols[x] = true;
        var platformCols = new bool[w];
        var groundTaken = new bool[w];

        List<Segment> BuildSegments(bool ground)
        {
            var segments = new List<Segment>();
            int x = Math.Max(0, featLeft);
            int limit = Math.Min(w - 1, featRight);
            while (x <= limit)
            {
                if (fixedCols[x] || (ground && (platformCols[x] || groundTaken[x])) || SurfaceAt(x) < 0)
                {
                    x++;
                    continue;
                }
                int start = x, surface = SurfaceAt(x);
                while (x <= limit && !fixedCols[x] && !(ground && (platformCols[x] || groundTaken[x])) &&
                       SurfaceAt(x) == surface)
                    x++;
                segments.Add(new Segment(start, x - 1, surface));
            }
            return segments;
        }

        if (gen.AllowLadders)
        {
            LadderTower? tower = null;
            for (int trial = 0; trial < 32 && tower is null; trial++)
            {
                var segments = BuildSegments(ground: false);
                if (segments.Count == 0) break;
                var seg = segments[BiasedIndex(rng, segments.Count, gen.HorizontalBias)];
                int deckWidth = rng.Range(2, 3);
                int total = deckWidth + 1;
                if (seg.End - seg.Start + 1 < total) continue;
                int start = seg.Start + BiasedIndex(rng, seg.End - seg.Start - total + 2, gen.HorizontalBias);
                bool flip = rng.Next(2) == 0;
                int ladderX = flip ? start + deckWidth : start;
                int deckStart = flip ? start : start + 1;
                int deckEnd = deckStart + deckWidth - 1;
                int floorRow = seg.Surface;
                int maxRun = floorRow - 1 - (ceilingRows + 4);
                if (maxRun < 2) continue;
                int run = rng.Range(2, Math.Min(3, maxRun));
                int topY = floorRow - 1 - run;
                bool clear = grid[floorRow * w + ladderX] == RoomGrid.Stone;
                for (int y = topY; y < floorRow && clear; y++)
                    for (int x = start; x < start + total; x++)
                        if (grid[y * w + x] != RoomGrid.Air) { clear = false; break; }
                if (!clear) continue;

                for (int y = topY + 1; y < floorRow; y++) grid[y * w + ladderX] = RoomGrid.Ladder;
                grid[topY * w + ladderX] = RoomGrid.ThinFloor;
                for (int y = topY; y < floorRow; y++)
                    for (int x = deckStart; x <= deckEnd; x++) grid[y * w + x] = RoomGrid.Stone;
                tower = new LadderTower(ladderX, topY, start, start + total - 1, floorRow);
                for (int x = Math.Max(0, start - 1); x <= Math.Min(w - 1, start + total); x++) fixedCols[x] = true;
            }
            if (tower is null)
            {
                failure = "could not place a ladder tower";
                return null;
            }
        }

        var platforms = new List<Platform>();
        int effMaxPlatforms = Math.Clamp(
            gen.MinPlatforms + (int)Math.Round((gen.MaxPlatforms - gen.MinPlatforms) * gen.GeometryDensity, MidpointRounding.AwayFromZero),
            gen.MinPlatforms, gen.MaxPlatforms);
        int targetPlatforms = rng.Range(gen.MinPlatforms, effMaxPlatforms);
        if (targetPlatforms > 0)
        {
            var segments = BuildSegments(ground: false);
            for (int i = 0; i < targetPlatforms; i++)
            {
                bool placed = false;
                for (int sample = 0; sample < 48 && !placed; sample++)
                {
                    int row, surf, start, len;
                    bool anchorPlatform = platforms.Count > 0 && rng.Next(100) < 45;
                    if (anchorPlatform)
                    {
                        var anchor = platforms[rng.Next(platforms.Count)];
                        int segIdx = segments.FindIndex(s => s.Start <= anchor.Start && s.End >= anchor.End);
                        if (segIdx < 0) continue;
                        var seg = segments[segIdx];
                        int maxOffset = Math.Min(4, anchor.Row - (ceilingRows + 4));
                        if (maxOffset < 2) continue;
                        int offset = BiasedRange(rng, 2, maxOffset, gen.VerticalBias);
                        row = anchor.Row - offset;
                        surf = anchor.Surface;
                        int totalRise = surf - row;
                        if (totalRise < gen.MinPlatformElevation || totalRise > gen.MaxPlatformElevation) continue;
                        int segLen = seg.End - seg.Start + 1;
                        if (segLen < gen.MinPlatformLength) continue;
                        len = rng.Range(gen.MinPlatformLength, Math.Min(gen.MaxPlatformLength, segLen));
                        int lo = Math.Max(seg.Start, anchor.Start - len + 1);
                        int hi = Math.Min(seg.End - len + 1, anchor.End);
                        if (lo > hi) continue;
                        start = lo + BiasedIndex(rng, hi - lo + 1, gen.HorizontalBias);
                    }
                    else
                    {
                        if (segments.Count == 0) continue;
                        var seg = segments[BiasedIndex(rng, segments.Count, gen.HorizontalBias)];
                        int maxOffset = Math.Min(4, Math.Min(gen.MaxPlatformElevation, seg.Surface - (ceilingRows + 4)));
                        int minOffset = gen.MinPlatformElevation;
                        if (maxOffset < minOffset) continue;
                        int offset = BiasedRange(rng, minOffset, maxOffset, gen.VerticalBias);
                        row = seg.Surface - offset;
                        surf = seg.Surface;
                        int segLen = seg.End - seg.Start + 1;
                        if (segLen < gen.MinPlatformLength) continue;
                        len = rng.Range(gen.MinPlatformLength, Math.Min(gen.MaxPlatformLength, segLen));
                        start = seg.Start + BiasedIndex(rng, segLen - len + 1, gen.HorizontalBias);
                    }
                    if (row < ceilingRows + 4) continue;
                    bool ok = true;
                    for (int x = start; x < start + len && ok; x++)
                    {
                        if (grid[row * w + x] != RoomGrid.Air) ok = false;
                        if (row - 1 >= 0 && grid[(row - 1) * w + x] == RoomGrid.Stone) ok = false;
                        if (row - 2 >= 0 && grid[(row - 2) * w + x] == RoomGrid.Stone) ok = false;
                        if (row + 1 < h && grid[(row + 1) * w + x] == RoomGrid.Stone) ok = false;
                        foreach (var p in platforms)
                            if (Math.Abs(p.Row - row) <= 1 && x >= p.Start && x <= p.End) { ok = false; break; }
                    }
                    if (!ok) continue;
                    for (int x = start; x < start + len; x++) grid[row * w + x] = RoomGrid.ThinFloor;
                    platforms.Add(new Platform(row, start, start + len - 1, surf));
                    for (int x = Math.Max(0, start - 1); x <= Math.Min(w - 1, start + len); x++) platformCols[x] = true;
                    placed = true;
                }
                if (!placed)
                {
                    if (platforms.Count < gen.MinPlatforms)
                    {
                        failure = $"could not place required platform {platforms.Count + 1} of {gen.MinPlatforms}";
                        return null;
                    }
                    break;
                }
            }
        }

        int effMaxGaps = Math.Clamp(
            gen.MinGaps + (int)Math.Round((gen.MaxGaps - gen.MinGaps) * gen.GeometryDensity, MidpointRounding.AwayFromZero),
            gen.MinGaps, gen.MaxGaps);
        int targetGaps = rng.Range(gen.MinGaps, effMaxGaps);
        int gapCount = 0;
        for (int i = 0; i < targetGaps; i++)
        {
            bool placed = false;
            for (int sample = 0; sample < 48 && !placed; sample++)
            {
                var segments = BuildSegments(ground: true);
                if (segments.Count == 0) break;
                var seg = segments[BiasedIndex(rng, segments.Count, gen.HorizontalBias)];
                int gapWidth = rng.Range(gen.MinGapWidth, gen.MaxGapWidth);
                int segLen = seg.End - seg.Start + 1;
                if (segLen < gapWidth + 2) continue;
                int start = seg.Start + 1 + BiasedIndex(rng, segLen - gapWidth - 1, gen.HorizontalBias);
                bool ok = true;
                for (int x = start; x < start + gapWidth; x++)
                    if (SurfaceAt(x) != seg.Surface || grid[seg.Surface * w + x] != RoomGrid.Stone) { ok = false; break; }
                if (!ok) continue;
                for (int x = start; x < start + gapWidth; x++) grid[seg.Surface * w + x] = RoomGrid.Air;
                for (int x = Math.Max(0, start - 1); x <= Math.Min(w - 1, start + gapWidth); x++) groundTaken[x] = true;
                gapCount++;
                placed = true;
            }
            if (!placed) break;
        }
        if (gapCount < gen.MinGaps)
        {
            failure = $"could not place required floor gap(s): placed {gapCount} of {gen.MinGaps}";
            return null;
        }

        int maxBlocks = (int)Math.Round(gen.SolidDensity * (1.5 + 3.0 * gen.GeometryDensity), MidpointRounding.AwayFromZero);
        int blockTarget = maxBlocks <= 0 ? 0 : rng.Range(1, maxBlocks);
        for (int i = 0; i < blockTarget; i++)
        {
            for (int sample = 0; sample < 48; sample++)
            {
                var segments = BuildSegments(ground: true);
                if (segments.Count == 0) break;
                var seg = segments[BiasedIndex(rng, segments.Count, gen.HorizontalBias)];
                int width = rng.Range(2, 4);
                int height = rng.Range(1, 2);
                int segLen = seg.End - seg.Start + 1;
                if (segLen < width + 2) continue;
                int start = seg.Start + 1 + BiasedIndex(rng, segLen - width - 1, gen.HorizontalBias);
                int top = seg.Surface - height;
                if (top < ceilingRows + 3) continue;
                bool ok = true;
                for (int x = start; x < start + width && ok; x++)
                {
                    if (SurfaceAt(x) != seg.Surface || grid[seg.Surface * w + x] != RoomGrid.Stone) { ok = false; break; }
                    for (int y = top; y < seg.Surface; y++)
                        if (grid[y * w + x] != RoomGrid.Air) { ok = false; break; }
                    if (grid[(top - 1) * w + x] == RoomGrid.Stone || grid[(top - 2) * w + x] == RoomGrid.Stone) ok = false;
                }
                if (!ok) continue;
                for (int x = start; x < start + width; x++)
                    for (int y = top; y < seg.Surface; y++) grid[y * w + x] = RoomGrid.Stone;
                for (int x = Math.Max(0, start - 1); x <= Math.Min(w - 1, start + width); x++) groundTaken[x] = true;
                break;
            }
        }

        return new BuiltProceduralRoom(grid, w, h, westFloor, eastFloor);
    }

    private static double BiasUnit(DeterministicRandom rng, double bias)
    {
        double u = rng.NextDouble();
        if (bias > 0) return 1 - Math.Pow(1 - u, 1 + 2 * bias);
        if (bias < 0) return Math.Pow(u, 1 - 2 * bias);
        return u;
    }

    private static int BiasedIndex(DeterministicRandom rng, int count, double bias)
    {
        if (count <= 1) return 0;
        int index = (int)Math.Floor(BiasUnit(rng, bias) * count);
        return Math.Clamp(index, 0, count - 1);
    }

    private static int BiasedRange(DeterministicRandom rng, int min, int max, double bias)
    {
        if (max <= min) return min;
        return min + BiasedIndex(rng, max - min + 1, bias);
    }
}
