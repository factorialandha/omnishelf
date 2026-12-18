using Omnishelf.App.ViewModels;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class GamePageTests
{
    private static FileAttributes? Dirs(string _) => FileAttributes.Directory;

    [Theory]
    [InlineData(@"\\attacker\share\Hades")]
    [InlineData(@"\\?\C:\Games\Hades")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData(@"C:\")]
    [InlineData(@"C:")]
    [InlineData(@"Games\Hades")]
    [InlineData(@"C:\Games\..\..\x")]
    [InlineData("")]
    public void Install_size_is_never_counted_for_shares_roots_or_odd_paths(string path)
    {
        Assert.Null(GamePageViewModel.LocalFolder(path, Dirs, _ => false));
    }

    [Fact]
    public void Install_size_refuses_network_drives_and_any_junction_on_the_way()
    {
        Assert.Equal(@"C:\Epic Games\Hades", GamePageViewModel.LocalFolder(@"c:/Epic Games/Hades/", Dirs, _ => false));
        Assert.Null(GamePageViewModel.LocalFolder(@"Z:\Games\Hades", Dirs, d => d == 'Z'));

        var seen = new List<string>();
        FileAttributes? JunctionAtGames(string p)
        {
            seen.Add(p);
            return p == @"C:\Games" ? FileAttributes.Directory | FileAttributes.ReparsePoint : FileAttributes.Directory;
        }

        Assert.Null(GamePageViewModel.LocalFolder(@"C:\Games\Hades", JunctionAtGames, _ => false));
        Assert.Equal([@"C:\Games"], seen);
        Assert.Null(GamePageViewModel.LocalFolder(@"C:\Games\Hades", p => p.EndsWith("Hades", StringComparison.Ordinal) ? null : FileAttributes.Directory, _ => false));
        Assert.Null(GamePageViewModel.LocalFolder(@"C:\Games\hades.exe", p => p.EndsWith(".exe", StringComparison.Ordinal) ? FileAttributes.Normal : FileAttributes.Directory, _ => false));
    }

    [Fact]
    public void Image_ids_have_no_trailing_newline()
    {
        Assert.True(GameDetails.IsImageId("abc123"));
        Assert.False(GameDetails.IsImageId("abc\n"));
        Assert.False(GameDetails.IsImageId("abc\r\n"));
        Assert.False(GameDetails.IsImageId(""));
    }

    [Fact]
    public void Summary_is_cut_at_a_word_and_sizes_read_naturally()
    {
        var text = string.Concat(Enumerable.Repeat("word ", 400));
        var cut = GamePageViewModel.Cut(text);
        Assert.True(cut.Length <= GamePageViewModel.ShortSummary + 1);
        Assert.EndsWith("word\u2026", cut, StringComparison.Ordinal);
        Assert.Equal("820\u00A0MB", GamePageViewModel.FormatSize(820L * 1024 * 1024));
        Assert.Equal("4.0\u00A0KB", GamePageViewModel.FormatSize(4096));
    }
}
