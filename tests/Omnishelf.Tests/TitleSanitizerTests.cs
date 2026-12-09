using Omnishelf.Core.Detection;
using Omnishelf.Sources.Steam;
using Xunit;

namespace Omnishelf.Tests;

public sealed class TitleSanitizerTests
{
    [Theory]
    [InlineData("  Portal 2  ", "Portal 2")]
    [InlineData("Blade &amp; Sorcery", "Blade & Sorcery")]
    [InlineData("Tom &quot;Q&quot; &#39;s &lt;3&gt;", "Tom \"Q\" 's <3>")]
    [InlineData("bell&#7;here &#x202E;x", "bellhere x")]
    [InlineData("&amp;amp; once", "&amp; once")]
    [InlineData("Rock & Roll", "Rock & Roll")]
    [InlineData("evil\u202Eexe.txt", "evilexe.txt")]
    [InlineData("tab\there\u0007", "tabhere")]
    [InlineData("zero\u200Bwidth\u2066iso", "zerowidthiso")]
    [InlineData("family \U0001F468\u200D\U0001F469", "family \U0001F468\u200D\U0001F469")]
    [InlineData("Pokémon ™", "Pokémon ™")]
    public void Cleans(string input, string expected) => Assert.Equal(expected, TitleSanitizer.Clean(input));

    // Not InlineData: xUnit re-encodes test arguments, which already replaces lone surrogates.
    [Fact]
    public void Lone_surrogates_become_replacement_characters()
    {
        Assert.Equal("lone \uFFFD high", TitleSanitizer.Clean("lone \uD800 high"));
        Assert.Equal("lone low \uFFFD", TitleSanitizer.Clean("lone low \uDC00"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u202E\u200B\u0000")]
    public void Nothing_left_is_null(string? input) => Assert.Null(TitleSanitizer.Clean(input));

    [Fact]
    public void Caps_length_without_splitting_a_pair()
    {
        Assert.Equal(TitleSanitizer.MaxLength, TitleSanitizer.Clean(new string('a', 5000))!.Length);

        var title = TitleSanitizer.Clean(new string('a', TitleSanitizer.MaxLength - 1) + "\U0001F600tail")!;
        Assert.Equal(TitleSanitizer.MaxLength - 1, title.Length);
        Assert.False(char.IsHighSurrogate(title[^1]));
    }

    [Fact]
    public async Task Runner_cleans_every_sources_titles()
    {
        var m = Fixtures.FullMachine();
        m.File(Fixtures.SteamRoot + @"\steamapps\appmanifest_570.acf", Fixtures.Acf("570", "Dota\u202E 2", "dota 2 beta", 4));
        m.File(Fixtures.SteamRoot + @"\steamapps\appmanifest_400.acf", Fixtures.Acf("400", "\u200B\u2066", "Portal", 4));

        var r = await new DetectionRunner(m).RunAsync(new SteamSource(), TestContext.Current.CancellationToken);

        Assert.Contains(r.Games, g => g.ExternalId == "570" && g.Title == "Dota 2");
        Assert.DoesNotContain(r.Games, g => g.ExternalId == "400");
        Assert.True(r.Rejected > 0);
    }
}
