using CommunityToolkit.Mvvm.ComponentModel;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>The panel over the game page while a launch starts, waits on the user, needs a yes, or fails.</summary>
public sealed partial class LaunchOverlayViewModel : ObservableObject
{
    [ObservableProperty]
    public partial GameTileViewModel? Tile { get; private set; }

    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    [ObservableProperty]
    public partial string Heading { get; private set; } = "";

    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    /// <summary>Spinner: Omnishelf is doing something.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>Waiting on the user in another app (Battle.net Play). Offers Stop waiting.</summary>
    [ObservableProperty]
    public partial bool IsWaiting { get; private set; }

    [ObservableProperty]
    public partial bool IsError { get; private set; }

    [ObservableProperty]
    public partial bool IsConfirm { get; private set; }

    [ObservableProperty]
    public partial bool CanOpenLauncher { get; private set; }

    /// <summary>Shown under the path when the file carries a mark of the web (Explorer would show SmartScreen).</summary>
    [ObservableProperty]
    public partial bool FromInternet { get; private set; }

    /// <summary>The executable the user is asked to agree to, shown in full.</summary>
    [ObservableProperty]
    public partial string? ExePath { get; private set; }

    /// <summary>TV mode, the first few launches: "Hold View + Menu to come back here." under Starting.</summary>
    [ObservableProperty]
    public partial bool ShowComeBackHint { get; set; }

    public void ShowStarting(GameTileViewModel tile, string message) =>
        Show(tile, tile.Title, message, busy: true);

    /// <summary>Play in VR (or a VR-only game): SteamVR opens first, and it, not Omnishelf, says if there's no headset.</summary>
    public void ShowStartingVr(GameTileViewModel tile) =>
        Show(tile, Strings.Format(Strings.StartingXInVr, tile.Title), Strings.SteamVrOpensFirstPutOnYourHeadset, busy: true);

    public void ShowWaiting(GameTileViewModel tile, string heading, string message) =>
        Show(tile, heading, message, waiting: true);

    public void ShowError(GameTileViewModel tile, string message, bool canOpenLauncher) =>
        Show(tile, Strings.Format(Strings.XDidntStart, tile.Title), message, error: true, canOpenLauncher: canOpenLauncher);

    public void ShowConfirm(GameTileViewModel tile, string exePath, bool fromInternet = false)
    {
        Show(tile, Strings.Format(Strings.RunX, tile.Title), Strings.ThisGameStartsFromItsOwnFile, confirm: true);
        ExePath = exePath;
        FromInternet = fromInternet;
    }

    public void Hide()
    {
        IsVisible = false;
        IsBusy = IsWaiting = IsError = IsConfirm = CanOpenLauncher = FromInternet = ShowComeBackHint = false;
        ExePath = null;
    }

    private void Show(GameTileViewModel tile, string heading, string message, bool busy = false, bool waiting = false,
        bool error = false, bool confirm = false, bool canOpenLauncher = false)
    {
        Tile = tile;
        Heading = heading;
        Message = message;
        IsBusy = busy;
        IsWaiting = waiting;
        IsError = error;
        IsConfirm = confirm;
        CanOpenLauncher = canOpenLauncher;
        ExePath = null;
        FromInternet = false;
        ShowComeBackHint = false;
        IsVisible = true;
    }
}
