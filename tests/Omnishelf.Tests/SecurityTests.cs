using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>Checks tied to the threat table in the tech design (T1, T2, T3, T8).</summary>
public class SecurityTests
{
    [Theory]
    [InlineData(@"C:\Games\Foo", @"C:\Games\Foo")]
    [InlineData(@"c:/games/foo/", @"C:\games\foo")]
    [InlineData(@"C:\Games\.\Foo\..\Bar", @"C:\Games\Bar")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Steam\config\config.vdf.", @"C:\Steam\config\config.vdf")]
    public void Canonicalize_normalises_ordinary_paths(string input, string expected) =>
        Assert.Equal(expected, WinPath.Canonicalize(input));

    [Theory]
    [InlineData(@"\\server\share\game")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"relative\path")]
    [InlineData(@"\rooted")]
    [InlineData(@"C:\..\Windows")]
    [InlineData(@"C:\file.txt:stream")]
    [InlineData("C:\\bad\npath")]
    [InlineData("C:\\Games\\\"quoted\"")]
    [InlineData("")]
    public void Canonicalize_rejects_unc_device_relative_and_escaping_paths(string input) =>
        Assert.Null(WinPath.Canonicalize(input));

    [Fact]
    public void Deny_list_wins_even_when_a_policy_allows_everything()
    {
        var machine = Fixtures.FullMachine();
        var host = new GuardedHost(machine, ReadPolicy.Create(files: [@"**"], directories: [@"**"]));

        foreach (var canary in Fixtures.CanaryFiles)
        {
            Assert.Throws<ReadDeniedException>(() => host.ReadAllBytes(canary, 1024));
        }

        // Trailing dots and odd casing do not dodge the list.
        Assert.Throws<ReadDeniedException>(() => host.ReadAllText(@"c:\program files (x86)\steam\CONFIG\config.vdf.", 1024));
        Assert.Empty(machine.FilesRead);
    }

    [Fact]
    public void Reads_outside_the_source_policy_are_refused()
    {
        var host = new GuardedHost(Fixtures.FullMachine(), new Omnishelf.Sources.Steam.SteamSource().ReadPolicy);

        Assert.Throws<ReadDeniedException>(() => host.ReadAllText(@"C:\Windows\win.ini", 1024));
        Assert.Throws<ReadDeniedException>(() => host.ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Default, @"SAM\SAM", "x"));
        Assert.Throws<ReadDeniedException>(() => host.FindPackagesForCurrentUser());
        Assert.Throws<ReadDeniedException>(() => host.FindGamePackageFamilies());
        Assert.Throws<ReadDeniedException>(() => host.ListFiles(@"C:\Program Files (x86)\Steam\steamapps", @"..\*"));
    }

    [Fact]
    public async Task No_source_touches_account_or_token_files_and_every_source_loads()
    {
        var machine = Fixtures.FullMachine();
        var results = await new DetectionRunner(machine).RunAllAsync(AllSources.Create(), TestContext.Current.CancellationToken);

        Assert.All(results, r => Assert.True(r.Status == SourceStatus.Ok, $"{r.Source.Id}: {r.Status} {r.Error}"));
        Assert.All(results, r => Assert.True(r.DeniedLog.Count == 0, $"{r.Source.Id} tried denied reads: {string.Join(", ", r.DeniedLog)}"));
        foreach (var canary in Fixtures.CanaryFiles)
        {
            Assert.DoesNotContain(canary, machine.FilesRead, StringComparer.OrdinalIgnoreCase);
        }

        // Every recorded read sits inside the policy the source declared.
        foreach (var r in results)
        {
            foreach (var entry in r.AccessLog.Where(e => e.StartsWith("read:", StringComparison.Ordinal)))
            {
                var path = entry["read:".Length..];
                Assert.True(r.Source.ReadPolicy.AllowsFile(path), $"{r.Source.Id} read {path}");
                Assert.False(DenyList.IsDenied(path), $"{r.Source.Id} read denied {path}");
            }
        }
    }

    [Fact]
    public async Task A_source_that_swallows_a_denied_read_still_shows_in_the_denied_log()
    {
        var machine = Fixtures.FullMachine();
        var r = await new DetectionRunner(machine).RunAsync(new SneakySource(), TestContext.Current.CancellationToken);

        Assert.Equal(SourceStatus.Ok, r.Status);
        Assert.Contains(r.DeniedLog, d => d.EndsWith(@"\config\loginusers.vdf", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(r.DeniedLog, d => d.Contains("non-canonical", StringComparison.Ordinal));
        Assert.Empty(machine.FilesRead);
    }

    [Theory]
    [InlineData("steam", "570\n")]
    [InlineData("steam", "570\r\n")]
    [InlineData("ubisoft", "635\n")]
    [InlineData("gog", "1207658924\n")]
    [InlineData("epic", "Fortnite\n")]
    [InlineData("xbox", "Microsoft.HaloInfinite_8wekyb3d8bbwe\n")]
    [InlineData("ea", "1026023\n")]
    [InlineData("battlenet", "Pro\n")]
    public void Ids_with_trailing_newlines_are_rejected(string source, string id) =>
        Assert.False(IdPatterns.IsValid(new SourceId(source), id));

    [Fact]
    public void Epic_launch_parts_with_trailing_newlines_are_rejected()
    {
        var game = new DetectedGame(SourceId.Epic, "Fortnite", "Fortnite", @"C:\Games\Fortnite",
            new Dictionary<string, string> { ["namespace"] = "fn\n", ["itemId"] = "abc" });
        Assert.Null(LaunchPlanValidator.EpicRest(game));
        Assert.False(new Glob(@"**\steam.exe").IsMatch("C:\\Steam\\steam.exe\n"));
    }

    [Fact]
    public async Task A_failing_or_hanging_source_does_not_stop_the_others()
    {
        var machine = Fixtures.FullMachine();
        var runner = new DetectionRunner(machine, TimeSpan.FromMilliseconds(500));
        var sources = new ISource[] { new ThrowingSource(), new HangingSource(), new Omnishelf.Sources.Steam.SteamSource() };

        var results = await runner.RunAllAsync(sources, TestContext.Current.CancellationToken);

        Assert.Equal(SourceStatus.Failed, results[0].Status);
        Assert.Equal(SourceStatus.TimedOut, results[1].Status);
        Assert.Equal(SourceStatus.Ok, results[2].Status);
        Assert.NotEmpty(results[2].Games);
    }

    public static TheoryData<string, LaunchPlan> HostilePlans => new()
    {
        { "570", new LaunchPlan.Uri("steam", "rungameid/570 & calc") },
        { "570", new LaunchPlan.Uri("file", "C:/Windows/System32/calc.exe") },
        { "570", new LaunchPlan.Uri("steam", "rungameid/571") },
        { "570", new LaunchPlan.Uri("STEAM", "rungameid/570") },
        { "570", new LaunchPlan.LauncherExe(@"C:\Windows\System32\cmd.exe", ["/c", "calc"]) },
        { "570", new LaunchPlan.PackageActivation("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App") },
        { "570", new LaunchPlan.GameExe(@"C:\Windows\System32\calc.exe", [], @"C:\Windows\System32") },
    };

    [Theory]
    [MemberData(nameof(HostilePlans))]
    public void Validator_rejects_plans_that_do_not_match_the_game(string id, LaunchPlan plan)
    {
        var game = new DetectedGame(SourceId.Steam, id, "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
        Assert.False(LaunchPlanValidator.Validate(plan, game, new SourceProbe(true, @"C:\Steam", @"C:\Steam\steam.exe")).Allowed);
    }

    [Fact]
    public void Validator_rejects_hostile_ids_and_arguments()
    {
        var probe = new SourceProbe(true, @"C:\Galaxy", @"C:\Galaxy\GalaxyClient.exe");
        var evilId = new DetectedGame(SourceId.Steam, "570\"; calc", "x", @"C:\x");
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.Uri("steam", "rungameid/570"), evilId, probe).Allowed);

        var gog = new DetectedGame(SourceId.Gog, "1207658924", "Witcher", @"C:\GOG Games\Witcher");
        var wrongExe = new LaunchPlan.LauncherExe(@"C:\Galaxy\..\Evil\GalaxyClient.exe", LaunchPlanValidator.GogArgs(gog)!);
        Assert.False(LaunchPlanValidator.Validate(wrongExe, gog, probe).Allowed);

        var injected = new LaunchPlan.LauncherExe(probe.LauncherExe!, ["/launchViaAutostart", "/gameId=1207658924\" /evil", "/command=runGame", @"/path=C:\GOG Games\Witcher"]);
        Assert.False(LaunchPlanValidator.Validate(injected, gog, probe).Allowed);

        var escape = new LaunchPlan.GameExe(@"C:\GOG Games\Witcher\..\..\Windows\notepad.exe", [], @"C:\GOG Games\Witcher");
        Assert.False(LaunchPlanValidator.Validate(escape, gog, probe).Allowed);

        var bnet = new DetectedGame(SourceId.BattleNet, "Pro & calc", "x", @"C:\x");
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.LauncherExe(@"C:\B\Battle.net.exe", ["--exec=launch Pro & calc"]), bnet,
            new SourceProbe(true, @"C:\B", @"C:\B\Battle.net.exe")).Allowed);
    }

    [Fact]
    public async Task Runner_drops_games_whose_ids_fail_the_pattern()
    {
        var r = await new DetectionRunner(new FakeRawHost()).RunAsync(new LyingSource(), TestContext.Current.CancellationToken);

        Assert.Equal(["Real"], r.Games.Select(g => g.Title));
        Assert.Equal(2, r.Rejected);
    }

    private abstract class TestSource : SourceBase
    {
        public override SourceId Id => SourceId.Steam;

        public override string DisplayName => GetType().Name;

        public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create();

        public override SourceProbe Probe(IReadOnlyHost host) => new(true);

        public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) => new LaunchPlan.Uri("steam", "x");
    }

    private sealed class ThrowingSource : TestSource
    {
        protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class HangingSource : TestSource
    {
        protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
        {
            Thread.Sleep(5_000);
            return [];
        }
    }

    private sealed class SneakySource : TestSource
    {
        protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
        {
            foreach (var path in new[] { Fixtures.SteamRoot + @"\config\loginusers.vdf", @"\\attacker\share\x" })
            {
                try
                {
                    host.ReadAllBytes(path, 1024);
                }
                catch (ReadDeniedException)
                {
                    // A buggy or hostile source hiding the refusal.
                }
            }

            return [];
        }
    }

    private sealed class LyingSource : TestSource
    {
        protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct) =>
        [
            new(SourceId.Steam, "10", "Real", @"C:\a"),
            new(SourceId.Steam, "10 && calc", "Fake", @"C:\b"),
            new(SourceId.Epic, "10", "Wrong source", @"C:\c"),
        ];
    }

    [Fact]
    public void Link_inside_an_allowed_folder_cannot_reach_a_denied_file()
    {
        var machine = Fixtures.FullMachine();
        var link = Fixtures.SteamRoot + @"\steamapps\appmanifest_999.acf";
        machine.File(link, "placeholder");
        machine.Links[link] = Fixtures.CanaryFiles[0];
        var host = new GuardedHost(machine, ReadPolicy.Create(files: [Fixtures.SteamRoot + @"\steamapps\*.acf"]));

        Assert.Throws<ReadDeniedException>(() => host.ReadAllText(link, 1024));
        Assert.DoesNotContain(Fixtures.CanaryFiles[0], machine.FilesRead, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(host.DeniedLog, d => d.Contains("config.vdf", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Link_to_another_allowed_file_is_read()
    {
        var machine = Fixtures.FullMachine();
        var link = Fixtures.SteamRoot + @"\steamapps\appmanifest_998.acf";
        var target = Fixtures.SteamRoot + @"\steamapps\real_998.acf";
        machine.File(link, "placeholder").File(target, "real");
        machine.Links[link] = target;
        var host = new GuardedHost(machine, ReadPolicy.Create(files: [Fixtures.SteamRoot + @"\steamapps\*.acf"]));

        Assert.Equal("real", host.ReadAllText(link, 1024));
        Assert.Empty(host.DeniedLog);
    }
}
