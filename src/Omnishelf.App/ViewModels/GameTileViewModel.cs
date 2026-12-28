using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Library;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>What a tile shows about a launch in progress.</summary>
public enum TileState
{
    Idle,
    Starting,
    Waiting,
    Running,
}

public sealed partial class GameTileViewModel(DetectedGame game, SourceResult result, GameStats? stats = null) : ObservableObject
{
    public DetectedGame Game { get; private set; } = game;

    public SourceResult Result { get; private set; } = result;

    public GameStats? Stats { get; private set; } = stats;

    /// <summary>New scan or playtime data for the same game. The tile stays, so its view keeps focus.</summary>
    internal void Update(DetectedGame game, SourceResult result, GameStats? stats)
    {
        if (GameKey.Of(game) != Key)
        {
            throw new ArgumentException("A tile can only be updated with the same game.", nameof(game));
        }

        Game = game;
        Result = result;
        Stats = stats;
        foreach (var name in new[] { nameof(Game), nameof(Result), nameof(Stats), nameof(Title), nameof(Played), nameof(PlayedFromLauncher), nameof(SourceName), nameof(SourceLabel), nameof(PlaceholderTitle), nameof(PlaceholderBackground), nameof(DarkTint), nameof(PlaceholderForeground), nameof(AccessibleName), nameof(PlayText), nameof(HasInstallFolder), nameof(IsFavourite), nameof(FavouriteLabel), nameof(ContinueCaption), nameof(HeroCaption), nameof(ShelfMeta), nameof(ShelfKicker), nameof(AddedCaption), nameof(IsInstalled), nameof(IsNotInstalled), nameof(IsFromCloudSaves), nameof(InstallLabel), nameof(PlayLabel), nameof(PlayButtonName), nameof(Vr), nameof(IsVr), nameof(CanPlayInVr), nameof(VrBadge), nameof(ShowShelfVrBadge), nameof(VrDetail), nameof(VrDetailLabel), nameof(PlayInVrName) })
        {
            OnPropertyChanged(name);
        }

        // Installed or uninstalled since the last scan: the grey copy appears or goes.
        if ((GreyCover is null) != (IsInstalled || Cover is null))
        {
            OnCoverChanged(Cover);
        }
    }

    public GameKey Key => GameKey.Of(Game);

    /// <summary>The user's own title when they gave one, else the launcher's.</summary>
    public string Title => Stats?.CustomTitle ?? Game.Title;

    /// <summary>
    /// Time played. Steam and GOG keep their own total, which counts play started anywhere (their own
    /// window, a shortcut, another PC synced to this one), so theirs is shown when they have one
    /// (decided 2026-11-21); elsewhere it's the time Omnishelf saw the game running.
    /// </summary>
    public TimeSpan Played => Game.PlaytimeMinutes is { } m ? TimeSpan.FromMinutes(m) : Stats?.Played ?? TimeSpan.Zero;

    /// <summary>True when <see cref="Played"/> is the launcher's own figure.</summary>
    public bool PlayedFromLauncher => Game.PlaytimeMinutes is not null;

    /// <summary>The title for search and A–Z order: no ®, ™ or ©, accents folded, spaces collapsed, lower case.</summary>
    public string SortKey => TitleKey(Title);

    private static string ReplaceLoneSurrogates(string text)
    {
        char[]? copy = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(text[i]))
            {
                copy ??= text.ToCharArray();
                copy[i] = '\uFFFD';
            }
        }

        return copy is null ? text : new string(copy);
    }

    internal static string TitleKey(string title)
    {
        // Normalize throws on an unpaired surrogate, and titles come from user-writable files and
        // registry values, so replace lone surrogates first: one bad title must not break the sort.
        var decomposed = ReplaceLoneSurrogates(title).Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposed.Length);
        var space = false;
        foreach (var c in decomposed)
        {
            if (c is '®' or '™' or '©' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    public string SourceName => Result.Source.DisplayName;

    /// <summary>The same game from other launchers, shown on this tile's page (see <see cref="DuplicateMerge"/>).</summary>
    public IReadOnlyList<GameTileViewModel> Alternates { get; private set; } = [];

    public bool HasAlternates => Alternates.Count > 0;

    /// <summary>How many other launchers have a copy merged into this tile (a second edition from this tile's own launcher doesn't count).</summary>
    public int OtherLauncherCount => Alternates.Select(a => a.Game.Source).Where(s => s != Game.Source).Distinct().Count();

    /// <summary>"Epic Games", or "Epic Games +2" when copies from two other launchers are merged into this tile.</summary>
    public string SourceLabel => OtherLauncherCount > 0 ? Strings.Format(Strings.LauncherPlusCount, LabelName, OtherLauncherCount) : SourceName;

    /// <summary>
    /// The name a merged tile's label starts with: a launcher when any copy is from one (even when the
    /// user's own copy is the one Play uses), else "Added", as on the filter chip.
    /// </summary>
    public string LabelName => !HasAlternates || !IsManual
        ? SourceName
        : Alternates.FirstOrDefault(a => !a.IsManual)?.SourceName ?? Strings.Added;

    /// <summary>The " +2" after the launcher name on a merged tile's placeholder, kept when the name is cut.</summary>
    public string MoreLaunchersText => OtherLauncherCount > 0 ? Strings.Format(Strings.MoreLaunchersCount, OtherLauncherCount) : "";

    /// <summary>For screen readers: "Epic Games", or "Epic Games and 2 more launchers".</summary>
    private string SourceSpoken => OtherLauncherCount switch
    {
        0 => SourceName,
        1 => Strings.Format(Strings.XAnd1MoreLauncher, SourceName),
        var n => Strings.Format(Strings.XAndXMoreLaunchers, SourceName, n),
    };

    /// <summary>
    /// The edition's name ("Legacy", "Enhanced") when another copy merged with this one comes from the same
    /// launcher, so the two can be told apart; otherwise null.
    /// </summary>
    public string? Edition { get; private set; }

    public bool ShowsEdition => Edition is not null;

    internal void SetEdition(string? edition)
    {
        if (Edition != edition)
        {
            Edition = edition;
            OnPropertyChanged(nameof(Edition));
            OnPropertyChanged(nameof(ShowsEdition));
            OnPropertyChanged(nameof(AlternateLabel));
        }
    }

    /// <summary>"Also in Epic Games and GOG", "Also added by you", or "Also in Steam, and added by you".</summary>
    public string? AlsoInText
    {
        get
        {
            if (Alternates.Count == 0)
            {
                return null;
            }

            var launchers = Alternates.Where(a => !a.IsManual && a.Game.Source != Game.Source).Select(a => a.SourceName).Distinct().ToList();
            var manual = Alternates.Any(a => a.IsManual);
            var list = launchers.Count switch
            {
                0 => null,
                1 => launchers[0],
                _ => Strings.Format(Strings.ListAnd, string.Join(Strings.ListSeparator, launchers.Take(launchers.Count - 1)), launchers[^1]),
            };
            return (list, manual) switch
            {
                (null, false) => null,
                (null, true) => Strings.AlsoAddedByYou,
                (_, true) => Strings.Format(Strings.AlsoInXAndAddedByYou, list),
                _ => Strings.Format(Strings.AlsoInX, list),
            };
        }
    }

    /// <summary>
    /// This copy's button on the main tile's page: "Play in Epic Games" or "Install in GOG", with the edition
    /// when the launcher has two ("Install in Steam · Legacy").
    /// </summary>
    public string AlternateLabel => Edition is { } e
        ? Strings.Format(Strings.JoinDot, IsInstalled ? Strings.Format(Strings.PlayInX, SourceName) : InstallLabel, e)
        : IsInstalled ? Strings.Format(Strings.PlayInX, SourceName) : InstallLabel;

    /// <summary>Whether this tile, or a copy merged into it, comes from <paramref name="source"/>.</summary>
    public bool IsIn(SourceId source) => Game.Source == source || Alternates.Any(a => a.Game.Source == source);

    internal void SetAlternates(IReadOnlyList<GameTileViewModel> alternates)
    {
        if (Alternates.Count == 0 && alternates.Count == 0)
        {
            return;
        }

        Alternates = alternates;
        OnPropertyChanged(nameof(Alternates));
        OnPropertyChanged(nameof(HasAlternates));
        OnPropertyChanged(nameof(AlsoInText));
        foreach (var name in new[] { nameof(SourceLabel), nameof(LabelName), nameof(MoreLaunchersText), nameof(ContinueCaption), nameof(HeroCaption), nameof(ShelfMeta), nameof(AddedCaption), nameof(AccessibleName) })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>A game the user added: it can be removed, not hidden.</summary>
    public bool IsManual => Game.Source == SourceId.Manual;

    public bool IsNotManual => !IsManual;

    /// <summary>The game page's Hide: installed launcher games only (an added game is removed instead).</summary>
    public bool CanHide => IsInstalled && !IsManual;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Marker), nameof(HasMarker), nameof(AccessibleName), nameof(PlayText), nameof(PlayLabel), nameof(CanPlay), nameof(IsNowPlaying), nameof(HasFeaturedMarker), nameof(ShelfKicker), nameof(ShelfMeta))]
    public partial TileState State { get; set; }

    /// <summary>When this game's running session was first seen, while it runs; TV Home's "Now playing" card counts from it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShelfMeta))]
    public partial DateTimeOffset? PlayingSince { get; set; }

    /// <summary>The game is running: TV Home features it as "Now playing", and A or B goes back to it.</summary>
    public bool IsNowPlaying => State == TileState.Running;

    /// <summary>The shelf's wide card shows the Starting/Playing tag, except as "Now playing" (its kicker says so).</summary>
    public bool HasFeaturedMarker => HasMarker && !IsNowPlaying;

    /// <summary>TV mode came back over the game: the session time under the card is read again.</summary>
    public void RefreshSessionTime() => OnPropertyChanged(nameof(ShelfMeta));

    /// <summary>The small label on a tile while its game is launching or running.</summary>
    public string? Marker => State switch
    {
        TileState.Starting => Strings.Starting,
        TileState.Waiting => Strings.Waiting,
        TileState.Running => Strings.Playing,
        _ => null,
    };

    public bool HasMarker => Marker is not null;

    /// <summary>The cover, once loaded; the tinted placeholder shows until then (or when there is none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    public partial Bitmap? Cover { get; set; }

    public bool HasCover => Cover is not null;

    // ---- Placeholder art (no cover, or until it arrives) -------------------------------------

    /// <summary>The eight hues a placeholder may use (the design palette), picked by a hash of the title.</summary>
    internal static readonly int[] PlaceholderHues = [12, 28, 40, 95, 140, 170, 195, 212];

    /// <summary>Set by the library when the Windows theme changes; placeholders follow it.</summary>
    internal static bool DarkTheme { get; set; } = true;

    /// <summary>The title in capitals, bottom-left on the tinted tile.</summary>
    public string PlaceholderTitle => Title.ToUpper(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Stable per title (FNV-1a of the sort key), so a game keeps its colour between runs.</summary>
    internal int PlaceholderHue
    {
        get
        {
            var hash = 2166136261u;
            foreach (var c in SortKey)
            {
                hash = (hash ^ c) * 16777619u;
            }

            return PlaceholderHues[hash % (uint)PlaceholderHues.Length];
        }
    }

    // A game that isn't installed gets a nearly grey tint (about 15% of the usual saturation).
    private double PlaceholderSaturation => IsInstalled ? 0.30 : 0.045;

    public IBrush PlaceholderBackground => new SolidColorBrush(new HslColor(1, PlaceholderHue, PlaceholderSaturation, DarkTheme ? 0.20 : 0.86).ToRgb());

    public IBrush PlaceholderForeground => new SolidColorBrush(new HslColor(1, PlaceholderHue, PlaceholderSaturation, DarkTheme ? 0.78 : 0.26).ToRgb());

    /// <summary>The dark tint in either theme: for the shelf, which sits on a dark band.</summary>
    public IBrush DarkTint => new SolidColorBrush(new HslColor(1, PlaceholderHue, PlaceholderSaturation, 0.20).ToRgb());

    // ---- Owned but not installed ---------------------------------------------------------------

    public bool IsInstalled => Game.IsInstalled;

    public bool IsNotInstalled => !Game.IsInstalled;

    /// <summary>
    /// Owned only because a cloud-save folder for it is on this PC (Ubisoft): on a shared PC it can belong
    /// to another account, so the page says where it came from.
    /// </summary>
    public bool IsFromCloudSaves => !Game.IsInstalled
        && Game.GetExtra(Omnishelf.Sources.Ubisoft.UbisoftSource.FoundByKey) == Omnishelf.Sources.Ubisoft.UbisoftSource.FoundByCloudSaves;

    /// <summary>The game page's main button for a game that isn't installed.</summary>
    public string InstallLabel => Strings.Format(Strings.InstallInX, SourceName);

    /// <summary>
    /// The cover in greyscale, one byte a pixel, drawn at 85% opacity over the colour one on a tile for
    /// a game that isn't installed (so the tile reads about 85% grey); the colour comes back on hover
    /// and keyboard focus.
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? GreyCover { get; set; }

    partial void OnCoverChanged(Bitmap? value) => GreyCover = IsInstalled || value is null ? null : Greyscale(value);

    /// <summary>
    /// A one-channel copy: a quarter of the memory of a colour copy, which matters with hundreds of
    /// owned games on the wall. Falls back to a full-colour-format grey copy where Gray8 can't be made.
    /// </summary>
    internal static Bitmap? Greyscale(Bitmap source)
    {
        var size = source.PixelSize;
        var stride = size.Width * 4;
        var count = size.Width * size.Height;

        // Pooled: at 320 px both buffers are large-object-heap sized, once for every owned cover.
        var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(stride * size.Height);
        var grey = System.Buffers.ArrayPool<byte>.Shared.Rent(count);
        try
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                source.CopyPixels(new Avalonia.PixelRect(size), handle.AddrOfPinnedObject(), stride * size.Height, stride);
            }
            finally
            {
                handle.Free();
            }

            var opaque = true;
            for (int i = 0, j = 0; j < count; i += 4, j++)
            {
                double b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                grey[j] = (byte)Math.Round((0.2126 * r) + (0.7152 * g) + (0.0722 * b));
                opaque &= pixels[i + 3] == 255;
            }

            // A cover with transparent parts keeps its alpha, so the tile shows through as before.
            return (opaque ? Gray8(size, source.Dpi, grey) : null) ?? Bgra(size, source.Dpi, grey, opaque ? null : pixels);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // An odd pixel format: the tile keeps its colour cover rather than none.
            return null;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(pixels);
            System.Buffers.ArrayPool<byte>.Shared.Return(grey);
        }
    }

    private static WriteableBitmap? Gray8(Avalonia.PixelSize size, Avalonia.Vector dpi, byte[] grey)
    {
        try
        {
            var target = new WriteableBitmap(size, dpi, Avalonia.Platform.PixelFormats.Gray8, Avalonia.Platform.AlphaFormat.Opaque);
            using (var fb = target.Lock())
            {
                for (var y = 0; y < size.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(grey, y * size.Width, fb.Address + (y * fb.RowBytes), size.Width);
                }
            }

            return target;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Grey in BGRA, with the source's premultiplied alpha when it has any (the grey is already premultiplied).</summary>
    private static WriteableBitmap Bgra(Avalonia.PixelSize size, Avalonia.Vector dpi, byte[] grey, byte[]? sourceBgra)
    {
        var target = new WriteableBitmap(size, dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        var row = new byte[size.Width * 4];
        using var fb = target.Lock();
        for (var y = 0; y < size.Height; y++)
        {
            for (var x = 0; x < size.Width; x++)
            {
                var j = (y * size.Width) + x;
                var v = grey[j];
                row[x * 4] = v;
                row[(x * 4) + 1] = v;
                row[(x * 4) + 2] = v;
                row[(x * 4) + 3] = sourceBgra is null ? (byte)255 : sourceBgra[(j * 4) + 3];
            }

            System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + (y * fb.RowBytes), row.Length);
        }

        return target;
    }

    /// <summary>The theme changed: redraw the placeholder colours.</summary>
    internal void ThemeChanged()
    {
        OnPropertyChanged(nameof(PlaceholderBackground));
        OnPropertyChanged(nameof(PlaceholderForeground));
    }

    // ---- Favourites and the Continue row -------------------------------------------------------

    public bool IsFavourite => Stats?.Favourite == true;

    /// <summary>The user picked this copy for Play over the same game's other copies.</summary>
    public bool IsPlayCopy => Stats?.PlayCopy == true;

    public string FavouriteLabel => IsFavourite ? Strings.RemoveFromFavourites : Strings.AddToFavourites;

    /// <summary>Under a Continue tile: "2 hours ago · Steam".</summary>
    public string ContinueCaption => Game.LastPlayed is { } t ? Strings.Format(Strings.JoinDot, Ago(t, DateTimeOffset.Now), SourceLabel) : SourceLabel;

    /// <summary>TV hero line: "Epic · Played yesterday · 12 h 5 min", or "GOG · Owned · not installed".</summary>
    public string HeroCaption
    {
        get
        {
            if (!IsInstalled)
            {
                return Strings.Format(IsFromCloudSaves ? Strings.XFoundFromCloudSaves : Strings.XOwnedNotInstalled, SourceLabel);
            }

            var parts = new List<string> { SourceLabel };
            if (Game.LastPlayed is { } t)
            {
                var ago = Ago(t, DateTimeOffset.Now);
                parts.Add(Strings.Format(Strings.PlayedX, char.ToLower(ago[0], System.Globalization.CultureInfo.CurrentCulture) + ago[1..]));
            }

            if (Played is var p && p > TimeSpan.Zero)
            {
                parts.Add(LibraryViewModel.Duration(p));
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Under the focused shelf cover, in capitals: "STEAM · 3 DAYS AGO · 22 H", or "GOG · NOT INSTALLED".</summary>
    public string ShelfMeta
    {
        get
        {
            if (IsNowPlaying)
            {
                var session = PlayingSince is { } since ? DateTimeOffset.Now - since : TimeSpan.Zero;
                return Strings.Format(Strings.ThisSessionX, LibraryViewModel.Duration(session))
                    .ToUpper(System.Globalization.CultureInfo.CurrentCulture);
            }

            var parts = new List<string> { SourceLabel };
            if (!IsInstalled)
            {
                parts.Add(Strings.NotInstalled);
            }
            else
            {
                if (Game.LastPlayed is { } t)
                {
                    parts.Add(Ago(t, DateTimeOffset.Now));
                }

                if (Played is var p && p > TimeSpan.Zero)
                {
                    parts.Add(LibraryViewModel.Duration(p));
                }
            }

            return string.Join(" · ", parts).ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        }
    }

    /// <summary>The featured shelf tile's kicker: "CONTINUE · 2 HOURS AGO", or "CONTINUE" when the time isn't known.</summary>
    public string ShelfKicker => IsNowPlaying ? Strings.NowPlayingCaps : (Game.LastPlayed is { } t ? Strings.Format(Strings.ContinueX, Ago(t, DateTimeOffset.Now)) : Strings.Continue).ToUpper(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>A "Recently added" card: "Steam · added today", "GOG · added Monday", or "Epic Games · not installed".</summary>
    public string AddedCaption => !IsInstalled ? Strings.Format(Strings.XNotInstalled, SourceLabel)
        : Stats?.FirstSeen is { } seen ? Strings.Format(Strings.XAddedX, SourceLabel, AddedWhen(seen, DateTimeOffset.Now))
        : SourceLabel;

    /// <summary>"today", "yesterday", "Monday" (within the week), else "3 Nov".</summary>
    internal static string AddedWhen(DateTimeOffset t, DateTimeOffset now)
    {
        var days = (now.ToLocalTime().Date - t.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => Strings.Today,
            1 => Strings.YesterdayLower,
            < 7 => t.ToLocalTime().ToString("dddd", System.Globalization.CultureInfo.CurrentCulture),
            _ => t.ToLocalTime().ToString(t.Year == now.Year ? "d MMM" : "d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture),
        };
    }

    /// <summary>"Just now", "25 minutes ago", "2 hours ago", "Yesterday", "3 days ago", "Last week", "3 Nov 2026".</summary>
    internal static string Ago(DateTimeOffset t, DateTimeOffset now)
    {
        var span = now - t;
        var days = (now.ToLocalTime().Date - t.ToLocalTime().Date).Days;
        return span.TotalMinutes switch
        {
            < 1 => Strings.JustNow,
            < 60 => span.TotalMinutes < 2 ? Strings.N1MinuteAgo : Strings.Format(Strings.XMinutesAgo, (int)span.TotalMinutes),
            _ when days == 0 => span.TotalHours < 2 ? Strings.N1HourAgo : Strings.Format(Strings.XHoursAgo, (int)span.TotalHours),
            _ when days == 1 => Strings.Yesterday,
            _ when days < 7 => Strings.Format(Strings.XDaysAgo, days),
            _ when days < 14 => Strings.LastWeek,
            _ => t.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture),
        };
    }

    public string AccessibleName => Vr == VrSupport.None ? BaseAccessibleName : Strings.Format(Strings.JoinComma, BaseAccessibleName, VrSpoken);

    private string BaseAccessibleName => !IsInstalled
        ? IsFavourite ? Strings.Format(Strings.XXFavouriteNotInstalled, Title, SourceSpoken) : Strings.Format(Strings.XXNotInstalled, Title, SourceSpoken)
        : (Marker, IsFavourite) switch
    {
        ({ } m, true) => Strings.Format(Strings.XXFavouriteX, Title, SourceSpoken, m),
        ({ } m, false) => Strings.Format(Strings.JoinCommaComma, Title, SourceSpoken, m),
        (null, true) => Strings.Format(Strings.XXFavourite, Title, SourceSpoken),
        _ => Strings.Format(Strings.JoinComma, Title, SourceSpoken),
    };

    /// <summary>"2 h 5 min played · last played yesterday", "Last played 3 Nov 2026", or "Not played yet".</summary>
    public string PlayText
    {
        get
        {
            if (State == TileState.Running)
            {
                return Strings.PlayingNow;
            }

            if (!IsInstalled)
            {
                return IsFromCloudSaves ? Strings.FoundFromCloudSaves : Strings.OwnedNotInstalled;
            }

            var last = Game.LastPlayed is { } t ? Strings.Format(Strings.LastPlayedX, Relative(t)) : null;
            if (Played is var p && p > TimeSpan.Zero)
            {
                return last is null ? Strings.Format(Strings.XPlayed, LibraryViewModel.Duration(p)) : Strings.Format(Strings.XPlayedX, LibraryViewModel.Duration(p), last);
            }

            return last is null ? Strings.NotPlayedYet : char.ToUpperInvariant(last[0]) + last[1..];
        }
    }

    /// <summary>"Last played yesterday", "Last played 3 Nov 2026".</summary>
    internal static string LastPlayedText(DateTimeOffset t)
    {
        var last = Strings.Format(Strings.LastPlayedX, Relative(t));
        return char.ToUpper(last[0], System.Globalization.CultureInfo.CurrentCulture) + last[1..];
    }

    private static string Relative(DateTimeOffset t)
    {
        var day = t.ToLocalTime().Date;
        var today = DateTime.Today;
        return day == today ? Strings.Today : day == today.AddDays(-1) ? Strings.YesterdayLower : day.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>The page's main button: Play, or what is happening while the game starts or runs.</summary>
    public string PlayLabel => State switch
    {
        TileState.Running => Strings.Playing,
        TileState.Starting => Strings.StartingEllipsis,
        TileState.Waiting => Strings.WaitingEllipsis,
        _ when !IsInstalled => InstallLabel,
        _ when Vr == VrSupport.Only => Strings.PlayInVr,
        _ => Strings.Play,
    };

    public bool CanPlay => State == TileState.Idle;

    public string PlayButtonName => !IsInstalled ? Strings.Format(Strings.XOpensXToInstallX, InstallLabel, SourceName, Title)
        : Vr == VrSupport.Only ? Strings.Format(Strings.PlayXInVrStartsSteamVr, Title)
        : Strings.Format(Strings.PlayX, Title);

    // ---- VR ----------------------------------------------------------------------------------

    /// <summary>How the game works with a headset (Steam's own flags).</summary>
    public VrSupport Vr => Game.Vr;

    /// <summary>The game plays in VR, only or as well: the VR badge, and it lists under VR.</summary>
    public bool IsVr => Vr != VrSupport.None;

    /// <summary>Plays on screen or in VR, and is installed: the page's second button, Play in VR.</summary>
    public bool CanPlayInVr => Vr == VrSupport.Optional && IsInstalled;

    /// <summary>The badge's text: "VR" or "VR ONLY".</summary>
    public string? VrBadge => Vr switch
    {
        VrSupport.Only => Strings.VrOnlyCaps,
        VrSupport.Optional => Strings.VrCaps,
        _ => null,
    };

    private string VrSpoken => Vr == VrSupport.Only ? Strings.VrOnlySpoken : Strings.Vr;

    /// <summary>The shelf puts the not-installed mark on the right, so the VR badge shows there only on installed games.</summary>
    public bool ShowShelfVrBadge => IsVr && IsInstalled;

    /// <summary>The game page's Details row for VR.</summary>
    public string? VrDetail => Vr switch
    {
        VrSupport.Only => Strings.AVrHeadsetSteamVrOpensFirst,
        VrSupport.Optional => Strings.WorksWithOrWithoutAHeadset,
        _ => null,
    };

    public string VrDetailLabel => Vr == VrSupport.Only ? Strings.Needs : Strings.Vr;

    public string PlayInVrName => Strings.Format(Strings.PlayXInVrStartsSteamVr, Title);

    public bool HasInstallFolder => !string.IsNullOrEmpty(Game.InstallPath);
}
