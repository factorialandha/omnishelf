using Omnishelf.App.Input;
using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;
using Omnishelf.Platform.Windows;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>
/// TV mode must never leave the PC worse off: the desktop's screen settings come back (on leaving TV mode,
/// on quitting, and on the next start after a crash), Omnishelf never keeps the PC awake, and the
/// controller still works after hours idle or asleep.
/// </summary>
[Collection("App folders")]
public sealed class TvSafetyTests
{
    private static readonly DisplayMode Desktop = new(1920, 1080, 60);
    private static readonly DisplayMode Tv = new(3840, 2160, 120);

    /// <summary>A TV left as TV mode set it: 4K 120 Hz for now, HDR on, TV only; the revert file holds the desktop's.</summary>
    private static (FakeTvSystem Tv, DisplayRevertFile File) LeftInTvState()
    {
        var file = new DisplayRevertFile(Path.Combine(Path.GetTempPath(), $"omnishelf-tvsafety-{Guid.NewGuid():N}"));
        Assert.True(file.Save(new DisplayRevert(FakeTvSystem.Device, Desktop, true, false, ScreenTopology.Extend)));
        var tv = new FakeTvSystem { Current = Tv, Hdr = true, Topology = ScreenTopology.External };
        return (tv, file);
    }

    private static void AssertDesktopBack(FakeTvSystem tv, DisplayRevertFile file)
    {
        Assert.Equal(Desktop, tv.Current);
        Assert.Equal(Desktop, tv.Saved); // A "for now" change never became the saved mode.
        Assert.False(tv.Hdr);
        Assert.Equal(ScreenTopology.Extend, tv.Topology);
        Assert.Null(file.Load());
    }

    private static void WithRevertFile(DisplayRevertFile file, Action body)
    {
        var old = LibraryViewModel.RevertFile;
        LibraryViewModel.RevertFile = file;
        try
        {
            body();
        }
        finally
        {
            LibraryViewModel.RevertFile = old;
        }
    }

    [Fact]
    public void Leaving_TV_mode_puts_the_screen_HDR_and_screens_back()
    {
        var (tv, file) = LeftInTvState();
        WithRevertFile(file, () =>
        {
            using var vm = new LibraryViewModel();
            vm.UseTvSystem(tv);
            vm.IsTvMode = true;
            vm.IsTvMode = false;
            AssertDesktopBack(tv, file);
        });
    }

    [Fact]
    public void Quitting_from_TV_mode_puts_everything_back()
    {
        var (tv, file) = LeftInTvState();
        WithRevertFile(file, () =>
        {
            using var vm = new LibraryViewModel();
            vm.UseTvSystem(tv);
            vm.IsTvMode = true;

            // What the window's Closed handler calls.
            vm.RestoreDesktopDisplay();
            AssertDesktopBack(tv, file);
        });
    }

    [Fact]
    public void The_next_start_after_a_crash_puts_everything_back_once()
    {
        var (tv, file) = LeftInTvState();
        WithRevertFile(file, () =>
        {
            // A fresh Omnishelf, as after a crash or power cut: what the window calls before anything shows.
            using var vm = new LibraryViewModel();
            vm.UseTvSystem(tv);
            vm.RestoreDisplayAfterCrash();
            AssertDesktopBack(tv, file);

            // Starting again changes nothing more.
            var calls = tv.Calls.Count;
            vm.RestoreDisplayAfterCrash();
            Assert.Equal(calls, tv.Calls.Count);
        });
    }

    [Fact]
    public void A_screen_that_is_gone_still_gets_its_screens_setting_back()
    {
        var file = new DisplayRevertFile(Path.Combine(Path.GetTempPath(), $"omnishelf-tvsafety-{Guid.NewGuid():N}"));
        Assert.True(file.Save(new DisplayRevert(@"\\.\DISPLAY9", Desktop, true, false, ScreenTopology.Extend)));
        var tv = new FakeTvSystem { Topology = ScreenTopology.External };
        WithRevertFile(file, () =>
        {
            using var vm = new LibraryViewModel();
            vm.UseTvSystem(tv);
            vm.RestoreDisplayAfterCrash();

            // Duplicate/extend is for the whole PC, so it comes back; mode and HDR are never sent to the wrong screen.
            Assert.Equal(["screens Extend"], tv.Calls);
            Assert.Null(file.Load());
        });
    }

    [Fact]
    public void Omnishelf_never_keeps_the_PC_awake()
    {
        // Sleep is the user's and Windows' call: no execution-state flags, power requests or display-required
        // calls anywhere in the app. The power menu's Sleep only asks Windows to sleep.
        string[] blockers = ["SetThreadExecutionState", "PowerCreateRequest", "PowerSetRequest", "ES_SYSTEM_REQUIRED", "ES_DISPLAY_REQUIRED", "ES_AWAYMODE_REQUIRED", "DisplayRequest"];
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Omnishelf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var src = Path.Combine(dir!.FullName, "src");
        var hits = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => blockers.Where(b => File.ReadAllText(f).Contains(b, StringComparison.Ordinal)).Select(b => $"{Path.GetRelativePath(src, f)}: {b}"))
            .ToList();
        Assert.Empty(hits);
    }

    private sealed class FakePad
    {
        public PadReading? Reading { get; set; }

        public TimeSpan Now { get; set; }

        public int Reads { get; private set; }

        public PadReading? Read(uint user)
        {
            Reads++;
            return user == 0 ? Reading : null;
        }
    }

    [Fact]
    public void The_controller_works_again_after_hours_switched_off()
    {
        var pad = new FakePad();
        var gamepad = new XInputGamepad(pad.Read, () => pad.Now);
        var pressed = new List<PadButton>();
        gamepad.Pressed += (_, b) => pressed.Add(b);

        // Five hours with no controller (it turned itself off): only checked about four times a second.
        var frame = TimeSpan.FromMilliseconds(16);
        const int Polls = 5 * 60 * 60 * 60;
        for (var i = 0; i < Polls; i++)
        {
            gamepad.Poll();
            pad.Now += frame;
        }

        // One look at the four controller slots every 16th tick, never a busy loop.
        Assert.Equal(Polls / 16 * 4, pad.Reads);

        // Switched back on and A pressed: seen within a quarter of a second.
        pad.Reading = new PadReading(0x1000, 0, 0, 0);
        for (var i = 0; i < 16; i++)
        {
            gamepad.Poll();
            pad.Now += frame;
        }

        Assert.Equal([PadButton.A], pressed);
    }

    [Fact]
    public void A_button_held_into_sleep_is_not_stuck_after_waking()
    {
        var pad = new FakePad { Reading = new PadReading(0x0002, 0, 0, 0) };
        var gamepad = new XInputGamepad(pad.Read, () => pad.Now);
        var pressed = new List<PadButton>();
        gamepad.Pressed += (_, b) => pressed.Add(b);

        // Down held as the PC went to sleep.
        gamepad.Poll();
        Assert.Equal([PadButton.Down], pressed);

        // Eight hours later the PC wakes; the controller reconnects with nothing held.
        pad.Now += TimeSpan.FromHours(8);
        gamepad.Reset();
        pad.Reading = new PadReading(0, 0, 0, 0);
        gamepad.Poll();
        Assert.Equal([PadButton.Down], pressed); // No ghost repeat of the old Down.

        // Each press after waking is one press.
        pad.Reading = new PadReading(0x0002, 0, 0, 0);
        gamepad.Poll();
        pad.Reading = new PadReading(0, 0, 0, 0);
        pad.Now += TimeSpan.FromMilliseconds(16);
        gamepad.Poll();
        pad.Reading = new PadReading(0x1000, 0, 0, 0);
        pad.Now += TimeSpan.FromMilliseconds(16);
        gamepad.Poll();
        Assert.Equal([PadButton.Down, PadButton.Down, PadButton.A], pressed);
    }

    [Fact]
    public void A_controller_on_another_slot_after_reconnecting_is_found()
    {
        PadReading? onSlot2 = null;
        var now = TimeSpan.Zero;
        var gamepad = new XInputGamepad(u => u == 2 ? onSlot2 : null, () => now);
        var pressed = new List<PadButton>();
        gamepad.Pressed += (_, b) => pressed.Add(b);
        gamepad.Poll();
        onSlot2 = new PadReading(0x2000, 0, 0, 0); // B
        gamepad.Reset();
        gamepad.Poll();
        Assert.Equal([PadButton.B], pressed);
    }
}
