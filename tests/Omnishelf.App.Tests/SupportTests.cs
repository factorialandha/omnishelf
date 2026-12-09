using System.Text.RegularExpressions;
using Omnishelf.App.ViewModels;
using Omnishelf.Core;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Sources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>Report a problem and the public-repo links.</summary>
public sealed partial class SupportTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Omnishelf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    [Fact]
    public void Every_address_comes_from_the_one_public_repo_setting()
    {
        Assert.StartsWith(PublicRepo.Url + "/releases/latest/download/", Omnishelf.Rules.RulesFetcher.DefaultUrl.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(PublicRepo.Url, Omnishelf.App.Services.AppUpdater.RepoUrl);
        Assert.Equal(new Uri(PublicRepo.PrivacyUrl), LibraryViewModel.PrivacyUri);

        // CI's anonymous check reads Owner and Name out of this file with sed: keep them plain one-line constants.
        var source = File.ReadAllText(RepoFile("src", "Omnishelf.Core", "PublicRepo.cs"));
        Assert.Matches("public const string Owner = \"" + PublicRepo.Owner + "\";", source);
        Assert.Matches("public const string Name = \"" + PublicRepo.Name + "\";", source);

        // Nothing else in the app's source names a repository.
        foreach (var file in Directory.EnumerateFiles(RepoFile("src"), "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal) || f.EndsWith(".resx", StringComparison.Ordinal))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.EndsWith("PublicRepo.cs", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("github.com/" + PublicRepo.Owner, File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(File.Exists(RepoFile("PRIVACY.md")));

        // The MSI's readme page can't read the constant, so it must spell the same address.
        Assert.Contains(PublicRepo.PrivacyUrl, File.ReadAllText(RepoFile("assets", "installer", "readme.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void Report_a_problem_fills_the_issue_forms_own_fields()
    {
        using var vm = new LibraryViewModel();
        var uri = vm.ProblemReportUri();
        Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
        Assert.StartsWith(PublicRepo.NewIssueUrl + "?template=" + LibraryViewModel.ProblemTemplate + "&", uri.AbsoluteUri, StringComparison.Ordinal);

        var form = File.ReadAllText(RepoFile(".github", "ISSUE_TEMPLATE", LibraryViewModel.ProblemTemplate));
        var keys = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=')[0]).Where(k => k != "template").ToList();
        Assert.Equal(["version", "windows", "launchers"], keys);
        foreach (var key in keys)
        {
            Assert.Matches($@"(?m)^\s+id: {key}\s*$", form);
        }

        Assert.Equal("(no scan yet)", vm.LauncherStatusText());
    }

    [Fact]
    public void The_launcher_lines_carry_no_paths_errors_or_game_names()
    {
        var steam = AllSources.Create().First(s => s.Id == SourceId.Steam);
        var gog = AllSources.Create().First(s => s.Id == SourceId.Gog);
        var game = new DetectedGame(SourceId.Steam, "220", "Half-Life 2", @"C:\Games\Half-Life 2");
        var ok = new SourceResult(steam, SourceStatus.Ok, SourceProbe.NotInstalled, [game], null, TimeSpan.Zero, []);
        var failed = new SourceResult(gog, SourceStatus.Failed, SourceProbe.NotInstalled, [], @"IOException: C:\Users\Someone\AppData\gog.db", TimeSpan.Zero, []);

        using var vm = new LibraryViewModel();
        vm.Sources.Add(new SourceStatusViewModel(ok));
        vm.Sources.Add(new SourceStatusViewModel(failed));

        var text = vm.LauncherStatusText();
        Assert.Equal("- Steam: 1 games\n- GOG: could not read", text);
        Assert.DoesNotContain("Half-Life", text, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\", vm.ProblemReportUri().AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain("C%3A", vm.ProblemReportUri().AbsoluteUri, StringComparison.Ordinal);
    }
}
