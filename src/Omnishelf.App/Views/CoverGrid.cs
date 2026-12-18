using Avalonia;
using Avalonia.Controls;

namespace Omnishelf.App.Views;

/// <summary>
/// Lays tiles out in rows that fill the width: as many columns as fit at <see cref="MinItemWidth"/>
/// (or exactly <see cref="Columns"/>), every tile the same size, <see cref="Gap"/> between them.
/// A tile is <see cref="ItemAspect"/> times as tall as it is wide, plus <see cref="ExtraHeight"/>
/// for a caption, so art boxes never change size when a cover arrives.
/// </summary>
public sealed class CoverGrid : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<CoverGrid, double>(nameof(MinItemWidth), 132);

    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<CoverGrid, int>(nameof(Columns));

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<CoverGrid, double>(nameof(Gap), 8);

    public static readonly StyledProperty<double> ItemAspectProperty =
        AvaloniaProperty.Register<CoverGrid, double>(nameof(ItemAspect), 1.5);

    public static readonly StyledProperty<double> ExtraHeightProperty =
        AvaloniaProperty.Register<CoverGrid, double>(nameof(ExtraHeight));

    static CoverGrid()
    {
        AffectsMeasure<CoverGrid>(MinItemWidthProperty, ColumnsProperty, GapProperty, ItemAspectProperty, ExtraHeightProperty);
    }

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    /// <summary>A fixed column count (the Continue row uses 4); 0 means as many as fit.</summary>
    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Art height over width: 1.5 for 2:3 covers, 0.5625 for 16:9.</summary>
    public double ItemAspect
    {
        get => GetValue(ItemAspectProperty);
        set => SetValue(ItemAspectProperty, value);
    }

    public double ExtraHeight
    {
        get => GetValue(ExtraHeightProperty);
        set => SetValue(ExtraHeightProperty, value);
    }

    /// <summary>The column count and tile size for a given width (also used by tests).</summary>
    internal (int Columns, double Width, double Height) Layout(double width) =>
        Layout(width, MinItemWidth, Columns, Gap, ItemAspect, ExtraHeight);

    /// <summary>
    /// The layout maths on its own, so tests can check it without creating a control (which would tie
    /// Avalonia's UI thread to whichever test thread got there first).
    /// </summary>
    internal static (int Columns, double Width, double Height) Layout(double width, double minItemWidth, int fixedColumns, double gap, double aspect, double extraHeight)
    {
        if (double.IsInfinity(width) || width <= 0)
        {
            width = minItemWidth * Math.Max(fixedColumns, 1);
        }

        var columns = fixedColumns > 0 ? fixedColumns : Math.Max(1, (int)Math.Floor((width + gap) / (minItemWidth + gap)));
        var itemWidth = Math.Max(0, (width - (gap * (columns - 1))) / columns);
        return (columns, itemWidth, (itemWidth * aspect) + extraHeight);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (columns, w, h) = Layout(availableSize.Width);
        var count = Children.Count(c => c.IsVisible);
        foreach (var child in Children)
        {
            child.Measure(new Size(w, h));
        }

        var rows = (count + columns - 1) / columns;
        var width = double.IsInfinity(availableSize.Width) ? (columns * w) + ((columns - 1) * Gap) : availableSize.Width;
        return new Size(width, rows == 0 ? 0 : (rows * h) + ((rows - 1) * Gap));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, w, h) = Layout(finalSize.Width);
        var i = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }

            var row = i / columns;
            var col = i % columns;
            child.Arrange(new Rect(col * (w + Gap), row * (h + Gap), w, h));
            i++;
        }

        return finalSize;
    }
}
