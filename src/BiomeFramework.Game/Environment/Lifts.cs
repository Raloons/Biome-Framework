namespace BiomeFramework.Environment;

public struct LiftCall
{
    public const double Wait = 1.5;
    public const int Near = 3;
    private double waited;

    // Beside the shaft, not in it: a lift on its way down hurts whoever is under it.
    public static bool Beside(int column, int left, int right) =>
        column < left && column >= left - Near || column > right && column <= right + Near;

    public bool Step(double seconds, bool still, int at, int top, int bottom, int row, bool resting, bool open)
    {
        if (!still || !resting || !open || row < top || row > bottom || row == at) { waited = 0; return false; }
        waited += Math.Clamp(seconds, 0, .1);
        if (waited < Wait) return false;
        waited = 0;
        return true;
    }
}

// The safety net. Lifts are called by the game's own pressure plates beside
// their shafts. Should one ever fail, the lift still comes to whoever waits there.
internal sealed class Lifts(dc.pr.Level level)
{
    private readonly List<dc.en.inter.elevator.SimpleElevator> found = [];
    private LiftCall[] calls = [];
    private int looked;
    internal dc.pr.Level Level => level;
    internal int Count => found.Count;
    internal int Called { get; private set; }
    internal int Steps { get; private set; }

    private void Look()
    {
        found.Clear();
        var all = level.entities;
        for (int i = 0; i < all.length; i++)
            if (all.getDyn(i) is dc.en.inter.elevator.SimpleElevator lift) found.Add(lift);
        calls = new LiftCall[found.Count];
    }

    internal void Update(double seconds)
    {
        // The game places its things after the first picture; look until they are there.
        if (found.Count == 0 && looked < 600 && looked++ % 30 == 0) Look();
        if (found.Count == 0 || level.game?.hero is not { } hero) return;
        int column = hero.cx, row = hero.cy;
        bool resting = Math.Abs(hero.dy) < .001;
        for (int i = 0; i < found.Count; i++)
        {
            var lift = found[i];
            int left = lift.xLeft, right = lift.xRight;
            if (!LiftCall.Beside(column, left, right)) { calls[i] = default; continue; }
            if (calls[i].Step(seconds, lift.isReady(), lift.cy, lift.yTop, lift.yBottom, row, resting, Open(column, row, left, right)))
            {
                Called++;
                Steps = column < left ? left - column : column - right;
                lift.onActivate(hero, false);
            }
        }
    }

    private bool Open(int column, int row, int left, int right)
    {
        for (int x = Math.Min(column, right + 1); x <= Math.Max(column, left - 1); x++)
            if (BiomePlan.Same(1, Convert.ToInt32(level.map.collisions.getDyn(x + row * level.map.wid)))) return false;
        return true;
    }
}
