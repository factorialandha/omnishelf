using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Platform;
using Omnishelf.App.ViewModels;

using Omnishelf.App.Resources;

namespace Omnishelf.App.Views;

/// <summary>
/// The notification-area icon, shown only while "keep running" is on. Clicking it opens the library;
/// its menu lists up to five recent games (each opens the window, then plays, so any confirmation
/// shows where the user can see it), Open and Quit.
/// </summary>
public sealed class TrayMenu : IDisposable
{
    internal const int MaxGames = 5;

    private readonly TrayIcon icon;
    private readonly LibraryViewModel vm;
    private readonly Action show;

    public TrayMenu(LibraryViewModel vm, Action show, Action quit)
    {
        this.vm = vm;
        this.show = show;
        icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Omnishelf/Assets/omnishelf.ico"))),
            ToolTipText = Strings.Omnishelf,
            IsVisible = vm.KeepInTray,
            Menu = [],
        };
        icon.Clicked += (_, _) => show();
        Quit = quit;
        Rebuild();
        vm.Continue.CollectionChanged += OnContinueChanged;
        vm.PropertyChanged += OnSettingChanged;
    }

    private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.KeepInTray))
        {
            icon.IsVisible = vm.KeepInTray;
        }
    }

    private Action Quit { get; }

    /// <summary>The menu's labels, for tests.</summary>
    internal IReadOnlyList<string?> Labels => [.. icon.Menu!.Items.Select(i => (i as NativeMenuItem)?.Header)];

    internal bool IsVisible => icon.IsVisible;

    private void OnContinueChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        var menu = icon.Menu!;
        menu.Items.Clear();
        foreach (var tile in vm.Continue.Where(t => t.IsInstalled).Take(MaxGames))
        {
            var item = new NativeMenuItem(Strings.Format(Strings.PlayX, Escape(Shorten(tile.Title))));
            item.Click += (_, _) =>
            {
                show();
                vm.PlayCommand.Execute(tile);
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new NativeMenuItemSeparator());
        }

        var open = new NativeMenuItem(Strings.OpenOmnishelf);
        open.Click += (_, _) => show();
        menu.Items.Add(open);
        var quit = new NativeMenuItem(Strings.QuitOmnishelf);
        quit.Click += (_, _) => Quit();
        menu.Items.Add(quit);
    }

    internal const int MaxTitle = 40;

    /// <summary>Long titles end in an ellipsis so the menu stays narrow (never cut inside a surrogate pair).</summary>
    internal static string Shorten(string title)
    {
        if (title.Length <= MaxTitle)
        {
            return title;
        }

        var cut = MaxTitle - 1;
        if (char.IsHighSurrogate(title[cut - 1]))
        {
            cut--;
        }

        return title[..cut].TrimEnd() + "…";
    }

    /// <summary>A title is the launcher's text: a lone '_' would become an access key in the menu.</summary>
    internal static string Escape(string title) => title.Replace("_", "__", StringComparison.Ordinal);

    public void Dispose()
    {
        vm.Continue.CollectionChanged -= OnContinueChanged;
        vm.PropertyChanged -= OnSettingChanged;
        icon.IsVisible = false;
        icon.Dispose();
    }
}
