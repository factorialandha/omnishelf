using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Xunit;

namespace Omnishelf.Tests;

public sealed class LauncherTests
{
    private static readonly SourceProbe SteamProbe = new(true, @"C:\Steam", @"C:\Steam\steam.exe");

    private sealed class RecordingExecutor : ILaunchExecutor
    {
        public List<LaunchPlan> Executed { get; } = [];

        public Task ExecuteAsync(ValidatedPlan plan, CancellationToken ct)
        {
            Executed.Add(plan.Plan);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Valid_plan_reaches_the_executor()
    {
        var exec = new RecordingExecutor();
        var game = new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
        var verdict = await new Launcher(exec).LaunchAsync(new LaunchPlan.Uri("steam", "rungameid/570"), game, SteamProbe, ct: TestContext.Current.CancellationToken);
        Assert.True(verdict.Allowed);
        Assert.Single(exec.Executed);
    }

    [Fact]
    public async Task Rejected_plan_never_reaches_the_executor()
    {
        var exec = new RecordingExecutor();
        var game = new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
        var verdict = await new Launcher(exec).LaunchAsync(new LaunchPlan.Uri("steam", "rungameid/571"), game, SteamProbe, ct: TestContext.Current.CancellationToken);
        Assert.False(verdict.Allowed);
        Assert.Empty(exec.Executed);
    }

    [Fact]
    public async Task Direct_exe_waits_for_confirmation()
    {
        var exec = new RecordingExecutor();
        var probe = new SourceProbe(false, null, null);
        var game = new DetectedGame(SourceId.Gog, "1207658924", "Witcher", @"C:\GOG Games\Witcher");
        var plan = new LaunchPlan.GameExe(@"C:\GOG Games\Witcher\witcher.exe", [], @"C:\GOG Games\Witcher");
        var verdict = await new Launcher(exec).LaunchAsync(plan, game, probe, ct: TestContext.Current.CancellationToken);
        Assert.Empty(exec.Executed);
        if (verdict.Allowed)
        {
            Assert.True(verdict.NeedsConfirmation);
            await new Launcher(exec).LaunchAsync(plan, game, probe, userConfirmed: true, ct: TestContext.Current.CancellationToken);
            Assert.Single(exec.Executed);
        }
    }

    private sealed class FakePublishers(bool answer) : IPublisherCheck
    {
        public List<(string Exe, string Publisher)> Asked { get; } = [];

        public int Open { get; private set; }

        public IDisposable? HoldIfSignedBy(string exePath, string publisher)
        {
            Asked.Add((exePath, publisher));
            if (!answer)
            {
                return null;
            }

            Open++;
            return new Release(() => Open--);
        }

        private sealed class Release(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }

    private sealed class CheckingExecutor(FakePublishers publishers) : ILaunchExecutor
    {
        public int HeldWhileStarting { get; private set; }

        public Task ExecuteAsync(ValidatedPlan plan, CancellationToken ct)
        {
            HeldWhileStarting = publishers.Open;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Signed_launcher_stays_held_open_while_it_starts_and_is_released_after()
    {
        var publishers = new FakePublishers(true);
        var exec = new CheckingExecutor(publishers);
        var probe = new SourceProbe(true, @"C:\Riot Games\Riot Client", @"C:\Riot Games\Riot Client\RiotClientServices.exe");
        var game = new DetectedGame(SourceId.Riot, "valorant.live", "VALORANT", @"C:\Riot Games\VALORANT\live");
        var plan = new LaunchPlan.LauncherExe(probe.LauncherExe!, ["--launch-product=valorant", "--launch-patchline=live"]);

        Assert.True((await new Launcher(exec, publishers).LaunchAsync(plan, game, probe, ct: TestContext.Current.CancellationToken)).Allowed);
        Assert.True((await new Launcher(exec, publishers).LaunchAsync(plan, game, probe, ct: TestContext.Current.CancellationToken)).Allowed);
        Assert.Equal(1, exec.HeldWhileStarting);
        Assert.Equal(0, publishers.Open);
        Assert.Equal(2, publishers.Asked.Count); // Checked again on every start, never cached.
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Riot_client_runs_only_when_signed_by_Riot(bool? isSigned)
    {
        var exec = new RecordingExecutor();
        var probe = new SourceProbe(true, @"C:\Riot Games\Riot Client", @"C:\Riot Games\Riot Client\RiotClientServices.exe");
        var game = new DetectedGame(SourceId.Riot, "valorant.live", "VALORANT", @"C:\Riot Games\VALORANT\live");
        var plan = new LaunchPlan.LauncherExe(probe.LauncherExe!, ["--launch-product=valorant", "--launch-patchline=live"]);
        var publishers = isSigned is { } s ? new FakePublishers(s) : null;

        var verdict = await new Launcher(exec, publishers).LaunchAsync(plan, game, probe, ct: TestContext.Current.CancellationToken);
        var open = await new Launcher(exec, publishers).LaunchAsync(new LaunchPlan.OpenLauncher(probe.LauncherExe!), game, probe, ct: TestContext.Current.CancellationToken);

        Assert.Equal(isSigned == true, verdict.Allowed);
        Assert.Equal(isSigned == true, open.Allowed);
        Assert.Equal(isSigned == true ? 2 : 0, exec.Executed.Count);
        Assert.All(publishers?.Asked ?? [], a => Assert.Equal("Riot Games, Inc.", a.Publisher));
    }

    [Fact]
    public async Task Rockstar_launcher_is_checked_too_and_other_launchers_are_not()
    {
        var exec = new RecordingExecutor();
        var publishers = new FakePublishers(false);
        var probe = new SourceProbe(true, @"C:\Program Files\Rockstar Games\Launcher", @"C:\Program Files\Rockstar Games\Launcher\Launcher.exe");
        var gta = new DetectedGame(SourceId.Rockstar, "gta5", "GTA V", @"D:\Games\GTAV");
        var verdict = await new Launcher(exec, publishers).LaunchAsync(new LaunchPlan.LauncherExe(probe.LauncherExe!, ["-launchTitleInFolder", @"D:\Games\GTAV"]), gta, probe, ct: TestContext.Current.CancellationToken);
        Assert.False(verdict.Allowed);
        Assert.Equal("Rockstar Games, Inc.", Assert.Single(publishers.Asked).Publisher);

        var dota = new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
        Assert.True((await new Launcher(exec, publishers).LaunchAsync(new LaunchPlan.Uri("steam", "rungameid/570"), dota, SteamProbe, ct: TestContext.Current.CancellationToken)).Allowed);
        Assert.Single(publishers.Asked);
    }
}
