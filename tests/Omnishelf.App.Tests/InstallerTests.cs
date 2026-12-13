using System.Text.RegularExpressions;
using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>
/// The installer must never own the data folder: uninstalling removes whatever folder the installer owns.
/// Velopack's MSI names its install folder and its uninstall cleanup after packTitle, so an .msi with packTitle
/// "Omnishelf" deleted %LOCALAPPDATA%\Omnishelf (the library). These read the pack command in ci/pipeline.yml.
/// </summary>
public sealed partial class InstallerTests
{
    private static string PackCommand()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Omnishelf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var yaml = File.ReadAllText(Path.Combine(dir!.FullName, "ci", "pipeline.yml"));
        var start = yaml.IndexOf("vpk pack ", StringComparison.Ordinal);
        Assert.True(start >= 0, "ci/pipeline.yml has no vpk pack command");
        Assert.Equal(-1, yaml.IndexOf("vpk pack ", start + 1, StringComparison.Ordinal));

        // The command runs over PowerShell continuation lines (ending in a backtick) to the line that doesn't.
        var lines = new List<string>();
        foreach (var line in yaml[start..].Split('\n'))
        {
            lines.Add(line.Trim());
            if (!line.TrimEnd().EndsWith('`'))
            {
                break;
            }
        }

        return string.Join(' ', lines);
    }

    private static string Option(string command, string name)
    {
        var match = Regex.Match(command, "--" + name + @"\s+(""[^""]*""|\S+)");
        Assert.True(match.Success, "vpk pack has no --" + name);
        return match.Groups[1].Value.Trim('"');
    }

    // The constant, not AppData.Root: idle-mode tests move Root for a moment.
    private const string DataFolderName = AppData.FolderName;

    [Fact]
    public void No_msi_is_built()
    {
        var command = PackCommand();
        Assert.DoesNotMatch(@"--msi\b", command);
        Assert.DoesNotMatch(@"--instLocation\b", command);
    }

    [Fact]
    public void Install_folder_is_never_the_data_folder()
    {
        // Setup.exe installs into %LOCALAPPDATA%\<packId> and its uninstall removes that folder.
        Assert.Equal("Omnishelf", DataFolderName);
        Assert.False(string.Equals(Option(PackCommand(), "packId"), DataFolderName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_msi_needs_a_title_that_is_not_the_data_folder()
    {
        // If the .msi ever comes back, packTitle (its install folder and cleanup id) must differ from the data
        // folder, and it needs an install/uninstall test on a Windows worker first.
        var command = PackCommand();
        if (Regex.IsMatch(command, @"--msi\b"))
        {
            Assert.False(string.Equals(Option(command, "packTitle"), DataFolderName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
