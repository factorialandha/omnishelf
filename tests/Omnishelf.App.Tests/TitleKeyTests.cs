using Omnishelf.App.ViewModels;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>Search and A–Z order ignore trademark symbols and accents; the title itself is shown as the store spells it.</summary>
public sealed class TitleKeyTests
{
    [Theory]
    [InlineData("Far Cry® 6", "far cry 6")]
    [InlineData("Tom Clancy's The Division™ 2", "tom clancy's the division 2")]
    [InlineData("Pokémon  Legends", "pokemon legends")]
    [InlineData("  ©Ubisoft Game ", "ubisoft game")]
    public void Keys_drop_symbols_fold_accents_and_collapse_spaces(string title, string key) =>
        Assert.Equal(key, GameTileViewModel.TitleKey(title));

    [Fact]
    public void Searching_far_cry_6_finds_the_store_title() =>
        Assert.Contains(GameTileViewModel.TitleKey("far cry 6"), GameTileViewModel.TitleKey("Far Cry® 6"), StringComparison.Ordinal);

    // Facts, not theory data: xUnit re-encodes lone surrogates in InlineData before the test sees them.
    [Fact]
    public void Lone_surrogates_do_not_throw_and_pairs_are_kept()
    {
        Assert.Equal("\uFFFDabc", GameTileViewModel.TitleKey("\uD800abc"));
        Assert.Equal("abc\uFFFD", GameTileViewModel.TitleKey("abc\uDC00"));
        Assert.Equal("\uFFFD\uFFFD", GameTileViewModel.TitleKey("\uDC00\uD800"));
        Assert.Equal("game \uD83C\uDFAE", GameTileViewModel.TitleKey("Game \uD83C\uDFAE"));
    }
}
