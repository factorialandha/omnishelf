using Omnishelf.App.ViewModels;
using Omnishelf.Core.Accounts;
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

    [Fact]
    public void A_launcher_read_from_unproven_files_says_preview()
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Epic);
        var row = new SourceStatusViewModel(new SourceResult(source, SourceStatus.Ok, new SourceProbe(true) { IsPreview = true }, [], null, TimeSpan.Zero, []));
        Assert.True(row.IsPreview);
        Assert.Equal("Epic Games, preview", row.RowName);

        row.IsEnabled = false;
        Assert.False(row.IsPreview);
        Assert.Equal("Epic Games", row.RowName);
    }

    [Fact]
    public void A_lost_list_of_games_that_arent_installed_is_said_on_the_row()
    {
        var source = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var ok = new SourceResult(source, SourceStatus.Ok, new SourceProbe(true), [], null, TimeSpan.Zero, []);
        Assert.False(new SourceStatusViewModel(ok).HasOwnedNotice);

        var from = new DateTimeOffset(new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Local));
        var row = new SourceStatusViewModel(ok with { OwnedLoss = OwnedLoss.Failed, OwnedListFrom = from });
        Assert.Equal("Can't read your games that aren't installed. Showing the list from 21 December 2026.", row.OwnedNotice);
        Assert.False(row.IsProblem); // The launcher itself was read: a plain note, no red dot.
        Assert.Equal("Can't read your games that aren't installed.", new SourceStatusViewModel(ok with { OwnedLoss = OwnedLoss.Empty }).OwnedNotice);

        row.IsEnabled = false;
        Assert.False(row.HasOwnedNotice);
    }
}
