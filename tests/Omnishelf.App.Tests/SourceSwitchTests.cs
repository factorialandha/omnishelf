using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class SourceSwitchTests
{
    [Fact]
    public void Keeps_only_known_launchers_from_the_saved_setting()
    {
        Assert.Empty(LibraryViewModel.ParseDisabledSources(null));
        Assert.Empty(LibraryViewModel.ParseDisabledSources(""));
        Assert.Equal(["epic", "xbox"], LibraryViewModel.ParseDisabledSources("epic,nope,xbox,epic,,../steam"));
    }

    [Fact]
    public void A_turned_off_launcher_says_so_and_counts_nothing()
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var failed = new SourceResult(source, SourceStatus.Failed, SourceProbe.NotInstalled, [], "IOException: busy", TimeSpan.Zero, []);
        (string Id, bool On)? toggled = null;
        var row = new SourceStatusViewModel(failed, enabled: true, (r, on) => toggled = (r.Id, on));

        Assert.True(row.IsProblem);
        Assert.Equal("Could not read", row.Summary);
        Assert.Equal("Look for Steam games", row.ToggleName);

        row.IsEnabled = false;
        Assert.Equal(("steam", false), toggled);
        Assert.Equal("Turned off", row.Summary);
        Assert.False(row.IsProblem); // Off is the user's choice, not a fault: no red dot.
        Assert.False(row.IsInstalled);
        Assert.Equal(0, row.GameCount);
    }
}
