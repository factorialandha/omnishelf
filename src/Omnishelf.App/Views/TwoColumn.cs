using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Omnishelf.App.Views;

/// <summary>
/// Two children side by side: the first <see cref="LeftWidth"/> wide, the second the rest, with
/// <see cref="Gap"/> between them and both aligned to <see cref="RowAlignment"/>. When <see cref="Stacked"/>
/// (a narrow window), the second goes under the first at full width. Hidden children take no room.
/// </summary>
public sealed class TwoColumn : Panel
{
    public static readonly StyledProperty<double> LeftWidthProperty =
        AvaloniaProperty.Register<TwoColumn, double>(nameof(LeftWidth), 300);

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<TwoColumn, double>(nameof(Gap), 40);

    public static readonly StyledProperty<bool> StackedProperty =
        AvaloniaProperty.Register<TwoColumn, bool>(nameof(Stacked));

    public static readonly StyledProperty<VerticalAlignment> RowAlignmentProperty =
        AvaloniaProperty.Register<TwoColumn, VerticalAlignment>(nameof(RowAlignment), VerticalAlignment.Top);

    /// <summary>Stack (as <see cref="Stacked"/>) whenever the panel is narrower than this.</summary>
    public static readonly StyledProperty<double> StackBelowProperty =
        AvaloniaProperty.Register<TwoColumn, double>(nameof(StackBelow));

    /// <summary>
    /// Side by side, the first child goes on the right at <see cref="LeftWidth"/> and the second fills the
    /// left. Stacked, the children keep their order.
    /// </summary>
    public static readonly StyledProperty<bool> FirstOnRightProperty =
        AvaloniaProperty.Register<TwoColumn, bool>(nameof(FirstOnRight));

    static TwoColumn()
    {
        AffectsMeasure<TwoColumn>(LeftWidthProperty, GapProperty, StackedProperty, RowAlignmentProperty, StackBelowProperty, FirstOnRightProperty);
    }

    public double StackBelow
    {
        get => GetValue(StackBelowProperty);
        set => SetValue(StackBelowProperty, value);
    }

    public bool FirstOnRight
    {
        get => GetValue(FirstOnRightProperty);
        set => SetValue(FirstOnRightProperty, value);
    }

    /// <summary>Stacked now: set so, or narrower than <see cref="StackBelow"/>.</summary>
    private bool IsStackedAt(double width) => Stacked || width < StackBelow;

    public double LeftWidth
    {
        get => GetValue(LeftWidthProperty);
        set => SetValue(LeftWidthProperty, value);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public bool Stacked
    {
        get => GetValue(StackedProperty);
        set => SetValue(StackedProperty, value);
    }

    public VerticalAlignment RowAlignment
    {
        get => GetValue(RowAlignmentProperty);
        set => SetValue(RowAlignmentProperty, value);
    }

    /// <summary>The first two children, each null when hidden. A lone left child keeps its width.</summary>
    private (Control? Left, Control? Right) Parts() =>
        (Children.Count > 0 && Children[0].IsVisible ? Children[0] : null, Children.Count > 1 && Children[1].IsVisible ? Children[1] : null);

    protected override Size MeasureOverride(Size availableSize)
    {
        var (left, right) = Parts();
        var width = double.IsInfinity(availableSize.Width) ? 1200 : availableSize.Width;
        var stacked = IsStackedAt(width);
        if (!stacked && right is null && left is not null)
        {
            left.Measure(new Size(Math.Min(LeftWidth, width), double.PositiveInfinity));
            return left.DesiredSize;
        }

        if (stacked || right is null || left is null)
        {
            double h = 0, w = 0;
            foreach (var c in new[] { left, right }.OfType<Control>())
            {
                c.Measure(new Size(width, double.PositiveInfinity));
                h += c.DesiredSize.Height;
                w = Math.Max(w, c.DesiredSize.Width);
            }

            var gaps = left is not null && right is not null ? Gap : 0;
            return new Size(w, h + gaps);
        }

        var leftWidth = Math.Min(LeftWidth, width);
        left.Measure(new Size(leftWidth, double.PositiveInfinity));
        right.Measure(new Size(Math.Max(0, width - leftWidth - Gap), double.PositiveInfinity));
        return new Size(width, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (left, right) = Parts();
        var stacked = IsStackedAt(finalSize.Width);
        foreach (var hidden in Children.Where(c => c != left && c != right))
        {
            hidden.Arrange(default);
        }

        if (!stacked && right is null && left is not null)
        {
            left.Arrange(new Rect(0, Top(left.DesiredSize.Height, finalSize.Height), Math.Min(LeftWidth, finalSize.Width), left.DesiredSize.Height));
            return finalSize;
        }

        if (stacked || right is null || left is null)
        {
            double y = 0;
            foreach (var c in new[] { left, right }.OfType<Control>())
            {
                c.Arrange(new Rect(0, y, finalSize.Width, c.DesiredSize.Height));
                y += c.DesiredSize.Height + Gap;
            }

            return finalSize;
        }

        var leftWidth = Math.Min(LeftWidth, finalSize.Width);
        var rowHeight = finalSize.Height;
        var rightWidth = Math.Max(0, finalSize.Width - leftWidth - Gap);
        if (FirstOnRight)
        {
            right.Arrange(new Rect(0, Top(right.DesiredSize.Height, rowHeight), rightWidth, right.DesiredSize.Height));
            left.Arrange(new Rect(rightWidth + Gap, Top(left.DesiredSize.Height, rowHeight), leftWidth, left.DesiredSize.Height));
            return finalSize;
        }

        left.Arrange(new Rect(0, Top(left.DesiredSize.Height, rowHeight), leftWidth, left.DesiredSize.Height));
        right.Arrange(new Rect(leftWidth + Gap, Top(right.DesiredSize.Height, rowHeight), rightWidth, right.DesiredSize.Height));
        return finalSize;
    }

    private double Top(double height, double row) => RowAlignment switch
    {
        VerticalAlignment.Bottom => row - height,
        VerticalAlignment.Center => (row - height) / 2,
        _ => 0,
    };
}
