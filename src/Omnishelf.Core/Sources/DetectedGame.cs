namespace Omnishelf.Core.Sources;

/// <summary>An installed game as one source reports it. Pure data.</summary>
/// <param name="Source">Which source found it.</param>
/// <param name="ExternalId">The source's own ID, already checked against <see cref="Launch.IdPatterns"/>.</param>
/// <param name="Title">Display title.</param>
/// <param name="InstallPath">Canonical install folder (used for process tracking and "Open folder").</param>
/// <param name="Extra">Small source-specific values a launch plan needs (for example Epic's namespace and item IDs).</param>
public sealed record DetectedGame(
    SourceId Source,
    string ExternalId,
    string Title,
    string? InstallPath,
    IReadOnlyDictionary<string, string>? Extra = null)
{
    public long? SizeBytes { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }

    /// <summary>The launcher's own playtime figure, in minutes (Steam and GOG keep one), or null if it has none.</summary>
    public int? PlaytimeMinutes { get; init; }

    /// <summary>
    /// False for a game the account owns but this PC doesn't have installed (read from the launcher's
    /// own local files, never from an account sign-in). It is never launched: its only action is the
    /// launcher's install page, from an explicit "Install in …" click.
    /// </summary>
    public bool IsInstalled { get; init; } = true;

    public string? GetExtra(string key) =>
        Extra is not null && Extra.TryGetValue(key, out var v) ? v : null;

    /// <summary>How the game works with a VR headset, as its launcher says (Steam only for now).</summary>
    public VrSupport Vr => GetExtra(VrExtra.Key) switch
    {
        VrExtra.Only => VrSupport.Only,
        VrExtra.Optional => VrSupport.Optional,
        _ => VrSupport.None,
    };
}

/// <summary>How a game works with a VR headset.</summary>
public enum VrSupport
{
    /// <summary>On screen only, or the launcher doesn't say.</summary>
    None,

    /// <summary>On screen or in VR: Play starts it on screen, Play in VR in SteamVR.</summary>
    Optional,

    /// <summary>Needs a headset: Steam starts SteamVR for it.</summary>
    Only,
}

/// <summary>The <see cref="DetectedGame.Extra"/> key and values that carry <see cref="VrSupport"/>.</summary>
public static class VrExtra
{
    public const string Key = "vr";
    public const string Only = "only";
    public const string Optional = "optional";
}
