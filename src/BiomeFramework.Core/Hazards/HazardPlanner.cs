using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BiomeFramework;

internal readonly record struct HazardBox(int X, int Y, int W, int H)
{
    public bool Contains(int x, int y) => x >= X && x < X + W && y >= Y && y < Y + H;

    public bool Overlaps(HazardBox other) =>
        X < other.X + other.W && other.X < X + W && Y < other.Y + other.H && other.Y < Y + H;

    public bool SatisfiesSpacing(HazardBox other, int spacing)
    {
        if (Overlaps(other)) return false;
        if (spacing <= 0) return true;
        int gapX = Math.Max(0, Math.Max(other.X - (X + W), X - (other.X + other.W)));
        int gapY = Math.Max(0, Math.Max(other.Y - (Y + H), Y - (other.Y + other.H)));
        return gapX >= spacing || gapY >= spacing;
    }
}

internal sealed record HazardCandidate(HazardType Type, int X, int Y, int Width, HazardSurface Surface);

internal sealed class HazardRoomInfo
{
    public required HashSet<(int X, int Y)> Protected { get; init; }
    public required List<HazardBox> CoreHazards { get; init; }
    public required HashSet<(int X, int Y)> ReachableNodes { get; init; }
}

internal sealed class HazardRuleOutcome
{
    public int Required { get; init; }
    public int Requested { get; init; }
    public int Placed { get; init; }
    public int EligibleCells { get; init; }
    public int RawCandidates { get; init; }
    public bool SpacingBlocked { get; init; }
    public bool OverlapBlocked { get; init; }
    public bool WalkBlocked { get; init; }
    public string? FailureDetail { get; init; }
    public List<ResolvedHazard> Added { get; init; } = [];
}

internal sealed class HazardDeterministicRandom
{
    private ulong state;

    public HazardDeterministicRandom(string seedText)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seedText));
        state = BitConverter.ToUInt64(hash, 0) ^ BitConverter.ToUInt64(hash, 8) ^ BitConverter.ToUInt64(hash, 16);
        if (state == 0) state = 0x9E3779B97F4A7C15UL;
    }

    public ulong NextUInt64()
    {
        ulong z = (state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int NextInt(int maxExclusive)
    {
        if (maxExclusive <= 0) return 0;
        return (int)(NextUInt64() % (ulong)maxExclusive);
    }

    public void Shuffle<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}

internal static class HazardPlanner
{
    public const int MaxHazardsPerRoom = 32;
    public const int MaxHazardRules = 64;
    public const int DoorProtectColumns = 9;

    private static readonly HazardSurface[] SurfaceOrder =
        [HazardSurface.Floor, HazardSurface.Wall, HazardSurface.Ceiling, HazardSurface.Platform, HazardSurface.ThinFloor];

    public static bool IsSupportedType(HazardType type) =>
        type is HazardType.UnstablePF or HazardType.Spikes or HazardType.LightningWall;

    public static string TypeName(HazardType type) => type switch
    {
        HazardType.UnstablePF => nameof(HazardType.UnstablePF),
        HazardType.Spikes => nameof(HazardType.Spikes),
        HazardType.LightningWall => nameof(HazardType.LightningWall),
        _ => $"Unknown({(int)type})",
    };

    public static string MarkerType(HazardType type) => type switch
    {
        HazardType.UnstablePF => "UnstablePF",
        HazardType.Spikes => "Spikes",
        HazardType.LightningWall => "LightningWall",
        _ => "",
    };

    public static HazardSurface SupportedSurfaces(HazardType type) => type switch
    {
        HazardType.UnstablePF => HazardSurface.Floor | HazardSurface.Platform | HazardSurface.ThinFloor,
        HazardType.Spikes => HazardSurface.Floor,
        HazardType.LightningWall => HazardSurface.Floor,
        _ => HazardSurface.None,
    };

    public static int DefaultMaxWidth(HazardType type) => type == HazardType.LightningWall ? 1 : 4;

    public static int EffectiveMinWidth(HazardRule rule) => rule.MinWidth ?? 1;

    public static int EffectiveMaxWidth(HazardRule rule) => rule.MaxWidth ?? DefaultMaxWidth(rule.Type);

    public static bool HasUnknownSurfaceBits(HazardSurface surface) =>
        (((int)surface) & ~((int)HazardSurface.All)) != 0;

    public static bool IsSingleSurface(HazardSurface surface) =>
        surface != HazardSurface.None && (((int)surface) & (((int)surface) - 1)) == 0 && !HasUnknownSurfaceBits(surface);

    public static bool ExplicitSurfaceAllowed(HazardType type, HazardSurface surface) =>
        IsSupportedType(type) && IsSingleSurface(surface) &&
        (((int)surface) & ~((int)SupportedSurfaces(type))) == 0;

    public static bool RuleSurfacesAllowed(HazardType type, HazardSurface surfaces) =>
        IsSupportedType(type) && surfaces != HazardSurface.None && !HasUnknownSurfaceBits(surfaces) &&
        (((int)surfaces) & ~((int)SupportedSurfaces(type))) == 0;

    public static string SurfaceText(HazardSurface surfaces)
    {
        if (surfaces == HazardSurface.None) return "None";
        var names = new List<string>();
        foreach (var flag in SurfaceOrder)
            if ((surfaces & flag) != 0) names.Add(flag.ToString());
        int unknown = ((int)surfaces) & ~((int)HazardSurface.All);
        if (unknown != 0) names.Add("Unknown(" + unknown + ")");
        return names.Count == 0 ? "None" : string.Join("|", names);
    }

    public static HazardSurface RuleSurfaceLabel(HazardSurface surfaces)
    {
        foreach (var flag in new[] { HazardSurface.Floor, HazardSurface.Platform, HazardSurface.ThinFloor })
            if ((surfaces & flag) != 0) return flag;
        return HazardSurface.None;
    }

    public static HazardBox FootprintBox(HazardType type, int x, int y, int width) =>
        new(x, y, width, type == HazardType.UnstablePF ? 2 : 1);

    public static ResolvedMarker MakeMarker(HazardType type, int x, int y, int width) => new()
    {
        Type = MarkerType(type),
        X = x,
        Y = y,
        W = width,
        H = 1,
        Properties = new Dictionary<string, string>(StringComparer.Ordinal),
    };

    public static bool FootprintEligible(HazardType type, ResolvedRoom room, int x, int y, int width, int height, out string reason)
    {
        reason = "";
        int rw = room.Width, rh = room.Height;
        if (width < 1 || height < 1 || x < 0 || y < 0 || (long)x + width > rw || (long)y + height > rh)
        {
            reason = $"footprint ({x},{y}) {width}x{height} is outside the {rw}x{rh} room";
            return false;
        }
        int Cell(int cx, int cy) => room.Collision[cy * rw + cx];
        switch (type)
        {
            case HazardType.UnstablePF:
                if (height != 1)
                {
                    reason = "UnstablePF marker must be 1 cell high; its width spans the plank row below it";
                    return false;
                }
                if (y + 1 >= rh)
                {
                    reason = "UnstablePF marker has no plank row below it";
                    return false;
                }
                for (int xx = x; xx < x + width; xx++)
                {
                    if (Cell(xx, y) != 0)
                    {
                        reason = $"UnstablePF marker cell ({xx},{y}) must be open air";
                        return false;
                    }
                    if (Cell(xx, y + 1) != 0)
                    {
                        reason = $"UnstablePF plank cell ({xx},{y + 1}) must be air in the collision grid";
                        return false;
                    }
                }
                return true;

            case HazardType.Spikes:
                if (height != 1)
                {
                    reason = "Spikes floor strip must be 1 cell high";
                    return false;
                }
                if (y + 1 >= rh)
                {
                    reason = "Spikes marker has no floor below it";
                    return false;
                }
                for (int xx = x; xx < x + width; xx++)
                {
                    if (Cell(xx, y) != 0)
                    {
                        reason = $"Spikes marker cell ({xx},{y}) must be open air";
                        return false;
                    }
                    if (Cell(xx, y + 1) != 1)
                    {
                        reason = $"Spikes marker cell ({xx},{y + 1}) needs solid stone floor directly below";
                        return false;
                    }
                }
                return true;

            case HazardType.LightningWall:
                if (width != 1 || height != 1)
                {
                    reason = "LightningWall marker must be 1 x 1 cells";
                    return false;
                }
                if (y + 1 >= rh)
                {
                    reason = "LightningWall marker has no floor below it";
                    return false;
                }
                if (Cell(x, y) != 0)
                {
                    reason = $"LightningWall marker cell ({x},{y}) must be open air";
                    return false;
                }
                if (Cell(x, y + 1) != 1)
                {
                    reason = $"LightningWall marker cell ({x},{y + 1}) needs solid stone floor directly below";
                    return false;
                }
                return true;

            default:
                reason = $"unsupported hazard type '{type}'";
                return false;
        }
    }

    public static bool ValidRegion(HazardRegion? region, ResolvedRoom? room, out string reason)
    {
        reason = "";
        if (region is null)
        {
            reason = "region is null";
            return false;
        }
        if (region.Width < 1 || region.Height < 1)
        {
            reason = $"region ({region.X},{region.Y}) {region.Width}x{region.Height} must have positive width and height";
            return false;
        }
        if (region.X < 0 || region.Y < 0)
        {
            reason = $"region ({region.X},{region.Y}) has negative coordinates";
            return false;
        }
        if (room is not null && ((long)region.X + region.Width > room.Width || (long)region.Y + region.Height > room.Height))
        {
            reason = $"region ({region.X},{region.Y}) {region.Width}x{region.Height} is outside room '{room.Name}' ({room.Width}x{room.Height})";
            return false;
        }
        return true;
    }

    public static bool RegionInside(HazardRegion inner, HazardRegion outer) =>
        inner.X >= outer.X && inner.Y >= outer.Y &&
        (long)inner.X + inner.Width <= (long)outer.X + outer.Width &&
        (long)inner.Y + inner.Height <= (long)outer.Y + outer.Height;

    public static string RuleSignature(HazardRule rule, int effectiveMinWidth, int effectiveMaxWidth)
    {
        static string RegionText(HazardRegion? region) =>
            region is null ? "-" : $"{region.X},{region.Y},{region.Width},{region.Height}";
        string regions = rule.Regions is null ? "-" : string.Join(";", rule.Regions.Select(RegionText));
        string density = rule.Density is { } d ? d.ToString("R", CultureInfo.InvariantCulture) : "-";
        return string.Join("|",
            rule.Room, (int)rule.Type, (int)rule.Surfaces, rule.MinCount, rule.MaxCount, density,
            rule.MinSpacing, rule.Mandatory, effectiveMinWidth, effectiveMaxWidth, RegionText(rule.Bounds), regions);
    }

    public static HazardRoomInfo BuildRoomInfo(ResolvedRoom room)
    {
        int w = room.Width, h = room.Height;
        var protectedCells = new HashSet<(int X, int Y)>();
        var coreHazards = new List<HazardBox>();

        void AddRect(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(w - 1, x1);
            y1 = Math.Min(h - 1, y1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    protectedCells.Add((x, y));
        }

        AddRect(0, 0, DoorProtectColumns - 1, h - 1);
        AddRect(w - DoorProtectColumns, 0, w - 1, h - 1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (room.Link[y * w + x] != 0) protectedCells.Add((x, y));

        foreach (var marker in room.Markers)
        {
            switch (marker.Type)
            {
                case "Examinable":
                case "MultiPressurePlate":
                    AddRect(marker.X - 1, marker.Y - 1, marker.X + marker.W, marker.Y + marker.H);
                    break;
                case "Elevator":
                {
                    int top = marker.Y + 1;
                    int bottom = marker.Y + marker.H;
                    AddRect(marker.X - 1, Math.Min(marker.Y, top - 5), marker.X + marker.W, bottom);
                    break;
                }
                case "UnstablePF":
                    AddRect(marker.X, marker.Y, marker.X + marker.W - 1, marker.Y + 1);
                    coreHazards.Add(FootprintBox(HazardType.UnstablePF, marker.X, marker.Y, marker.W));
                    break;
                default:
                    AddRect(marker.X, marker.Y, marker.X + marker.W - 1, marker.Y + marker.H - 1);
                    break;
            }
        }

        for (int x = 0; x < w; x++)
        {
            int y = 0;
            while (y < h)
            {
                if (room.Collision[y * w + x] != 3) { y++; continue; }
                int top = y;
                while (y < h && room.Collision[y * w + x] == 3) y++;
                int bottom = y - 1;
                AddRect(x - 1, top - 1, x + 1, bottom + 1);
            }
        }

        var visited = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int v = room.Collision[y * w + x];
                if (v is not (6 or 7) || visited[y * w + x]) continue;
                int d = v == 6 ? 1 : -1;
                int py = y + 1, px = x - d;
                if (py < h && px >= 0 && px < w && room.Collision[py * w + px] == v) continue;
                int cx = x, cy = y, n = 0;
                while (cx >= 0 && cx < w && cy >= 0 && cy < h && room.Collision[cy * w + cx] == v)
                {
                    visited[cy * w + cx] = true;
                    n++;
                    cx += d;
                    cy -= 1;
                }
                if (n == 0) continue;
                int headX = x + d * (n - 1);
                int headY = y - (n - 1);
                int floor = y + 1;
                int minX = Math.Min(x, headX), maxX = Math.Max(x, headX);
                AddRect(minX - 2, headY - 1, maxX + 2, floor + 1);
            }
        }

        var existingPlanks = room.Markers.Where(m => m.Type == "UnstablePF").ToList();
        var easy = RoomRules.RoomWalk.Build(w, h, room.Collision, planks: true, existingPlanks, BuildPlateCalls(room));
        var doorW = (X: 4, Y: room.West);
        var reachable = easy.Nodes.Contains(doorW) ? easy.Reach(doorW) : [];

        return new HazardRoomInfo
        {
            Protected = protectedCells,
            CoreHazards = coreHazards,
            ReachableNodes = reachable,
        };
    }

    public static bool OverlapsProtected(HazardRoomInfo info, HazardBox box, out (int X, int Y) hit)
    {
        for (int y = box.Y; y < box.Y + box.H; y++)
        {
            for (int x = box.X; x < box.X + box.W; x++)
            {
                if (info.Protected.Contains((x, y)))
                {
                    hit = (x, y);
                    return true;
                }
            }
        }
        hit = default;
        return false;
    }

    public static bool PlankDeltaSafe(ResolvedRoom room, ResolvedMarker candidate, out string reason)
    {
        reason = "";
        var existingPlanks = room.Markers.Where(m => m.Type == "UnstablePF").ToList();
        var withPlanks = new List<ResolvedMarker>(existingPlanks) { candidate };
        var plateCalls = BuildPlateCalls(room);
        int w = room.Width, h = room.Height;
        var noPlanks = RoomRules.RoomWalk.Build(w, h, room.Collision, planks: false, existingPlanks, plateCalls);
        var easyBase = RoomRules.RoomWalk.Build(w, h, room.Collision, planks: true, existingPlanks, plateCalls);
        var easyWith = RoomRules.RoomWalk.Build(w, h, room.Collision, planks: true, withPlanks, plateCalls);
        var doorW = (X: 4, Y: room.West);
        var doorE = (X: w - 5, Y: room.East);

        if (!noPlanks.Nodes.Contains(doorW) || !noPlanks.Nodes.Contains(doorE))
        {
            reason = "door standing cells are missing";
            return false;
        }
        if (!noPlanks.Reach(doorW).Contains(doorE))
        {
            reason = "doors are not connected without breakable planks";
            return false;
        }
        if (!easyWith.Nodes.Contains(doorW) || !easyWith.Nodes.Contains(doorE))
        {
            reason = "door standing cells are missing with the plank present";
            return false;
        }
        var forward = easyWith.Reach(doorW);
        if (!forward.Contains(doorE))
        {
            reason = "the east door cannot be reached from the west door with the plank present";
            return false;
        }
        var homeW = easyWith.ReachReverse(doorW);
        var homeE = easyWith.ReachReverse(doorE);
        foreach (var node in easyWith.Nodes)
        {
            if (easyBase.Nodes.Contains(node)) continue;
            if (!forward.Contains(node))
            {
                reason = $"new plank standing cell ({node.X},{node.Y}) cannot be reached from the west door";
                return false;
            }
            if (!homeW.Contains(node) || !homeE.Contains(node))
            {
                reason = $"new plank standing cell ({node.X},{node.Y}) cannot return to a door";
                return false;
            }
        }
        foreach (var marker in room.Markers.Where(m => m.Type is "Examinable" or "MultiPressurePlate"))
        {
            var node = (marker.X, marker.Y + 1);
            if (!forward.Contains(node))
            {
                reason = $"{marker.Type} marker at ({marker.X},{marker.Y}) is no longer reachable with the plank present";
                return false;
            }
        }
        return true;
    }

    private static List<(int X, int FloorRow, int X0, int X1, int Top, int Bottom)> BuildPlateCalls(ResolvedRoom room)
    {
        var result = new List<(int X, int FloorRow, int X0, int X1, int Top, int Bottom)>();
        var lifts = room.Markers.Where(m => m.Type == "Elevator").ToList();
        if (lifts.Count == 0) return result;
        foreach (var plate in room.Markers.Where(m => m.Type == "MultiPressurePlate"))
        {
            double Far(ResolvedMarker q, int y) => Math.Abs(plate.X - q.X - 2) + Math.Abs(plate.Y - y + 1) * 0.05;
            double Score(ResolvedMarker q) => Math.Max(Far(q, q.Y + 1), Far(q, q.Y + q.H));
            var best = lifts[0];
            foreach (var q in lifts.Skip(1))
                if (Score(q) < Score(best)) best = q;
            bool ambiguous = lifts.Any(q => q != best && !(Score(best) < Math.Min(Far(q, q.Y + 1), Far(q, q.Y + q.H))));
            if (ambiguous) continue;
            result.Add((plate.X, plate.Y + 1, best.X, best.X + best.W - 1, best.Y + 1, best.Y + best.H));
        }
        return result;
    }

    public static HazardRuleOutcome PlaceRule(
        string biomeId,
        int ruleIndex,
        ResolvedRoom room,
        HazardRoomInfo info,
        List<HazardBox> occupied,
        HazardRule rule,
        int minWidth,
        int maxWidth,
        int remainingCapacity)
    {
        HazardType type = rule.Type;
        int minRequired = rule.Mandatory ? Math.Max(1, rule.MinCount) : rule.MinCount;
        var rawCandidates = GenerateCandidates(room, info, occupied, rule, type, minWidth, maxWidth);
        var eligibleCells = new HashSet<(int X, int Y)>();
        foreach (var candidate in rawCandidates)
            for (int x = candidate.X; x < candidate.X + candidate.Width; x++)
                eligibleCells.Add((x, candidate.Y));
        int eligibleCount = eligibleCells.Count;
        int target = rule.Density is { } density
            ? (int)Math.Round(density * eligibleCount / 100.0, MidpointRounding.AwayFromZero)
            : rule.MaxCount;
        target = Math.Clamp(target, minRequired, rule.MaxCount);

        var ordered = new List<HazardCandidate>(rawCandidates);
        new HazardDeterministicRandom($"bf-hazards/1|{biomeId}|{room.Name}|{ruleIndex}").Shuffle(ordered);
        var added = new List<ResolvedHazard>();
        bool spacingBlocked = false, overlapBlocked = false, walkBlocked = false;
        string? lastWalkReason = null;

        foreach (var candidate in ordered)
        {
            if (added.Count >= target) break;
            if (added.Count >= remainingCapacity) break;
            var box = FootprintBox(type, candidate.X, candidate.Y, candidate.Width);
            bool overlaps = false, spacingOk = true;
            foreach (var other in occupied)
            {
                if (box.Overlaps(other)) { overlaps = true; break; }
                if (rule.MinSpacing > 0 && !box.SatisfiesSpacing(other, rule.MinSpacing)) spacingOk = false;
            }
            if (overlaps) { overlapBlocked = true; continue; }
            if (!spacingOk) { spacingBlocked = true; continue; }

            var marker = MakeMarker(type, candidate.X, candidate.Y, candidate.Width);
            if (type == HazardType.UnstablePF && !PlankDeltaSafe(room, marker, out string walkReason))
            {
                walkBlocked = true;
                lastWalkReason = walkReason;
                continue;
            }
            room.Markers = [.. room.Markers, marker];
            occupied.Add(box);
            added.Add(new ResolvedHazard
            {
                Room = room.Name,
                RoomId = room.Id,
                Type = type,
                MarkerType = MarkerType(type),
                X = candidate.X,
                Y = candidate.Y,
                Width = candidate.Width,
                Height = 1,
                Surface = candidate.Surface,
                Source = "rule",
                RuleIndex = ruleIndex,
            });
        }

        return new HazardRuleOutcome
        {
            Required = minRequired,
            Requested = target,
            Placed = added.Count,
            EligibleCells = eligibleCount,
            RawCandidates = rawCandidates.Count,
            SpacingBlocked = spacingBlocked,
            OverlapBlocked = overlapBlocked,
            WalkBlocked = walkBlocked,
            FailureDetail = lastWalkReason,
            Added = added,
        };
    }

    private static List<HazardCandidate> GenerateCandidates(
        ResolvedRoom room,
        HazardRoomInfo info,
        List<HazardBox> occupied,
        HazardRule rule,
        HazardType type,
        int minWidth,
        int maxWidth)
    {
        var list = new List<HazardCandidate>();
        int w = room.Width, h = room.Height;
        var surface = RuleSurfaceLabel(rule.Surfaces);

        bool CellBlocked(int x, int y)
        {
            if (info.Protected.Contains((x, y))) return true;
            foreach (var box in occupied)
                if (box.Contains(x, y)) return true;
            return false;
        }

        bool InRuleArea(HazardBox box)
        {
            bool Inside(HazardRegion region) =>
                box.X >= region.X && box.Y >= region.Y &&
                box.X + box.W <= region.X + region.Width &&
                box.Y + box.H <= region.Y + region.Height;
            if (rule.Bounds is { } bounds && !Inside(bounds)) return false;
            if (rule.Regions is { Count: > 0 } regions && !regions.Any(Inside)) return false;
            return true;
        }

        void AddRunCandidates(int start, int end, int markerY, int minW, int maxW)
        {
            int length = end - start + 1;
            if (length < minW) return;
            if (length <= maxW)
            {
                var candidate = new HazardCandidate(type, start, markerY, length, surface);
                if (InRuleArea(FootprintBox(type, candidate.X, candidate.Y, candidate.Width))) list.Add(candidate);
                return;
            }
            for (int x = start; x + maxW - 1 <= end; x++)
            {
                var candidate = new HazardCandidate(type, x, markerY, maxW, surface);
                if (InRuleArea(FootprintBox(type, candidate.X, candidate.Y, candidate.Width))) list.Add(candidate);
            }
        }

        switch (type)
        {
            case HazardType.UnstablePF:
                for (int plankRow = 1; plankRow < h; plankRow++)
                {
                    int markerY = plankRow - 1;
                    bool EligibleCell(int cx) =>
                        room.Collision[markerY * w + cx] == 0 &&
                        room.Collision[plankRow * w + cx] == 0 &&
                        !CellBlocked(cx, markerY) && !CellBlocked(cx, plankRow);
                    int x = 0;
                    while (x < w)
                    {
                        if (!EligibleCell(x)) { x++; continue; }
                        int start = x;
                        while (x < w && EligibleCell(x)) x++;
                        int end = x - 1;
                        int left = start - 1, right = end + 1;
                        bool leftSupport = left >= 0 && room.Collision[plankRow * w + left] is 1 or 2;
                        bool rightSupport = right < w && room.Collision[plankRow * w + right] is 1 or 2;
                        if (!leftSupport || !rightSupport) continue;
                        AddRunCandidates(start, end, markerY, minWidth, maxWidth);
                    }
                }
                break;

            case HazardType.Spikes:
            case HazardType.LightningWall:
                for (int y = 0; y < h - 1; y++)
                {
                    bool EligibleCell(int cx) =>
                        room.Collision[y * w + cx] == 0 &&
                        room.Collision[(y + 1) * w + cx] == 1 &&
                        info.ReachableNodes.Contains((cx, y + 1)) &&
                        !CellBlocked(cx, y) && !CellBlocked(cx, y + 1);
                    int x = 0;
                    while (x < w)
                    {
                        if (!EligibleCell(x)) { x++; continue; }
                        int start = x;
                        while (x < w && EligibleCell(x)) x++;
                        int end = x - 1;
                        if (type == HazardType.LightningWall)
                        {
                            for (int cx = start; cx <= end; cx++)
                            {
                                var candidate = new HazardCandidate(type, cx, y, 1, surface);
                                if (InRuleArea(FootprintBox(type, candidate.X, candidate.Y, 1))) list.Add(candidate);
                            }
                        }
                        else
                        {
                            AddRunCandidates(start, end, y, minWidth, maxWidth);
                        }
                    }
                }
                break;
        }

        list.Sort((a, b) =>
        {
            int c = a.Y.CompareTo(b.Y);
            if (c != 0) return c;
            c = a.X.CompareTo(b.X);
            if (c != 0) return c;
            return a.Width.CompareTo(b.Width);
        });
        return list;
    }
}
