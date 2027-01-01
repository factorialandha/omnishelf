using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core.Sources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Making optional store sign-in easier to find: a dismissible tip above All games (and on the TV Home), one
/// quiet line in Not installed for a store chip that isn't imported, and one on a game page with no
/// playtime. None of them signs in by itself; each only opens the store's own sign-in when clicked.
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string SignInTipSetting = "signInTipHidden";

    /// <summary>Hidden for good: by its × (or X on TV), or by the first import.</summary>
    private bool signInTipHidden;

    /// <summary>Raised by "Sign in to stores…": the window scrolls Settings to Store accounts.</summary>
    public event EventHandler? StoreAccountsRequested;

    /// <summary>Stores with a sign-in that this PC has the launcher for, in the Settings order.</summary>
    public IReadOnlyList<AccountRowViewModel> SignInTipStores =>
        [.. Accounts.Where(a => a.IsAvailable && a.AddsGames && Sources.Any(s => s.Id == a.Source.Value && s.IsInstalled))];

    private bool WantsSignInTip => !signInTipHidden && !Accounts.Any(a => a.IsImported && a.AddsGames) && SignInTipStores.Count > 0;

    /// <summary>Desktop Library, above All games.</summary>
    public bool ShowSignInTip => WantsSignInTip && !IsTvMode && Section == LibrarySection.Library && !IsSearching && ShowWallNow;

    /// <summary>TV Home, under the shelf.</summary>
    public bool ShowTvSignInTip => WantsSignInTip && IsTvHome;

    /// <summary>"Sign in to Epic, GOG, Xbox, Battle.net or itch.io to add every game you own, with playtime. …"</summary>
    public string SignInTipText => Strings.Format(Strings.SignInToXToAddEveryGame, OrList(SignInTipStores.Select(a => a.Name).ToList()));

    /// <summary>Short store marks for the tip (hidden when narrow).</summary>
    public IReadOnlyList<string> SignInTipBadges => [.. SignInTipStores.Select(a => Badge(a.Source))];

    /// <summary>TV: the tip has focus, so the hints offer X to hide it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlayHints))]
    public partial bool IsSignInTipFocused { get; set; }

    [RelayCommand]
    private void HideSignInTip()
    {
        HideSignInTipForGood();
        IsSignInTipFocused = false;
    }

    private void HideSignInTipForGood()
    {
        if (signInTipHidden)
        {
            return;
        }

        signInTipHidden = true;
        NotifySignInTips();
        _ = UseStoreAsync(st => st.SetSetting(SignInTipSetting, "1"), "Couldn't save the setting: the library file is busy or read-only.");
    }

    /// <summary>Brings the tip back (tests, which share one library file across runs).</summary>
    internal void ResetSignInTip()
    {
        signInTipHidden = false;
        _ = UseStoreAsync(st => st.SetSetting(SignInTipSetting, "0"), "Couldn't save the setting: the library file is busy or read-only.");
        NotifySignInTips();
    }

    /// <summary>Settings > Launchers and accounts, scrolled to Store accounts.</summary>
    [RelayCommand]
    private void OpenStoreAccounts()
    {
        Section = LibrarySection.Sources;
        OpenSettingsGroup(SettingsGroup.Launchers);
        StoreAccountsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The store's sign-in row when it can sign in and hasn't imported yet; otherwise null.</summary>
    internal AccountRowViewModel? SignInRowFor(SourceId source) =>
        Accounts.FirstOrDefault(a => a.Source == source && a.IsAvailable && !a.IsImported);

    /// <summary>Not installed with one store's chip on, and that store isn't imported.</summary>
    public AccountRowViewModel? NotInstalledSignInStore =>
        !IsTvMode && Section == LibrarySection.NotInstalled && !IsSearching && SelectedFilter?.Source is { } source && SignInRowFor(source) is { AddsGames: true } row ? row : null;

    public bool ShowNotInstalledSignIn => NotInstalledSignInStore is not null;

    public string NotInstalledSignInText => NotInstalledSignInStore is { } row ? Strings.Format(Strings.OnlyXGamesThisPcHasSeen, row.Name) : "";

    public string NotInstalledSignInLink => NotInstalledSignInStore is { } row ? Strings.Format(Strings.SignInToXEllipsis, row.Name) : "";

    private void NotifySignInTips()
    {
        foreach (var name in new[]
        {
            nameof(SignInTipStores), nameof(ShowSignInTip), nameof(ShowTvSignInTip), nameof(SignInTipText), nameof(SignInTipBadges),
            nameof(NotInstalledSignInStore), nameof(ShowNotInstalledSignIn), nameof(NotInstalledSignInText), nameof(NotInstalledSignInLink),
        })
        {
            OnPropertyChanged(name);
        }

        if (Page is { } page)
        {
            page.SignInStore = SignInRowFor(page.Tile.Game.Source);
        }
    }

    private static string Badge(SourceId source) => source.Value switch
    {
        "epic" => "EPIC",
        "gog" => "GOG",
        "xbox" => "XBOX",
        "battlenet" => "B.NET",
        "itch" => "ITCH",
        _ => source.Value.ToUpperInvariant(),
    };

    /// <summary>"A", "A or B", "A, B or C".</summary>
    private static string OrList(List<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => Strings.Format(Strings.XOrY, string.Join(", ", names[..^1]), names[^1]),
    };
}
