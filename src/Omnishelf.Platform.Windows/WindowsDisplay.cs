using System.Runtime.InteropServices;

namespace Omnishelf.Platform.Windows;

/// <summary>A display mode: size in pixels and refresh rate in hertz.</summary>
public readonly record struct DisplayMode(int Width, int Height, int RefreshHz);

/// <summary>Which screens show the desktop, as Windows + P names them.</summary>
public enum ScreenTopology
{
    /// <summary>PC screen only.</summary>
    Internal = 1,

    /// <summary>Duplicate.</summary>
    Clone = 2,

    /// <summary>Extend.</summary>
    Extend = 4,

    /// <summary>Second screen only.</summary>
    External = 8,
}

/// <summary>What TV Settings shows about the screen Omnishelf is on.</summary>
public sealed record DisplayInfo(
    string Device,
    string? FriendlyName,
    DisplayMode Current,
    DisplayMode? Saved,
    IReadOnlyList<DisplayMode> Modes,
    bool HdrSupported,
    bool HdrOn,
    int ConnectedScreens,
    ScreenTopology? Topology);

/// <summary>
/// The screen settings TV mode can change, all for the signed-in user only and none needing admin.
/// <list type="bullet">
/// <item>Resolution and refresh rate: ChangeDisplaySettingsEx, only modes the driver lists for that device,
/// each tried with CDS_TEST first, never CDS_GLOBAL. "Persist" writes the user's own registry copy
/// (CDS_UPDATEREGISTRY); otherwise the change lasts until <see cref="RestoreSavedMode"/> or a restart.</item>
/// <item>HDR: DisplayConfigSetDeviceInfo, offered only where Windows says the display supports it.</item>
/// <item>Which screens: SetDisplayConfig with SDC_APPLY and one SDC_TOPOLOGY_* flag, as Windows + P does;
/// never SDC_SAVE_TO_DATABASE.</item>
/// </list>
/// The caller always keeps a way back (a 15 s revert, and a file for after a crash).
/// </summary>
public static class WindowsDisplay
{
    /// <summary>
    /// The GDI device name (such as \\.\DISPLAY2) of the monitor a window is on, or null. Names, not
    /// indexes, so a saved choice can't land on another screen.
    /// </summary>
    public static string? DeviceForWindow(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
        {
            return null;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        return monitor != 0 && GetMonitorInfoW(monitor, ref info) ? info.Device : null;
    }

    /// <summary>Everything TV Settings shows for one device, or null when Windows doesn't answer.</summary>
    public static DisplayInfo? Read(string device)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var current = NewDevMode();
        if (!EnumDisplaySettingsExW(device, EnumCurrentSettings, ref current, 0))
        {
            return null;
        }

        var saved = NewDevMode();
        DisplayMode? savedMode = EnumDisplaySettingsExW(device, EnumRegistrySettings, ref saved, 0) ? ToMode(saved) : null;

        var modes = new HashSet<DisplayMode>();
        for (var i = 0; i < 2000; i++)
        {
            var dm = NewDevMode();
            if (!EnumDisplaySettingsExW(device, i, ref dm, 0))
            {
                break;
            }

            // Only modes at the desktop's colour depth: the others are the same sizes for old apps.
            if (dm.BitsPerPel == current.BitsPerPel)
            {
                modes.Add(ToMode(dm));
            }
        }

        var target = FindTarget(device);
        var (hdrSupported, hdrOn) = target is { } t ? ReadHdr(t) : (false, false);
        return new DisplayInfo(
            device,
            target?.FriendlyName,
            ToMode(current),
            savedMode,
            [.. modes],
            hdrSupported,
            hdrOn,
            CountConnectedScreens(),
            CurrentTopology());
    }

    /// <summary>
    /// Switches the device to a mode it lists, after Windows says yes to a test of it. Persist writes the
    /// user's own saved mode; without it the change is for now only. False if anything says no.
    /// </summary>
    public static bool ApplyMode(string device, DisplayMode mode, bool persist)
    {
        if (!OperatingSystem.IsWindows() || !IsListed(device, mode))
        {
            return false;
        }

        var dm = NewDevMode();
        if (!EnumDisplaySettingsExW(device, EnumCurrentSettings, ref dm, 0))
        {
            return false;
        }

        dm.PelsWidth = (uint)mode.Width;
        dm.PelsHeight = (uint)mode.Height;
        dm.DisplayFrequency = (uint)mode.RefreshHz;
        dm.Fields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
        if (ChangeDisplaySettingsExW(device, ref dm, 0, CdsTest, 0) != DispChangeSuccessful)
        {
            return false;
        }

        return ChangeDisplaySettingsExW(device, ref dm, 0, persist ? CdsUpdateRegistry : 0, 0) == DispChangeSuccessful;
    }

    /// <summary>Puts the device back to the user's saved mode (undoes a "for now only" change).</summary>
    public static bool RestoreSavedMode(string device) =>
        OperatingSystem.IsWindows() && ChangeDisplaySettingsExW(device, 0, 0, 0, 0) == DispChangeSuccessful;

    /// <summary>Turns HDR on or off for the device, if Windows says it supports HDR. False otherwise.</summary>
    public static bool SetHdr(string device, bool on)
    {
        if (!OperatingSystem.IsWindows() || FindTarget(device) is not { } t || !ReadHdr(t).Supported)
        {
            return false;
        }

        // Windows 11 24H2 and later: the HDR switch itself (the older call also switches SDR colour management).
        var hdr = new SetState { Header = Header(DeviceInfoSetHdrState, Marshal.SizeOf<SetState>(), t), Value = on ? 1u : 0u };
        if (DisplayConfigSetDeviceInfo(ref hdr) == 0)
        {
            return true;
        }

        var advanced = new SetState { Header = Header(DeviceInfoSetAdvancedColorState, Marshal.SizeOf<SetState>(), t), Value = on ? 1u : 0u };
        return DisplayConfigSetDeviceInfo(ref advanced) == 0;
    }

    /// <summary>Which screens show the desktop now, or null if Windows doesn't say.</summary>
    public static ScreenTopology? CurrentTopology()
    {
        if (!OperatingSystem.IsWindows() || GetDisplayConfigBufferSizes(QdcDatabaseCurrent, out var paths, out var modes) != 0)
        {
            return null;
        }

        var p = new PathInfo[paths];
        var m = new ModeInfo[modes];
        if (QueryDisplayConfig(QdcDatabaseCurrent, ref paths, p, ref modes, m, out var topology) != 0)
        {
            return null;
        }

        return Enum.IsDefined((ScreenTopology)topology) ? (ScreenTopology)topology : null;
    }

    /// <summary>Applies one of the four Windows + P choices. Windows + P itself always still works.</summary>
    public static bool SetTopology(ScreenTopology topology) =>
        OperatingSystem.IsWindows() && Enum.IsDefined(topology)
        && SetDisplayConfig(0, null, 0, null, SdcApply | (uint)topology) == 0;

    private static bool IsListed(string device, DisplayMode mode)
    {
        for (var i = 0; i < 2000; i++)
        {
            var dm = NewDevMode();
            if (!EnumDisplaySettingsExW(device, i, ref dm, 0))
            {
                return false;
            }

            if (ToMode(dm) == mode)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountConnectedScreens()
    {
        if (GetDisplayConfigBufferSizes(QdcAllPaths, out var paths, out var modes) != 0)
        {
            return 1;
        }

        var p = new PathInfo[paths];
        var m = new ModeInfo[modes];
        if (QueryDisplayConfig(QdcAllPaths, ref paths, p, ref modes, m, 0) != 0)
        {
            return 1;
        }

        return p.Take((int)paths).Where(x => x.TargetAvailable != 0)
            .Select(x => (x.TargetAdapterLow, x.TargetAdapterHigh, x.TargetId)).Distinct().Count();
    }

    private sealed record Target(uint AdapterLow, int AdapterHigh, uint Id, string? FriendlyName);

    /// <summary>The active path whose source is this GDI device: its monitor, for HDR and the TV's name.</summary>
    private static Target? FindTarget(string device)
    {
        if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var paths, out var modes) != 0)
        {
            return null;
        }

        var p = new PathInfo[paths];
        var m = new ModeInfo[modes];
        if (QueryDisplayConfig(QdcOnlyActivePaths, ref paths, p, ref modes, m, 0) != 0)
        {
            return null;
        }

        foreach (var path in p.Take((int)paths))
        {
            var source = new SourceName { Header = new DeviceInfoHeader { Type = DeviceInfoGetSourceName, Size = Marshal.SizeOf<SourceName>(), AdapterLow = path.SourceAdapterLow, AdapterHigh = path.SourceAdapterHigh, Id = path.SourceId } };
            if (DisplayConfigGetDeviceInfo(ref source) != 0 || !string.Equals(source.GdiDeviceName, device, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = new TargetName { Header = new DeviceInfoHeader { Type = DeviceInfoGetTargetName, Size = Marshal.SizeOf<TargetName>(), AdapterLow = path.TargetAdapterLow, AdapterHigh = path.TargetAdapterHigh, Id = path.TargetId } };
            var friendly = DisplayConfigGetDeviceInfo(ref name) == 0 && !string.IsNullOrWhiteSpace(name.MonitorFriendlyDeviceName) ? name.MonitorFriendlyDeviceName.Trim() : null;
            return new Target(path.TargetAdapterLow, path.TargetAdapterHigh, path.TargetId, friendly);
        }

        return null;
    }

    private static DeviceInfoHeader Header(uint type, int size, Target t) =>
        new() { Type = type, Size = size, AdapterLow = t.AdapterLow, AdapterHigh = t.AdapterHigh, Id = t.Id };

    private static (bool Supported, bool On) ReadHdr(Target t)
    {
        // Windows 11 24H2 and later tell HDR apart from SDR colour management.
        var info2 = new AdvancedColorInfo2 { Header = Header(DeviceInfoGetAdvancedColorInfo2, Marshal.SizeOf<AdvancedColorInfo2>(), t) };
        if (DisplayConfigGetDeviceInfo(ref info2) == 0)
        {
            return ((info2.Value & 0x10) != 0, (info2.Value & 0x20) != 0);
        }

        var info = new AdvancedColorInfo { Header = Header(DeviceInfoGetAdvancedColorInfo, Marshal.SizeOf<AdvancedColorInfo>(), t) };
        if (DisplayConfigGetDeviceInfo(ref info) != 0)
        {
            return (false, false);
        }

        // advancedColorSupported, and not advancedColorForceDisabled (policy).
        var supported = (info.Value & 0x1) != 0 && (info.Value & 0x8) == 0;
        return (supported, (info.Value & 0x2) != 0);
    }

    private static DisplayMode ToMode(DevMode dm) => new((int)dm.PelsWidth, (int)dm.PelsHeight, (int)dm.DisplayFrequency);

    private static DevMode NewDevMode() => new() { Size = (ushort)Marshal.SizeOf<DevMode>(), DeviceName = "", FormName = "" };

    private const int EnumCurrentSettings = -1;
    private const int EnumRegistrySettings = -2;
    private const uint CdsUpdateRegistry = 0x1;
    private const uint CdsTest = 0x2;
    private const int DispChangeSuccessful = 0;
    private const uint DmPelsWidth = 0x80000;
    private const uint DmPelsHeight = 0x100000;
    private const uint DmDisplayFrequency = 0x400000;
    private const uint MonitorDefaultToNearest = 2;
    private const uint QdcAllPaths = 0x1;
    private const uint QdcOnlyActivePaths = 0x2;
    private const uint QdcDatabaseCurrent = 0x4;
    private const uint SdcApply = 0x80;
    private const uint DeviceInfoGetSourceName = 1;
    private const uint DeviceInfoGetTargetName = 2;
    private const uint DeviceInfoGetAdvancedColorInfo = 9;
    private const uint DeviceInfoSetAdvancedColorState = 10;
    private const uint DeviceInfoGetAdvancedColorInfo2 = 15;
    private const uint DeviceInfoSetHdrState = 16;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint IcmMethod;
        public uint IcmIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public int MonitorLeft;
        public int MonitorTop;
        public int MonitorRight;
        public int MonitorBottom;
        public int WorkLeft;
        public int WorkTop;
        public int WorkRight;
        public int WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    /// <summary>DISPLAYCONFIG_PATH_INFO (72 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public uint SourceAdapterLow;
        public int SourceAdapterHigh;
        public uint SourceId;
        public uint SourceModeInfoIdx;
        public uint SourceStatusFlags;
        public uint TargetAdapterLow;
        public int TargetAdapterHigh;
        public uint TargetId;
        public uint TargetModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint TargetStatusFlags;
        public uint Flags;
    }

    /// <summary>DISPLAYCONFIG_MODE_INFO (64 bytes); only its size matters here.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo
    {
        public uint InfoType;
        public uint Id;
        public uint AdapterLow;
        public int AdapterHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public uint Type;
        public int Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public DeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string GdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo2
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
        public uint ActiveColorMode;
    }

    /// <summary>DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE and DISPLAYCONFIG_SET_HDR_STATE share this shape.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SetState
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

#pragma warning disable SYSLIB1054 // DllImport keeps the project free of unsafe code, as in WindowsProcessSnapshot.
#pragma warning disable CA1838 // Fixed-size strings in structs, read once.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsExW(string device, int modeNum, ref DevMode devMode, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ChangeDisplaySettingsExW(string device, ref DevMode devMode, nint hwnd, uint flags, nint param);

    /// <summary>The null-DEVMODE form: back to the saved (registry) mode.</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ChangeDisplaySettingsExW(string device, nint devMode, nint hwnd, uint flags, nint param);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, nint topologyId);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, out uint topologyId);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SetDisplayConfig(uint numPaths, PathInfo[]? paths, uint numModes, ModeInfo[]? modes, uint flags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceName info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetName info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo2 info);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DisplayConfigSetDeviceInfo(ref SetState info);
#pragma warning restore CA1838
#pragma warning restore SYSLIB1054
}
