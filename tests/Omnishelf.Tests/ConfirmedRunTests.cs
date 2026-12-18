using Omnishelf.Core.Launch;
using Xunit;

namespace Omnishelf.Tests;

public sealed class ConfirmedRunTests
{
    private static readonly LaunchPlan.GameExe Shown = new(@"C:\GOG Games\Witcher\System\witcher.exe", ["-skipintro"], @"C:\GOG Games\Witcher\System");

    [Fact]
    public void Same_file_and_arguments_match_whatever_the_path_case()
    {
        var key = ConfirmedRun.Key(Shown);
        Assert.True(ConfirmedRun.Matches(Shown with { ExePath = @"c:\gog games\witcher\SYSTEM\Witcher.exe" }, key));
    }

    [Fact]
    public void A_different_file_after_the_prompt_is_not_confirmed()
    {
        var key = ConfirmedRun.Key(Shown);
        Assert.False(ConfirmedRun.Matches(Shown with { ExePath = @"C:\GOG Games\Witcher\System\other.exe" }, key));
        Assert.False(ConfirmedRun.Matches(Shown with { ExePath = @"C:\GOG Games\Witcher\System\..\..\evil\witcher.exe" }, key));
    }

    [Fact]
    public void Changed_arguments_ask_again()
    {
        var key = ConfirmedRun.Key(Shown);
        Assert.False(ConfirmedRun.Matches(Shown with { Args = ["-skipintro", "+exec evil.cfg"] }, key));
        Assert.False(ConfirmedRun.Matches(Shown with { Args = ["-SKIPINTRO"] }, key));
    }

    [Fact]
    public void Nothing_agreed_or_a_bad_path_never_matches()
    {
        Assert.False(ConfirmedRun.Matches(Shown, null));
        Assert.Null(ConfirmedRun.Key(Shown with { ExePath = @"relative\witcher.exe" }));
    }
}
