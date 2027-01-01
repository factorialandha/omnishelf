using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Omnishelf.App.Resources;
using Omnishelf.Core.Accounts;
using Omnishelf.Sources.Accounts;

namespace Omnishelf.App.Views;

/// <summary>
/// A store's own sign-in page in an embedded Microsoft WebView2, with these limits (threat row
/// T20): an InPrivate session in its own data folder per store (deleted after), dev tools off, no new
/// windows, pages outside the store's sign-in hosts opened in the user's own browser (https only), no
/// script injected and no form read. The store's address is always shown above the page. Once the page
/// is signed in, the provider reads the library through the allow-listed GET endpoints with the window's
/// cookies, the window closes, and the session goes with it (import once). Ubisoft gives neither a redirect nor
/// a cookie, so there the window also reads one answer its page receives (<see cref="IResponseSignIn"/>); what
/// the page sends is never read.
/// </summary>
#pragma warning disable CA1001 // A window: its token source is disposed in OnClosed, the window's own end of life.
public sealed class SignInWindow : Window
#pragma warning restore CA1001
{
    private readonly IAccountProvider provider;
    private readonly string storeName;
    private readonly NativeWebView web;
    private readonly TextBlock address;
    private readonly TextBlock note;
    private readonly CancellationTokenSource cts = new();
    private readonly TaskCompletionSource<(AccountImport? Import, string? Error)> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool importing;
    private bool finished;

    // Redirect sign-ins (Xbox): this window's own random state and PKCE verifier, never stored.
    private readonly string state = Pkce.NewState();
    private readonly string verifier = Pkce.NewVerifier();

    public SignInWindow(IAccountProvider provider, string storeName)
    {
        ArgumentNullException.ThrowIfNull(provider);
        this.provider = provider;
        this.storeName = storeName;
        Title = Strings.Format(Strings.SignInToX, storeName);
        Width = 960;
        Height = 760;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Bind(BackgroundProperty, this.GetResourceObservable("ShellBackground"));

        // The page's host, in the app's own header: page content can't draw over it.
        address = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, Text = provider.Endpoints.SignInPage.Host };
        address.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        Avalonia.Automation.AutomationProperties.SetName(address, Strings.PageAddress);
        note = new TextBlock { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left, Classes = { "muted", "explain" }, Text = provider is IRedirectSignIn
            ? Strings.Format(Strings.SignInOnMicrosoftsPageForX, storeName)
            : provider is IResponseSignIn ? Strings.Format(Strings.SignInOnXsOwnPageForPlaytime, storeName)
            : Strings.Format(Strings.SignInOnXsOwnPage, storeName) };
        var cancel = new Button { Content = Strings.Cancel, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 0, 0, 0) };
        cancel.Click += (_, _) => Close();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 12) };
        // A lock and "https://" before the host: every page this window shows is https on the store's own domain.
        var lockIcon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 3 7 L 3 4.5 A 4 4 0 0 1 11 4.5 L 11 7 M 1.5 7 L 12.5 7 L 12.5 15 L 1.5 15 Z"),
            StrokeThickness = 1.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        lockIcon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(lockIcon, Avalonia.Automation.AccessibilityView.Raw);
        var scheme = new TextBlock { FontSize = 16, Text = "https://", VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        var hostLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        hostLine.Children.Add(lockIcon);
        hostLine.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { scheme, address } });
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(hostLine);
        text.Children.Add(note);
        top.Children.Add(text);
        Grid.SetColumn(cancel, 1);
        top.Children.Add(cancel);

        web = new NativeWebView();
        web.EnvironmentRequested += OnEnvironmentRequested;
        web.AdapterCreated += OnAdapterCreated;
        web.NavigationStarted += OnNavigationStarted;
        web.NewWindowRequested += OnNewWindowRequested;
        web.NavigationCompleted += OnNavigationCompleted;

        var dock = new DockPanel();
        var header = new Border { Child = top, BorderThickness = new Thickness(0, 0, 0, 1) };
        header.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Divider"));
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(web);
        Content = dock;

        Closing += (_, _) => Finish(null, null);
        Closed += (_, _) => _ = DeleteDataFolderLaterAsync(provider);
    }

    /// <summary>Opens the window over <paramref name="owner"/>; completes with the import, nothing (cancelled), or an error in words.</summary>
    public async Task<(AccountImport? Import, string? Error)> RunAsync(Window owner)
    {
        DeleteDataFolder(provider);
        Show(owner);
        return await result.Task.ConfigureAwait(true);
    }

    /// <summary>The store's own WebView2 data folder, under the app's local data.</summary>
    public static string DataFolder(IAccountProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return DataFolder(provider.Source);
    }

    private static string DataFolder(Omnishelf.Core.Sources.SourceId source) =>
        Services.AppData.In("webview", source.Value);

    /// <summary>Removes any sign-in data left by a window that couldn't clean up (a crash, or WebView2 still holding files).</summary>
    public static void DeleteLeftovers()
    {
        foreach (var source in AccountProviders.Sources)
        {
            DeleteDataFolder(source);
        }
    }

    private static void DeleteDataFolder(IAccountProvider provider) => DeleteDataFolder(provider.Source);

    private static void DeleteDataFolder(Omnishelf.Core.Sources.SourceId source)
    {
        try
        {
            var folder = DataFolder(source);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // WebView2 can hold files for a moment after the window closes; the next start tries again.
        }
    }

    private static async Task DeleteDataFolderLaterAsync(IAccountProvider provider)
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            DeleteDataFolder(provider);
            if (!Directory.Exists(DataFolder(provider)))
            {
                Trace("sign-in data folder deleted");
                return;
            }
        }
    }

    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        e.EnableDevTools = false;
        if (e is WindowsWebView2EnvironmentRequestedEventArgs w)
        {
            // InPrivate: cookies and storage live in memory and are gone when the window closes.
            w.IsInPrivateModeEnabled = true;
            w.UserDataFolder = DataFolder(provider);
            w.ProfileName = provider.Source.Value;
            w.AllowSingleSignOnUsingOSPrimaryAccount = false;
        }
    }

    /// <summary>
    /// Locks the WebView2 down before the first page loads (threat row T20): downloads cancelled, every
    /// permission (camera, microphone, location, notifications, clipboard) denied, no external app schemes,
    /// no context menu or status bar, and no autofill or password saving. If it can't be reached, nothing
    /// is shown: the window fails closed.
    /// </summary>
    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        try
        {
            if (e.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle { CoreWebView2: not 0 } handle)
            {
                throw new InvalidOperationException("Not a WebView2 adapter.");
            }

            var core = Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(handle.CoreWebView2);
            var settings = core.Settings;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = false;
            core.DownloadStarting += (_, d) => d.Cancel = true;
            core.PermissionRequested += (_, p) => p.State = Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Deny;
            core.LaunchingExternalUriScheme += (_, l) => l.Cancel = true;

            // Frames stay on the store's hosts, its captcha and its cookie banner: ad and tracker frames are cancelled.
            // Test runs only (OMNISHELF_SIGNIN_TRACE=1): which hosts load in frames, host names only, blocked ones marked.
            core.FrameNavigationStarting += (_, f) =>
            {
                Uri.TryCreate(f.Uri, UriKind.Absolute, out var frame);
                var allowed = provider.Endpoints.AllowsFrame(frame);
                if (!allowed)
                {
                    f.Cancel = true;
                }

                TraceFrameHost(frame, allowed);
            };

            if (provider is IResponseSignIn answer)
            {
                core.WebResourceResponseReceived += (_, r) => OnResponseReceived(answer, r);
            }
        }
#pragma warning disable CA1031 // Any failure to lock the view down: don't show the page at all.
        catch (Exception)
#pragma warning restore CA1031
        {
            Finish(null, Strings.TheSignInWindowCouldntOpen);
            Close();
            return;
        }

        web.Navigate(provider switch
        {
            IRedirectSignIn redirect => redirect.SignInUri(state, Pkce.Challenge(verifier)),
            IResponseSignIn answered => answered.SignInUri,
            _ => provider.Endpoints.SignInPage,
        });
    }

    /// <summary>
    /// Takes the session from the one sign-in answer and nothing else. Only the request's method, address and
    /// origin are looked at: its body holds the password and is never touched.
    /// </summary>
    private async void OnResponseReceived(IResponseSignIn answer, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (importing || finished)
        {
            return;
        }

        SessionTicket? ticket = null;
        try
        {
            var sent = e.Request.Headers;
            var got = e.Response.Headers;
            var askedBy = sent.Contains("Origin") ? sent.GetHeader("Origin") : sent.Contains("Referer") ? sent.GetHeader("Referer") : null;
            if (!answer.IsSignInAnswer(e.Request.Method, e.Request.Uri, e.Response.StatusCode, got.Contains("Content-Type") ? got.GetHeader("Content-Type") : null, askedBy))
            {
                return;
            }

            using var body = await e.Response.GetContentAsync().ConfigureAwait(true);
            ticket = await ReadAnswerAsync(body, answer.MaxAnswerBytes).ConfigureAwait(true) is { } json ? answer.ReadTicket(json) : null;
        }
#pragma warning disable CA1031 // An answer WebView2 can't hand over isn't the one we want; the page stays usable.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Trace("sign-in answer not read: " + ex.GetType().Name);
            return;
        }

        if (ticket is null)
        {
            Trace("sign-in answer without a session");
            return;
        }

        if (importing || finished)
        {
            return;
        }

        Trace(System.Globalization.CultureInfo.InvariantCulture, $"captured (ticket {ticket.Ticket.Length}, session {ticket.SessionId.Length}, user {ticket.UserId.Length} characters)");
        await ImportWithTicketAsync(answer, ticket).ConfigureAwait(true);
    }

    /// <summary>The answer as text, or null when it is larger than <paramref name="max"/>.</summary>
    private static async Task<string?> ReadAnswerAsync(Stream? body, int max)
    {
        if (body is null)
        {
            return null;
        }

        var buffer = new byte[max + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length)).ConfigureAwait(true)) > 0)
        {
            length += read;
        }

        return length > max ? null : System.Text.Encoding.UTF8.GetString(buffer, 0, length);
    }

    /// <summary>The page goes at once, with its session; the window stays only to say what is happening.</summary>
    private async Task ImportWithTicketAsync(IResponseSignIn answer, SessionTicket ticket)
    {
        importing = true;
        var agent = web.UserAgent;
        note.Text = Strings.Format(Strings.ReadingYourXPlaytime, storeName);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => (web.Parent as Panel)?.Children.Remove(web), Avalonia.Threading.DispatcherPriority.Background);
        try
        {
            using var http = new AccountHttp(provider.Endpoints, [], agent);
            var counted = new CountingHttp(http);
            var import = await answer.ImportWithTicketAsync(counted, ticket, DateTimeOffset.Now, cts.Token).ConfigureAwait(true);
            note.Text = Strings.Format(Strings.ImportedPlaytimeForXGamesClosing, import.Games.Count);
            Trace(System.Globalization.CultureInfo.InvariantCulture, $"{counted.Calls} reads, playtime for {import.Games.Count} games");
            Finish(import, null);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // The user closed the window.
        }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or AccountEndpointDeniedException or ArgumentException
            or InvalidOperationException or OperationCanceledException)
        {
            // Our own InvalidDataException messages name the step and the HTTP status only.
            Trace("import failed: " + ex.GetType().Name + (ex is InvalidDataException ? ": " + ex.Message : ""));
            Finish(null, Strings.Format(Strings.CouldntReadYourXGames, storeName));
        }
        finally
        {
            importing = false;
        }

        Close();
    }

    /// <summary>Counts the reads, for the test-run trace.</summary>
    private sealed class CountingHttp(IAccountHttp inner) : IAccountHttp
    {
        public int Calls { get; private set; }

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct) => inner.GetAsync(uri, ct);

        public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
        {
            Calls++;
            return inner.GetAsync(uri, auth, ct);
        }
    }

    private static void Trace(IFormatProvider culture, FormattableString line) => Trace(line.ToString(culture));

    private static void TraceFrameHost(Uri? u, bool allowed)
    {
        if (u is null || u.Host.Length == 0)
        {
            return;
        }

        Trace(allowed ? u.Host : u.Host + " (blocked)");
    }

    private static readonly bool Tracing = Environment.GetEnvironmentVariable("OMNISHELF_SIGNIN_TRACE") == "1";

    /// <summary>Test runs only (OMNISHELF_SIGNIN_TRACE=1): host names and steps, never a URL, code or token.</summary>
    private static void Trace(string line)
    {
        if (!Tracing)
        {
            return;
        }

        try
        {
            File.AppendAllText(
                Services.AppData.In("signin-frames.txt"),
                line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Top-level pages stay on the store's own hosts. Anything else (a redirect or a script, not a click)
    /// is cancelled and said in the header; only a click that asks for a new window opens the user's browser.
    /// </summary>
    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        // Redirect sign-in: the one exact redirect URL carries the code. It is cancelled before it renders
        // and never shown; an error or a wrong state ends the sign-in instead of navigating on.
        if (provider is IRedirectSignIn redirect && redirect.MatchRedirect(e.Request, state) is { } outcome)
        {
            e.Cancel = true;
            Trace("redirect caught before loading: " + (outcome.Code is null ? "error " + outcome.Error : "code"));
            if (outcome.Code is { } code && !importing && !finished)
            {
                _ = ImportWithCodeAsync(redirect, code);
            }
            else if (outcome.Code is null)
            {
                Finish(null, Strings.Format(Strings.CouldntSignInToX, storeName));
                Close();
            }

            return;
        }

        if (provider.Endpoints.AllowsNavigation(e.Request))
        {
            if (e.Request is { Scheme: "https" } uri)
            {
                address.Text = uri.Host;
                Trace("page " + uri.Host);
            }

            return;
        }

        Trace("page " + (e.Request?.Host is { Length: > 0 } refused ? refused : "?") + " (refused)");
        e.Cancel = true;
        note.Text = Strings.Format(Strings.ThisIsntXsSignInPage, storeName, e.Request?.Host is { Length: > 0 } host ? host : e.Request?.Scheme ?? "?");
    }

    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        // Never a second window: a sign-in page goes in this one, anything else to the user's browser.
        e.Handled = true;
        if (provider.Endpoints.AllowsNavigation(e.Request) && e.Request is { } uri)
        {
            web.Navigate(uri);
        }
        else
        {
            OpenOutside(e.Request);
        }
    }

    private async void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        if (e.Request is { Scheme: "https" } shown && provider.Endpoints.AllowsNavigation(shown))
        {
            address.Text = shown.Host;
        }

        // Fallback: if the redirect wasn't seen as it started (a server redirect the start event missed),
        // take the code from the loaded page's address. The page itself is never read.
        if (provider is IRedirectSignIn late && !importing && !finished && late.MatchRedirect(e.Request, state) is { } outcome)
        {
            Trace("redirect caught after loading: " + (outcome.Code is null ? "error " + outcome.Error : "code"));
            if (outcome.Code is { } code)
            {
                await ImportWithCodeAsync(late, code).ConfigureAwait(true);
            }
            else
            {
                Finish(null, Strings.Format(Strings.CouldntSignInToX, storeName));
                Close();
            }

            return;
        }

        if (!e.IsSuccess || importing || finished || provider is IRedirectSignIn or IResponseSignIn || !provider.Endpoints.AllowsNavigation(e.Request))
        {
            return;
        }

        importing = true;
        try
        {
            if (web.TryGetCookieManager() is not { } cookieManager)
            {
                return;
            }

            var cookies = (await cookieManager.GetCookiesAsync().ConfigureAwait(true))
                .Select(c => new SessionCookie(c.Name, c.Value, c.Domain, c.Path))
                .ToList();
            using var http = new AccountHttp(provider.Endpoints, cookies, web.UserAgent);
            var import = await provider.TryImportAsync(http, DateTimeOffset.Now, cts.Token).ConfigureAwait(true);
            if (import is not null)
            {
                note.Text = Strings.Format(Strings.ImportedXGamesClosing, import.Games.Count);
                Finish(import, null);
                Close();
            }
        }
        catch (InvalidDataException)
        {
            Finish(null, Strings.Format(Strings.CouldntReadYourXGames, storeName));
            Close();
        }
        catch (HttpRequestException)
        {
            // A network hiccup before sign-in finished: the next page load tries again.
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            importing = false;
        }
    }

    private async Task ImportWithCodeAsync(IRedirectSignIn redirect, string code)
    {
        importing = true;
        note.Text = Strings.Format(Strings.ReadingYourXGames, storeName);
        try
        {
            using var http = new AccountHttp(provider.Endpoints, [], web.UserAgent);
            var import = await redirect.ImportWithCodeAsync(http, code, verifier, DateTimeOffset.Now, cts.Token).ConfigureAwait(true);
            note.Text = Strings.Format(Strings.ImportedXGamesClosing, import.Games.Count);
            Trace("imported " + import.Games.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Finish(import, null);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // The user closed the window.
        }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or AccountEndpointDeniedException or ArgumentException
            or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or OperationCanceledException)
        {
            // One code, one try: any failure (a timeout too) ends this sign-in with a message; the user can sign in again.
            // Our own InvalidDataException messages name the step and the HTTP status only (no URL, code or token).
            Trace("import failed: " + ex.GetType().Name + (ex is InvalidDataException ? ": " + ex.Message : ""));
            Finish(null, Strings.Format(Strings.CouldntReadYourXGames, storeName));
        }
        finally
        {
            importing = false;
        }

        Close();
    }

    private void Finish(AccountImport? import, string? error)
    {
        if (finished)
        {
            return;
        }

        finished = true;
        cts.Cancel();
        result.TrySetResult((import, error));
    }

    /// <summary>A link the user clicked off the store's sign-in pages (help, terms): the user's own browser, https only.</summary>
    private static void OpenOutside(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" } || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
        {
            return;
        }

        try
        {
            using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }))
            {
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser registered: the link just doesn't open.
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        cts.Dispose();
        base.OnClosed(e);
    }
}
