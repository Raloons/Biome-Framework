namespace BiomeFramework.Environment;

// A conservative two-world-pixel sampling margin also covers rounded anchors.
public readonly record struct ViewRect(double Left, double Top, double Right, double Bottom)
{
    public bool Intersects(double x, double y, double width, double height, double scale = 1) =>
        width > 0 && height > 0 && scale > 0 && x <= Right + 2 && y <= Bottom + 2 &&
        x + width * scale >= Left - 2 && y + height * scale >= Top - 2;

    public static ViewRect Camera(double x, double y, double width, double height) =>
        new(x - width / 2, y - height / 2, x + width / 2, y + height / 2);
}

[Flags]
public enum DisplayChange { None = 0, Visibility = 1, X = 2, Y = 4, Scale = 8 }

// Managed mirror of our private holders only. It never queries native state.
// Hidden holders keep their last submitted transform; reentry refreshes before draw.
public sealed class DisplayState
{
    private bool Known, Visible = true;
    private double X = double.NaN, Y = double.NaN, Scale = double.NaN;

    public DisplayChange Change(bool visible, double x, double y, double scale)
    {
        var changes = !Known || Visible != visible ? DisplayChange.Visibility : DisplayChange.None;
        Known = true; Visible = visible;
        if (!visible) return changes;
        if (X != x) { X = x; changes |= DisplayChange.X; }
        if (Y != y) { Y = y; changes |= DisplayChange.Y; }
        if (Scale != scale) { Scale = scale; changes |= DisplayChange.Scale; }
        return changes;
    }
}
