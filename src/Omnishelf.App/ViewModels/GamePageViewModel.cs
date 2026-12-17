using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.App.Services;
using Omnishelf.Core.Host;
using Omnishelf.Core.Sources;
using Omnishelf.Library;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// The game page around one tile: the hero, "Your play", Details, "Your copies" and About. Details, the
/// backdrop and screenshots arrive later (from the proxy, or from disk); until then, and whenever there
/// are none, each row or section that would be empty is hidden, never shown with a blank value.
/// </summary>
public sealed partial class GamePageViewModel : ObservableObject
{
    /// <summary>About this long, the description is cut, with "More" to read the rest.</summary>
    public const int ShortSummary = 1200;

    public GamePageViewModel(GameTileViewModel tile)
    {
        Tile = tile;
        tile.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GameTileViewModel.Stats) or nameof(GameTileViewModel.Game) or nameof(GameTileViewModel.Title))
            {
                RefreshPlay();
            }
        };
        Copies = [new CopyRow(tile, primary: true), .. tile.Alternates.Select(a => new CopyRow(a, primary: false))];
    }

    public GameTileViewModel Tile { get; }

    // ---- Hero ---------------------------------------------------------------------------------

    /// <summary>The art backdrop (an IGDB artwork, else the first screenshot); the tint shows until it loads.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackdrop))]
    public partial Bitmap? Backdrop { get; set; }

    public bool HasBackdrop => Backdrop is not null;

    /// <summary>Details are still being read or downloaded: the About section shows placeholder lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAboutSkeleton))]
    public partial bool IsLoadingDetails { get; internal set; } = true;

    /// <summary>Placeholder lines where About will be, until the details arrive or turn out to be missing.</summary>
    public bool ShowAboutSkeleton => IsLoadingDetails && !HasAbout;

    /// <summary>The title's tint, dark in both themes, because the hero always is.</summary>
    public IBrush Tint => new SolidColorBrush(new HslColor(1, Tile.PlaceholderHue, 0.30, 0.20).ToRgb());

    /// <summary>The placeholder cover's title colour on that tint.</summary>
    public IBrush TintForeground => new SolidColorBrush(new HslColor(1, Tile.PlaceholderHue, 0.30, 0.78).ToRgb());

    /// <summary>"ROGUELIKE · SUPERGIANT GAMES · 2020", from whatever of the three is known.</summary>
    public string? Kicker
    {
        get
        {
            if (Details is not { } d)
            {
                return null;
            }

            var parts = new[] { d.Genres.Count > 0 ? d.Genres[0] : null, d.Developers.Count > 0 ? d.Developers[0] : null, d.Released?.Year.ToString(CultureInfo.InvariantCulture) }
                .OfType<string>().ToList();
            return parts.Count == 0 ? null : string.Join(" · ", parts).ToUpper(CultureInfo.CurrentCulture);
        }
    }

    public bool HasKicker => Kicker is not null;

    /// <summary>Under Play: "Epic Games · Enter".</summary>
    public string PlayHint => Strings.Format(Strings.XEnter, Tile.Vr == VrSupport.Only ? Strings.StartsSteamVr : Tile.SourceName);

    /// <summary>The "…" menu: folder, edit, the other launchers, then hide or remove.</summary>
    public IReadOnlyList<MenuEntry> Menu { get; init; } = [];

    // ---- Your play ----------------------------------------------------------------------------

    public string? TimePlayed => Tile.Played is var p && p > TimeSpan.Zero ? LibraryViewModel.Duration(p) : null;

    /// <summary>Under the time played: whose count it is, when it's the launcher's ("Time played, from Steam").</summary>
    public string TimePlayedLabel => Tile.PlayedFromLauncher ? Strings.Format(Strings.TimePlayedFromX, NoBreak(Tile.SourceName)) : Strings.TimePlayed;

    /// <summary>A launcher name kept on one line when a label wraps ("Ubisoft Connect" never splits).</summary>
    internal static string NoBreak(string name) => name.Replace(' ', '\u00A0');

    public string? LastPlayed => (Tile.Game.LastPlayed ?? Tile.Stats?.LastPlayed) is { } t ? GameTileViewModel.Ago(t, DateTimeOffset.Now) : null;

    public string? Sessions => Tile.Stats is { Sessions: > 0 and var n } ? n.ToString("N0", CultureInfo.CurrentCulture) : null;

    public string? FirstPlayed => Tile.Stats?.FirstPlayed is { } t ? t.ToLocalTime().ToString("MMM yyyy", CultureInfo.CurrentCulture) : null;

    public bool HasTimePlayed => TimePlayed is not null;

    public bool HasLastPlayed => LastPlayed is not null;

    public bool HasSessions => Sessions is not null;

    public bool HasFirstPlayed => FirstPlayed is not null;

    /// <summary>The game's store when it offers sign-in and isn't imported (set by the library); else null.</summary>
    public AccountRowViewModel? SignInStore
    {
        get => signInStore;
        set
        {
            if (SetProperty(ref signInStore, value))
            {
                OnPropertyChanged(nameof(ShowPlaytimeSignIn));
                OnPropertyChanged(nameof(PlaytimeSignInText));
                OnPropertyChanged(nameof(PlaytimeSignInLink));
                OnPropertyChanged(nameof(ShowPlaySection));
            }
        }
    }

    private AccountRowViewModel? signInStore;

    /// <summary>Your play has no playtime, and signing in to the game's store could bring it in.</summary>
    public bool ShowPlaytimeSignIn => SignInStore is not null && !HasTimePlayed;

    public string PlaytimeSignInText => SignInStore is { } row ? Strings.Format(Strings.NoPlaytimeYetSignInToX, row.Name) : "";

    public string PlaytimeSignInLink => SignInStore is { } row ? Strings.Format(Strings.SignInToXEllipsis, row.Name) : "";

    /// <summary>The Your play block shows for stats, or for the sign-in line alone.</summary>
    public bool ShowPlaySection => HasPlay || ShowPlaytimeSignIn;

    public bool HasPlay => HasTimePlayed || HasLastPlayed || HasSessions || HasFirstPlayed;

    private void RefreshPlay()
    {
        foreach (var name in new[] { nameof(TimePlayed), nameof(TimePlayedLabel), nameof(LastPlayed), nameof(Sessions), nameof(FirstPlayed), nameof(HasTimePlayed), nameof(HasLastPlayed), nameof(HasSessions), nameof(HasFirstPlayed), nameof(HasPlay), nameof(ShowPlaytimeSignIn), nameof(ShowPlaySection), nameof(Folder), nameof(HasFolder), nameof(HasDetailRows), nameof(PlayHint), nameof(HasNotInstalledNote), nameof(NotInstalledNote) })
        {
            OnPropertyChanged(name);
        }
    }

    // ---- Details ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Kicker), nameof(HasKicker), nameof(Developer), nameof(HasDeveloper), nameof(Publisher), nameof(HasPublisher),
        nameof(Released), nameof(HasReleased), nameof(Genres), nameof(HasGenres), nameof(HasDetailRows), nameof(Summary), nameof(HasSummary),
        nameof(IsSummaryCut), nameof(HasAbout), nameof(HasAttribution), nameof(HasNotInstalledNote))]
    public partial GameDetails? Details { get; set; }

    public string? Developer => Join(Details?.Developers);

    public string? Publisher => Join(Details?.Publishers);

    public string? Released => Details?.Released?.ToString("d MMM yyyy", CultureInfo.CurrentCulture);

    public IReadOnlyList<string> Genres => Details?.Genres ?? [];

    /// <summary>"15.2 GB", once counted; null while counting or when the folder can't be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallSize), nameof(HasDetailRows))]
    public partial string? InstallSize { get; set; }

    public string? Folder => Tile.IsInstalled && !string.IsNullOrEmpty(Tile.Game.InstallPath) ? HostPlatform.Display(Tile.Game.InstallPath) : null;

    public bool HasDeveloper => Developer is not null;

    public bool HasPublisher => Publisher is not null;

    public bool HasReleased => Released is not null;

    public bool HasGenres => Genres.Count > 0;

    public bool HasInstallSize => InstallSize is not null;

    public bool HasFolder => Folder is not null;

    public bool HasDetailRows => Tile.IsVr || HasDeveloper || HasPublisher || HasReleased || HasGenres || HasInstallSize || HasFolder;

    private static string? Join(IReadOnlyList<string>? names) => names is { Count: > 0 } ? string.Join(", ", names) : null;

    // ---- Your copies --------------------------------------------------------------------------

    /// <summary>Every launcher that has this game, the one Play uses first.</summary>
    public IReadOnlyList<CopyRow> Copies { get; }

    /// <summary>Only worth a section when there's more than the one copy Play already names.</summary>
    public bool HasCopies => Copies.Count > 1;

    // ---- About --------------------------------------------------------------------------------

    /// <summary>The description, cut near <see cref="ShortSummary"/> characters until "More" is chosen. Plain text only.</summary>
    public string? Summary => Details?.Summary is not { } s ? null : ShowFullSummary || s.Length <= ShortSummary ? s : Cut(s);

    public bool HasSummary => Details?.Summary is not null;

    public bool IsSummaryCut => Details?.Summary is { Length: > ShortSummary } && !ShowFullSummary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(IsSummaryCut))]
    public partial bool ShowFullSummary { get; set; }

    /// <summary>At most three screenshots in the strip; the third says "+N" when there are more.</summary>
    public IReadOnlyList<ShotTile> Shots { get; private set; } = [];

    public bool HasShots => Shots.Count > 0;

    public bool HasAbout => HasSummary || HasShots;

    /// <summary>For a game that isn't installed and has nothing else to show, one line on what to do.</summary>
    public string NotInstalledNote => Strings.Format(Tile.IsFromCloudSaves ? Strings.NotInstalledFoundFromCloudSavesInstallItInX : Strings.NotInstalledInstallItInXTo, Tile.SourceName);

    /// <summary>Also shown, whatever else the page has, for a game owned only because of a cloud-save folder (security review).</summary>
    public bool HasNotInstalledNote => Tile.IsNotInstalled && ((!HasAbout && !HasDetailRows && !HasPlay) || (Tile.IsFromCloudSaves && !HasCopies));

    /// <summary>IGDB's terms: say where the description and images came from, wherever they're shown.</summary>
    public bool HasAttribution => HasAbout;

    internal static string Cut(string s)
    {
        var cut = s.LastIndexOf(' ', ShortSummary);
        return string.Concat(s.AsSpan(0, cut > ShortSummary / 2 ? cut : ShortSummary).TrimEnd(" ,;:"), "…");
    }

    // ---- Loading ------------------------------------------------------------------------------

    /// <summary>
    /// Fill in details, backdrop, screenshots and install size. Runs on the UI thread except while waiting;
    /// stops quietly when the page closes (ct). With downloads off, only what's already saved is used.
    /// <paramref name="fetch"/> is cancelled when downloads are turned off: from then on nothing more is
    /// downloaded, and the page carries on with what's saved.
    /// </summary>
    public async Task LoadAsync(CoverCache? cache, bool download, CancellationToken ct, CancellationToken fetch = default)
    {
        var size = Folder is { } folder ? Task.Run(() => FolderSize(folder, ct), ct) : Task.FromResult<long?>(null);
        using var online = download ? CancellationTokenSource.CreateLinkedTokenSource(ct, fetch) : null;

        // A download when allowed; once downloads are turned off, only what's saved.
        async Task<T?> Get<T>(Func<CancellationToken, bool, Task<T?>> get)
            where T : class
        {
            if (online is { IsCancellationRequested: false })
            {
                try
                {
                    return await get(online.Token, true);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Downloads were turned off: fall through to the saved copy.
                }
            }

            return await get(ct, false);
        }

        try
        {
            // Reading the saved details and decoding images happen on a worker thread: a 1920 px
            // backdrop decoded on the UI thread held the page up as it opened.
            var game = Tile.Game;
            if (cache is not null && await Get((t, d) => Task.Run(() => cache.GetDetailsAsync(game, t, d), t)) is { } details)
            {
                Apply(details);

                var backdrop = details.Artworks.Select(id => (IgdbImage.Art, id)).Concat(details.Screenshots.Take(1).Select(id => (IgdbImage.Shot, id)));
                foreach (var (kind, id) in backdrop)
                {
                    if (await Get((t, d) => cache.GetImageAsync(kind, id, t, d)) is { } file && await DecodeAsync(file, 1920, ct) is { } bitmap)
                    {
                        Backdrop = bitmap;
                        break;
                    }
                }

                foreach (var shot in Shots)
                {
                    if (await Get((t, d) => cache.GetImageAsync(IgdbImage.Shot, shot.Id, t, d)) is { } file)
                    {
                        shot.Image = await DecodeAsync(file, 640, ct);
                    }
                }
            }

            // Counting a big install can take a while; About doesn't wait for it.
            IsLoadingDetails = false;
            if (await size is { } bytes)
            {
                InstallSize = FormatSize(bytes);
            }
        }
        catch (OperationCanceledException)
        {
            // The page closed first.
        }
        finally
        {
            IsLoadingDetails = false;
        }
    }

    /// <summary>Show these details, with an empty box for each screenshot until its image arrives.</summary>
    internal void Apply(GameDetails details)
    {
        Details = details;
        Shots = [.. details.Screenshots.Take(3).Select((id, i) => new ShotTile(id, i == 2 && details.Screenshots.Count > 3 ? Strings.Format(Strings.PlusCount, details.Screenshots.Count - 2) : null))];
        OnPropertyChanged(nameof(Shots));
        OnPropertyChanged(nameof(HasShots));
        OnPropertyChanged(nameof(HasAbout));
        OnPropertyChanged(nameof(ShowAboutSkeleton));
        OnPropertyChanged(nameof(HasAttribution));
        OnPropertyChanged(nameof(HasNotInstalledNote));
    }

    private static Task<Bitmap?> DecodeAsync(string file, int width, CancellationToken ct) => Task.Run(() => Decode(file, width), ct);

    private static Bitmap? Decode(string file, int width)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Stop counting after this many files, so a bad path can't walk a whole disk.</summary>
    internal const int MaxCountedFiles = 1_000_000;

    /// <summary>
    /// The folder's total size, without following links out of it; null if it can't be read, or isn't a
    /// plain local folder (see <see cref="LocalFolder"/>), or has more than <see cref="MaxCountedFiles"/> files.
    /// </summary>
    internal static long? FolderSize(string folder, CancellationToken ct)
    {
        if (LocalFolder(folder) is not { } local)
        {
            return null;
        }

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            long total = 0;
            var count = 0;
            foreach (var file in new DirectoryInfo(local).EnumerateFiles("*", options))
            {
                total += file.Length;
                if (++count > MaxCountedFiles)
                {
                    return null;
                }

                if (count % 1024 == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }
            }

            return count == 0 ? null : total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The install path as a canonical local folder we may walk, or null. The path comes from launcher
    /// files, so (T3, as for the detection report) it must not reach the network: UNC and device paths are
    /// refused by <see cref="WinPath.Canonicalize"/>, a drive root is refused, a network drive is refused,
    /// and so is any folder on the way that is a junction or link, since one could point at a share and
    /// opening it would make Windows sign in there. Attributes are read from the entries themselves, which
    /// never follows them.
    /// </summary>
    internal static string? LocalFolder(string? path, Func<string, FileAttributes?>? attributes = null, Func<char, bool>? isNetworkDrive = null)
    {
        if (WinPath.Canonicalize(path) is not { Length: > 3 } canonical)
        {
            return null;
        }

        attributes ??= ReadAttributes;
        isNetworkDrive ??= IsNetworkDrive;
        if (isNetworkDrive(canonical[0]))
        {
            return null;
        }

        var prefix = canonical[..2];
        foreach (var part in canonical[3..].Split('\\'))
        {
            prefix += "\\" + part;
            if (attributes(prefix) is not { } a || (a & FileAttributes.ReparsePoint) != 0 || (a & FileAttributes.Directory) == 0)
            {
                return null;
            }
        }

        return canonical;
    }

    private static FileAttributes? ReadAttributes(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsNetworkDrive(char drive)
    {
        try
        {
            return new DriveInfo(drive + ":\\").DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>"15.2 GB", "820 MB", "4 KB", with a non-breaking space so the unit never wraps away from its number.</summary>
    internal static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? Strings.Format(Strings.XBytes, bytes)
            : value < 100 ? value.ToString("0.0", CultureInfo.CurrentCulture) + "\u00A0" + units[unit]
            : value.ToString("0", CultureInfo.CurrentCulture) + "\u00A0" + units[unit];
    }
}

/// <summary>One "Your copies" row: the launcher's badge, its name, its state, and Play or Install for the others.</summary>
public sealed class CopyRow(GameTileViewModel tile, bool primary)
{
    public GameTileViewModel Tile { get; } = tile;

    public string Badge => Tile.Game.Source.Value switch
    {
        "steam" => "ST",
        "epic" => "EPIC",
        "gog" => "GOG",
        "ubisoft" => "UBI",
        "xbox" => "XBOX",
        "ea" => "EA",
        "battlenet" => "BNET",
        "amazon" => "AMZN",
        "itch" => "ITCH",
        "riot" => "RIOT",
        "rockstar" => "R★",
        _ => "EXE",
    };

    /// <summary>"Steam", or "Steam · Enhanced" when Steam brings two editions.</summary>
    public string Name => Tile.Game.Source == SourceId.Manual ? Strings.AddedByYou
        : Tile.Edition is { } e ? Strings.Format(Strings.JoinDot, Tile.SourceName, e) : Tile.SourceName;

    public string Status => (Tile.IsInstalled, primary) switch
    {
        (true, true) => Tile.IsPlayCopy ? Strings.InstalledYourPickForPlay : Strings.InstalledUsedByPlay,
        (true, false) => Strings.Installed,
        (false, true) => Tile.IsFromCloudSaves ? Strings.FoundFromCloudSavesNotInstalledUsedByInstall : Strings.OwnedNotInstalledUsedByInstall,
        _ => Tile.IsFromCloudSaves ? Strings.FoundFromCloudSavesNotInstalled : Strings.OwnedCommaNotInstalled,
    };

    /// <summary>"Use for Play" under an installed copy that Play doesn't use.</summary>
    public bool CanUseForPlay => !primary && Tile.IsInstalled;

    /// <summary>"Let Play choose" under the copy the user picked.</summary>
    public bool CanLetPlayChoose => primary && Tile.IsPlayCopy;

    public string UseForPlayName => Strings.Format(Strings.UseXCopyForPlay, Name);

    public string LetPlayChooseName => Strings.Format(Strings.LetPlayChooseXName, Tile.Title);

    /// <summary>The row's own button, for every copy except the one Play already uses.</summary>
    public bool HasAction => !primary;

    public string ActionLabel => Tile.IsInstalled ? Strings.Play : Strings.Install;

    public bool OpensLauncher => !Tile.IsInstalled;

    public string ActionName => Tile.IsInstalled ? Strings.Format(Strings.PlayXInX, Tile.Title, Name) : Strings.Format(Strings.InstallXInXOpensX, Tile.Title, Name, Name);
}

/// <summary>A screenshot in the About strip; its image arrives later, its box is there from the start.</summary>
public sealed partial class ShotTile(string id, string? more) : ObservableObject
{
    public string Id { get; } = id;

    /// <summary>"+6" over the last tile when there are more screenshots than fit.</summary>
    public string? More { get; } = more;

    public bool HasMore => More is not null;

    [ObservableProperty]
    public partial Bitmap? Image { get; set; }
}

/// <summary>One "…" menu item; a Header of "-" is a separator line.</summary>
public sealed record MenuEntry(string Header, string? Icon = null, System.Windows.Input.ICommand? Command = null, object? Parameter = null)
{
    public static MenuEntry Separator { get; } = new("-");

    public Avalonia.Controls.PathIcon? IconElement => Icon is null ? null : new Avalonia.Controls.PathIcon { Data = Geometry.Parse(Icon), Width = 14, Height = 14 };
}
