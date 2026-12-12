using Omnishelf.App.Input;
using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;
using Omnishelf.Platform.Windows;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>TV Settings' pure parts: the revert file, the mode lists, the battery and the Windows Settings links.</summary>
public sealed class TvSettingsTests
{
    [Fact]
    public void The_revert_file_round_trips_and_drops_anything_odd()
    {
        var r = new DisplayRevert(@"\\.\DISPLAY2", new DisplayMode(2560, 1440, 165), true, false, ScreenTopology.Extend);
        Assert.Equal(r, DisplayRevert.Parse(r.Serialize()));

        Assert.Null(DisplayRevert.Parse(""));
        Assert.Null(DisplayRevert.Parse("device=\\\\.\\DISPLAY1\n"));
        Assert.Null(DisplayRevert.Parse("device=C:\\evil\nmode=1920x1080@60\n"));
        Assert.Null(DisplayRevert.Parse("device=\\\\.\\DISPLAY\nmode=1920x1080@60\n"));
        Assert.Null(DisplayRevert.Parse("device=\\\\.\\DISPLAY1\nmode=-1920x1080@60\ntopology=99\n"));
        Assert.Null(DisplayRevert.Parse("device=\\\\.\\DISPLAY1\nmode=99999x1080@60\nhdr=yes\n"));
        Assert.Equal(ScreenTopology.External, DisplayRevert.Parse("device=\\\\.\\DISPLAY12\ntopology=External\n")?.Topology);
    }

    [Fact]
    public void The_oldest_value_of_each_setting_is_kept()
    {
        var folder = Directory.CreateTempSubdirectory("omnishelf-revert-").FullName;
        try
        {
            var file = new DisplayRevertFile(folder);
            Assert.True(file.Save(new DisplayRevert(@"\\.\DISPLAY1", new DisplayMode(2560, 1440, 165), true, null, null)));
            Assert.True(file.Save(new DisplayRevert(@"\\.\DISPLAY1", new DisplayMode(3840, 2160, 60), true, false, null)));
            Assert.True(file.Save(new DisplayRevert(@"\\.\DISPLAY1", null, false, true, ScreenTopology.Extend)));
            Assert.Equal(new DisplayRevert(@"\\.\DISPLAY1", new DisplayMode(2560, 1440, 165), true, false, ScreenTopology.Extend), file.Load());
            file.Delete();
            Assert.Null(file.Load());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Sizes_from_720p_up_largest_first_and_rates_highest_first()
    {
        var modes = new FakeTvSystem().Modes;
        Assert.Equal([(3840, 2160), (2560, 1440), (1920, 1080), (1280, 720)], DisplayChoices.Resolutions(modes));
        Assert.Equal([120, 60], DisplayChoices.Rates(modes, 3840, 2160));
        Assert.Equal([60], DisplayChoices.Rates(modes, 1280, 720));

        // A new size keeps the rate if it can, else the nearest below, else the lowest it has.
        Assert.Equal(new DisplayMode(2560, 1440, 120), DisplayChoices.ForSize(modes, 2560, 1440, 120));
        Assert.Equal(new DisplayMode(1280, 720, 60), DisplayChoices.ForSize(modes, 1280, 720, 120));
        Assert.Equal(new DisplayMode(3840, 2160, 60), DisplayChoices.ForSize(modes, 3840, 2160, 30));
        Assert.Null(DisplayChoices.ForSize(modes, 1024, 768, 60));
    }

    [Theory]
    [InlineData(1, 3, ControllerBattery.Wired)]
    [InlineData(0, 0, ControllerBattery.Wired)]
    [InlineData(0xFF, 2, ControllerBattery.Wired)]
    [InlineData(2, 0, ControllerBattery.Empty)]
    [InlineData(3, 1, ControllerBattery.Low)]
    [InlineData(3, 2, ControllerBattery.Medium)]
    [InlineData(2, 3, ControllerBattery.Full)]
    public void Battery_levels_map_from_XInput(byte type, byte level, ControllerBattery expected) =>
        Assert.Equal(expected, XInputGamepad.Battery(type, level));

    [Fact]
    public void Windows_Settings_links_are_a_fixed_list_of_exact_pages()
    {
        Assert.Equal(
            [
                "ms-settings:signinoptions", "ms-settings:powersleep", "ms-settings:bluetooth", "ms-settings:network-wifi",
                "ms-settings:display", "ms-settings:nightlight", "ms-settings:sound", "ms-settings:gaming-gamebar", "ms-settings:windowsupdate",
            ],
            Enum.GetValues<SettingsPage>().Select(WindowsConsolePower.SettingsUri));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsConsolePower.SettingsUri((SettingsPage)99));
    }

    [Fact]
    public void A_kept_TV_mode_is_read_back_only_when_it_is_well_formed()
    {
        Assert.Equal((@"\\.\DISPLAY2", new DisplayMode(3840, 2160, 120)), LibraryViewModel.ParseTvMode(@"\\.\DISPLAY2=3840x2160@120"));
        Assert.Null(LibraryViewModel.ParseTvMode(null));
        Assert.Null(LibraryViewModel.ParseTvMode(""));
        Assert.Null(LibraryViewModel.ParseTvMode("=3840x2160@120"));
        Assert.Null(LibraryViewModel.ParseTvMode(@"\\.\DISPLAY2=3840x2160"));
        Assert.Null(LibraryViewModel.ParseTvMode("x\nmode=1x1@1=3840x2160@120"));
    }
}
