using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.App.Services;
using Omnishelf.Platform.Windows;
using Omnishelf.Sources.Steam;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// VR and the Steam client (a VR section plus badges, and an Apps row on TV Home): Steam's
/// own VR flags mark games VR or VR only; a VR section (sidebar and TV tab) lists them with Start SteamVR;
/// TV Home has an Apps row with Steam Big Picture and SteamVR. Omnishelf never checks for a headset:
/// SteamVR says so itself when it can't find one.
/// </summary>
public sealed partial class LibraryViewModel
{
    /// <summary>Games Steam marks as VR (installed and owned), for the sidebar count.</summary>
    public int VrCount => visibleTiles.Count(t => t.IsVr);

    /// <summary>Any VR game: the VR section and TV tab show only then.</summary>
    public bool HasVr => visibleTiles.Any(t => t.IsVr);

    private SourceResult? SteamResult => lastResults.FirstOrDefault(r => r.Source.Id == SourceId.Steam && r.Probe.Installed);

    /// <summary>Steam is on this PC: Steam Big Picture is in TV Home's Apps row.</summary>
    public bool HasSteam => SteamResult is not null;

    /// <summary>SteamVR is installed (from the last scan): Start SteamVR shows.</summary>
    public bool HasSteamVr => PreviewSteamVr ?? SteamResult?.Source is SteamSource { SteamVrInstalled: true };

    /// <summary>For tests and previews: SteamVR counts as installed without a scan.</summary>
    internal bool? PreviewSteamVr { get; set; }

    /// <summary>For tests and previews: the launchers a scan reported (Steam's result decides the Apps row).</summary>
    internal void PreviewResults(IReadOnlyList<SourceResult> results)
    {
        lastResults = results;
        RaiseSteamChanged();
    }

    /// <summary>The VR section's line under the heading, with Start SteamVR when it's installed.</summary>
    public bool ShowVrHeader => IsVrSection && !IsSearching;

    /// <summary>TV Home's Apps row: Big Picture and SteamVR, when Steam is here.</summary>
    public bool ShowAppsRow => IsTvHome && HasSteam;

    /// <summary>What has focus in TV mode, for the A hint: a VR-only game, an Apps card, or anything else.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayHintLabel), nameof(BackHintLabel))]
    public partial TvFocusKind TvFocus { get; set; }

    /// <summary>The A hint: PLAY IN VR on a VR-only game (as its page says), OPEN on an Apps card, else PLAY.</summary>
    public string PlayHintLabel => TvFocus switch
    {
        TvFocusKind.VrOnlyGame => Strings.PlayInVrCaps,
        TvFocusKind.App => Strings.OpenCaps,
        TvFocusKind.NowPlaying => Strings.BackToGameCaps,
        _ => Strings.PlayCaps,
    };

    /// <summary>The B hint: BACK TO GAME on the "Now playing" card (B at Home goes back to the game), else BACK.</summary>
    public string BackHintLabel => TvFocus == TvFocusKind.NowPlaying ? Strings.BackToGameCaps : Strings.BACK;

    /// <summary>Big Picture or SteamVR was opened from Omnishelf: TV mode watches it and comes back when it closes.</summary>
    public event EventHandler<SteamClientPart>? SteamPartOpened;

    private void RaiseSteamChanged()
    {
        OnPropertyChanged(nameof(HasSteam));
        OnPropertyChanged(nameof(HasSteamVr));
        OnPropertyChanged(nameof(ShowAppsRow));
    }

    [RelayCommand]
    private Task StartSteamVrAsync() => OpenSteamPartAsync(SteamClientPart.SteamVr, Strings.SteamVr);

    [RelayCommand]
    private Task OpenBigPictureAsync() => OpenSteamPartAsync(SteamClientPart.BigPicture, Strings.SteamBigPicture);

    private async Task OpenSteamPartAsync(SteamClientPart part, string name)
    {
        if (SteamResult is not { } steam)
        {
            StatusText = Strings.Format(Strings.XDidntOpenIsSteamInstalled, name);
            return;
        }

        // As for a game: Steam's window may come up in front of the full-screen TV window.
        if (OperatingSystem.IsWindows() && IsTvMode && WindowsForeground.ForegroundProcessId() == Environment.ProcessId)
        {
            WindowsForeground.AllowNextToTakeForeground();
        }

        try
        {
            var verdict = await launcher.OpenSteamAsync(part, steam.Probe);
            if (!verdict.Allowed)
            {
                StatusText = Strings.Format(Strings.XDidntOpenIsSteamInstalled, name);
                return;
            }
        }
        catch (Exception ex) when (LaunchMessages.IsLaunchFailure(ex))
        {
            CountFailure("steam-part:error", SourceId.Steam);
            StatusText = Strings.Format(Strings.XDidntOpenIsSteamInstalled, name);
            return;
        }

        StatusText = Strings.Format(Strings.OpeningX, name);
        SteamPartOpened?.Invoke(this, part);
    }

    /// <summary>Steam's own processes, for watching Big Picture (its window belongs to steamwebhelper).</summary>
    public IReadOnlyCollection<int> SteamProcessIds()
    {
        if (!OperatingSystem.IsWindows() || SteamResult?.Probe.LauncherExe is not { } exe)
        {
            return [];
        }

        var ids = new HashSet<int>(HostPlatform.ProcessIdsOf(exe));
        ids.UnionWith(HostPlatform.ProcessIdsOf("steamwebhelper.exe"));
        return ids;
    }

    /// <summary>SteamVR's status window process (vrmonitor), for watching SteamVR.</summary>
    public static IReadOnlyCollection<int> SteamVrProcessIds() =>
        OperatingSystem.IsWindows() ? HostPlatform.ProcessIdsOf("vrmonitor.exe") : [];
}

/// <summary>What kind of control has focus in TV mode, for the A hint.</summary>
public enum TvFocusKind
{
    Other,
    VrOnlyGame,
    App,

    /// <summary>TV Home's "Now playing" card: A and B go back to the running game.</summary>
    NowPlaying,
}
