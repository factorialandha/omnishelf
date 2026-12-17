using System.Diagnostics;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;

namespace Omnishelf.Platform.Linux;

/// <summary>
/// Starts a <see cref="ValidatedPlan"/> on Linux. Links go to <c>xdg-open</c> as one argument, so Steam,
/// Heroic or Lutris (whichever registered the scheme) starts the game with its own Wine or Proton setup.
/// Executables get an argument list and no shell. Windows app packages don't exist here.
/// </summary>
internal sealed class LinuxLaunchExecutor : ILaunchExecutor
{
    public Task ExecuteAsync(ValidatedPlan validated, CancellationToken ct)
    {
        switch (validated.Plan)
        {
            case LaunchPlan.Uri uri:
                Start("xdg-open", [LinkFor(uri)], null);
                break;

            case LaunchPlan.LauncherExe exe:
                Start(Posix(exe.ExePath), exe.Args, Path.GetDirectoryName(Posix(exe.ExePath)));
                break;

            case LaunchPlan.OpenLauncher open:
                Start(Posix(open.ExePath), [], Path.GetDirectoryName(Posix(open.ExePath)));
                break;

            case LaunchPlan.GameExe exe:
                Start(Posix(exe.ExePath), exe.Args, Posix(exe.WorkingDirectory));
                break;

            default:
                throw new NotSupportedException($"{validated.Plan.GetType().Name} can't start on Linux");
        }

        return Task.CompletedTask;
    }

    /// <summary>The link as its handler expects it. Lutris takes <c>lutris:rungameid/N</c>, without the slashes.</summary>
    internal static string LinkFor(LaunchPlan.Uri uri) =>
        uri.Scheme == "lutris" ? $"lutris:{uri.Rest}" : uri.ToString();

    private static string Posix(string path) =>
        WinPath.ToPosix(path) ?? throw new InvalidOperationException("Not a path on this PC");

    internal static void Start(string program, IReadOnlyList<string> args, string? workingDirectory)
    {
        var psi = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? "",
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using (Process.Start(psi))
        {
        }
    }
}
