using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Omnishelf.App.Resources;
using Omnishelf.Core.Accounts;
using Omnishelf.Sources.Accounts;

namespace Omnishelf.App.Views;

/// <summary>
/// Sign-in for a store with an official API key (itch.io): no web page in the app. The user makes a key on
/// the store's own site (opened in their browser), pastes it here, and Omnishelf reads the library once
/// with it. The key lives in this window's text box only: never saved, logged or sent anywhere else.
/// </summary>
#pragma warning disable CA1001 // A window: its token source is disposed in OnClosed, the window's own end of life.
public sealed class KeySignInWindow : Window
#pragma warning restore CA1001
{
    private readonly IAccountProvider provider;
    private readonly IKeySignIn keys;
    private readonly string storeName;
    private readonly TextBox key;
    private readonly TextBlock status;
    private readonly Avalonia.Controls.Shapes.Path warning;
    private readonly StackPanel statusRow;
    private readonly Button import;
    private readonly CancellationTokenSource cts = new();
    private readonly TaskCompletionSource<(AccountImport? Import, string? Error)> result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public KeySignInWindow(IAccountProvider provider, IKeySignIn keys, string storeName)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(keys);
        this.provider = provider;
        this.keys = keys;
        this.storeName = storeName;
        Title = Strings.Format(Strings.SignInToX, storeName);
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Bind(BackgroundProperty, this.GetResourceObservable("ShellBackground"));

        var heading = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, Text = Strings.Format(Strings.SignInToX, storeName) };
        heading.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var explain = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted", "explain" }, Text = Strings.Format(Strings.MakeAnApiKeyOnXThenPasteIt, storeName) };
        // Secondary button with the opens-the-browser mark; only Import games carries the accent.
        var openLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        openLabel.Children.Add(new TextBlock { Text = Strings.Format(Strings.OpenXsApiKeysPage, storeName), VerticalAlignment = VerticalAlignment.Center });
        var externalMark = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 6 2.5 L 2.5 2.5 L 2.5 11.5 L 11.5 11.5 L 11.5 8 M 8 2.5 L 11.5 2.5 L 11.5 6 M 11.5 2.5 L 6.5 7.5"),
            Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center,
        };
        externalMark.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(externalMark, Avalonia.Automation.AccessibilityView.Raw);
        openLabel.Children.Add(externalMark);
        var open = new Button { Content = openLabel, HorizontalAlignment = HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetName(open, Strings.Format(Strings.OpenXsApiKeysPage, storeName));
        open.Click += (_, _) => OpenOutside(keys.KeyPage);

        key = new TextBox { PasswordChar = '•', MaxLength = 128 };
        Avalonia.Automation.AutomationProperties.SetName(key, Strings.Format(Strings.XApiKey, storeName));
        // A plain button (not a toggle style) so it reads like the other secondary buttons; its name says what it does next.
        var reveal = new Button { Content = Strings.ShowKey, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(reveal, Strings.ShowKey);
        reveal.Click += (_, _) =>
        {
            var shown = !key.RevealPassword;
            key.RevealPassword = shown;
            reveal.Content = shown ? Strings.HideKey : Strings.ShowKey;
            Avalonia.Automation.AutomationProperties.SetName(reveal, shown ? Strings.HideKey : Strings.ShowKey);
        };
        var keyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        keyRow.Children.Add(key);
        Grid.SetColumn(reveal, 1);
        keyRow.Children.Add(reveal);

        // Messages: text2 with the neutral warning mark for problems, never red.
        status = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted", "explain" } };
        warning = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 7 1 L 13 12 L 1 12 Z M 7 5 L 7 8.5 M 7 10 L 7 10.6"),
            StrokeThickness = 1.3, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), IsVisible = false,
        };
        warning.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetResourceObservable("TextSecondary"));
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(warning, Avalonia.Automation.AccessibilityView.Raw);
        statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
        statusRow.Children.Add(warning);
        statusRow.Children.Add(status);
        status.MaxWidth = 480;

        var cancel = new Button { Content = Strings.Cancel };
        cancel.Click += (_, _) => Close();
        import = new Button { Content = Strings.ImportGames, Classes = { "accent" }, IsDefault = true, IsEnabled = false };
        import.Click += async (_, _) => await ImportAsync().ConfigureAwait(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(import);

        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        panel.Children.Add(heading);
        panel.Children.Add(explain);
        panel.Children.Add(open);
        // A visible label (placeholder text disappears once you type); it is also the box's accessible name.
        var keyLabel = new Label { Content = Strings.ApiKey, Target = key, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, -8) };
        Avalonia.Automation.AutomationProperties.SetLabeledBy(key, keyLabel);
        panel.Children.Add(keyLabel);
        panel.Children.Add(keyRow);
        panel.Children.Add(statusRow);
        panel.Children.Add(buttons);
        Content = panel;

        // Import only once the box holds something key-shaped; the format hint only after the user typed or pasted.
        key.TextChanged += (_, _) =>
        {
            var value = (key.Text ?? "").Trim();
            var shaped = keys.IsKeyShaped(value);
            import.IsEnabled = shaped;
            if (value.Length == 0 || shaped)
            {
                HideStatus();
            }
            else
            {
                ShowStatus(Strings.Format(Strings.ThatDoesntLookLikeAnXApiKey, storeName), problem: true);
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        Opened += (_, _) => key.Focus();

        Closing += (_, _) =>
        {
            key.Text = "";
            cts.Cancel();
            result.TrySetResult((null, null));
        };
    }

    public async Task<(AccountImport? Import, string? Error)> RunAsync(Window owner)
    {
        Show(owner);
        return await result.Task.ConfigureAwait(true);
    }

    private async Task ImportAsync()
    {
        var value = (key.Text ?? "").Trim();
        if (!keys.IsKeyShaped(value))
        {
            ShowStatus(Strings.Format(Strings.ThatDoesntLookLikeAnXApiKey, storeName), problem: true);
            return;
        }

        import.IsEnabled = false;
        key.IsEnabled = false;
        ShowStatus(Strings.Format(Strings.ReadingYourXGames, storeName), problem: false);
        try
        {
            using var http = new AccountHttp(provider.Endpoints, [], null);
            var games = await keys.ImportWithKeyAsync(http, value, DateTimeOffset.Now, cts.Token).ConfigureAwait(true);
            key.Text = "";
            result.TrySetResult((games, null));
            Close();
            return;
        }
        catch (UnauthorizedAccessException)
        {
            ShowStatus(Strings.Format(Strings.XDidntAcceptThatKey, storeName), problem: true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or AccountEndpointDeniedException or ArgumentException
            or InvalidOperationException or OperationCanceledException)
        {
            ShowStatus(Strings.Format(Strings.CouldntReadYourXGames, storeName), problem: true);
        }

        import.IsEnabled = keys.IsKeyShaped((key.Text ?? "").Trim());
        key.IsEnabled = true;
    }

    private void ShowStatus(string text, bool problem)
    {
        status.Text = text;
        warning.IsVisible = problem;
        statusRow.IsVisible = true;
    }

    private void HideStatus()
    {
        statusRow.IsVisible = false;
        status.Text = "";
    }

    /// <summary>The store's key page in the user's own browser, https only.</summary>
    private static void OpenOutside(Uri uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" })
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
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        key.Text = "";
        cts.Dispose();
        base.OnClosed(e);
    }
}
