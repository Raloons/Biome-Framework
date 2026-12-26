using BiomeFramework.Rooms;

namespace BiomeFramework;

internal static class RoomRules
{
    private sealed record LiftInfo(int X0, int X1, int Top, int Bottom, ResolvedMarker Marker);
    private sealed record PlateCall(int X, int Y, int FloorRow, LiftInfo Lift, ResolvedMarker Marker);
    private sealed record StairFlight(int Foot, int Head, int N, int HeadY, int Floor, int MarkerX, int MarkerY);

    private static readonly string[] SupportedMarkers = ["Examinable", "Elevator", "MultiPressurePlate", "UnstablePF", "InvisibleSlopes"];

    public static ResolvedMarker[] Analyze(
        string roomName,
        string path,
        int w, int h, int west, int east,
        int[] grid, int[] link,
        RoomMarker[] rawMarkers,
        Dictionary<string, BiomeText> texts,
        HashSet<string> usedTextIds,
        bool allowUnreachablePlatforms,
        ValidationReport report,
        bool validateWalk = true)
    {
        void Error(string code, string message) => report.Error(code, path, $"Room '{roomName}': {message}");

        var markers = new List<ResolvedMarker>();
        var plans = new List<(ResolvedMarker Marker, string Type)>();
        var plates = new List<ResolvedMarker>();
        var elevators = new List<ResolvedMarker>();
        var planks = new List<ResolvedMarker>();
        var explicitInvisible = new List<ResolvedMarker>();

        foreach (var raw in rawMarkers ?? [])
        {
            string type = raw.Type ?? "";
            var props = raw.Properties ?? new Dictionary<string, string>(StringComparer.Ordinal);
            int x = raw.X, y = raw.Y, mw = raw.W, mh = raw.H;
            if (!SupportedMarkers.Contains(type))
            {
                Error(ValidationCodes.RoomMarkerUnsupported, $"marker type '{type}' at ({x},{y}) is not supported in BF-M002 (supported: {string.Join(", ", SupportedMarkers)}).");
                continue;
            }
            if (mw < 1 || mh < 1 || x < 0 || y < 0 || x + mw > w || y + mh > h)
            {
                Error(ValidationCodes.RoomMarkerBounds, $"{type} marker at ({x},{y}) size {mw} x {mh} is outside the {w} x {h} room.");
                continue;
            }
            if (type != "InvisibleSlopes")
            {
                bool stone = false;
                for (int yy = y; yy < y + mh && !stone; yy++)
                    for (int xx = x; xx < x + mw; xx++)
                        if (grid[yy * w + xx] == 1) { stone = true; Error(ValidationCodes.RoomMarkerInStone, $"{type} marker at ({x},{y}) covers stone cell ({xx},{yy})."); break; }
                if (stone) continue;
            }

            switch (type)
            {
                case "Examinable":
                    if (mw != 1 || mh != 1)
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"Examinable marker at ({x},{y}) must be 1 x 1 cells.");
                        continue;
                    }
                    bool propsOk = true;
                    foreach (var key in props.Keys)
                        if (key is not ("customId" or "xr" or "yr"))
                        {
                            Error(ValidationCodes.RoomMarkerInvalid, $"Examinable marker at ({x},{y}) has unknown property '{key}' (allowed: customId, xr, yr).");
                            propsOk = false;
                        }
                    if (!props.TryGetValue("customId", out string? customId) || string.IsNullOrWhiteSpace(customId))
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"Examinable marker at ({x},{y}) needs a customId property.");
                        propsOk = false;
                    }
                    string xr = props.GetValueOrDefault("xr", "0.5");
                    string yr = props.GetValueOrDefault("yr", "0");
                    if (!double.TryParse(xr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ||
                        !double.TryParse(yr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"Examinable marker at ({x},{y}) xr/yr must be numbers.");
                        propsOk = false;
                    }
                    if (!propsOk || string.IsNullOrWhiteSpace(customId)) continue;
                    usedTextIds.Add(customId);
                    if (!texts.ContainsKey(customId))
                        Error(ValidationCodes.RoomMarkerTextMissing, $"Examinable marker at ({x},{y}) customId '{customId}' has no matching text; call AddText(\"{customId}\", ...).");
                    if (grid[y * w + x] != 0)
                    {
                        Error(ValidationCodes.RoomMarkerInStone, $"Examinable marker at ({x},{y}) must be in open air.");
                        continue;
                    }
                    if (y + 1 >= h || grid[(y + 1) * w + x] != 1)
                    {
                        Error(ValidationCodes.RoomMarkerNeedsFloor, $"Examinable marker at ({x},{y}) needs a stone floor directly below it.");
                        continue;
                    }
                    markers.Add(new ResolvedMarker
                    {
                        Type = type, X = x, Y = y, W = 1, H = 1,
                        Properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["customId"] = customId, ["xr"] = xr, ["yr"] = yr },
                    });
                    break;

                case "MultiPressurePlate":
                    if (mw != 1 || mh != 1)
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"MultiPressurePlate marker at ({x},{y}) must be 1 x 1 cells.");
                        continue;
                    }
                    if (props.Count > 0)
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"MultiPressurePlate marker at ({x},{y}) does not accept properties.");
                        continue;
                    }
                    if (grid[y * w + x] != 0)
                    {
                        Error(ValidationCodes.RoomMarkerInStone, $"MultiPressurePlate marker at ({x},{y}) must be in open air above its floor.");
                        continue;
                    }
                    if (y + 1 >= h || grid[(y + 1) * w + x] != 1)
                    {
                        Error(ValidationCodes.RoomMarkerNeedsFloor, $"MultiPressurePlate marker at ({x},{y}) needs a stone floor directly below it.");
                        continue;
                    }
                    var plate = new ResolvedMarker { Type = type, X = x, Y = y, W = 1, H = 1, Properties = new Dictionary<string, string>(StringComparer.Ordinal) };
                    plates.Add(plate);
                    markers.Add(plate);
                    break;

                case "Elevator":
                {
                    if (mh < 2)
                    {
                        Error(ValidationCodes.RoomLiftInvalid, $"Elevator marker at ({x},{y}) must span at least two cells vertically (top floor above bottom floor).");
                        continue;
                    }
                    bool ok = true;
                    foreach (var key in props.Keys)
                        if (key != "customId")
                        {
                            Error(ValidationCodes.RoomMarkerInvalid, $"Elevator marker at ({x},{y}) has unknown property '{key}' (allowed: customId only).");
                            ok = false;
                        }
                    string? custom = props.GetValueOrDefault("customId");
                    if (custom is not null && custom != "top")
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"Elevator marker at ({x},{y}) customId must be 'top' when present (got '{custom}').");
                        ok = false;
                    }
                    if (!ok) continue;
                    var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (custom == "top") normalized["customId"] = "top";
                    var elevator = new ResolvedMarker { Type = type, X = x, Y = y, W = mw, H = mh, Properties = normalized };
                    elevators.Add(elevator);
                    markers.Add(elevator);
                    break;
                }

                case "UnstablePF":
                    if (mh != 1)
                    {
                        Error(ValidationCodes.RoomPlankInvalid, $"UnstablePF marker at ({x},{y}) must be 1 cell high (its width spans the plank row below it).");
                        continue;
                    }
                    if (props.Count > 0)
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"UnstablePF marker at ({x},{y}) does not accept properties.");
                        continue;
                    }
                    if (y + 1 >= h)
                    {
                        Error(ValidationCodes.RoomPlankInvalid, $"UnstablePF marker at ({x},{y}) has no plank row below it.");
                        continue;
                    }
                    bool planksClear = true;
                    for (int xx = x; xx < x + mw; xx++)
                        if (grid[(y + 1) * w + xx] != 0)
                        {
                            Error(ValidationCodes.RoomPlankInvalid, $"UnstablePF plank cell ({xx},{y + 1}) must be air in the collision grid (the game adds the breakable plank from the marker).");
                            planksClear = false;
                            break;
                        }
                    if (!planksClear) continue;
                    var plank = new ResolvedMarker { Type = type, X = x, Y = y, W = mw, H = 1, Properties = new Dictionary<string, string>(StringComparer.Ordinal) };
                    planks.Add(plank);
                    markers.Add(plank);
                    break;

                case "InvisibleSlopes":
                    if (props.Count > 0)
                    {
                        Error(ValidationCodes.RoomMarkerInvalid, $"InvisibleSlopes marker at ({x},{y}) does not accept properties.");
                        continue;
                    }
                    var invisible = new ResolvedMarker { Type = type, X = x, Y = y, W = mw, H = mh, Properties = new Dictionary<string, string>(StringComparer.Ordinal) };
                    explicitInvisible.Add(invisible);
                    markers.Add(invisible);
                    break;
            }
        }

        var visitedStairs = new bool[w * h];
        var flights = new List<StairFlight>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int v = grid[y * w + x];
                if (v is not (6 or 7) || visitedStairs[y * w + x]) continue;
                int d = v == 6 ? 1 : -1;
                int py = y + 1, px = x - d;
                if (py < h && px >= 0 && px < w && grid[py * w + px] == v) continue;
                int cx = x, cy = y, n = 0;
                while (cx >= 0 && cx < w && cy >= 0 && cy < h && grid[cy * w + cx] == v)
                {
                    visitedStairs[cy * w + cx] = true;
                    n++;
                    cx += d;
                    cy -= 1;
                }
                int headX = x + d * (n - 1), headY = y - (n - 1);
                flights.Add(new StairFlight(x, headX, n, headY, y + 1, Math.Min(x, headX), headY));
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (grid[y * w + x] is 6 or 7 && !visitedStairs[y * w + x])
                    Error(ValidationCodes.RoomStairInvalid, $"stair cell at ({x},{y}) is not part of a valid up-right or up-left flight.");

        var lifts = new List<LiftInfo>();
        foreach (var elevator in elevators)
        {
            int x0 = elevator.X, x1 = elevator.X + elevator.W - 1, top = elevator.Y + 1, bottom = elevator.Y + elevator.H;
            if (top < 5 || bottom >= h || bottom <= top)
            {
                Error(ValidationCodes.RoomLiftInvalid, $"Elevator marker at ({elevator.X},{elevator.Y}) needs top floor row >= 5, bottom row < {h}, and bottom > top (got top {top}, bottom {bottom}).");
                continue;
            }
            bool shaftClear = true;
            for (int yy = top - 5; yy < bottom && shaftClear; yy++)
                for (int xx = x0; xx <= x1; xx++)
                    if (grid[yy * w + xx] != 0)
                    {
                        Error(ValidationCodes.RoomLiftInvalid, $"lift shaft at columns {x0}..{x1} is blocked at ({xx},{yy}); cells from row {top - 5} to {bottom - 1} must be air.");
                        shaftClear = false;
                        break;
                    }
            bool pit = true;
            for (int xx = x0; xx <= x1; xx++)
                if (grid[bottom * w + xx] != 1) { pit = false; break; }
            if (!pit) Error(ValidationCodes.RoomLiftInvalid, $"lift shaft at columns {x0}..{x1} needs a stone pit floor across row {bottom}.");
            for (int xx = x0; xx <= x1; xx++)
            {
                bool held = false;
                for (int yy = 0; yy <= top - 5; yy++)
                    if (grid[yy * w + xx] == 1) { held = true; break; }
                if (!held)
                {
                    Error(ValidationCodes.RoomLiftInvalid, $"nothing holds the chains above lift column {xx}: add stone in rows 0..{top - 5}.");
                    break;
                }
            }
            bool topLanding = false;
            foreach (int sx in new[] { x0 - 1, x1 + 1 })
                if (sx >= 0 && sx < w && grid[top * w + sx] == 1 && grid[(top - 1) * w + sx] == 0 && grid[(top - 2) * w + sx] == 0) topLanding = true;
            if (!topLanding) Error(ValidationCodes.RoomLiftInvalid, $"lift at columns {x0}..{x1} needs a landing (stone floor with 2 cells of clear air above) on row {top} beside the shaft.");
            bool bottomAccess = false;
            foreach (int sx in new[] { x0 - 1, x1 + 1 })
                if (sx >= 0 && sx < w && grid[(bottom - 1) * w + sx] == 0 && grid[(bottom - 2) * w + sx] == 0) bottomAccess = true;
            if (!bottomAccess) Error(ValidationCodes.RoomLiftInvalid, $"lift at columns {x0}..{x1} has no way to reach it at row {bottom} (need 2 cells of clear air above the floor beside the shaft).");
            lifts.Add(new LiftInfo(x0, x1, top, bottom, elevator));
        }
        for (int i = 0; i < lifts.Count; i++)
            for (int j = i + 1; j < lifts.Count; j++)
                if (lifts[i].X0 <= lifts[j].X1 && lifts[j].X0 <= lifts[i].X1 && lifts[i].Bottom >= lifts[j].Top && lifts[j].Bottom >= lifts[i].Top)
                    Error(ValidationCodes.RoomLiftInvalid, $"lift shafts at columns {lifts[i].X0}..{lifts[i].X1} and {lifts[j].X0}..{lifts[j].X1} overlap.");
        foreach (var lift in lifts)
            for (int yy = lift.Top - 5; yy < lift.Bottom; yy++)
                for (int xx = lift.X0; xx <= lift.X1; xx++)
                    foreach (var m in markers)
                        if (m.Type is "Examinable" or "MultiPressurePlate" or "UnstablePF" or "InvisibleSlopes" &&
                            xx >= m.X && xx < m.X + m.W && yy >= m.Y && yy < m.Y + m.H)
                        {
                            Error(ValidationCodes.RoomLiftInvalid, $"a {m.Type} marker at ({m.X},{m.Y}) lies inside the lift shaft at columns {lift.X0}..{lift.X1}.");
                            goto markerOverlapDone;
                        }
        markerOverlapDone:

        foreach (var flight in flights)
        {
            int d = flight.Head >= flight.Foot ? 1 : -1;
            string where = $"stairs from ({flight.Foot},{flight.Floor - 1}) to ({flight.Head},{flight.HeadY})";
            for (int i = 0; i < flight.N; i++)
            {
                int x = flight.Foot + d * i, y = flight.Floor - 1 - i;
                int expect = d > 0 ? 6 : 7;
                if (grid[y * w + x] != expect)
                    Error(ValidationCodes.RoomStairInvalid, $"{where}: cell ({x},{y}) is not part of a continuous slope.");
                if (grid[(y + 1) * w + x] != 1)
                    Error(ValidationCodes.RoomStairInvalid, $"{where}: stair cell ({x},{y}) has no stone directly below it.");
                for (int yy = Math.Max(0, y - 4); yy < y; yy++)
                    if (grid[yy * w + x] == 1)
                    {
                        Error(ValidationCodes.RoomStairInvalid, $"{where}: low ceiling at ({x},{yy}) (need 4 clear rows above every stair cell).");
                        break;
                    }
                if (link[y * w + x] != 0)
                    Error(ValidationCodes.RoomStairInvalid, $"{where}: stair cell ({x},{y}) lies in a door zone.");
                foreach (var m in markers)
                    if (m.Type != "InvisibleSlopes" && x >= m.X && x < m.X + m.W && y >= m.Y && y < m.Y + m.H)
                        Error(ValidationCodes.RoomStairInvalid, $"{where}: a {m.Type} marker at ({m.X},{m.Y}) stands on the stairs.");
                foreach (var lift in lifts)
                    if (x >= lift.X0 - 1 && x <= lift.X1 + 1 && y >= lift.Top - 5 && y < lift.Bottom)
                        Error(ValidationCodes.RoomStairInvalid, $"{where}: stair cell ({x},{y}) is in the way of the lift shaft at columns {lift.X0}..{lift.X1}.");
            }
            int topRow = flight.Floor - flight.N;
            foreach (var (lx, ly) in new[] { (flight.Foot - d, flight.Floor), (flight.Foot - 2 * d, flight.Floor), (flight.Head + d, topRow), (flight.Head + 2 * d, topRow) })
            {
                if (lx < 0 || lx >= w || ly < 0 || ly >= h || grid[ly * w + lx] != 1)
                    Error(ValidationCodes.RoomStairInvalid, $"{where}: needs a stone landing at ({lx},{ly}).");
                else if (ly - 1 >= 0 && grid[(ly - 1) * w + lx] is 1 or 6 or 7)
                    Error(ValidationCodes.RoomStairInvalid, $"{where}: landing at ({lx},{ly}) needs clear air above it.");
            }
        }
        var matchedInvisible = new HashSet<ResolvedMarker>();
        foreach (var flight in flights)
        {
            var matching = explicitInvisible.FirstOrDefault(m => m.X == flight.MarkerX && m.Y == flight.MarkerY && m.W == flight.N && m.H == flight.N);
            if (matching is not null) { matchedInvisible.Add(matching); continue; }
            markers.Add(new ResolvedMarker
            {
                Type = "InvisibleSlopes", X = flight.MarkerX, Y = flight.MarkerY, W = flight.N, H = flight.N,
                Properties = new Dictionary<string, string>(StringComparer.Ordinal),
            });
        }
        foreach (var m in explicitInvisible.Where(m => !matchedInvisible.Contains(m)))
            Error(ValidationCodes.RoomStairMarkerMismatch, $"InvisibleSlopes marker at ({m.X},{m.Y}) size {m.W} x {m.H} does not match any stair flight; remove it or fix the stair cells.");

        var ladderRuns = new List<(int X, int TopY, int BottomY)>();
        for (int x = 0; x < w; x++)
        {
            int y = 0;
            while (y < h)
            {
                if (grid[y * w + x] != 3) { y++; continue; }
                int top = y;
                while (y < h && grid[y * w + x] == 3) y++;
                int bottom = y - 1;
                ladderRuns.Add((x, top, bottom));
                // Shipped RoomTemplate.__constructor__ (v35, ordinary room groups): a ladder cell
                // may not touch the top/bottom boundary, and the cells immediately above and below
                // every ladder cell must be Plain(1), OneWay(2), Ladder(3) or Door(5), never air.
                if (top == 0 || bottom == h - 1)
                    Error(ValidationCodes.RoomLadderInvalid, $"ladder in column {x} rows {top}..{bottom} touches the top or bottom room boundary; native RoomTemplate rejects ladder cells at row 0 or {h - 1}.");
                if (top > 0 && grid[(top - 1) * w + x] is not (1 or 2 or 3 or 5))
                    Error(ValidationCodes.RoomLadderInvalid, $"ladder top at ({x},{top}) has an invalid cell immediately above at ({x},{top - 1}); native RoomTemplate requires stone (#), thin floor (=), ladder (H) or door (5), never air.");
                if (bottom + 1 < h && grid[(bottom + 1) * w + x] is not (1 or 2 or 3 or 5))
                    Error(ValidationCodes.RoomLadderInvalid, $"ladder bottom at ({x},{bottom}) has an invalid cell immediately below at ({x},{bottom + 1}); native RoomTemplate requires stone (#), thin floor (=), ladder (H) or door (5), never air.");
                for (int yy = top; yy <= bottom; yy++)
                {
                    if (link[yy * w + x] != 0)
                        Error(ValidationCodes.RoomLadderInvalid, $"ladder cell ({x},{yy}) lies in a door zone.");
                    foreach (var m in markers)
                        if (m.Type != "InvisibleSlopes" && x >= m.X && x < m.X + m.W && yy >= m.Y && yy < m.Y + m.H)
                            Error(ValidationCodes.RoomLadderInvalid, $"a {m.Type} marker at ({m.X},{m.Y}) overlaps the ladder at ({x},{yy}).");
                }
            }
        }
        if (ladderRuns.Count > 0)
            report.Warning(ValidationCodes.RoomLadderExperimental, path,
                $"Room '{roomName}': native ladder cells are supported but experimental in BF-M002 (research notes report awkward ladder play; verify natively before relying on them).");

        var plateCalls = new List<PlateCall>();
        var plateLift = new Dictionary<ResolvedMarker, LiftInfo>();
        foreach (var plate in plates)
        {
            if (lifts.Count == 0)
            {
                Error(ValidationCodes.RoomLiftInvalid, $"MultiPressurePlate at ({plate.X},{plate.Y}) has no Elevator marker in this room.");
                continue;
            }
            double Far(LiftInfo q, int y) => Math.Abs(plate.X - q.X0 - 2) + Math.Abs(plate.Y - y + 1) * 0.05;
            double Score(LiftInfo q) => Math.Max(Far(q, q.Top), Far(q, q.Bottom));
            var best = lifts[0];
            foreach (var q in lifts.Skip(1)) if (Score(q) < Score(best)) best = q;
            bool ambiguous = lifts.Any(q => q != best && !(Score(best) < Math.Min(Far(q, q.Top), Far(q, q.Bottom))));
            if (ambiguous)
            {
                Error(ValidationCodes.RoomLiftInvalid, $"MultiPressurePlate at ({plate.X},{plate.Y}) is not clearly nearest to one lift; it could call one lift or another.");
                continue;
            }
            if (link[plate.Y * w + plate.X] != 0)
            {
                Error(ValidationCodes.RoomLiftInvalid, $"MultiPressurePlate at ({plate.X},{plate.Y}) lies in a door zone.");
                continue;
            }
            plateLift[plate] = best;
            plateCalls.Add(new PlateCall(plate.X, plate.Y, plate.Y + 1, best, plate));
        }
        foreach (var lift in lifts)
        {
            foreach (int floor in new[] { lift.Top, lift.Bottom })
            {
                foreach (var side in new[] { new[] { lift.X0 - 1, lift.X0 - 2, lift.X0 - 3 }, new[] { lift.X1 + 1, lift.X1 + 2, lift.X1 + 3 } })
                {
                    int? found = null;
                    foreach (int sx in side)
                    {
                        if (sx < 0 || sx >= w) continue;
                        if (grid[floor * w + sx] == 1 || grid[(floor - 1) * w + sx] != 0) { found = sx; break; }
                    }
                    if (found is int fx && grid[(floor - 1) * w + fx] == 0)
                    {
                        if (!plateCalls.Any(pc => pc.X == fx && pc.Y == floor - 1 && pc.Lift == lift))
                            Error(ValidationCodes.RoomLiftInvalid, $"lift at columns {lift.X0}..{lift.X1} needs a MultiPressurePlate at ({fx},{floor - 1}) beside the shaft on floor row {floor}.");
                    }
                }
                if (!plateCalls.Any(pc => pc.Lift == lift && pc.FloorRow == floor))
                    Error(ValidationCodes.RoomLiftInvalid, $"lift at columns {lift.X0}..{lift.X1} has no pressure plate that calls it to floor row {floor}.");
            }
        }
        if (lifts.Count > 0 && markers.Any(m => m.Type == "Examinable"))
            Error(ValidationCodes.RoomLiftInvalid, "room has both a lift and an Examinable marker; a pressure plate could open the notice instead of calling the lift.");

        if (validateWalk)
        {
            var noPlanks = RoomWalk.Build(w, h, grid, planks: false, planks, plateCalls.Select(p => (p.X, p.FloorRow, p.Lift.X0, p.Lift.X1, p.Lift.Top, p.Lift.Bottom)));
            var easy = RoomWalk.Build(w, h, grid, planks: true, planks, plateCalls.Select(p => (p.X, p.FloorRow, p.Lift.X0, p.Lift.X1, p.Lift.Top, p.Lift.Bottom)));
            var doorW = (X: 4, Y: west);
            var doorE = (X: w - 5, Y: east);
            bool doorsOk = true;
            if (!noPlanks.Nodes.Contains(doorW)) { Error(ValidationCodes.RoomWalkDisconnected, $"west door has no standing cell at ({doorW.X},{doorW.Y})."); doorsOk = false; }
            if (!noPlanks.Nodes.Contains(doorE)) { Error(ValidationCodes.RoomWalkDisconnected, $"east door has no standing cell at ({doorE.X},{doorE.Y})."); doorsOk = false; }
            if (doorsOk)
            {
                var forward = noPlanks.Reach(doorW);
                if (!forward.Contains(doorE))
                {
                    Error(ValidationCodes.RoomWalkDisconnected, "the east door cannot be reached from the west door without breakable planks; connect the room with floors, stairs, a ladder or a lift.");
                    doorsOk = false;
                }
                else
                {
                    foreach (var (door, label) in new[] { (doorW, "west"), (doorE, "east") })
                    {
                        var home = noPlanks.ReachReverse(door);
                        var lost = forward.Where(n => !home.Contains(n)).OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
                        if (lost.Count > 0)
                            Error(ValidationCodes.RoomReturnRouteBroken, $"{lost.Count} reachable cell(s) cannot return to the {label} door (first stuck at ({lost[0].X},{lost[0].Y})); a jump or drop is one-way.");
                    }
                }
                var easyForward = easy.Reach(doorW);
                foreach (var marker in markers.Where(m => m.Type is "Examinable" or "MultiPressurePlate"))
                {
                    var node = (marker.X, marker.Y + 1);
                    if (!easyForward.Contains(node))
                        Error(ValidationCodes.RoomMarkerUnreachable, $"{marker.Type} marker at ({marker.X},{marker.Y}) cannot be reached from the west door (even with breakable planks present).");
                }
                var unreachable = easy.Nodes.Where(n => !easyForward.Contains(n)).OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
                if (unreachable.Count > 0 && !allowUnreachablePlatforms)
                    Error(ValidationCodes.RoomUnreachablePlatform, $"{unreachable.Count} standing surface cell(s) cannot be reached from the west door (first at ({unreachable[0].X},{unreachable[0].Y})); connect the platform or set allowUnreachablePlatforms for intentional overhead caps.");
                else if (unreachable.Count == 0 || allowUnreachablePlatforms)
                {
                    foreach (var (door, label) in new[] { (doorW, "west"), (doorE, "east") })
                    {
                        var easyHome = easy.ReachReverse(door);
                        var lost = easyForward.Where(n => !easyHome.Contains(n)).OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
                        if (lost.Count > 0)
                            Error(ValidationCodes.RoomReturnRouteBroken, $"{lost.Count} standing surface cell(s) cannot return to the {label} door even with breakable planks present (first stuck at ({lost[0].X},{lost[0].Y})).");
                    }
                }
            }
        }

        return [.. markers];
    }

    /// <summary>
    /// Port of the research layout's movement model: a cautious walker (jumps 4 up / 6 across,
    /// no rune/wall climb), ladders, thin floors, optional breakable planks and lift calls by plates.
    /// </summary>
    internal sealed class RoomWalk
    {
        private readonly int w, h;
        private readonly int[] g;
        internal readonly HashSet<(int X, int Y)> Nodes = [];
        private readonly Dictionary<(int X, int Y), HashSet<(int X, int Y)>> edges = [];
        private readonly Dictionary<(int X, int Y), HashSet<(int X, int Y)>> reverse = [];

        private RoomWalk(int w, int h, int[] g) { this.w = w; this.h = h; this.g = g; }

        private int At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 1 : g[y * w + x];
        private bool Ladder(int x, int y) => At(x, y) == 3 || At(x, y - 1) == 3 || At(x, y + 1) == 3;

        private bool Clear(double x, double y)
        {
            int x0 = (int)Math.Floor(x + .2), x1 = (int)Math.Floor(x + .8);
            int y0 = (int)Math.Floor(y - 1.75 + 1e-5), y1 = (int)Math.Floor(y - 1e-5);
            for (int xx = x0; xx <= x1; xx++)
                for (int yy = y0; yy <= y1; yy++)
                    if (At(xx, yy) == 1) return false;
            return true;
        }

        internal static RoomWalk Build(int w, int h, int[] grid, bool planks, List<ResolvedMarker> plankMarkers, IEnumerable<(int X, int FloorRow, int X0, int X1, int Top, int Bottom)> plateCalls)
        {
            var g = (int[])grid.Clone();
            if (planks)
                foreach (var m in plankMarkers)
                    for (int x = m.X; x < m.X + m.W; x++)
                        if (x >= 0 && x < w && m.Y + 1 >= 0 && m.Y + 1 < h) g[(m.Y + 1) * w + x] = 2;
            var walk = new RoomWalk(w, h, g);
            for (int y = 2; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (walk.Clear(x, y) && (walk.At(x, y) is 1 or 2 || walk.Ladder(x, y)))
                        walk.Nodes.Add((x, y));
            foreach (var node in walk.Nodes) walk.edges[node] = walk.Next(node);
            foreach (var pc in plateCalls)
            {
                var from = (pc.X, pc.FloorRow);
                if (!walk.Nodes.Contains(from)) continue;
                int other = pc.FloorRow == pc.Top ? pc.Bottom : pc.Top;
                foreach (var target in walk.Nodes.Where(n => n.Y == other && n.X >= pc.X0 - 3 && n.X <= pc.X1 + 3))
                    walk.edges[from].Add(target);
            }
            foreach (var (from, set) in walk.edges)
                foreach (var to in set)
                {
                    if (!walk.reverse.TryGetValue(to, out var back)) walk.reverse[to] = back = [];
                    back.Add(from);
                }
            return walk;
        }

        private HashSet<(int X, int Y)> Next((int X, int Y) node)
        {
            int x = node.X, y = node.Y;
            var result = new HashSet<(int X, int Y)>();
            for (int d = -1; d <= 1; d += 2)
            {
                if (Nodes.Contains((x + d, y))) result.Add((x + d, y));
                if (Ladder(x, y) && Nodes.Contains((x, y + d))) result.Add((x, y + d));
            }
            for (int xx = Math.Max(0, x - 6); xx < Math.Min(w, x + 7); xx++)
                for (int yy = Math.Max(2, y - 4); yy < Math.Min(h, y + 7); yy++)
                {
                    if (!Nodes.Contains((xx, yy)) || (xx == x && yy == y)) continue;
                    bool reachable = false;
                    foreach (double apex in new[] { .5, 1, 2, 3, 4 })
                    {
                        bool clear = true;
                        for (int i = 0; i <= 32; i++)
                        {
                            double t = i / 32.0;
                            if (!Clear(x + (xx - x) * t, y + (yy - y) * t - 4 * apex * t * (1 - t))) { clear = false; break; }
                        }
                        if (clear) { reachable = true; break; }
                    }
                    if (reachable) result.Add((xx, yy));
                }
            for (int xx = x - 1; xx <= x + 1; xx++)
                for (int yy = y + 1; yy < h; yy++)
                {
                    if (!Clear(xx, yy)) break;
                    if (Nodes.Contains((xx, yy)))
                    {
                        result.Add((xx, yy));
                        if (At(xx, yy) is 1 or 2) break;
                    }
                }
            return result;
        }

        internal HashSet<(int X, int Y)> Reach((int X, int Y) start)
        {
            var seen = new HashSet<(int X, int Y)>();
            if (!Nodes.Contains(start)) return seen;
            var todo = new Queue<(int X, int Y)>();
            seen.Add(start);
            todo.Enqueue(start);
            while (todo.Count > 0)
            {
                var at = todo.Dequeue();
                if (!edges.TryGetValue(at, out var next)) continue;
                foreach (var n in next)
                    if (seen.Add(n)) todo.Enqueue(n);
            }
            return seen;
        }

        internal HashSet<(int X, int Y)> ReachReverse((int X, int Y) start)
        {
            var seen = new HashSet<(int X, int Y)>();
            if (!Nodes.Contains(start)) return seen;
            var todo = new Queue<(int X, int Y)>();
            seen.Add(start);
            todo.Enqueue(start);
            while (todo.Count > 0)
            {
                var at = todo.Dequeue();
                if (!reverse.TryGetValue(at, out var prev)) continue;
                foreach (var n in prev)
                    if (seen.Add(n)) todo.Enqueue(n);
            }
            return seen;
        }
    }
}
