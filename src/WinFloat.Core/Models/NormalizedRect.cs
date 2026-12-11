namespace WinFloat.Core.Models;

/// <summary>Normalized crop rectangle relative to the target window content bounds (0.0 to 1.0).</summary>
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public static NormalizedRect Full => new(0, 0, 1, 1);

    /// <summary>Clamps coordinates into valid bounds with a minimum width/height of 0.01.</summary>
    public NormalizedRect Clamp()
    {
        var x = Math.Clamp(X, 0.0, 1.0);
        var y = Math.Clamp(Y, 0.0, 1.0);
        var w = Math.Clamp(Width, 0.01, 1.0 - x);
        var h = Math.Clamp(Height, 0.01, 1.0 - y);
        return new(x, y, w, h);
    }
}
