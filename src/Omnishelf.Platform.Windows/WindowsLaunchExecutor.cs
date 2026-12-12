using System.Diagnostics;
using System.Runtime.InteropServices;
using Omnishelf.Core.Launch;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// Starts a <see cref="ValidatedPlan"/>, which only <see cref="Launcher"/> can create. URIs go through
/// ShellExecute with nothing else; executables get an ArgumentList and no shell; packages are
/// activated by AUMID. The "runas" verb is never used (threat T14).
/// </summary>
internal sealed class WindowsLaunchExecutor : ILaunchExecutor
{
    /// <summary>How long to wait for Battle.net to come up before handing it a launch.</summary>
    public static readonly TimeSpan BattleNetStartWait = TimeSpan.FromSeconds(60);

    public async Task ExecuteAsync(ValidatedPlan validated, CancellationToken ct)
    {
        switch (validated.Plan)
        {
            case LaunchPlan.Uri uri:
                using (Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true }))
                {
                }

                break;

            case LaunchPlan.LauncherExe exe:
                if (string.Equals(Path.GetFileName(exe.ExePath), "Battle.net.exe", StringComparison.OrdinalIgnoreCase))
                {
                    await EnsureRunningAsync(exe.ExePath, "Battle.net", ct).ConfigureAwait(false);
                }

                Start(exe.ExePath, exe.Args, Path.GetDirectoryName(exe.ExePath), hideConsole: true);
                break;

            case LaunchPlan.OpenLauncher open:
                Start(open.ExePath, [], Path.GetDirectoryName(open.ExePath), hideConsole: true);
                break;

            case LaunchPlan.GameExe exe:
                Start(exe.ExePath, exe.Args, exe.WorkingDirectory, hideConsole: false);
                break;

            case LaunchPlan.PackageActivation pkg:
                var manager = (IApplicationActivationManager)new ApplicationActivationManager();
                Marshal.ThrowExceptionForHR(manager.ActivateApplication(pkg.Aumid, null, ActivateOptions.None, out _));
                break;

            default:
                throw new ArgumentException("Unknown plan", nameof(validated));
        }
    }

    private static void Start(string exe, IReadOnlyList<string> args, string? workingDirectory, bool hideConsole)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? "",

            // Never hand our console to a launcher (Phase 0: GOG Galaxy wrote its log into the
            // probe's console and kept it from exiting). Games keep a visible console, since a
            // DRM-free game can be a console program.
            CreateNoWindow = hideConsole,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using (Process.Start(psi))
        {
        }
    }

    /// <summary>Battle.net ignores --exec unless it is already running (research report). Async and cancellable.</summary>
    private static async Task EnsureRunningAsync(string exe, string processName, CancellationToken ct)
    {
        if (IsRunning(processName))
        {
            return;
        }

        Start(exe, [], Path.GetDirectoryName(exe), hideConsole: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(BattleNetStartWait);
        try
        {
            // A cold start drops --exec, so wait until the client window is shown (this may be the
            // sign-in window; the user finishes in the client anyway), then hand the launch over.
            while (!HasMainWindow(processName))
            {
                await Task.Delay(500, timeout.Token).ConfigureAwait(false);
            }

            await Task.Delay(TimeSpan.FromSeconds(3), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Waited long enough; hand over the launch anyway.
        }
    }

    private static bool HasMainWindow(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        var found = false;
        foreach (var p in processes)
        {
            try
            {
                found |= p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0;
            }
            catch (InvalidOperationException)
            {
                // Exited while we looked.
            }
            finally
            {
                p.Dispose();
            }
        }

        return found;
    }

    private static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    [Flags]
    private enum ActivateOptions
    {
        None = 0,
    }

    [ComImport]
    [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, ActivateOptions options, out uint processId);
    }

    [ComImport]
    [Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager
    {
    }
}
