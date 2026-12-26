namespace BiomeFramework.Environment;

public static class Motion
{
    public static double Quarter(double value) => Math.Floor(value * 4 + .5) / 4;
    private static double Wrap(double x, double period) => (x % period + period) % period;

    public static double Fit(double width, double height, int pictureWidth, int pictureHeight) => Math.Max(1, Math.Max(width / pictureWidth, height / pictureHeight));

    public static (double X, double Y, double Scale) Place(Layer rank, double x, double lift, double width, double height, double seconds)
    {
        double scale = Math.Max(1, width / rank.Width);
        return (Quarter(-Wrap(x * rank.RateX + seconds * rank.Drift, rank.Width * scale)), Quarter(height * rank.At - rank.Ground * scale + lift * rank.RateY), scale);
    }

    public static int Step(double seconds, int number, int steps, double perSecond) => (int)(((long)(seconds * perSecond) + number * 5) % steps);

    public static double Light(double alpha, double pulse, double seconds, int number)
    {
        if (pulse == 0) return alpha;
        double t = Math.Floor(seconds * 12) / 12 + number * 1.7;
        return Math.Clamp(Math.Round(alpha * (1 + pulse * (.6 * Math.Sin(t * 5.3) + .4 * Math.Sin(t * 8.9))) * 256) / 256, 0, 1);
    }

    public static (int X, int Y, double Alpha) Drop(Drops drops, int number, double seconds)
    {
        double t = seconds / drops.Seconds + number * .61803;
        long turn = (long)t;
        double share = t - turn;
        return ((int)((turn * 61 + number * 37) % 101 / 100.0 * drops.Wide) - drops.Wide / 2, (int)(share * drops.Fall), Math.Round(Math.Clamp(Math.Min(share / .1, (1 - share) / .3), 0, 1) * 16) / 16);
    }
}
