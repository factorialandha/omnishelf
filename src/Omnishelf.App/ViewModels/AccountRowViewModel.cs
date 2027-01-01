using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Sources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// One store's row in Settings > Accounts: whether its games were imported, what an import gives and
/// what it doesn't (make clear what needs staying signed in), and the
/// "New games found since your last scan" note.
/// </summary>
public sealed partial class AccountRowViewModel(SourceId source, string name) : ObservableObject
{
    public SourceId Source { get; } = source;

    public string Name { get; } = name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsImported), nameof(SignInLabel))]
    public partial AccountImport? Import { get; set; }

    /// <summary>Games found on this PC for the store that the last import didn't list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewGames), nameof(NewGamesText))]
    public partial int NewSinceImport { get; set; }

    /// <summary>Titles of those games, so the row can say which ones.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewGamesText))]
    public partial IReadOnlyList<string> NewTitles { get; set; } = [];

    /// <summary>A failed sign-in or import, in words; null when the last try went fine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    /// <summary>A sign-in window is open for this store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSignIn))]
    public partial bool IsSigningIn { get; set; }

    /// <summary>False when the project has switched this store's sign-in off (rules bundle).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSignIn), nameof(Status))]
    public partial bool IsAvailable { get; set; } = true;

    /// <summary>
    /// Stores whose sign-in has been checked importing on a real PC. Every other store's row says Preview
    /// until it has.
    /// </summary>
    internal static readonly IReadOnlySet<string> ProvenOnRealPc = new HashSet<string>(StringComparer.Ordinal) { "gog", "battlenet", "xbox" };

    /// <summary>Not yet proven on a real PC: the row shows a Preview tag and says so to a screen reader.</summary>
    public bool IsPreview => !ProvenOnRealPc.Contains(Source.Value);

    /// <summary>The row's name as a screen reader says it: "Epic Games, preview".</summary>
    public string RowName => IsPreview ? Strings.Format(Strings.XPreview, Name) : Name;

    /// <summary>The import lists the account's games. Ubisoft's only adds playtime to games already here.</summary>
    public bool AddsGames => Source != SourceId.Ubisoft;

    public bool IsImported => Import is not null;

    public bool HasNewGames => Import is not null && NewSinceImport > 0;

    public bool HasError => Error is not null;

    public bool CanSignIn => IsAvailable && !IsSigningIn;

    public string SignInLabel => Import is null ? Strings.SignIn : Strings.SignInAgain;

    public string SignInName => Strings.Format(Strings.SignInToX, Name);

    public string ForgetName => Strings.Format(Strings.ForgetXImport, Name);

    /// <summary>
    /// The row leads with the store, its status and Sign in; what an import gives (and Forget) open on demand,
    /// so the rows compare at a glance. Failures and new games always show.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsToggleText))]
    public partial bool IsDetailsOpen { get; set; }

    public string DetailsToggleText => IsDetailsOpen ? Strings.HideDetails : Strings.WhatSigningInGives;

    public string DetailsToggleName => Strings.Format(Strings.WhatSigningInToXGives, Name);

    [RelayCommand]
    private void ToggleDetails() => IsDetailsOpen = !IsDetailsOpen;

    public string Status => !IsAvailable ? Strings.SignInIsSwitchedOffForNow
        : Import is null ? Strings.NotSignedIn
        : Strings.Format(AddsGames
            ? Import.Games.Count == 1 ? Strings.Imported1GameOnX : Strings.ImportedXGamesOnY
            : Import.Games.Count == 1 ? Strings.ImportedPlaytimeFor1GameOnX : Strings.ImportedPlaytimeForXGamesOnY, Import.Games.Count, Import.ImportedAt.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture));

    public string NewGamesText => NewSinceImport == 1
        ? Strings.Format(Strings.N1NewGameSinceYourLastScan, NewTitles.Count > 0 ? NewTitles[0] : Name)
        : Strings.Format(Strings.XNewGamesSinceYourLastScan, NewSinceImport, TitleList());

    /// <summary>Up to three titles, then "and N more".</summary>
    private string TitleList()
    {
        var shown = string.Join(", ", NewTitles.Take(3));
        return NewTitles.Count > 3 ? Strings.Format(Strings.XAndNMore, shown, NewTitles.Count - 3) : shown;
    }

    /// <summary>What signing in gives for this store, and what only signing in again picks up.</summary>
    public string WhatItGives => Source.Value switch
    {
        "gog" => Strings.GogImportGives,
        "battlenet" => Strings.BattleNetImportGives,
        "epic" => Strings.EpicImportGives,
        "xbox" => Strings.XboxImportGives,
        "itch" => Strings.ItchImportGives,
        "ubisoft" => Strings.UbisoftImportGives,
        _ => "",
    };
}
