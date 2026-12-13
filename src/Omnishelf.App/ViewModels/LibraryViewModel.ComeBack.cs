using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.Core.Tracking;
using Omnishelf.Library;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// TV mode, while a game Omnishelf started runs: holding View + Menu brings Omnishelf back over it (the
/// window does that part), and TV Home then features the game as "Now playing", with A or B going back to
/// it. A TV Settings switch turns the shortcut off; the Starting screen mentions it for the first few launches.
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string ComeBackShortcutSetting = "tvComeBackShortcut";
    private const string ComeBackHintsSetting = "tvComeBackHints";

    /// <summary>How many TV launches show "Hold View + Menu to come back here." under Starting.</summary>
    public const int ComeBackHintLaunches = 5;

    private int comeBackHintsShown;

    /// <summary>TV Settings › Controllers: "Controller shortcut to return to Omnishelf". On by default.</summary>
    [ObservableProperty]
    public partial bool ComeBackShortcutOn { get; set; } = true;

    partial void OnComeBackShortcutOnChanged(bool value)
    {
        ComeBackShortcutChanged?.Invoke(this, EventArgs.Empty);
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(ComeBackShortcutSetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    /// <summary>The shortcut was switched on or off: the window starts or stops watching for it.</summary>
    public event EventHandler? ComeBackShortcutChanged;

    [RelayCommand]
    private void ToggleComeBackShortcut() => ComeBackShortcutOn = !ComeBackShortcutOn;

    private void LoadComeBackSettings(LibraryStore st)
    {
        ComeBackShortcutOn = st.GetSetting(ComeBackShortcutSetting) != "0";
        comeBackHintsShown = int.TryParse(st.GetSetting(ComeBackHintsSetting), out var n) ? Math.Clamp(n, 0, ComeBackHintLaunches) : 0;
    }

    /// <summary>
    /// A TV launch is starting: whether its Starting screen mentions the shortcut. Counts the launch, so only
    /// the first <see cref="ComeBackHintLaunches"/> show it.
    /// </summary>
    private bool TakeComeBackHint()
    {
        if (!IsTvMode || !ComeBackShortcutOn || comeBackHintsShown >= ComeBackHintLaunches)
        {
            return false;
        }

        comeBackHintsShown++;
        var shown = comeBackHintsShown.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _ = UseStoreAsync(st => st.SetSetting(ComeBackHintsSetting, shown), "Couldn't save the setting: the library file is busy or read-only.");
        return true;
    }

    /// <summary>The processes of the games Omnishelf started that are running now: the shortcut acts only over these.</summary>
    public IReadOnlyCollection<int> ActiveGameProcessIds() =>
        [.. tracker.Active.Where(s => s.State == SessionState.Running).SelectMany(s => s.ProcessIds)];

    /// <summary>The running game's tile, if one is running: TV Home's "Now playing" card.</summary>
    public GameTileViewModel? NowPlayingTile =>
        Continue.Concat(visibleTiles).FirstOrDefault(t => t.IsNowPlaying);

    /// <summary>A or B on the "Now playing" card (or B at Home): the window hands the foreground back to the game.</summary>
    public event EventHandler? BackToGameRequested;

    [RelayCommand]
    private void BackToGame()
    {
        if (NowPlayingTile is not null)
        {
            BackToGameRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Omnishelf came back over the running game: Home, focused on its card, with the session time read again.</summary>
    public void CameBackOverGame()
    {
        BuildShelf();
        if (!IsTvMode || NowPlayingTile is not { } playing)
        {
            return;
        }

        playing.RefreshSessionTime();
        IsPowerMenuOpen = false;
        TvTab = TvTab.Home;
        ShelfFocus = playing;
    }
}
