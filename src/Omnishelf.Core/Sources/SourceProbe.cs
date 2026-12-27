namespace Omnishelf.Core.Sources;

/// <summary>Whether a launcher is installed, and where its own executable lives.</summary>
/// <param name="Installed">True when the launcher was found.</param>
/// <param name="InstallRoot">The launcher's install folder, if known.</param>
/// <param name="LauncherExe">Full path to the launcher's own executable, if one is used for launching.</param>
/// <param name="Version">Launcher version, if it records one.</param>
public sealed record SourceProbe(bool Installed, string? InstallRoot = null, string? LauncherExe = null, string? Version = null)
{
    public static readonly SourceProbe NotInstalled = new(false);

    /// <summary>The launcher's files are in a format not yet checked on a real PC: its row says Preview.</summary>
    public bool IsPreview { get; init; }
}
