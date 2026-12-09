using Omnishelf.Core.Detection;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.Tests;

public sealed class DetectionReportTests
{
    [Fact]
    public async Task Lists_every_source_and_game_without_paths()
    {
        var machine = Fixtures.FullMachine();
        var results = await new DetectionRunner(machine).RunAllAsync(AllSources.Create(), TestContext.Current.CancellationToken);

        // Only Dota 2's folder "exists": the rest read as missing, which is how ghosts show up.
        var report = DetectionReport.Build(results, p => p.Contains("dota 2 beta", StringComparison.OrdinalIgnoreCase), DateTimeOffset.UnixEpoch);

        Assert.Contains("== Steam: ok", report, StringComparison.Ordinal);
        Assert.Contains("[installed] Dota 2 (id 570", report, StringComparison.Ordinal);
        Assert.Contains("[installed, folder missing] Portal 2 (id 620", report, StringComparison.Ordinal);
        foreach (var r in results)
        {
            Assert.Contains($"== {r.Source.DisplayName}:", report, StringComparison.Ordinal);
            foreach (var g in r.Games.Where(g => !string.IsNullOrEmpty(g.InstallPath)))
            {
                Assert.DoesNotContain(g.InstallPath!, report, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.DoesNotContain(@":\", report, StringComparison.Ordinal);
        Assert.DoesNotContain("12345", report, StringComparison.Ordinal); // The Steam account folder.
    
    }

    [Fact]
    public void Lists_launchers_turned_off_in_settings_without_reading_them()
    {
        var report = DetectionReport.Build([], _ => false, DateTimeOffset.UnixEpoch, ["Riot Client", "itch.io"]);

        Assert.Contains("== Riot Client: turned off in Settings, not read", report, StringComparison.Ordinal);
        Assert.Contains("== itch.io: turned off in Settings, not read", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Owned games: off", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_when_owned_games_were_not_read()
    {
        var report = DetectionReport.Build([], _ => false, DateTimeOffset.UnixEpoch, ownedRead: false);

        Assert.Contains("Owned games: off in Settings, not read.", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Never_checks_a_folder_that_is_not_a_local_drive_path()
    {
        var steam = Omnishelf.Sources.AllSources.Create().First(s => s.Id == Omnishelf.Core.Sources.SourceId.Steam);
        var games = new[]
        {
            new Omnishelf.Core.Sources.DetectedGame(steam.Id, "1", "Share", @"\\evil-host\share\game"),
            new Omnishelf.Core.Sources.DetectedGame(steam.Id, "2", "Device", @"\\?\C:\Games\x"),
            new Omnishelf.Core.Sources.DetectedGame(steam.Id, "3", "Local", @"C:\Games\..\Games\Local"),
        };
        var result = new SourceResult(steam, SourceStatus.Ok, new Omnishelf.Core.Sources.SourceProbe(true), games, null, TimeSpan.Zero, []);
        var asked = new List<string>();

        var report = DetectionReport.Build([result], p => { asked.Add(p); return true; }, DateTimeOffset.UnixEpoch);

        Assert.Equal([@"C:\Games\Local"], asked);
        Assert.Contains("[installed, folder not local] Share", report, StringComparison.Ordinal);
        Assert.Contains("[installed, folder not local] Device", report, StringComparison.Ordinal);
        Assert.DoesNotContain("evil-host", report, StringComparison.Ordinal);
    }
}
