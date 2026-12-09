using System.Globalization;
using Omnishelf.App.Input;
using Omnishelf.Platform.Windows;

namespace Omnishelf.App.Services;

/// <summary>The screen, sound and controller settings TV Settings reads and changes. Replaced in tests.</summary>
public interface ITvSystem
{
    /// <summary>The GDI device name of the screen the window is on.</summary>
    string? DeviceForWindow(nint hwnd);

    DisplayInfo? ReadDisplay(string device);

    bool ApplyMode(string device, DisplayMode mode, bool persist);

    bool RestoreSavedMode(string device);

    bool SetHdr(string device, bool on);

    bool SetTopology(ScreenTopology topology);

    AudioOutput? ReadAudio();

    bool SetVolume(float level);

    bool SetMute(bool muted);

    ControllerBattery? ReadBattery();
}

/// <summary>The real one: Windows display, Core Audio and XInput, all per user, none needing admin.</summary>
public sealed class WindowsTvSystem : ITvSystem
{
    public string? DeviceForWindow(nint hwnd) => WindowsDisplay.DeviceForWindow(hwnd);

    public DisplayInfo? ReadDisplay(string device) => WindowsDisplay.Read(device);

    public bool ApplyMode(string device, DisplayMode mode, bool persist) => WindowsDisplay.ApplyMode(device, mode, persist);

    public bool RestoreSavedMode(string device) => WindowsDisplay.RestoreSavedMode(device);

    public bool SetHdr(string device, bool on) => WindowsDisplay.SetHdr(device, on);

    public bool SetTopology(ScreenTopology topology) => WindowsDisplay.SetTopology(topology);

    public AudioOutput? ReadAudio() => WindowsAudio.Read();

    public bool SetVolume(float level) => WindowsAudio.SetVolume(level);

    public bool SetMute(bool muted) => WindowsAudio.SetMute(muted);

    public ControllerBattery? ReadBattery() => XInputGamepad.ReadBattery();
}

/// <summary>
/// What to put back on the screen: written before any change, so a crash, a power cut or a black TV never
/// leaves the PC stuck. Deleted when the user keeps a change; with "only while in TV mode", kept until TV
/// mode ends. Each field is the value from before Omnishelf first changed it.
/// </summary>
public sealed record DisplayRevert(string Device, DisplayMode? Mode, bool ModeWasSaved, bool? Hdr, ScreenTopology? Topology)
{
    /// <summary>Fields this one doesn't have yet are taken from the change about to happen; the oldest value wins.</summary>
    public DisplayRevert Merge(DisplayRevert older) => older.Device != Device
        ? this
        : new(Device, older.Mode ?? Mode, older.Mode is null ? ModeWasSaved : older.ModeWasSaved, older.Hdr ?? Hdr, older.Topology ?? Topology);

    public string Serialize()
    {
        var c = CultureInfo.InvariantCulture;
        var lines = new List<string> { "device=" + Device };
        if (Mode is { } m)
        {
            lines.Add(string.Create(c, $"mode={m.Width}x{m.Height}@{m.RefreshHz}"));
            lines.Add("modeSaved=" + (ModeWasSaved ? "1" : "0"));
        }

        if (Hdr is { } h)
        {
            lines.Add("hdr=" + (h ? "1" : "0"));
        }

        if (Topology is { } t)
        {
            lines.Add("topology=" + t);
        }

        return string.Join('\n', lines) + "\n";
    }

    /// <summary>Reads what <see cref="Serialize"/> wrote; anything odd is dropped, never guessed.</summary>
    public static DisplayRevert? Parse(string text)
    {
        string? device = null;
        DisplayMode? mode = null;
        var modeSaved = false;
        bool? hdr = null;
        ScreenTopology? topology = null;
        foreach (var raw in text.Split('\n').Take(16))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var value = line[(eq + 1)..];
            switch (line[..eq])
            {
                case "device" when IsDeviceName(value):
                    device = value;
                    break;
                case "mode":
                    mode = ParseMode(value);
                    break;
                case "modeSaved":
                    modeSaved = value == "1";
                    break;
                case "hdr" when value is "0" or "1":
                    hdr = value == "1";
                    break;
                case "topology" when Enum.TryParse<ScreenTopology>(value, out var t) && Enum.IsDefined(t) && !int.TryParse(value, out _):
                    topology = t;
                    break;
            }
        }

        return device is null || (mode is null && hdr is null && topology is null) ? null : new DisplayRevert(device, mode, modeSaved, hdr, topology);
    }

    /// <summary>A GDI display name such as \\.\DISPLAY1, nothing else.</summary>
    internal static bool IsDeviceName(string value) =>
        value.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal) && value.Length is > 11 and <= 16 && value[11..].All(char.IsAsciiDigit);

    private static DisplayMode? ParseMode(string value)
    {
        var x = value.IndexOf('x', StringComparison.Ordinal);
        var at = value.IndexOf('@', StringComparison.Ordinal);
        if (x <= 0 || at <= x)
        {
            return null;
        }

        var c = CultureInfo.InvariantCulture;
        return int.TryParse(value[..x], NumberStyles.None, c, out var w) && int.TryParse(value[(x + 1)..at], NumberStyles.None, c, out var h)
            && int.TryParse(value[(at + 1)..], NumberStyles.None, c, out var hz) && w is > 0 and <= 16384 && h is > 0 and <= 16384 && hz is >= 0 and <= 1000
            ? new DisplayMode(w, h, hz)
            : null;
    }
}

/// <summary>The revert file in %LOCALAPPDATA%\Omnishelf. Replaced in tests by a folder of their own.</summary>
public sealed class DisplayRevertFile(string folder)
{
    public static DisplayRevertFile Default { get; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf"));

    private string FilePath => Path.Combine(folder, "display-revert.txt");

    public DisplayRevert? Load()
    {
        try
        {
            var info = new FileInfo(FilePath);
            return info.Exists && info.Length < 4096 ? DisplayRevert.Parse(File.ReadAllText(info.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves, merging with what's there so the oldest value of each field is kept. False if it couldn't be written.</summary>
    public bool Save(DisplayRevert revert)
    {
        try
        {
            var merged = Load() is { } older ? revert.Merge(older) : revert;
            Directory.CreateDirectory(folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, merged.Serialize());
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Delete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind, it only puts back what is already there.
        }
    }
}

/// <summary>Turns the driver's mode list into what TV Settings offers. Pure, so it is tested.</summary>
public static class DisplayChoices
{
    /// <summary>Sizes from 1280 × 720 up, largest first.</summary>
    public static IReadOnlyList<(int Width, int Height)> Resolutions(IEnumerable<DisplayMode> modes) =>
        [.. modes.Where(m => m.Width >= 1280 && m.Height >= 720).Select(m => (m.Width, m.Height)).Distinct()
            .OrderByDescending(s => (long)s.Width * s.Height).ThenByDescending(s => s.Width)];

    /// <summary>Refresh rates listed for one size, highest first.</summary>
    public static IReadOnlyList<int> Rates(IEnumerable<DisplayMode> modes, int width, int height) =>
        [.. modes.Where(m => m.Width == width && m.Height == height && m.RefreshHz > 1).Select(m => m.RefreshHz).Distinct().OrderDescending()];

    /// <summary>The mode for a new size: the current rate if that size has it, else the nearest below, else the lowest.</summary>
    public static DisplayMode? ForSize(IEnumerable<DisplayMode> modes, int width, int height, int currentHz)
    {
        var rates = Rates(modes, width, height);
        if (rates.Count == 0)
        {
            return null;
        }

        var hz = rates.Contains(currentHz) ? currentHz : rates.Where(r => r < currentHz).DefaultIfEmpty(rates[^1]).Max();
        return new DisplayMode(width, height, hz);
    }
}
