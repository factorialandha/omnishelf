using System.Globalization;
using Avalonia;

namespace Omnishelf.App.Views;

/// <summary>
/// The window's normal position (screen pixels), size (DIPs) and whether it was maximised, saved on close
/// and restored on start. A saved place that no longer overlaps any screen (a monitor was unplugged) is
/// dropped, so the window never opens off screen.
/// </summary>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized)
{
    /// <summary>At least this much of the title bar must be on a screen to restore there.</summary>
    private const int MinVisibleWidth = 120;
    private const int MinVisibleHeight = 32;

    public string Format() => string.Create(CultureInfo.InvariantCulture, $"{X},{Y},{Width:0},{Height:0},{(Maximized ? 1 : 0)}");

    public static WindowPlacement? Parse(string? text)
    {
        var parts = text?.Split(',');
        if (parts is not { Length: 5 }
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
            || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
            || parts[4] is not ("0" or "1")
            || !double.IsFinite(w) || !double.IsFinite(h)
            || w is < 480 or > 20000 || h is < 400 or > 20000)
        {
            return null;
        }

        return new WindowPlacement(x, y, w, h, parts[4] == "1");
    }

    /// <summary>The placement if its top strip is on one of these screens' working areas, else null.</summary>
    public WindowPlacement? FitTo(IEnumerable<PixelRect> workingAreas, double scaling)
    {
        var titleBar = new PixelRect(X, Y, (int)Math.Max(MinVisibleWidth, Width * scaling), MinVisibleHeight);
        foreach (var area in workingAreas)
        {
            var overlap = area.Intersect(titleBar);
            if (overlap.Width >= MinVisibleWidth && overlap.Height >= MinVisibleHeight)
            {
                return this;
            }
        }

        return null;
    }
}
