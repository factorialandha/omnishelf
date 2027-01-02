using System.Threading.Channels;
using Omnishelf.Core.Sources;
using Omnishelf.Core.Tracking;
using Xunit;

namespace Omnishelf.Tests;

public sealed class TrackingTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 21, 20, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    /// <summary>Reports each wait the tracker starts; a wait ends only when the test fires it.</summary>
    private sealed class TimerClock : TimeProvider
    {
        private readonly Channel<TimeSpan> waits = Channel.CreateUnbounded<TimeSpan>();
        private Action fireLast = () => { };

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            fireLast = () => callback(state);
            waits.Writer.TryWrite(dueTime);
            return new Timer();
        }

        public async Task<TimeSpan> NextWaitAsync(CancellationToken ct) =>
            await waits.Reader.ReadAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);

        public void FireLast() => fireLast();

        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeProcesses : IProcessSnapshot
    {
        public List<RunningProcess> Running { get; } = [];

        public IReadOnlyList<RunningProcess> Capture() => [.. Running];
    }

    private static readonly DetectedGame Dota = new(SourceId.Steam, "570", "Dota 2", @"C:\Steam\steamapps\common\dota 2 beta");
    private static readonly DetectedGame Minecraft = new(SourceId.Xbox, "Microsoft.MinecraftUWP_8wekyb3d8bbwe", "Minecraft", @"C:\XboxGames\Minecraft\Content");

    [Fact]
    public async Task Running_sessions_are_reported_after_every_poll_so_they_can_be_saved()
    {
        var procs = new FakeProcesses();
        procs.Running.Add(new RunningProcess(42, @"C:\Steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe", null));
        var tracker = new SessionTracker(procs, TimeProvider.System);
        tracker.Begin(Dota);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        IReadOnlyList<PlaySession>? reported = null;

        await tracker.RunAsync(_ => { }, stop.Token, running =>
        {
            reported = running;
            stop.Cancel();
        });

        Assert.Equal(SessionState.Running, Assert.Single(reported!).State);
    }

    [Fact]
    public async Task A_game_launched_during_the_idle_wait_is_checked_right_away()
    {
        var time = new TimerClock();
        var procs = new FakeProcesses();
        var tracker = new SessionTracker(procs, time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var seen = new TaskCompletionSource<SessionState>();
        var loop = tracker.RunAsync(s => seen.TrySetResult(s.State), stop.Token);
        Assert.Equal(SessionTracker.SlowPoll, await time.NextWaitAsync(stop.Token));

        // Launched and up while the tracker is in its 30 s idle wait; the game may be closed again before that ends.
        procs.Running.Add(new RunningProcess(42, @"C:\Steam\steamapps\common\dota 2 beta\dota2.exe", null));
        tracker.Begin(Dota);

        Assert.Equal(SessionTracker.StartingPoll, await time.NextWaitAsync(stop.Token));
        time.FireLast();
        Assert.Equal(SessionState.Running, await seen.Task.WaitAsync(TimeSpan.FromSeconds(10), stop.Token));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    [Fact]
    public void Session_runs_then_closes_with_playtime()
    {
        var clock = new ManualClock();
        var procs = new FakeProcesses();
        var tracker = new SessionTracker(procs, clock);
        var s = tracker.Begin(Dota);

        Assert.Empty(tracker.Poll());
        Assert.Equal(SessionState.Starting, s.State);
        Assert.Equal(SessionTracker.StartingPoll, tracker.NextDelay);

        clock.Advance(TimeSpan.FromSeconds(10));
        procs.Running.Add(new RunningProcess(42, @"C:\Steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe", null));
        Assert.Single(tracker.Poll());
        Assert.Equal(SessionState.Running, s.State);
        Assert.Equal(SessionTracker.FastPoll, tracker.NextDelay);

        clock.Advance(TimeSpan.FromMinutes(30));
        tracker.Poll();
        Assert.Equal(SessionTracker.SlowPoll, tracker.NextDelay);

        procs.Running.Clear();
        clock.Advance(TimeSpan.FromSeconds(30));
        tracker.Poll();
        Assert.Equal(SessionState.Running, s.State); // one miss is a grace poll
        clock.Advance(TimeSpan.FromSeconds(30));
        tracker.Poll();
        Assert.Equal(SessionState.Closed, s.State);
        Assert.Equal(TimeSpan.FromMinutes(30), s.Played);
        Assert.Empty(tracker.Active);
    }

    [Fact]
    public void Stop_waiting_drops_a_starting_game_but_not_a_running_one()
    {
        var clock = new ManualClock();
        var procs = new FakeProcesses();
        var tracker = new SessionTracker(procs, clock);
        var waiting = tracker.Begin(Minecraft, SessionTracker.UserStartWindow);
        var running = tracker.Begin(Dota);
        procs.Running.Add(new RunningProcess(42, @"C:\Steam\steamapps\common\dota 2 beta\dota2.exe", null));
        tracker.Poll();

        Assert.Same(waiting, tracker.StopWaiting(Minecraft));
        Assert.Equal(SessionState.Failed, waiting.State);
        Assert.Null(tracker.StopWaiting(Dota));
        Assert.Equal(SessionState.Running, running.State);
        Assert.Same(running, Assert.Single(tracker.Active));
    }

    [Fact]
    public void Nothing_starts_within_two_minutes_is_failed()
    {
        var clock = new ManualClock();
        var tracker = new SessionTracker(new FakeProcesses(), clock);
        var s = tracker.Begin(Dota);
        clock.Advance(SessionTracker.StartupWindow);
        tracker.Poll();
        Assert.Equal(SessionState.Failed, s.State);
        Assert.Equal(TimeSpan.Zero, s.Played);
    }

    [Theory]
    [InlineData(@"C:\Steam\steamapps\common\dota 2 beta\dota2.exe", true)]
    [InlineData(@"c:\steam\STEAMAPPS\common\Dota 2 Beta\bin\dota2.exe", true)]
    [InlineData(@"C:\Steam\steamapps\common\dota 2 beta2\x.exe", false)] // sibling folder sharing a prefix
    [InlineData(@"C:\Steam\steam.exe", false)]
    [InlineData(null, false)]
    public void Matches_only_inside_the_install_folder(string? image, bool expected) =>
        Assert.Equal(expected, SessionTracker.Matches(Dota, new RunningProcess(1, image, null)));

    [Fact]
    public void Drive_root_install_matches_nothing() =>
        Assert.False(SessionTracker.Matches(Dota with { InstallPath = @"D:\" }, new RunningProcess(1, @"D:\anything.exe", null)));

    [Fact]
    public void Xbox_matches_by_package_family_not_path()
    {
        Assert.True(SessionTracker.Matches(Minecraft, new RunningProcess(1, @"C:\Program Files\WindowsApps\x\Minecraft.Windows.exe", "Microsoft.MinecraftUWP_8wekyb3d8bbwe")));
        Assert.False(SessionTracker.Matches(Minecraft, new RunningProcess(1, @"C:\XboxGames\Minecraft\Content\Minecraft.Windows.exe", null)));
    }

    [Fact]
    public void Launching_twice_keeps_one_session()
    {
        var tracker = new SessionTracker(new FakeProcesses(), new ManualClock());
        Assert.Same(tracker.Begin(Dota), tracker.Begin(Dota));
        Assert.Single(tracker.Active);
    }

    [Fact]
    public void User_finished_launch_gets_a_longer_startup_window()
    {
        var clock = new ManualClock();
        var tracker = new SessionTracker(new FakeProcesses(), clock);
        var s = tracker.Begin(Dota, SessionTracker.UserStartWindow);
        clock.Advance(TimeSpan.FromMinutes(5));
        tracker.Poll();
        Assert.Equal(SessionState.Starting, s.State);
        Assert.Equal(SessionTracker.WaitingPoll, tracker.NextDelay);
        clock.Advance(TimeSpan.FromMinutes(5));
        tracker.Poll();
        Assert.Equal(SessionState.Failed, s.State);
    }
}
