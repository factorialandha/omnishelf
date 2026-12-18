using Omnishelf.App.Input;
using Omnishelf.App.Services;
using Omnishelf.Platform.Windows;

namespace Omnishelf.App.Tests;

/// <summary>A TV with a PC monitor beside it: 4K at 60 or 120 Hz, HDR, two screens, a controller with half a battery.</summary>
internal sealed class FakeTvSystem : ITvSystem
{
    public const string Device = @"\\.\DISPLAY2";

    public List<DisplayMode> Modes { get; } =
    [
        new(3840, 2160, 120), new(3840, 2160, 60), new(2560, 1440, 120), new(2560, 1440, 60),
        new(1920, 1080, 120), new(1920, 1080, 60), new(1280, 720, 60), new(800, 600, 60),
    ];

    public DisplayMode Current { get; set; } = new(1920, 1080, 60);

    public DisplayMode Saved { get; set; } = new(1920, 1080, 60);

    public bool HdrSupported { get; set; } = true;

    public bool Hdr { get; set; }

    public int Screens { get; set; } = 2;

    public ScreenTopology Topology { get; set; } = ScreenTopology.Extend;

    public bool Accepts { get; set; } = true;

    public float Volume { get; set; } = 0.62f;

    public bool Muted { get; set; }

    public ControllerBattery? Battery { get; set; } = ControllerBattery.Medium;

    public List<string> Calls { get; } = [];

    public string? DeviceForWindow(nint hwnd) => Device;

    public DisplayInfo? ReadDisplay(string device) => device == Device
        ? new DisplayInfo(device, "LG TV SSCR2", Current, Saved, Modes, HdrSupported, Hdr, Screens, Topology)
        : null;

    public bool ApplyMode(string device, DisplayMode mode, bool persist)
    {
        Calls.Add($"mode {mode.Width}x{mode.Height}@{mode.RefreshHz}{(persist ? " saved" : "")}");
        if (!Accepts || !Modes.Contains(mode))
        {
            return false;
        }

        Current = mode;
        if (persist)
        {
            Saved = mode;
        }

        return true;
    }

    public bool RestoreSavedMode(string device)
    {
        Calls.Add("restore");
        Current = Saved;
        return true;
    }

    public bool SetHdr(string device, bool on)
    {
        Calls.Add($"hdr {on}");
        Hdr = on;
        return Accepts;
    }

    public bool SetTopology(ScreenTopology topology)
    {
        Calls.Add($"screens {topology}");
        Topology = topology;
        return Accepts;
    }

    public AudioOutput? ReadAudio() => new("LG TV SSCR2 (HDMI)", Volume, Muted);

    public bool SetVolume(float level)
    {
        Volume = level;
        return true;
    }

    public bool SetMute(bool muted)
    {
        Muted = muted;
        return true;
    }

    public ControllerBattery? ReadBattery() => Battery;
}
