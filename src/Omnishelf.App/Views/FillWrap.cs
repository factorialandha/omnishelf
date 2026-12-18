using Avalonia;
using Avalonia.Controls;

namespace Omnishelf.App.Views;

/// <summary>
/// Cards in rows that fill the width: as many columns as fit at <see cref="MinItemWidth"/>, each then
/// stretched to share the row (but no wider than <see cref="MaxItemWidth"/>), with <see cref="Gap"/> between
/// them. Narrower than one card, the single column takes the whole width. Every card in a row gets the row's
/// tallest height, so their bottoms line up. Hidden children take no room.
/// </summary>
public sealed class FillWrap : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<FillWrap, double>(nameof(MinItemWidth), 420);

    public static readonly StyledProperty<double> MaxItemWidthProperty =
        AvaloniaProperty.Register<FillWrap, double>(nameof(MaxItemWidth), 520);

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<FillWrap, double>(nameof(Gap), 16);

    static FillWrap()
    {
        AffectsMeasure<FillWrap>(MinItemWidthProperty, MaxItemWidthProperty, GapProperty);
    }

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double MaxItemWidth
    {
        get => GetValue(MaxItemWidthProperty);
        set => SetValue(MaxItemWidthProperty, value);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Columns and the width of each, for this much room.</summary>
    internal static (int Columns, double Width) Layout(double available, double min, double max, double gap)
    {
        if (double.IsInfinity(available) || double.IsNaN(available))
        {
            return (1, min);
        }

        var columns = Math.Max(1, (int)Math.Floor((available + gap) / (min + gap)));
        var width = (available - (gap * (columns - 1))) / columns;
        return (columns, columns == 1 ? Math.Max(0, available) : Math.Min(max, width));
    }

    private List<Control> Visible() => [.. Children.Where(c => c.IsVisible)];

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Visible();
        var (columns, width) = Layout(availableSize.Width, MinItemWidth, MaxItemWidth, Gap);
        var height = 0d;
        for (var i = 0; i < items.Count; i += columns)
        {
            var row = 0d;
            foreach (var c in items.Skip(i).Take(columns))
            {
                c.Measure(new Size(width, double.PositiveInfinity));
                row = Math.Max(row, c.DesiredSize.Height);
            }

            height += row + (i + columns < items.Count ? Gap : 0);
        }

        var used = Math.Min(items.Count, columns);
        return new Size(used == 0 ? 0 : (used * width) + ((used - 1) * Gap), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var items = Visible();
        var (columns, width) = Layout(finalSize.Width, MinItemWidth, MaxItemWidth, Gap);
        var y = 0d;
        for (var i = 0; i < items.Count; i += columns)
        {
            var row = items.Skip(i).Take(columns).ToList();
            var height = row.Max(c => c.DesiredSize.Height);
            for (var j = 0; j < row.Count; j++)
            {
                row[j].Arrange(new Rect(j * (width + Gap), y, width, height));
            }

            y += height + Gap;
        }

        return finalSize;
    }
}
