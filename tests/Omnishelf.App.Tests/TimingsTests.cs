using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

[Collection("Timings file")]
public sealed class TimingsTests
{
    [Fact]
    public void Each_timing_is_one_short_line_and_the_file_keeps_only_the_latest()
    {
        var before = Timings.File;
        var file = Path.Combine(Path.GetTempPath(), $"omnishelf-timings-{Guid.NewGuid():N}", "timings.txt");
        Timings.File = file;
        try
        {
            for (var i = 0; i < Timings.MaxLines + 5; i++)
            {
                Timings.Record("rescan", TimeSpan.FromMilliseconds(812.4), i);
            }

            var lines = File.ReadAllLines(file);
            Assert.Equal(Timings.MaxLines, lines.Length);
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ rescan 812 ms 204 games$", lines[^1]);
            Assert.EndsWith(" rescan 812 ms 5 games", lines[0], StringComparison.Ordinal);
            Assert.NotNull(Timings.SinceProcessStart());
        }
        finally
        {
            Timings.File = before;
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }
}
