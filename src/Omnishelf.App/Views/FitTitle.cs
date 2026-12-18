using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Omnishelf.App.Views;

/// <summary>
/// A title that must read in full (the game page hero): it wraps up to <see cref="TextBlock.MaxLines"/>
/// lines and steps its font down through <see cref="Sizes"/> before it ever needs an ellipsis.
/// Only at the smallest size does the usual trimming apply.
/// </summary>
public sealed class FitTitle : TextBlock
{
    public static readonly StyledProperty<string> SizesProperty =
        AvaloniaProperty.Register<FitTitle, string>(nameof(Sizes), "64,48,40");

    /// <summary>Font sizes to try, largest first, comma separated.</summary>
    public string Sizes
    {
        get => GetValue(SizesProperty);
        set => SetValue(SizesProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsInfinity(availableSize.Width) && availableSize.Width > 0 && !string.IsNullOrEmpty(Text))
        {
            var fit = Fit(availableSize.Width);
            if (!fit.Equals(FontSize))
            {
                SetCurrentValue(FontSizeProperty, fit);
            }
        }

        return base.MeasureOverride(availableSize);
    }

    private double Fit(double width)
    {
        var sizes = ParsedSizes();
        var lines = MaxLines > 0 ? MaxLines : int.MaxValue;
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var inner = Math.Max(1, width - Padding.Left - Padding.Right);
        foreach (var size in sizes)
        {
            using var layout = new TextLayout(Text, typeface, size, Brushes.Black, TextAlignment.Left, TextWrapping.Wrap, maxWidth: inner);
            var wordsFit = (Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
            {
                using var word = new TextLayout(w, typeface, size, Brushes.Black);
                return word.WidthIncludingTrailingWhitespace <= inner;
            });
            if (wordsFit && layout.TextLines.Count <= lines)
            {
                return size;
            }
        }

        return sizes[^1];
    }

    private double[] ParsedSizes()
    {
        var parsed = Sizes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0)
            .Where(v => v > 0)
            .ToArray();
        return parsed.Length > 0 ? parsed : [FontSize];
    }
}
