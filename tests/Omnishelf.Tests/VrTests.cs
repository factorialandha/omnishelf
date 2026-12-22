using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Omnishelf.Formats;
using Omnishelf.Sources.Steam;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>VR games from Steam's own flags, Play in VR, and opening SteamVR and Big Picture.</summary>
public sealed class VrTests
{
    private const string AppInfoPath = Fixtures.SteamRoot + @"\appcache\appinfo.vdf";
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

    private static DetectedGame Steam(string id, string? vr) =>
        new(SourceId.Steam, id, "Game", @"C:\Steam\steamapps\common\Game", vr is null ? null : new Dictionary<string, string> { [VrExtra.Key] = vr });

    [Fact]
    public void App_info_reads_vr_flags_as_strings_ints_and_the_vr_only_category()
    {
        var bytes = OwnedGamesTests.AppInfoV29Vr(
            new() { [1] = "openvr", [2] = "onlyvr", [3] = "cat54", [4] = "openvr0" },
            (1, "Optional", "Game"), (2, "Only", "Game"), (3, "Category", "Game"), (4, "Off", "Game"), (5, "Flat", "Game"));
        var info = SteamAppInfo.Read(bytes, new HashSet<uint> { 1, 2, 3, 4, 5 });

        Assert.Equal(SteamVrSupport.Optional, info[1].Vr);
        Assert.Equal(SteamVrSupport.Only, info[2].Vr);
        Assert.Equal(SteamVrSupport.Only, info[3].Vr);
        Assert.Equal(SteamVrSupport.None, info[4].Vr);
        Assert.Equal(SteamVrSupport.None, info[5].Vr);
        Assert.Equal("Only", info[2].Name);
    }

    [Fact]
    public async Task Installed_steam_games_carry_vr_and_steamvr_stays_out_of_the_library()
    {
        var m = Fixtures.FullMachine();
        m.File(Fixtures.SteamRoot + @"\steamapps\appmanifest_250820.acf", Fixtures.Acf("250820", "SteamVR", "SteamVR", 4));
        m.File(AppInfoPath, OwnedGamesTests.AppInfoV29Vr(new() { [570] = "onlyvr", [620] = "openvr" }, (570, "Dota 2", "Game"), (620, "Portal 2", "Game")));
        var source = new SteamSource();
        var r = await new DetectionRunner(m, includeOwned: false).RunAsync(source, TestContext.Current.CancellationToken);

        Assert.Equal(VrSupport.Only, r.Games.Single(g => g.ExternalId == "570").Vr);
        Assert.Equal(VrSupport.Optional, r.Games.Single(g => g.ExternalId == "620").Vr);
        Assert.DoesNotContain(r.Games, g => g.ExternalId == SteamSource.SteamVrAppId);
        Assert.True(source.SteamVrInstalled);
        Assert.Empty(r.DeniedLog);
    }

    [Fact]
    public async Task A_rescan_reuses_the_vr_flags_until_the_cache_changes_size()
    {
        var m = Fixtures.FullMachine();
        m.File(AppInfoPath, OwnedGamesTests.AppInfoV29Vr(new() { [570] = "onlyvr" }, (570, "Dota 2", "Game"), (620, "Portal 2", "Game")));
        var source = new SteamSource();
        var runner = new DetectionRunner(m, includeOwned: false);
        int Reads() => m.FilesRead.Count(f => f.EndsWith("appinfo.vdf", StringComparison.OrdinalIgnoreCase));
        var ct = TestContext.Current.CancellationToken;

        await runner.RunAsync(source, ct);
        var second = await runner.RunAsync(source, ct);
        Assert.Equal(1, Reads());
        Assert.Equal(VrSupport.Only, second.Games.Single(g => g.ExternalId == "570").Vr);

        // Steam rewrote it: read again.
        m.File(AppInfoPath, OwnedGamesTests.AppInfoV29Vr(new() { [570] = "onlyvr", [620] = "openvr" }, (570, "Dota 2", "Game"), (620, "Portal 2", "Game")));
        var third = await runner.RunAsync(source, ct);
        Assert.Equal(2, Reads());
        Assert.Equal(VrSupport.Optional, third.Games.Single(g => g.ExternalId == "620").Vr);
    }

    [Fact]
    public async Task Vr_flags_come_from_the_sharded_cache_and_are_reused_until_a_shard_changes()
    {
        var m = Fixtures.FullMachine();
        m.File(AppInfoPath, []);
        OwnedGamesTests.AddShards(m, new() { [570] = "onlyvr" }, (570, "Dota 2", "Game"), (620, "Portal 2", "Game"));
        var source = new SteamSource();
        var runner = new DetectionRunner(m, includeOwned: false);
        int Reads() => m.FilesRead.Count(f => f.Contains(@"\appinfo_", StringComparison.OrdinalIgnoreCase));
        var ct = TestContext.Current.CancellationToken;

        await runner.RunAsync(source, ct);
        var reads = Reads();
        var second = await runner.RunAsync(source, ct);
        Assert.Equal(reads, Reads());
        Assert.Equal(VrSupport.Only, second.Games.Single(g => g.ExternalId == "570").Vr);
        Assert.Empty(second.DeniedLog);

        OwnedGamesTests.AddShards(m, new() { [620] = "openvr" }, (620, "Portal 2", "Game"));
        var third = await runner.RunAsync(source, ct);
        Assert.Equal(VrSupport.Optional, third.Games.Single(g => g.ExternalId == "620").Vr);
    }

    [Fact]
    public async Task No_app_info_means_no_vr_and_the_games_still_list()
    {
        var source = new SteamSource();
        var r = await new DetectionRunner(Fixtures.FullMachine(), includeOwned: false).RunAsync(source, TestContext.Current.CancellationToken);

        Assert.Contains(r.Games, g => g.ExternalId == "570");
        Assert.All(r.Games, g => Assert.Equal(VrSupport.None, g.Vr));
        Assert.False(source.SteamVrInstalled);
    }

    [Fact]
    public async Task A_broken_app_info_cache_costs_only_the_vr_badges()
    {
        var m = Fixtures.FullMachine();
        m.File(AppInfoPath, [1, 2, 3, 4, 5, 6, 7, 8]);
        var r = await new DetectionRunner(m, includeOwned: false).RunAsync(new SteamSource(), TestContext.Current.CancellationToken);

        Assert.Contains(r.Games, g => g.ExternalId == "570");
        Assert.All(r.Games, g => Assert.Equal(VrSupport.None, g.Vr));
    }

    [Fact]
    public void Play_in_vr_is_only_for_installed_steam_games_that_play_either_way()
    {
        Assert.Equal(new LaunchPlan.Uri("steam", "launch/620/vr"), SteamSource.PlanVrLaunch(Steam("620", VrExtra.Optional)));
        Assert.Null(SteamSource.PlanVrLaunch(Steam("570", VrExtra.Only)));
        Assert.Null(SteamSource.PlanVrLaunch(Steam("570", null)));
        Assert.Null(SteamSource.PlanVrLaunch(Steam("620", VrExtra.Optional) with { IsInstalled = false }));
        Assert.Null(SteamSource.PlanVrLaunch(new DetectedGame(SourceId.Epic, "620", "Game", @"C:\Games\Game", new Dictionary<string, string> { [VrExtra.Key] = VrExtra.Optional })));
    }

    [Theory]
    [InlineData(VrExtra.Optional, "launch/620/vr", true)]
    [InlineData(VrExtra.Only, "launch/620/vr", false)]
    [InlineData(null, "launch/620/vr", false)]
    [InlineData(VrExtra.Optional, "launch/621/vr", false)]
    [InlineData(VrExtra.Optional, "launch/620/othervr", false)]
    [InlineData(VrExtra.Optional, "launch/620/vr/../x", false)]
    [InlineData(VrExtra.Only, "rungameid/620", true)]
    public void The_validator_takes_the_vr_link_only_for_that_game_when_it_plays_in_vr(string? vr, string rest, bool allowed) =>
        Assert.Equal(allowed, LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", rest), Steam("620", vr), SteamProbe).Allowed);

    [Fact]
    public async Task Steam_parts_open_by_their_fixed_links_and_only_with_steam_found()
    {
        var exec = new RecordingExecutor();
        var launcher = new Launcher(exec);
        var ct = TestContext.Current.CancellationToken;

        Assert.True((await launcher.OpenSteamAsync(SteamClientPart.BigPicture, SteamProbe, ct)).Allowed);
        Assert.True((await launcher.OpenSteamAsync(SteamClientPart.SteamVr, SteamProbe, ct)).Allowed);
        Assert.False((await launcher.OpenSteamAsync(SteamClientPart.SteamVr, SourceProbe.NotInstalled, ct)).Allowed);
        Assert.Equal([new LaunchPlan.Uri("steam", "open/bigpicture"), new LaunchPlan.Uri("steam", "rungameid/250820")], exec.Executed);
    }

    [Fact]
    public void Big_picture_is_the_full_screen_steam_window_not_a_maximised_one()
    {
        TopWindow W(nint h, int pid, bool full) => new(h, pid, true, false, false, false, false, 1920, full ? 1080 : 1040, full);
        var steam = new[] { 10, 11 };

        Assert.Null(GameWindow.PickFullScreen([W(1, 10, false)], steam));
        Assert.Null(GameWindow.PickFullScreen([W(2, 99, true)], steam));
        Assert.Equal((nint)3, GameWindow.PickFullScreen([W(1, 10, false), W(3, 11, true)], steam)?.Handle);
    }
}
