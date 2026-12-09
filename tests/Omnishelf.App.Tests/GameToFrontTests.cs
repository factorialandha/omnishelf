using Omnishelf.App.Services;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class GameToFrontTests
{
    private const nint Ours = 100;
    private const int OurPid = 1;
    private const int GamePid = 42;
    private const int LauncherPid = 7;
    private const int BrowserPid = 9;
    private const nint GameHwnd = 200;
    private const int ShellPid = 3;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A desktop with a z-order: whoever is in front, and Windows' rule that only the window in front may hand it on.</summary>
    private sealed class Desktop : IForegroundAccess
    {
        public List<TopWindow> Open { get; } = [new(Ours, OurPid, true, false, false, false, false, 1920, 1080)];

        public nint Front { get; set; } = Ours;

        public bool Shell { get; set; }

        public List<nint> Brought { get; } = [];

        public IReadOnlyList<TopWindow> Windows() => [.. Open];

        public int ForegroundProcessId() => Shell ? ShellPid : Open.FirstOrDefault(w => w.Handle == Front)?.ProcessId ?? 0;

        public bool IsForeground(nint hwnd) => !Shell && Front == hwnd;

        public bool ShellIsForeground() => Shell;

        public bool BringForward(nint hwnd)
        {
            Brought.Add(hwnd);
            Front = hwnd;
            Shell = false;
            return true;
        }

        public void Show(nint hwnd, int pid) => Open.Add(new(hwnd, pid, true, false, false, false, false, 1920, 1080));
    }

    private static (GameToFront front, Desktop desk, Clock clock, PlaySession session) Running()
    {
        var desk = new Desktop();
        var clock = new Clock();
        var front = new GameToFront(desk, clock, () => Ours);
        var procs = new Procs();
        var tracker = new SessionTracker(procs, clock);
        var s = tracker.Begin(new DetectedGame(SourceId.Steam, "570", "Dota 2", @"C:\Games\Dota"));
        procs.Running.Add(new RunningProcess(GamePid, @"C:\Games\Dota\dota2.exe", null));
        tracker.Poll();
        return (front, desk, clock, s);
    }

    private sealed class Procs : IProcessSnapshot
    {
        public List<RunningProcess> Running { get; } = [];

        public IReadOnlyList<RunningProcess> Capture() => [.. Running];
    }

    [Fact]
    public void A_game_that_opens_behind_Omnishelf_is_brought_in_front()
    {
        var (front, desk, _, s) = Running();
        front.Start(s);
        Assert.Empty(desk.Brought); // no window yet: keep looking
        Assert.True(front.IsBusy);

        desk.Show(GameHwnd, GamePid);
        front.Tick();
        Assert.Equal([GameHwnd], desk.Brought);
        Assert.Equal(GameHwnd, desk.Front);

        // Once it's in front, it's never pushed again, even if the user comes back to Omnishelf.
        desk.Front = Ours;
        front.Tick();
        Assert.Single(desk.Brought);
    }

    [Fact]
    public void A_game_already_in_front_is_left_alone()
    {
        var (front, desk, _, s) = Running();
        desk.Show(GameHwnd, GamePid);
        desk.Front = GameHwnd;
        front.Start(s);
        Assert.Empty(desk.Brought);
    }

    [Fact]
    public void Nothing_is_taken_from_a_window_the_user_went_to()
    {
        var (front, desk, clock, s) = Running();
        desk.Show(GameHwnd, GamePid);
        desk.Show(300, BrowserPid);
        desk.Front = 300;
        front.Start(s);
        clock.Now += GameToFront.PushFor;
        front.Tick();
        Assert.Empty(desk.Brought);

        // When the game closes, Omnishelf doesn't jump over the browser either.
        var backs = 0;
        front.ComeBack += (_, _) => backs += front.TakeBack() ? 1 : 0;
        desk.Open.RemoveAll(w => w.Handle == GameHwnd);
        for (var i = 0; i < GameToFront.MissesBeforeBack; i++)
        {
            front.Tick();
        }

        Assert.Equal(0, backs);
        Assert.Equal(300, desk.Front);
        Assert.False(front.IsBusy);
    }

    [Fact]
    public void When_the_game_closes_Omnishelf_comes_back_over_the_desktop_or_the_launcher()
    {
        foreach (var overLauncher in new[] { false, true })
        {
            var (front, desk, _, s) = Running();
            desk.Show(GameHwnd, GamePid);
            front.Start(s, () => [LauncherPid]);
            var cameBack = false;
            front.ComeBack += (_, _) => cameBack = front.TakeBack();

            desk.Open.RemoveAll(w => w.Handle == GameHwnd);
            if (overLauncher)
            {
                desk.Show(400, LauncherPid);
                desk.Front = 400;
            }
            else
            {
                desk.Shell = true;
            }

            for (var i = 0; i < GameToFront.MissesBeforeBack - 1; i++)
            {
                front.Tick();
            }

            Assert.False(cameBack); // a restart flickers: wait a moment
            front.Tick();
            Assert.True(cameBack);
            Assert.Equal(Ours, desk.Front);
            Assert.False(front.IsBusy);
        }
    }

    [Fact]
    public void A_stub_that_hands_over_to_the_real_game_does_not_end_it()
    {
        var (front, desk, _, s) = Running();
        front.Start(s);
        var backs = 0;
        front.ComeBack += (_, _) => backs++;

        // The stub never shows a window, so having none isn't "closed".
        for (var i = 0; i < 10; i++)
        {
            front.Tick();
        }

        Assert.Equal(0, backs);
        Assert.True(front.IsBusy);
    }

    [Fact]
    public void The_tracker_closing_the_session_brings_Omnishelf_back_and_stop_forgets_it()
    {
        var (front, desk, _, s) = Running();
        desk.Show(GameHwnd, GamePid);
        front.Start(s);
        var backs = 0;
        front.ComeBack += (_, _) => backs++;
        front.SessionClosed(s);
        Assert.Equal(1, backs);
        Assert.False(front.IsBusy);

        front.Start(s);
        front.Stop();
        front.SessionClosed(s);
        Assert.Equal(1, backs);
    }

    [Fact]
    public void Big_picture_is_watched_like_a_game_and_Omnishelf_comes_back_over_steam_when_it_closes()
    {
        const nint Bpm = 300;
        const nint SteamWindow = 301;
        const int SteamPid = 55;
        var desk = new Desktop();
        var front = new GameToFront(desk, new Clock(), () => Ours);
        var backs = 0;
        front.ComeBack += (_, _) => backs++;
        IReadOnlyCollection<int> SteamIds() => [SteamPid];
        front.StartApp(SteamIds, GameWindow.PickFullScreen, SteamIds);

        // Steam's desktop window isn't Big Picture: not pushed, not "closed".
        desk.Open.Add(new(SteamWindow, SteamPid, true, false, false, false, false, 1920, 1040));
        front.Tick();
        Assert.Empty(desk.Brought);

        desk.Open.Add(new(Bpm, SteamPid, true, false, false, false, false, 1920, 1080, FullScreen: true));
        front.Tick();
        Assert.Equal([Bpm], desk.Brought);

        // Closed: Steam's own window is in front, which Omnishelf may come back over.
        desk.Open.RemoveAll(w => w.Handle == Bpm);
        desk.Front = SteamWindow;
        for (var i = 0; i < GameToFront.MissesBeforeBack; i++)
        {
            front.Tick();
        }

        Assert.Equal(1, backs);
        Assert.False(front.IsBusy);
        Assert.True(front.TakeBack());
        Assert.Equal(Ours, desk.Front);
    }
}
