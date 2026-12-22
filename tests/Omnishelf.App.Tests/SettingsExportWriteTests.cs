using System.ComponentModel;
using Omnishelf.App.Resources;
using Omnishelf.App.ViewModels;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>Writing a settings file: "Settings exported." only once it's all there, and an earlier file is kept when writing fails.</summary>
[Collection("App folders")]
public sealed class SettingsExportWriteTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("omnishelf-export-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task A_new_file_replaces_the_old_one_and_leaves_nothing_behind()
    {
        using var vm = new LibraryViewModel();
        var path = Path.Combine(folder, "Omnishelf settings.json");
        await File.WriteAllTextAsync(path, "old backup", TestContext.Current.CancellationToken);
        var data = vm.PrepareSettingsExport();
        Assert.NotNull(data);

        await vm.ExportSettingsToFileAsync(path, data);

        Assert.Equal(data, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(Strings.SettingsExported, vm.BackupNote);
        Assert.Equal([path], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task A_failed_write_says_so_and_leaves_no_partial_file()
    {
        using var vm = new LibraryViewModel();
        var path = Path.Combine(folder, "missing folder", "Omnishelf settings.json");

        await vm.ExportSettingsToFileAsync(path, [1, 2, 3]);

        Assert.Equal(Strings.CouldntWriteTheFileTryAnotherFolder, vm.BackupNote);
        Assert.Empty(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_stream_that_fails_on_flush_is_never_reported_as_exported()
    {
        using var vm = new LibraryViewModel();
        var notes = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.BackupNote))
            {
                notes.Add(vm.BackupNote);
            }
        };

        await vm.ExportSettingsAsync(() => Task.FromResult<Stream>(new FailingFlush()), [1, 2, 3]);

        Assert.DoesNotContain(Strings.SettingsExported, notes);
        Assert.Equal(Strings.CouldntWriteTheFileTryAnotherFolder, vm.BackupNote);
    }

    private sealed class FailingFlush : MemoryStream
    {
        public override Task FlushAsync(CancellationToken cancellationToken) => throw new IOException("disk full");
    }
}
