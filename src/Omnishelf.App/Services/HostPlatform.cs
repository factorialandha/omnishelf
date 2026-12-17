using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Tracking;
using Omnishelf.Platform.Linux;
using Omnishelf.Platform.Windows;

namespace Omnishelf.App.Services;

/// <summary>
/// The platform layer for the OS this copy runs on: Windows, or Linux (feature/linux), where paths are in
/// Z:\ form (the whole Linux file system as one drive, as Wine shows it). Everything else in the app goes
/// through here rather than naming a platform.
/// </summary>
internal static class HostPlatform
{
    public static bool IsLinux { get; } = OperatingSystem.IsLinux();

    public static IRawHost CreateHost() => IsLinux ? LinuxPlatform.CreateHost() : WindowsPlatform.CreateHost();

    public static Launcher CreateLauncher() => IsLinux ? LinuxPlatform.CreateLauncher() : WindowsPlatform.CreateLauncher();

    public static SessionTracker CreateTracker() => IsLinux ? LinuxPlatform.CreateTracker() : WindowsPlatform.CreateTracker();

    public static IReadOnlyList<string?> ForbiddenRunRoots() => IsLinux ? LinuxPlatform.ForbiddenRunRoots() : WindowsPlatform.ForbiddenRunRoots();

    public static string? FinalPathOf(string path) => IsLinux ? LinuxPlatform.FinalPathOf(path) : WindowsPlatform.FinalPathOf(path);

    public static bool IsFromInternet(string path) => !IsLinux && WindowsPlatform.IsFromInternet(path);

    public static bool IsRunning(string exePath) => IsLinux ? LinuxPlatform.IsRunning(exePath) : WindowsPlatform.IsRunning(exePath);

    public static IReadOnlyCollection<int> ProcessIdsOf(string exePath) => IsLinux ? LinuxPlatform.ProcessIdsOf(exePath) : WindowsPlatform.ProcessIdsOf(exePath);

    public static bool OpenFolder(string? path) => IsLinux ? LinuxPlatform.OpenFolder(path) : WindowsPlatform.OpenFolder(path);

    /// <summary>A path as the user knows it: <c>/home/me/Games</c> on Linux rather than its Z:\ form.</summary>
    public static string? Display(string? path) => IsLinux && WinPath.ToPosix(path) is { } posix ? posix : path;
}
