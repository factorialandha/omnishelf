using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Omnishelf.App.Services;

/// <summary>What the TV power menu does to the PC. Replaced in tests.</summary>
public interface IConsolePower
{
    /// <summary>Sleep (or hibernate, if that's how the PC is set up). False if Windows refused.</summary>
    bool Sleep();

    /// <summary>Restart, letting apps close normally (a game with unsaved work can still stop it).</summary>
    bool Restart();

    /// <summary>Shut down, letting apps close normally.</summary>
    bool ShutDown();

    /// <summary>Opens one of the fixed Settings pages from the TV setup checklist.</summary>
    bool OpenSettings(SettingsPage page);
}

/// <summary>The power actions that ask first while a game is running.</summary>
public enum PowerAction
{
    Restart,
    ShutDown,
}

/// <summary>
/// The Windows Settings pages TV mode links to (the setup checklist and TV Settings). Each maps to one exact
/// ms-settings: URI below; nothing is ever built from input or matched by prefix.
/// </summary>
public enum SettingsPage
{
    /// <summary>Accounts › Sign-in options: "only allow Windows Hello" and "require sign-in" live here.</summary>
    SignInOptions,

    /// <summary>System › Power: sleep timing.</summary>
    PowerAndSleep,

    /// <summary>Bluetooth and devices: pairing a controller or headset.</summary>
    Bluetooth,

    /// <summary>Network › Wi-Fi.</summary>
    WiFi,

    /// <summary>System › Display: scale, colour, advanced display.</summary>
    Display,

    /// <summary>System › Display › Night light.</summary>
    NightLight,

    /// <summary>System › Sound: which output plays, microphones, per-app volume.</summary>
    Sound,

    /// <summary>Gaming › Game Bar.</summary>
    GameBar,

    /// <summary>Windows Update.</summary>
    WindowsUpdate,
}

/// <summary>
/// The real one: no admin needed for any of it. Restart and shut down run shutdown.exe from System32 by
/// its absolute path (never a PATH lookup) without /f, so apps close normally; sleep is SetSuspendState.
/// </summary>
public sealed class WindowsConsolePower : IConsolePower
{
    public static string SettingsUri(SettingsPage page) => page switch
    {
        SettingsPage.SignInOptions => "ms-settings:signinoptions",
        SettingsPage.PowerAndSleep => "ms-settings:powersleep",
        SettingsPage.Bluetooth => "ms-settings:bluetooth",
        SettingsPage.WiFi => "ms-settings:network-wifi",
        SettingsPage.Display => "ms-settings:display",
        SettingsPage.NightLight => "ms-settings:nightlight",
        SettingsPage.Sound => "ms-settings:sound",
        SettingsPage.GameBar => "ms-settings:gaming-gamebar",
        SettingsPage.WindowsUpdate => "ms-settings:windowsupdate",
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    };

    public bool Sleep()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return NativeMethods.SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public bool Restart() => RunShutdown("/r");

    public bool ShutDown() => RunShutdown("/s");

    public bool OpenSettings(SettingsPage page)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using (Process.Start(new ProcessStartInfo(SettingsUri(page)) { UseShellExecute = true }))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool RunShutdown(string action)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(action);
            psi.ArgumentList.Add("/t");
            psi.ArgumentList.Add("0");
            using (Process.Start(psi))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        [DllImport("powrprof.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool forceCritical, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);
    }
}
