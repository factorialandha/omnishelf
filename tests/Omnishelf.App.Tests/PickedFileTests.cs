using Omnishelf.App.Resources;
using Omnishelf.App.ViewModels;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>A picked file that can't be opened (denied, or in use) is said in Settings, never thrown at the window.</summary>
[Collection("App folders")]
public sealed class PickedFileTests
{
    public static TheoryData<Exception> OpenFailures => [new UnauthorizedAccessException("denied"), new IOException("in use")];

    [Theory]
    [MemberData(nameof(OpenFailures))]
    public async Task A_file_that_cant_be_opened_is_said_in_settings(Exception failure)
    {
        using var vm = new LibraryViewModel();

        await vm.ImportSettingsAsync(() => Task.FromException<Stream>(failure));
        Assert.Equal(Strings.CouldntReadTheFile, vm.BackupNote);

        await vm.ExportSettingsAsync(() => Task.FromException<Stream>(failure), [1, 2, 3]);
        Assert.Equal(Strings.CouldntWriteTheFileTryAnotherFolder, vm.BackupNote);

        await vm.WriteReportAsync(() => Task.FromException<Stream>(failure));
        Assert.Equal(Strings.CouldntWriteTheFileTryAnotherFolder, vm.ReportNote);
        Assert.False(vm.IsWritingReport);
    }
}
