using Avalonia;
using Velopack;
using Omnishelf.App.Services;
using Omnishelf.Sources;

namespace Omnishelf.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First, before anything else: Velopack's install, update and uninstall hooks run here and exit.
        // Updates are applied only by AppUpdater after its signature check, never automatically at start.
        // Uninstalling removes the sign-in start too, so Windows isn't left starting a missing file.
        VelopackApp.Build().SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => new SignInStart(new SignInStart.RunKey(), null).Set(false))
            .Run();

        // Linux (feature/linux): Steam, Heroic and Lutris instead of the Windows launchers.
        AllSources.Linux = HostPlatform.IsLinux;

        // Omnishelf.exe --report report.txt: detect once, write what was found (no paths), and exit.
        if (args is ["--report", var file])
        {
            return WriteReport(file);
        }

        // Omnishelf.exe --idle-check result.txt (CI): start normally, measure idle memory and CPU, write them, exit.
        if (args is [IdleCheck.Flag, var idleFile])
        {
            IdleCheck.ConfigureOffline(idleFile);
        }

        // Started by Windows at sign-in (the Run key's one fixed flag). Any other arguments are ignored.
        App.StartedAtSignIn = args is [SignInStart.Flag];

        // Already running (perhaps in the notification area): bring that window forward instead,
        // except when this start came from sign-in, which should never pop a window open.
        // An idle check never signals a running copy (it passes no arguments anyway): it just doesn't run.
        using var instance = SingleInstance.Claim(() => App.ShowRequested?.Invoke(), out var alreadyRunning, signal: !App.StartedAtSignIn && IdleCheck.File is null);
        if (alreadyRunning)
        {
            return IdleCheck.File is null ? 0 : 2;
        }

        // With the weekly summary on, a crash leaves one line (its type and Omnishelf method) for the next summary.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                UsageStats.RecordCrash(UsageStats.CrashFile, ex);
            }
        };

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    private static int WriteReport(string file)
    {
        // The rules in use add data some launchers need (Rockstar titles), same as the app's own scans.
        var text = DetectionReportWriter.Build(AllSources.Create(ViewModels.LibraryViewModel.OpenRules()?.Current), [], includeOwned: true);
        try
        {
            File.WriteAllText(file, text);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 1;
        }
    }
}
