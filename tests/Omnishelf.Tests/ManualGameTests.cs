using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Omnishelf.Library;
using Omnishelf.Sources.Manual;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>"Added by you": games the user adds by picking an .exe.</summary>
public sealed class ManualGameTests
{
    private const string Exe = @"C:\Games\Hollow Knight\hollow_knight.exe";
    private static readonly string[] Roots = [@"C:\Windows", @"C:\Users\Player\AppData\Local\Omnishelf", @"C:\Program Files\WindowsApps"];

    [Fact]
    public void Ids_are_random_and_have_one_shape()
    {
        var a = IdPatterns.NewManualId();
        Assert.Matches("^m[0-9a-f]{12}$", a);
        Assert.NotEqual(a, IdPatterns.NewManualId());
        Assert.True(IdPatterns.IsValid(SourceId.Manual, a));
        Assert.False(IdPatterns.IsValid(SourceId.Manual, "m0123456789ab\n"));
        Assert.False(IdPatterns.IsValid(SourceId.Manual, "M0123456789AB"));
        Assert.False(IdPatterns.IsValid(SourceId.Manual, "570"));
    }

    [Theory]
    [InlineData(Exe, null)]
    [InlineData(@"D:\Itch\Celeste [v1.4]\Celeste.exe", null)]
    [InlineData(@"\\server\share\game.exe", "Pick a file on this PC's own drives.")]
    [InlineData(@"C:\Games\run.bat", "Only programs (.exe files) can be added.")]
    [InlineData(@"C:\game.exe", "Programs straight in a drive's top folder can't be added. Pick the game's own file in its folder.")]
    [InlineData(@"C:\Windows\System32\cmd.exe", "Omnishelf doesn't run programs from Windows' own folders or from its own folder.")]
    [InlineData(@"c:\windows\notepad.exe", "Omnishelf doesn't run programs from Windows' own folders or from its own folder.")]
    [InlineData(@"C:\Users\Player\AppData\Local\Omnishelf\Update.exe", "Omnishelf doesn't run programs from Windows' own folders or from its own folder.")]
    [InlineData(@"C:\Program Files\WindowsApps\Some.App_1.0_x64__abc\app.exe", "Omnishelf doesn't run files from that folder.")] // Already on the deny list.
    [InlineData(@"C:\Games\..\Windows\notepad.exe", "Omnishelf doesn't run programs from Windows' own folders or from its own folder.")]
    public void Only_a_local_exe_outside_system_and_own_folders_can_be_added(string path, string? refusal) =>
        Assert.Equal(refusal, ManualExe.Refusal(path, Roots));

    [Fact]
    public async Task Lists_only_files_that_still_exist_and_reads_nothing_else()
    {
        var machine = new FakeRawHost().File(Exe, "MZ").File(@"C:\Games\Hollow Knight\other.exe", "MZ");
        var source = new ManualSource(
        [
            new ManualEntry("m0123456789ab", "hollow knight", Exe),
            new ManualEntry("m0123456789ac", "Gone", @"C:\Games\Gone\gone.exe"),
            new ManualEntry("bad id", "Bad", Exe),
        ]);

        var result = await new DetectionRunner(machine).RunAsync(source, TestContext.Current.CancellationToken);
        var game = Assert.Single(result.Games);
        Assert.Equal("m0123456789ab", game.ExternalId);
        Assert.Equal(@"C:\Games\Hollow Knight", game.InstallPath);
        Assert.Equal(Exe, game.GetExtra("exe"));

        // Each path is literal: a sibling file, or a pattern-looking name, matches nothing else.
        Assert.True(source.ReadPolicy.AllowsFile(Exe));
        Assert.False(source.ReadPolicy.AllowsFile(@"C:\Games\Hollow Knight\other.exe"));
        var bracket = new ManualSource([new ManualEntry("m0123456789ad", "Celeste", @"D:\Itch\Celeste [v1.4]\Celeste.exe")]);
        Assert.True(bracket.ReadPolicy.AllowsFile(@"D:\Itch\Celeste [v1.4]\Celeste.exe"));
        Assert.False(bracket.ReadPolicy.AllowsFile(@"D:\Itch\Celeste v\Celeste.exe"));
        Assert.False(bracket.ReadPolicy.AllowsFile(@"D:\Itch\Celeste [v1x4]\Celeste.exe"));
    }

    [Fact]
    public void Runs_exactly_the_added_file_with_no_arguments_after_a_confirm()
    {
        var game = new DetectedGame(SourceId.Manual, "m0123456789ab", "Hollow Knight", @"C:\Games\Hollow Knight",
            new Dictionary<string, string> { ["exe"] = Exe });
        var probe = new SourceProbe(true);
        var plan = new ManualSource([]).PlanLaunch(game, probe);

        var verdict = LaunchPlanValidator.Validate(plan, game, probe);
        Assert.True(verdict.Allowed);
        Assert.True(verdict.NeedsConfirmation);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.GameExe(@"C:\Games\Hollow Knight\other.exe", [], @"C:\Games\Hollow Knight"), game, probe).Allowed);
        Assert.False(LaunchPlanValidator.Validate(new LaunchPlan.GameExe(Exe, ["-x"], @"C:\Games\Hollow Knight"), game, probe).Allowed);
    }

    [Fact]
    public void Playtime_counts_only_the_added_file_not_its_neighbours()
    {
        var game = new DetectedGame(SourceId.Manual, "m0123456789ab", "Hollow Knight", @"C:\Games\Hollow Knight",
            new Dictionary<string, string> { ["exe"] = Exe });
        var procs = new Processes();
        var tracker = new SessionTracker(procs, TimeProvider.System);
        var session = tracker.Begin(game);

        procs.Running.Add(new RunningProcess(1, @"C:\Games\Hollow Knight\crashhandler.exe", null));
        tracker.Poll();
        Assert.Equal(SessionState.Starting, session.State);

        procs.Running.Add(new RunningProcess(2, Exe, null));
        tracker.Poll();
        Assert.Equal(SessionState.Running, session.State);
    }

    [Fact]
    public void Store_adds_lists_and_removes_with_playtime_and_the_confirmation()
    {
        using var store = LibraryStore.OpenInMemory();
        var now = new DateTimeOffset(2026, 11, 23, 2, 0, 0, TimeSpan.Zero);
        store.AddManualGame(new ManualGame("m0123456789ab", "Hollow Knight", Exe), now);
        Assert.Equal([new ManualGame("m0123456789ab", "Hollow Knight", Exe)], store.ManualGames());

        var game = new DetectedGame(SourceId.Manual, "m0123456789ab", "Hollow Knight", @"C:\Games\Hollow Knight");
        var key = GameKey.Of(game);
        store.SyncDetected([game], now);
        store.SetConfirmedExe(key, Exe);
        store.AddSession(key, now, now.AddHours(1));

        store.RemoveManualGame("m0123456789ab");
        Assert.Empty(store.ManualGames());
        Assert.False(store.Stats().ContainsKey(key));
        Assert.Null(store.ConfirmedExe(key));
    }

    [Fact]
    public void A_title_comes_from_the_file_name() =>
        Assert.Equal("hollow knight", ManualSource.TitleFor(Exe));

    private sealed class Processes : IProcessSnapshot
    {
        public List<RunningProcess> Running { get; } = [];

        public IReadOnlyList<RunningProcess> Capture() => [.. Running];
    }
}
