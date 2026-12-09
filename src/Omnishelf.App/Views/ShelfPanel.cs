using Avalonia;
using Avalonia.Controls;

namespace Omnishelf.App.Views;

/// <summary>
/// The shelf's covers in one row, bottom-aligned on the shelf's ledge. The current cover (the one showing
/// <see cref="FocusItem"/>, the shelf game that last had focus) is <see cref="FocusWidth"/> by
/// <see cref="FocusHeight"/>, the rest <see cref="ItemWidth"/> by <see cref="ItemHeight"/>, so its neighbours
/// move aside rather than being covered. Each child also gets
/// <see cref="CaptionHeight"/> under the art for the current cover's title, and the current one has the
/// "current" class so its caption shows.
/// </summary>
public sealed class ShelfPanel : Panel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(ItemWidth), 157);

    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(ItemHeight), 236);

    public static readonly StyledProperty<double> FocusWidthProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(FocusWidth), 170);

    public static readonly StyledProperty<double> FocusHeightProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(FocusHeight), 256);

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(Gap), 10);

    public static readonly StyledProperty<double> CaptionHeightProperty =
        AvaloniaProperty.Register<ShelfPanel, double>(nameof(CaptionHeight), 56);

    /// <summary>The game the shelf is on; the cover showing it is the current one. None when it's the featured game.</summary>
    public static readonly StyledProperty<object?> FocusItemProperty =
        AvaloniaProperty.Register<ShelfPanel, object?>(nameof(FocusItem));

    private Control? current;

    static ShelfPanel()
    {
        AffectsMeasure<ShelfPanel>(FocusItemProperty, ItemWidthProperty, ItemHeightProperty, FocusWidthProperty, FocusHeightProperty, GapProperty, CaptionHeightProperty);
    }

    public object? FocusItem
    {
        get => GetValue(FocusItemProperty);
        set => SetValue(FocusItemProperty, value);
    }

    public double ItemWidth
    {
        get => GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    public double FocusWidth
    {
        get => GetValue(FocusWidthProperty);
        set => SetValue(FocusWidthProperty, value);
    }

    public double FocusHeight
    {
        get => GetValue(FocusHeightProperty);
        set => SetValue(FocusHeightProperty, value);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public double CaptionHeight
    {
        get => GetValue(CaptionHeightProperty);
        set => SetValue(CaptionHeightProperty, value);
    }

    /// <summary>The cover shown big with its caption, or null when the shelf is on its featured game.</summary>
    public Control? Current => current is not null && Children.Contains(current) ? current : null;

    private void UpdateCurrent()
    {
        var next = FocusItem is null ? null : Children.FirstOrDefault(c => c.IsVisible && ReferenceEquals(c.DataContext, FocusItem));
        if (ReferenceEquals(next, current))
        {
            return;
        }

        current?.Classes.Set("current", false);
        current = next;
        current?.Classes.Set("current", true);
    }

    private (double W, double H) SizeOf(Control child) =>
        ReferenceEquals(child, Current) ? (FocusWidth, FocusHeight) : (ItemWidth, ItemHeight);

    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateCurrent();
        double width = 0;
        var any = false;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }

            var (w, h) = SizeOf(child);
            child.Measure(new Size(w, h + CaptionHeight));
            width += (any ? Gap : 0) + w;
            any = true;
        }

        return new Size(width, any ? FocusHeight + CaptionHeight : 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible)
            {
                child.Arrange(default);
                continue;
            }

            var (w, h) = SizeOf(child);
            child.Arrange(new Rect(x, FocusHeight - h, w, h + CaptionHeight));
            x += w + Gap;
        }

        return finalSize;
    }
}
