using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Omnishelf.App.Services;
using Omnishelf.App.ViewModels;
using Omnishelf.App.Views;

namespace Omnishelf.App;

public sealed class App : Application
{
    /// <summary>Set once the window exists: another start of Omnishelf asked this one to show itself.</summary>
    internal static Action? ShowRequested { get; private set; }

    /// <summary>Started by Windows at sign-in: with "keep running" on, only the notification-area icon appears.</summary>
    internal static bool StartedAtSignIn { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new LibraryViewModel();
            var window = new MainWindow { DataContext = vm };
            vm.RepairSignInStart();
            Action quit = window.Quit;
            if (vm.StartsAsConsole(StartedAtSignIn))
            {
                // Console start: straight into TV mode, full screen, black until the library is ready.
                vm.StartConsoleSession();
                desktop.MainWindow = window;
            }
            else if (StartedAtSignIn && vm.KeepInTray)
            {
                // No window yet: the tray icon opens it. Quit, or closing it once "keep running" is off, exits.
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var shut = false;
                quit = () =>
                {
                    if (!shut)
                    {
                        shut = true;
                        desktop.Shutdown();
                    }
                };
                window.Closed += (_, _) => quit();
            }
            else
            {
                desktop.MainWindow = window;
            }

            var tray = new TrayMenu(vm, window.ShowFromTray, quit);
            vm.QuitRequested += (_, _) => quit();
            ShowRequested = () => Dispatcher.UIThread.Post(window.ShowFromTray);
            desktop.Exit += (_, _) => tray.Dispose();

            // Updates download in the background and apply only after the app closes, never mid-game.
            var updater = new AppUpdater();
            var updates = new CancellationTokenSource();
            updater.UpdateReady += (_, _) => Dispatcher.UIThread.Post(() => vm.UpdateReadyVersion = updater.ReadyVersion);
            vm.UseUpdater(updater, a => Dispatcher.UIThread.Post(a));
            desktop.Exit += (_, _) =>
            {
                updates.Cancel();
                updater.ApplyOnExit();
            };
            // Quit from the tray shuts down without asking first (no ShutdownRequested), so Exit closes the library too.
            desktop.ShutdownRequested += (_, _) => vm.Dispose();
            desktop.Exit += (_, _) => vm.Dispose();
            _ = vm.RefreshAsync();
            _ = vm.TrackAsync();
            if (IdleCheck.File is { } idleFile)
            {
                // CI's idle check: no update check (nothing goes online), then measure and exit.
                IdleCheck.Start(idleFile, desktop);
            }
            else
            {
                _ = updater.RunAsync(updates.Token);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
