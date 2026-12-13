using Omnishelf.App.ViewModels;
using Omnishelf.Library;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>TV mode left preview: an old "Start in TV mode" tick that didn't count (preview off) stays without effect.</summary>
public sealed class TvPreviewRetiredTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("omnishelf-tvpreview-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string? Run(string? preview, string? startInTv)
    {
        using var st = LibraryStore.Open(Path.Combine(dir, "library.db"));
        if (preview is not null)
        {
            st.SetSetting("tvModePreview", preview);
        }

        if (startInTv is not null)
        {
            st.SetSetting("startInTv", startInTv);
        }

        LibraryViewModel.RetireTvPreviewSetting(st);
        Assert.Equal(preview is null ? null : "retired", st.GetSetting("tvModePreview"));
        return st.GetSetting("startInTv");
    }

    [Fact]
    public void Start_in_tv_with_the_preview_off_is_turned_off() => Assert.Equal("0", Run("0", "1"));

    [Fact]
    public void Start_in_tv_with_the_preview_on_stays_on() => Assert.Equal("1", Run("1", "1"));

    [Fact]
    public void A_new_library_is_left_alone() => Assert.Null(Run(null, null));

    [Fact]
    public void It_runs_once_so_a_later_tick_counts()
    {
        Assert.Equal("0", Run("0", "1"));
        using var st = LibraryStore.Open(Path.Combine(dir, "library.db"));
        st.SetSetting("startInTv", "1");
        LibraryViewModel.RetireTvPreviewSetting(st);
        Assert.Equal("1", st.GetSetting("startInTv"));
    }
}
