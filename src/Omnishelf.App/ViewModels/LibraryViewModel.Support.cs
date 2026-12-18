using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Services;
using Omnishelf.Core;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Links to the public repository (<see cref="PublicRepo"/>) and Settings &gt; Troubleshooting &gt; Report a
/// problem: it opens a new GitHub issue (the "problem" form in .github/ISSUE_TEMPLATE) with the Omnishelf
/// and Windows versions and each launcher's status filled in. Nothing is sent by Omnishelf: the page opens
/// in the browser and the person reads and submits it there. No paths, IDs, account names or game names.
/// </summary>
public sealed partial class LibraryViewModel
{
    public static string RepoDisplay => PublicRepo.Display;

    public static Uri RepoUri { get; } = new(PublicRepo.Url);

    public static Uri NoticesUri { get; } = new(PublicRepo.NoticesUrl);

    public static Uri PrivacyUri { get; } = new(PublicRepo.PrivacyUrl);

    /// <summary>The issue form in .github/ISSUE_TEMPLATE that the pre-filled fields belong to.</summary>
    public const string ProblemTemplate = "problem.yml";

    /// <summary>Raised with an https address on the public repository for the window to open in the browser.</summary>
    public event EventHandler<Uri>? WebPageRequested;

    [RelayCommand]
    private void ReportProblem() => WebPageRequested?.Invoke(this, ProblemReportUri());

    /// <summary>The new-issue address with the form's version, windows and launchers fields filled in.</summary>
    public Uri ProblemReportUri()
    {
        var version = typeof(LibraryViewModel).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        var channel = BuildChannel.Name.Length > 0 ? BuildChannel.Name : "dev";
        var art = UseStagingArtServer ? ", test art server" : "";
        var windows = string.Create(
            CultureInfo.InvariantCulture,
            $"Windows {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})");

        var query = new StringBuilder("?template=").Append(ProblemTemplate)
            .Append("&version=").Append(Uri.EscapeDataString($"{version} ({channel}{art})"))
            .Append("&windows=").Append(Uri.EscapeDataString(windows))
            .Append("&launchers=").Append(Uri.EscapeDataString(LauncherStatusText()));
        return new Uri(PublicRepo.NewIssueUrl + query);
    }

    /// <summary>One line per launcher: name, what Omnishelf found, and whether its store sign-in imported.</summary>
    internal string LauncherStatusText()
    {
        var lines = new StringBuilder();
        foreach (var s in Sources)
        {
            var state = !s.IsEnabled ? "turned off"
                : !s.IsInstalled ? "not found"
                : s.IsProblem ? "could not read"
                : string.Create(CultureInfo.InvariantCulture, $"{s.GameCount} games");
            var imported = Accounts.Any(a => a.Source.Value == s.Id && a.IsImported) ? ", signed in" : "";
            lines.Append("- ").Append(s.Name).Append(": ").Append(state).Append(imported).Append('\n');
        }

        return lines.Length > 0 ? lines.ToString().TrimEnd('\n') : "(no scan yet)";
    }
}
