using System.Runtime.InteropServices;

namespace Omnishelf.App.Services;

/// <summary>
/// Whether the user asked for less motion: on Windows, "Animation effects" off (Settings, Accessibility,
/// Visual effects). Elsewhere, or if Windows can't say, motion stays on.
/// </summary>
internal static class Motion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public static bool Reduced
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }

            try
            {
                return NativeMethods.SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var on, 0) && !on;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
    }
}
