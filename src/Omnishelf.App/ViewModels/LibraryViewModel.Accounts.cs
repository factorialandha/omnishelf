using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Sources.Accounts;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Optional store sign-in.
/// Off by default: with nothing imported, the library is exactly what the launchers' own files say.
/// Import once: the sign-in window reads the store's library, Omnishelf keeps only that list
/// (no account name, token or cookie), and the window's session is thrown away. Nothing here ever signs
/// in by itself; the "new games since your last scan" note only compares IDs on this PC.
/// </summary>
public sealed partial class LibraryViewModel
{
    private readonly AccountImportStore? accountImports = OpenAccountImports();

    public ObservableCollection<AccountRowViewModel> Accounts { get; } =
        [.. AccountProviders.Sources.Select(s => new AccountRowViewModel(s, AccountDisplayName(s.Value)))];

    /// <summary>The store's sign-in, with what the current rules allow (Epic's launcher client comes from them).</summary>
    public IAccountProvider? ProviderFor(AccountRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return AccountProviders.For(row.Source, rules?.Current, UbisoftGames);
    }

    /// <summary>
    /// The library's Ubisoft games with the ID Ubisoft's statistics know them by, from the launcher's product
    /// cache. Called off the UI thread, once signed in.
    /// </summary>
    private IReadOnlyList<UbisoftGame> UbisoftGames()
    {
        if (localResults.FirstOrDefault(r => r.Source.Id == Omnishelf.Core.Sources.SourceId.Ubisoft) is not { Status: SourceStatus.Ok } local)
        {
            return [];
        }

        try
        {
            var spaces = Omnishelf.Sources.Ubisoft.UbisoftSource.SpaceIds(CreateHost(), local.Probe, local.Games.Select(g => g.ExternalId).ToHashSet(StringComparer.Ordinal));
            return [.. local.Games.Where(g => spaces.ContainsKey(g.ExternalId)).Select(g => new UbisoftGame(g.ExternalId, g.Title, spaces[g.ExternalId]))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Omnishelf.Formats.FormatException)
        {
            throw new InvalidDataException("Ubisoft Connect's product cache couldn't be read (" + ex.GetType().Name + ").", ex);
        }
    }

    /// <summary>Raised by "Sign in"; the window opens the store's sign-in window and calls <see cref="FinishSignInAsync"/>.</summary>
    public event EventHandler<AccountRowViewModel>? SignInRequested;

    internal static Func<AccountImportStore?> CreateAccountImports { get; set; } = () =>
        new AccountImportStore(Services.AppData.In("accounts"));

    private static AccountImportStore? OpenAccountImports()
    {
        try
        {
            return CreateAccountImports();
        }
#pragma warning disable CA1031 // No accounts folder: sign-in just isn't offered.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private static string AccountDisplayName(string source) => source switch
    {
        "gog" => "GOG",
        "battlenet" => "Battle.net",
        "epic" => "Epic Games",
        "xbox" => "Xbox",
        "itch" => "itch.io",
        "ubisoft" => "Ubisoft Connect",
        _ => source,
    };

    /// <summary>Loads each store's last import and applies the rules' per-store switch.</summary>
    private void LoadAccounts()
    {
        foreach (var row in Accounts)
        {
            row.IsAvailable = accountImports is not null && (rules?.Current.AllowsSignIn(row.Source) ?? true)
                && AccountProviders.For(row.Source, rules?.Current) is not null;
            row.Import = row.IsAvailable ? accountImports?.Load(row.Source) : null;
        }
    }

    /// <summary>
    /// Folds each store's import into its scan result (local data wins) and counts games this PC found
    /// that the import didn't list. A store whose sign-in is switched off contributes nothing.
    /// </summary>
    /// <summary>The last scan's own results, before any import was folded in.</summary>
    private IReadOnlyList<SourceResult> localResults = [];

    private List<SourceResult> ApplyAccounts(IReadOnlyList<SourceResult> results)
    {
        LoadAccounts();
        localResults = results;
        var merged = results.ToList();
        foreach (var row in Accounts)
        {
            var i = merged.FindIndex(r => r.Source.Id == row.Source);
            if (i < 0 || row.Import is null)
            {
                row.NewSinceImport = 0;
                row.NewTitles = [];
                continue;
            }

            var fresh = AccountMerge.NewSinceImport(merged[i], row.Import);
            row.NewTitles = [.. fresh.Select(g => g.Title)];
            row.NewSinceImport = fresh.Count;
            merged[i] = AccountMerge.Apply(merged[i], row.Import, ShowOwnedGames);
        }

        OnPropertyChanged(nameof(HasNewAccountGames));
        OnPropertyChanged(nameof(LaunchersGroupSummary));
        OnPropertyChanged(nameof(NewAccountGamesText));
        return merged;
    }

    /// <summary>One quiet line in Settings when any store has games the last import didn't list.</summary>
    public bool HasNewAccountGames => Accounts.Any(a => a.HasNewGames);

    public string NewAccountGamesText => Strings.Format(Strings.NewGamesFoundInXSignInAgain,
        string.Join(", ", Accounts.Where(a => a.HasNewGames).Select(a => a.Name)));

    [RelayCommand]
    private void SignInToStore(AccountRowViewModel? row)
    {
        if (row is null || !row.CanSignIn || accountImports is null)
        {
            return;
        }

        row.Error = null;
        row.IsSigningIn = true;
        SignInRequested?.Invoke(this, row);
    }

    /// <summary>The sign-in window closed: save what it imported (null = cancelled), or show what went wrong.</summary>
    public async Task FinishSignInAsync(AccountRowViewModel row, AccountImport? import, string? error)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.IsSigningIn = false;
        if (error is not null)
        {
            // Not counted in the usage summary: that only ever says whether sign-in is on, never which store.
            row.Error = error;
            return;
        }

        if (import is null || import.Source != row.Source || accountImports is null)
        {
            return;
        }

        // Games this PC already has for the store that the account doesn't list are not "new since the scan".
        import = AccountMerge.WithLocalBaseline(import, localResults.FirstOrDefault(r => r.Source.Id == row.Source));
        try
        {
            accountImports.Save(import);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            row.Error = Strings.CouldntSaveTheImportedGames;
            return;
        }

        row.Import = import;

        // The library's sign-in tip has done its job once any store's games are imported.
        if (row.AddsGames)
        {
            HideSignInTipForGood();
        }

        await RefreshAsync();
    }

    /// <summary>Removes a store's imported games from the library (the launcher's own files still count).</summary>
    [RelayCommand]
    private async Task ForgetStoreImport(AccountRowViewModel? row)
    {
        if (row is null || accountImports is null)
        {
            return;
        }

        try
        {
            accountImports.Forget(row.Source);

            // The test-only frame trace (OMNISHELF_SIGNIN_TRACE) sits beside the imports; nothing from a sign-in stays (T24).
            if (Path.GetDirectoryName(accountImports.Folder) is { } dataFolder)
            {
                File.Delete(Path.Combine(dataFolder, "signin-frames.txt"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            row.Error = Strings.CouldntSaveTheImportedGames;
            return;
        }

        row.Import = null;
        row.NewSinceImport = 0;
        row.NewTitles = [];
        await RefreshAsync();
    }
}
