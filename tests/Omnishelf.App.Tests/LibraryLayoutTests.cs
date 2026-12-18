using Omnishelf.App.ViewModels;
using Omnishelf.App.Views;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>
/// The redesigned library: grid columns, "2\u00A0hours ago" captions and placeholder tints. No Avalonia
/// objects here: these run in parallel with the window test, which must own the UI thread.
/// </summary>
public sealed class LibraryLayoutTests
{
    private static readonly string[] Titles = ["Celeste", "Hades", "Dota 2", "Outer Wilds", "Stardew Valley", "Far Cry 5", "Diablo IV", "Halo"];

    [Theory]
    [InlineData(1016, 0, 7)]   // 1280 px window, less the 208 px sidebar and page padding
    [InlineData(552, 0, 4)]    // narrow window
    [InlineData(100, 0, 1)]    // never fewer than one column
    [InlineData(1016, 4, 4)]   // the Continue row: always four
    public void Columns_fill_the_width(double width, int fixedColumns, int expected)
    {
        // The CoverGrid defaults: 132 px minimum, 8 px gap, 2:3 art, no caption.
        var (columns, w, h) = CoverGrid.Layout(width, 132, fixedColumns, 8, 1.5, 0);
        Assert.Equal(expected, columns);
        Assert.Equal(width, (columns * w) + ((columns - 1) * 8), 3);
        Assert.Equal(w * 1.5, h, 3);
    }

    [Fact]
    public void Continue_tiles_are_16_by_9_plus_a_caption()
    {
        var (_, w, h) = CoverGrid.Layout(1000, 132, 4, 12, 0.5625, 24);
        Assert.Equal((1000 - 36) / 4.0, w, 3);
        Assert.Equal((w * 0.5625) + 24, h, 3);
    }

    [Fact]
    public void Ago_reads_like_a_person_would_say_it()
    {
        var now = new DateTimeOffset(DateTime.Today.AddHours(20));
        Assert.Equal("Just now", GameTileViewModel.Ago(now.AddSeconds(-20), now));
        Assert.Equal("1 minute ago", GameTileViewModel.Ago(now.AddSeconds(-70), now));
        Assert.Equal("25\u00A0minutes ago", GameTileViewModel.Ago(now.AddMinutes(-25), now));
        Assert.Equal("2\u00A0hours ago", GameTileViewModel.Ago(now.AddHours(-2), now));
        Assert.Equal("Yesterday", GameTileViewModel.Ago(now.AddDays(-1), now));
        Assert.Equal("3\u00A0days ago", GameTileViewModel.Ago(now.AddDays(-3), now));
        Assert.Equal("Last week", GameTileViewModel.Ago(now.AddDays(-9), now));
        Assert.Equal(now.AddDays(-40).ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture), GameTileViewModel.Ago(now.AddDays(-40), now));
    }

    [Fact]
    public void Placeholder_tint_is_stable_for_a_title_and_varies_across_titles()
    {
        var hues = Titles.Select(t => Tile(t).PlaceholderHue).ToList();
        Assert.Equal(Tile("Celeste").PlaceholderHue, hues[0]);
        Assert.Equal(Tile("CELESTE™").PlaceholderHue, hues[0]);
        Assert.True(hues.Distinct().Count() >= 3);
        Assert.Equal("STARDEW VALLEY", Tile("Stardew Valley").PlaceholderTitle);
    }

    private static GameTileViewModel Tile(string title)
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var game = new DetectedGame(SourceId.Steam, "1", title, null);
        return new GameTileViewModel(game, new SourceResult(source, SourceStatus.Ok, SourceProbe.NotInstalled, [game], null, TimeSpan.Zero, []));
    }
}
