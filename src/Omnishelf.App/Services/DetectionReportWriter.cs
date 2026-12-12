using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Platform.Windows;

namespace Omnishelf.App.Services;

/// <summary>
/// One detection run on this PC as a <see cref="DetectionReport"/>. Used by
/// <c>Omnishelf.exe --report</c> and by Settings > "Create detection report…", so both give the same text.
/// </summary>
internal static class DetectionReportWriter
{
    /// <param name="sources">The launchers to read.</param>
    /// <param name="turnedOff">Names of launchers turned off in Settings: listed, never read.</param>
    /// <param name="includeOwned">Read owned games too: the app passes "Show games I own"; <c>--report</c> passes true.</param>
    public static string Build(IReadOnlyList<ISource> sources, IReadOnlyCollection<string> turnedOff, bool includeOwned)
    {
        var host = WindowsPlatform.CreateHost();
        var results = new DetectionRunner(host, includeOwned: includeOwned).RunAllAsync(sources).GetAwaiter().GetResult();
        return DetectionReport.Build(results, host.DirectoryExists, DateTimeOffset.Now, turnedOff, includeOwned);
    }
}
