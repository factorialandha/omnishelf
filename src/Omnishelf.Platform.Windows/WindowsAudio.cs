using System.Runtime.InteropServices;

namespace Omnishelf.Platform.Windows;

/// <summary>The default sound output: its name, volume (0 to 1) and mute.</summary>
public sealed record AudioOutput(string? Name, float Volume, bool Muted);

/// <summary>
/// Volume and mute of the default sound output, through Core Audio (IAudioEndpointVolume), the documented
/// API the Windows volume flyout uses. Per user, no admin. Choosing which output plays is left to Windows
/// Settings: Windows has no public API for it.
/// </summary>
public static class WindowsAudio
{
    /// <summary>Marks the changes Omnishelf makes, so change notifications can tell them from the user's own.</summary>
    public static readonly Guid EventContext = new("6d1b3b52-6a3c-4f3e-9a7e-0e5f3c2b9d41");

    /// <summary>The default output now, or null when there is none or Windows doesn't answer.</summary>
    public static AudioOutput? Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var device = DefaultDevice();
            if (device is null)
            {
                return null;
            }

            try
            {
                var volume = Volume(device);
                try
                {
                    if (volume.GetMasterVolumeLevelScalar(out var level) != 0 || volume.GetMute(out var muted) != 0)
                    {
                        return null;
                    }

                    return new AudioOutput(FriendlyName(device), level, muted);
                }
                finally
                {
                    Marshal.ReleaseComObject(volume);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>Sets the default output's volume (clamped to 0..1). False if Windows says no.</summary>
    public static bool SetVolume(float level) => Use(v =>
    {
        var context = EventContext;
        return v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context) == 0;
    });

    /// <summary>Mutes or unmutes the default output. False if Windows says no.</summary>
    public static bool SetMute(bool muted) => Use(v =>
    {
        var context = EventContext;
        return v.SetMute(muted, ref context) == 0;
    });

    private static bool Use(Func<IAudioEndpointVolume, bool> action)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var device = DefaultDevice();
            if (device is null)
            {
                return false;
            }

            try
            {
                var volume = Volume(device);
                try
                {
                    return action(volume);
                }
                finally
                {
                    Marshal.ReleaseComObject(volume);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return false;
        }
    }

    private static IMMDevice? DefaultDevice()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            // eRender, eMultimedia: what games and videos play through.
            return enumerator.GetDefaultAudioEndpoint(0, 1, out var device) == 0 ? device : null;
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static IAudioEndpointVolume Volume(IMMDevice device)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtxAll, 0, out var o));
        return (IAudioEndpointVolume)o;
    }

    private static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0)
        {
            return null;
        }

        try
        {
            var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
            var value = default(PropVariant);
            if (store.GetValue(ref key, out value) != 0)
            {
                return null;
            }

            try
            {
                // VT_LPWSTR
                return value.Type == 31 && value.Pointer != 0 ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                _ = PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private const uint ClsCtxAll = 0x17;

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Pointer;
        public nint Pointer2;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig]
        int OpenPropertyStore(uint access, out IPropertyStore store);
    }

    [ComImport]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(nint notify);

        [PreserveSig]
        int UnregisterControlChangeNotify(nint notify);

        [PreserveSig]
        int GetChannelCount(out uint count);

        [PreserveSig]
        int SetMasterVolumeLevel(float levelDb, ref Guid context);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, ref Guid context);

        [PreserveSig]
        int GetMasterVolumeLevel(out float levelDb);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig]
        int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);

        [PreserveSig]
        int GetChannelVolumeLevel(uint channel, out float levelDb);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint channel, out float level);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

#pragma warning disable SYSLIB1054 // DllImport keeps the project free of unsafe code, as in WindowsProcessSnapshot.
    [DllImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PropVariantClear(ref PropVariant value);
#pragma warning restore SYSLIB1054
}
