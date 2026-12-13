using System.Text.RegularExpressions;
using Omnishelf.App.Input;
using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>TV mode: holding View + Menu over a game brings Omnishelf back, under the limits the security review set.</summary>
public sealed partial class ComeBackTests
{
    private static readonly TimeSpan Ms100 = TimeSpan.FromMilliseconds(100);

    [Fact]
    public void The_hold_fires_once_after_a_second_and_a_half()
    {
        var hold = new ComeBackHold();
        var t = TimeSpan.Zero;
        Assert.False(hold.Update(true, true, t));
        Assert.False(hold.Update(true, true, t + TimeSpan.FromMilliseconds(1400)));
        Assert.True(hold.Update(true, true, t + TimeSpan.FromMilliseconds(1500)));
        Assert.False(hold.Update(true, true, t + TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void It_rearms_only_after_both_buttons_are_released()
    {
        var hold = new ComeBackHold();
        Assert.True(Hold(hold, TimeSpan.Zero));

        // Letting go of one button and pressing it again isn't a new hold.
        Assert.False(hold.Update(true, false, TimeSpan.FromSeconds(3)));
        Assert.False(Hold(hold, TimeSpan.FromSeconds(4)));

        Assert.False(hold.Update(false, false, TimeSpan.FromSeconds(10)));
        Assert.True(Hold(hold, TimeSpan.FromSeconds(11)));
    }

    [Fact]
    public void One_button_alone_or_a_short_press_does_nothing()
    {
        var hold = new ComeBackHold();
        for (var t = TimeSpan.Zero; t < TimeSpan.FromSeconds(3); t += Ms100)
        {
            Assert.False(hold.Update(true, false, t));
            Assert.False(hold.Update(false, true, t));
        }

        // Both for a second, one let go, both again: the time starts over.
        Assert.False(hold.Update(true, true, TimeSpan.FromSeconds(4)));
        Assert.False(hold.Update(true, true, TimeSpan.FromSeconds(5)));
        Assert.False(hold.Update(true, false, TimeSpan.FromSeconds(5.1)));
        Assert.False(hold.Update(true, true, TimeSpan.FromSeconds(5.2)));
        Assert.False(hold.Update(true, true, TimeSpan.FromSeconds(6.6)));
    }

    private static bool Hold(ComeBackHold hold, TimeSpan from)
    {
        var fired = false;
        for (var t = from; t <= from + TimeSpan.FromSeconds(2); t += Ms100)
        {
            fired |= hold.Update(true, true, t);
        }

        return fired;
    }

    [Theory]
    [InlineData(true, true, true, false, true)]
    [InlineData(false, true, true, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, true, true, false)]
    public void The_watch_runs_only_with_the_switch_on_in_tv_mode_while_a_game_is_in_front(bool on, bool tv, bool game, bool inFront, bool runs) =>
        Assert.Equal(runs, ComeBackWatch.ShouldRun(on, tv, game, inFront));

    [Fact]
    public void The_watch_reads_view_and_menu_and_fires_on_the_hold() => UiThread.Run(() =>
    {
        var now = TimeSpan.Zero;
        ushort buttons = 0x0030; // View + Menu
        var watch = new ComeBackWatch(user => user == 0 ? new PadReading(buttons, 0, 0, 0) : null, () => now);
        var held = 0;
        watch.Held += (_, _) => held++;

        watch.Update(false);
        Assert.False(watch.IsRunning);
        for (; now <= TimeSpan.FromSeconds(2); now += Ms100)
        {
            watch.Poll();
        }

        Assert.Equal(1, held);

        // Stopping forgets the hold; Menu alone (or any other button) never fires.
        buttons = 0x0010;
        for (; now <= TimeSpan.FromSeconds(6); now += Ms100)
        {
            watch.Poll();
        }

        Assert.Equal(1, held);
    });

    private sealed class FakeWindows : IComeBackAccess
    {
        public int Foreground { get; set; } = 42;

        public bool OursInFront { get; set; }

        /// <summary>Another window comes in front after this many reads of the foreground.</summary>
        public int SwitchAfterReads { get; set; } = int.MaxValue;

        private int reads;

        public bool Elevated { get; set; }

        public bool Alt { get; set; }

        public bool Allows { get; set; } = true;

        public int Taps { get; private set; }

        public int Asks { get; private set; }

        public nint ForegroundWindow() => OursInFront ? 7 : ++reads > SwitchAfterReads ? 200 : 100;

        public int ProcessOf(nint hwnd) => hwnd == 100 ? Foreground : 999;

        public bool IsElevated(nint hwnd) => Elevated;

        public bool AltIsDown() => Alt;

        public void TapAlt() => Taps++;

        public bool BringForward(nint hwnd)
        {
            Asks++;
            return Allows && Taps > 0;
        }
    }

    private static readonly int[] Game = [42, 43];

    [Fact]
    public void Over_the_game_it_taps_alt_once_and_comes_back()
    {
        var win = new FakeWindows();
        var logged = new List<ComeBackOutcome>();
        var shortcut = new ComeBackShortcut(win, () => true, () => true, logged.Add);
        Assert.Equal(ComeBackOutcome.Returned, shortcut.Return(7, Game));
        Assert.Equal(1, win.Taps);
        Assert.Equal(1, win.Asks);
        Assert.Equal([ComeBackOutcome.Returned], logged);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Switched_off_or_out_of_tv_mode_it_never_sends_a_key(bool on, bool tv)
    {
        var win = new FakeWindows();
        var shortcut = new ComeBackShortcut(win, () => on, () => tv);
        Assert.Equal(ComeBackOutcome.Off, shortcut.Return(7, Game));
        Assert.Equal(0, win.Taps);
        Assert.Equal(0, win.Asks);
    }

    [Fact]
    public void Over_anything_but_the_game_it_only_asks()
    {
        var win = new FakeWindows { Foreground = 99 };
        var shortcut = new ComeBackShortcut(win, () => true, () => true);
        Assert.Equal(ComeBackOutcome.NotOverGame, shortcut.Return(7, Game));
        Assert.Equal(ComeBackOutcome.NotOverGame, shortcut.Return(7, []));
        Assert.Equal(0, win.Taps);
        Assert.Equal(2, win.Asks);
    }

    [Fact]
    public void Over_an_elevated_game_or_with_alt_held_it_only_asks()
    {
        var elevated = new FakeWindows { Elevated = true };
        Assert.Equal(ComeBackOutcome.Elevated, new ComeBackShortcut(elevated, () => true, () => true).Return(7, Game));
        Assert.Equal(0, elevated.Taps);

        var alt = new FakeWindows { Alt = true };
        Assert.Equal(ComeBackOutcome.AltHeld, new ComeBackShortcut(alt, () => true, () => true).Return(7, Game));
        Assert.Equal(0, alt.Taps);
    }

    [Fact]
    public void If_another_window_comes_in_front_before_the_tap_it_only_asks()
    {
        var win = new FakeWindows { SwitchAfterReads = 1 };
        Assert.Equal(ComeBackOutcome.NotOverGame, new ComeBackShortcut(win, () => true, () => true).Return(7, Game));
        Assert.Equal(0, win.Taps);
        Assert.Equal(1, win.Asks);
    }

    [Fact]
    public void Already_in_front_or_refused_it_says_so()
    {
        var front = new FakeWindows { OursInFront = true };
        Assert.Equal(ComeBackOutcome.AlreadyInFront, new ComeBackShortcut(front, () => true, () => true).Return(7, Game));
        Assert.Equal(0, front.Taps);

        var refused = new FakeWindows { Allows = false };
        Assert.Equal(ComeBackOutcome.Refused, new ComeBackShortcut(refused, () => true, () => true).Return(7, Game));
        Assert.Equal(1, refused.Taps);
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Omnishelf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    private static IEnumerable<(string Path, string Text)> Sources() =>
        Directory.EnumerateFiles(RepoFile("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (f, File.ReadAllText(f)));

    [Fact]
    public void Input_is_synthesised_in_one_method_and_only_as_alt()
    {
        var files = Sources().Where(s => s.Text.Contains("SendInput", StringComparison.Ordinal)).ToList();
        var only = Assert.Single(files);
        Assert.EndsWith("WindowsComeBack.cs", only.Path, StringComparison.Ordinal);

        // Every SendInput call sits in TapAlt; the only other mention is the import.
        var text = only.Text;
        var tapStart = text.IndexOf("public static void TapAlt()", StringComparison.Ordinal);
        Assert.True(tapStart >= 0);
        var tapEnd = text.IndexOf("\n    }\n", tapStart, StringComparison.Ordinal);
        var outside = text[..tapStart] + text[tapEnd..];
        Assert.Equal(["private static extern uint SendInput("], SendInputMentions().Matches(outside).Select(m => m.Value));

        // The only key it can name is Alt (VK_MENU), and no other virtual-key constant exists in the file.
        Assert.Matches(@"private const ushort VkMenu = 0x12;", text);
        Assert.Equal(["VkMenu"], VirtualKeyConstants().Matches(text).Select(m => m.Groups[1].Value).Distinct());
        Assert.All(KeyCalls().Matches(text), m => Assert.Equal("VkMenu", m.Groups[1].Value));
    }

    [Fact]
    public void Nothing_ever_vibrates_or_writes_to_a_controller() =>
        Assert.DoesNotContain(Sources(), s => s.Text.Contains("XInputSetState", StringComparison.Ordinal));

    [GeneratedRegex(@"private static extern uint SendInput\(|SendInput\(")]
    private static partial Regex SendInputMentions();

    [GeneratedRegex(@"const ushort (Vk\w+)")]
    private static partial Regex VirtualKeyConstants();

    [GeneratedRegex(@"Key\((\w+),")]
    private static partial Regex KeyCalls();
}
