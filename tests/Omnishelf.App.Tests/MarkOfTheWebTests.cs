using Omnishelf.Platform.Windows;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class MarkOfTheWebTests
{
    [Theory]
    [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/a.zip\r\n", 3)]
    [InlineData("[ZoneTransfer]\nZoneId=4\n", 4)]
    [InlineData("[ZoneTransfer]\nZoneId=1\n", 1)]
    [InlineData("[ZoneTransfer]\nZoneId=-3\n", null)]
    [InlineData("nothing", null)]
    public void Reads_the_zone_from_a_mark_of_the_web(string text, int? zone) =>
        Assert.Equal(zone, WindowsPlatform.ParseZone(text));
}

public sealed class AddGameTests
{
    [Theory]
    [InlineData(@"C:\Windows\notepad.exe", "Omnishelf doesn't run programs from Windows' own folders or from its own folder.")]
    [InlineData(@"C:\Games\setup.bat", "Only programs (.exe files) can be added.")]
    [InlineData(@"\\nas\games\game.exe", "Pick a file on this PC's own drives.")]
    public async Task Refuses_files_that_may_not_be_added(string path, string message)
    {
        var roots = ViewModels.LibraryViewModel.ForbiddenRunRoots;
        ViewModels.LibraryViewModel.ForbiddenRunRoots = () => [@"C:\Windows"];
        try
        {
            using var vm = new ViewModels.LibraryViewModel();
            await vm.AddGameAsync(path);
            Assert.True(vm.StatusText == message || vm.StatusText?.StartsWith("Adding games needs", StringComparison.Ordinal) == true, vm.StatusText);
        }
        finally
        {
            ViewModels.LibraryViewModel.ForbiddenRunRoots = roots;
        }
    }
}

/// <summary>Shares the covers folder with the smoke test's start-up sweep, so the two never run at once.</summary>
[Collection("App folders")]
public sealed class CustomCoverTests
{
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.png", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef.png", false)]
    [InlineData("..\\0123456789abcdef0123456789abcdef.png", false)]
    [InlineData("C:\\x\\0123456789abcdef0123456789abcdef.png", false)]
    [InlineData("0123456789abcdef0123456789abcdef.png:evil", false)]
    [InlineData("CON.png", false)]
    [InlineData(null, false)]
    public void Only_names_we_made_are_ours(string? name, bool ours)
    {
        Assert.Equal(ours, Services.CustomCovers.IsOurs(name));
        Assert.Equal(ours, Services.CustomCovers.PathOf(name) is not null);
    }

    [Fact]
    public void A_small_file_claiming_a_huge_image_is_refused_before_decoding()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omnishelf-bomb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // A PNG header (signature + IHDR) that claims 30000 x 30000 pixels, with no image data.
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52,
                0, 0, 0x75, 0x30, 0, 0, 0x75, 0x30, 8, 6, 0, 0, 0, 0, 0, 0, 0 };
            var file = Path.Combine(dir, "bomb.png");
            File.WriteAllBytes(file, png);
            var folder = Services.CustomCovers.Folder;
            Services.CustomCovers.Folder = Path.Combine(dir, "art");
            try
            {
                Assert.Null(Services.CustomCovers.Import(file));
                Assert.False(Directory.Exists(Services.CustomCovers.Folder));
            }
            finally
            {
                Services.CustomCovers.Folder = folder;
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Sweep_keeps_used_images_and_deletes_the_rest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "omnishelf-sweep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var folder = Services.CustomCovers.Folder;
        Services.CustomCovers.Folder = dir;
        try
        {
            const string used = "0123456789abcdef0123456789abcdef.png", orphan = "fedcba9876543210fedcba9876543210.png", other = "notes.png";
            foreach (var n in new[] { used, orphan, other })
            {
                File.WriteAllText(Path.Combine(dir, n), "x");
            }

            const string fresh = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.png";
            foreach (var n in new[] { used, orphan, other })
            {
                File.SetLastWriteTimeUtc(Path.Combine(dir, n), DateTime.UtcNow.AddHours(-1));
            }

            File.WriteAllText(Path.Combine(dir, fresh), "x"); // Picked in an editor since the app started.
            Services.CustomCovers.Sweep([used, null], DateTime.UtcNow.AddMinutes(-1));
            Assert.True(File.Exists(Path.Combine(dir, used)));
            Assert.False(File.Exists(Path.Combine(dir, orphan)));
            Assert.True(File.Exists(Path.Combine(dir, fresh)));
            Assert.True(File.Exists(Path.Combine(dir, other))); // Not a name we made: never touched.
        }
        finally
        {
            Services.CustomCovers.Folder = folder;
            Directory.Delete(dir, recursive: true);
        }
    }
}
