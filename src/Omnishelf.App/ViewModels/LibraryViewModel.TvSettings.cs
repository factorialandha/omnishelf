using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Input;
using Omnishelf.App.Resources;
using Omnishelf.App.Services;
using Omnishelf.Platform.Windows;

namespace Omnishelf.App.ViewModels;

/// <summary>The groups of TV Settings, in list order.</summary>
public enum TvSettingsCategory
{
    Display,
    Sound,
    Controllers,
    Network,
    TvMode,
    Accessibility,
    MoreWindows,
}

/// <summary>
/// TV Settings: the screen, sound and controller settings a TV user needs without a mouse, plus links to the
/// Windows Settings pages that Omnishelf doesn't change itself. Screen changes (resolution, refresh rate, HDR,
/// which screens) take effect at once and go back after <see cref="RevertSeconds"/> unless kept, and a revert
/// file written before each change puts the screen back after a crash.
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string TvOnlyDisplaySetting = "tvDisplayOnlyInTv";
    private const string TvModeChoiceSetting = "tvDisplayMode";
    private const string TvHdrChoiceSetting = "tvDisplayHdr";
    private const string TvScreensChoiceSetting = "tvDisplayScreens";

    /// <summary>How long a screen change waits for Keep before going back.</summary>
    public const int RevertSeconds = 15;

    /// <summary>Focus moving away right after a change is Windows redrawing, not the user leaving.</summary>
    internal static readonly TimeSpan DeactivateGrace = TimeSpan.FromSeconds(2);

    /// <summary>Replaced in tests; the real one talks to Windows.</summary>
    internal static Func<ITvSystem> CreateTvSystem { get; set; } = () => new WindowsTvSystem();

    /// <summary>Replaced in tests with a folder of their own.</summary>
    internal static DisplayRevertFile RevertFile { get; set; } = DisplayRevertFile.Default;

    private ITvSystem? tvSystem;

    private ITvSystem TvSystem => tvSystem ??= CreateTvSystem();

    /// <summary>Tests: a fake screen, sound and controller for this view model.</summary>
    internal void UseTvSystem(ITvSystem system) => tvSystem = system;

    // ---- Open, close, categories -----------------------------------------------------------------


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvDisplayCategory), nameof(IsTvSoundCategory), nameof(IsTvControllersCategory), nameof(IsTvNetworkCategory),
        nameof(IsTvModeCategory), nameof(IsTvAccessibilityCategory), nameof(IsTvMoreCategory))]
    public partial TvSettingsCategory TvSettingsCategory { get; set; }

    public bool IsTvDisplayCategory => TvSettingsCategory == TvSettingsCategory.Display;

    public bool IsTvSoundCategory => TvSettingsCategory == TvSettingsCategory.Sound;

    public bool IsTvControllersCategory => TvSettingsCategory == TvSettingsCategory.Controllers;

    public bool IsTvNetworkCategory => TvSettingsCategory == TvSettingsCategory.Network;

    public bool IsTvModeCategory => TvSettingsCategory == TvSettingsCategory.TvMode;

    public bool IsTvAccessibilityCategory => TvSettingsCategory == TvSettingsCategory.Accessibility;

    public bool IsTvMoreCategory => TvSettingsCategory == TvSettingsCategory.MoreWindows;

    /// <summary>The screen the window is on (a GDI name such as \\.\DISPLAY2); the window sets it.</summary>
    internal string? TvScreenDevice { get; set; }

    /// <summary>The window's handle, for finding the screen it is on; the window sets it.</summary>
    internal Func<nint>? WindowHandle { get; set; }

    /// <summary>Which screen the window is on now (TV mode starting, or TV Settings opening).</summary>
    private void FindTvScreen()
    {
        if (WindowHandle?.Invoke() is { } hwnd and not 0)
        {
            TvScreenDevice = TvSystem.DeviceForWindow(hwnd) ?? TvScreenDevice;
        }
    }

    /// <summary>The window has gone full screen in TV mode: find its screen and bring back the TV screen choices.</summary>
    internal void OnTvWindowReady()
    {
        FindTvScreen();
        ApplyTvDisplayChoices();
    }

    /// <summary>Quick settings' "All settings": the Settings tab, on Display.</summary>
    [RelayCommand]
    private void OpenTvSettings()
    {
        if (!IsTvMode)
        {
            return;
        }

        IsPowerMenuOpen = false;
        IsTvSetupOpen = false;
        TvTab = TvTab.Settings;
    }

    /// <summary>The Settings tab opened (read everything fresh) or closed (a change waiting for Keep goes back).</summary>
    private void OnTvSettingsTabChanged(bool open)
    {
        if (open)
        {
            FindTvScreen();
            ReadTvSettings();
        }
        else if (IsDisplayConfirmOpen)
        {
            RevertDisplay();
        }
    }

    [RelayCommand]
    private void ShowTvSettingsCategory(TvSettingsCategory category)
    {
        TvSettingsCategory = category;
        if (category is TvSettingsCategory.Sound or TvSettingsCategory.Controllers)
        {
            ReadSoundAndController();
        }
    }

    /// <summary>Reads the screen, sound and controller now (TV Settings opening, or coming back to it).</summary>
    internal void ReadTvSettings()
    {
        TvDisplay = TvScreenDevice is { } device ? TvSystem.ReadDisplay(device) : null;
        ReadSoundAndController();
    }

    private DateTime batteryReadAt;

    private void ReadSoundAndController()
    {
        TvAudio = TvSystem.ReadAudio();

        // Gently: at most every 30 s.
        if (DateTime.UtcNow - batteryReadAt > TimeSpan.FromSeconds(30))
        {
            batteryReadAt = DateTime.UtcNow;
            Battery = TvSystem.ReadBattery();
        }
    }

    // ---- Display: what shows ---------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLead), nameof(ScreenSummary), nameof(HdrText), nameof(HasTvDisplay), nameof(TvScreenName), nameof(ResolutionText), nameof(RefreshText), nameof(CanChangeRate),
        nameof(HdrAvailable), nameof(IsHdrOn), nameof(IsHdrOff), nameof(ShowScreensRow), nameof(ScreensText), nameof(TvOnlyCaption))]
    public partial DisplayInfo? TvDisplay { get; set; }

    public bool HasTvDisplay => TvDisplay is not null;

    /// <summary>"LG TV SSCR2 · changes take effect at once, and go back in 15 seconds unless you keep them."</summary>
    public string DisplayLead => TvDisplay is null ? Strings.WindowsDidntSayWhichScreen : Strings.Format(Strings.XChangesGoBack, TvScreenName, RevertSeconds);

    /// <summary>Quick settings: "3840 × 2160 · 120 Hz".</summary>
    public string ScreenSummary => TvDisplay is null ? "" : Strings.Format(Strings.XAtY, ResolutionText, RefreshText);

    public string HdrText => IsHdrOn ? Strings.On : Strings.Off;

    /// <summary>"LG TV SSCR2", or "Display 2" when Windows has no name for it.</summary>
    public string TvScreenName => TvDisplay?.FriendlyName
        ?? (TvDisplay?.Device is { } d ? Strings.Format(Strings.DisplayX, d.Replace(@"\\.\DISPLAY", "", StringComparison.Ordinal)) : "");

    public string ResolutionText => TvDisplay is { Current: var m } ? Strings.Format(Strings.XByY, m.Width, m.Height) : "";

    public string RefreshText => TvDisplay is { Current: var m } ? Strings.Format(Strings.XHz, m.RefreshHz) : "";

    public bool CanChangeRate => TvDisplay is { } d && DisplayChoices.Rates(d.Modes, d.Current.Width, d.Current.Height).Count > 1;

    public bool HdrAvailable => TvDisplay?.HdrSupported == true;

    public bool IsHdrOn => TvDisplay?.HdrOn == true;

    public bool IsHdrOff => TvDisplay?.HdrOn == false;

    /// <summary>Which screens: only with two or more screens plugged in.</summary>
    public bool ShowScreensRow => TvDisplay is { ConnectedScreens: > 1, Topology: not null };

    public string ScreensText => TvDisplay?.Topology switch
    {
        ScreenTopology.Internal => Strings.ScreensPcOnly,
        ScreenTopology.Clone => Strings.ScreensDuplicate,
        ScreenTopology.Extend => Strings.ScreensExtend,
        ScreenTopology.External => Strings.ScreensSecondOnly,
        _ => "",
    };

    /// <summary>"Leaving TV mode puts the desktop back to 2560 × 1440 at 165 Hz."</summary>
    public string TvOnlyCaption => RevertFile.Load() is { Mode: { } m } && OnlyWhileInTv
        ? Strings.Format(Strings.LeavingTvPutsBackX, m.Width, m.Height, m.RefreshHz)
        : Strings.LeavingTvPutsBackTheDesktop;

    /// <summary>
    /// On (the default): screen changes made in TV mode last only while TV mode is on, and leaving it puts the
    /// desktop back. Off: they become the PC's own settings.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TvOnlyCaption))]
    public partial bool OnlyWhileInTv { get; set; } = true;

    partial void OnOnlyWhileInTvChanged(bool value)
    {
        if (loadingSetting)
        {
            return;
        }

        _ = UseStoreAsync(st => st.SetSetting(TvOnlyDisplaySetting, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        if (!value)
        {
            // What's on the screen now becomes the PC's own setting; nothing is put back on leaving.
            if (TvScreenDevice is { } device && TvDisplay is { } d && RevertFile.Load()?.Mode is not null)
            {
                TvSystem.ApplyMode(device, d.Current, persist: true);
            }

            RevertFile.Delete();
            _ = UseStoreAsync(ClearTvChoices, "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    // ---- Display: changes ------------------------------------------------------------------------

    [RelayCommand]
    private void NextResolution() => StepResolution(-1);

    [RelayCommand]
    private void PreviousResolution() => StepResolution(1);

    /// <summary>Right goes to the next smaller size, as the list is largest first; left to a larger one.</summary>
    private void StepResolution(int step)
    {
        if (TvDisplay is not { } d || IsDisplayConfirmOpen)
        {
            return;
        }

        var sizes = DisplayChoices.Resolutions(d.Modes);
        var at = sizes.ToList().IndexOf((d.Current.Width, d.Current.Height));
        var next = at < 0 ? 0 : at - step;
        if (next < 0 || next >= sizes.Count || next == at)
        {
            return;
        }

        if (DisplayChoices.ForSize(d.Modes, sizes[next].Width, sizes[next].Height, d.Current.RefreshHz) is { } mode)
        {
            ChangeMode(mode);
        }
    }

    [RelayCommand]
    private void NextRate() => StepRate(-1);

    [RelayCommand]
    private void PreviousRate() => StepRate(1);

    private void StepRate(int step)
    {
        if (TvDisplay is not { } d || IsDisplayConfirmOpen)
        {
            return;
        }

        var rates = DisplayChoices.Rates(d.Modes, d.Current.Width, d.Current.Height);
        var at = rates.ToList().IndexOf(d.Current.RefreshHz);
        var next = at < 0 ? 0 : at - step;
        if (next >= 0 && next < rates.Count && next != at)
        {
            ChangeMode(d.Current with { RefreshHz = rates[next] });
        }
    }

    [RelayCommand]
    private void SetHdr(bool on)
    {
        if (TvDisplay is not { HdrSupported: true } d || d.HdrOn == on || IsDisplayConfirmOpen || TvScreenDevice is not { } device)
        {
            return;
        }

        Change(new DisplayRevert(device, null, false, d.HdrOn, null), () => TvSystem.SetHdr(device, on));
    }

    [RelayCommand]
    private void ToggleHdr() => SetHdr(!IsHdrOn);

    [RelayCommand]
    private void ToggleOnlyWhileInTv() => OnlyWhileInTv = !OnlyWhileInTv;

    [RelayCommand]
    private void NextScreens() => StepScreens(1);

    [RelayCommand]
    private void PreviousScreens() => StepScreens(-1);

    private static readonly ScreenTopology[] TopologyOrder = [ScreenTopology.External, ScreenTopology.Internal, ScreenTopology.Clone, ScreenTopology.Extend];

    private void StepScreens(int step)
    {
        if (TvDisplay is not { Topology: { } now } || !ShowScreensRow || IsDisplayConfirmOpen || TvScreenDevice is not { } device)
        {
            return;
        }

        var next = TopologyOrder[(Array.IndexOf(TopologyOrder, now) + step + TopologyOrder.Length) % TopologyOrder.Length];
        Change(new DisplayRevert(device, null, false, null, now), () => TvSystem.SetTopology(next));
    }

    private void ChangeMode(DisplayMode mode)
    {
        if (TvScreenDevice is not { } device || TvDisplay is not { } d)
        {
            return;
        }

        var persist = !OnlyWhileInTv;
        Change(new DisplayRevert(device, d.Current, !persist, null, null), () => TvSystem.ApplyMode(device, mode, persist));
    }

    /// <summary>The values from before the change waiting for Keep, to go back to.</summary>
    private DisplayRevert? pendingRevert;

    private DateTime pendingSince;

    /// <summary>
    /// Every screen change: write what to put back first (and don't change anything if that fails), make
    /// the change, then ask Keep or Go back with a countdown.
    /// </summary>
    private void Change(DisplayRevert before, Func<bool> apply)
    {
        if (!RevertFile.Save(before))
        {
            DisplayMessage = Strings.CouldntSaveAWayBack;
            return;
        }

        if (!apply())
        {
            if (!OnlyWhileInTv)
            {
                RevertFile.Delete();
            }

            DisplayMessage = Strings.WindowsDidntAcceptThatScreenSetting;
            return;
        }

        DisplayMessage = null;
        pendingRevert = before;
        IsScreensChangePending = before.Topology is not null;
        pendingSince = DateTime.UtcNow;
        RevertSecondsLeft = RevertSeconds;
        IsDisplayConfirmOpen = true;
        revertTimer ??= NewRevertTimer();
        revertTimer?.Start();
        ReadTvSettings();
    }

    private DispatcherTimer? revertTimer;

    private DispatcherTimer? NewRevertTimer()
    {
        try
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += (_, _) => TickDisplayRevert();
            return t;
        }
        catch (InvalidOperationException)
        {
            // No dispatcher (unit tests): they tick by hand.
            return null;
        }
    }

    /// <summary>Keep or Go back, with the countdown, over TV Settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTvPanelOpen))]
    public partial bool IsDisplayConfirmOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayConfirmText), nameof(RevertProgress))]
    public partial int RevertSecondsLeft { get; set; }

    /// <summary>The change waiting is which screens show: the confirm also says Windows + P works.</summary>
    [ObservableProperty]
    public partial bool IsScreensChangePending { get; set; }

    /// <summary>1 down to 0 as the countdown runs.</summary>
    public double RevertProgress => RevertSecondsLeft / (double)RevertSeconds;

    public string DisplayConfirmText => Strings.Format(RevertSecondsLeft == 1 ? Strings.GoesBackInOneSecond : Strings.GoesBackInXSeconds, RevertSecondsLeft);

    /// <summary>Why the last screen change didn't happen, in text2 under the rows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisplayMessage))]
    public partial string? DisplayMessage { get; set; }

    public bool HasDisplayMessage => DisplayMessage is not null;

    /// <summary>One second of the countdown; at zero the change goes back.</summary>
    internal void TickDisplayRevert()
    {
        if (!IsDisplayConfirmOpen)
        {
            revertTimer?.Stop();
            return;
        }

        RevertSecondsLeft--;
        if (RevertSecondsLeft <= 0)
        {
            RevertDisplay();
        }
    }

    /// <summary>The window lost focus while a change waited: treated as "can't see it", so it goes back.</summary>
    internal void OnWindowDeactivated()
    {
        if (IsDisplayConfirmOpen && DateTime.UtcNow - pendingSince > DeactivateGrace)
        {
            RevertDisplay();
        }
    }

    [RelayCommand]
    private void KeepDisplay()
    {
        if (!IsDisplayConfirmOpen)
        {
            return;
        }

        EndConfirm();
        if (OnlyWhileInTv)
        {
            // The revert file stays until TV mode ends; the choice is re-applied next time TV mode starts.
            SaveTvChoices();
        }
        else
        {
            RevertFile.Delete();
        }

        OnPropertyChanged(nameof(TvOnlyCaption));
    }

    [RelayCommand]
    private void RevertDisplay()
    {
        if (!IsDisplayConfirmOpen || pendingRevert is not { } back)
        {
            return;
        }

        EndConfirm();
        GoBack(back);
        if (!OnlyWhileInTv)
        {
            RevertFile.Delete();
        }

        ReadTvSettings();
    }

    private void EndConfirm()
    {
        revertTimer?.Stop();
        IsDisplayConfirmOpen = false;
        pendingRevert = null;
    }

    /// <summary>Go back from one change to exactly what was on the screen before it.</summary>
    private void GoBack(DisplayRevert before)
    {
        if (before.Topology is { } t)
        {
            TvSystem.SetTopology(t);
        }

        if (before.Mode is { } m)
        {
            TvSystem.ApplyMode(before.Device, m, persist: !OnlyWhileInTv);
        }

        if (before.Hdr is { } h)
        {
            TvSystem.SetHdr(before.Device, h);
        }
    }

    /// <summary>Put back the values from before Omnishelf first changed anything (TV mode ending, or after a crash).</summary>
    private void PutBack(DisplayRevert back)
    {
        if (back.Topology is { } t)
        {
            TvSystem.SetTopology(t);
        }

        // \\.\DISPLAYn names can renumber after a topology change or a reboot with other screens, so the
        // mode and HDR go back only to a screen that still exists and still lists that mode.
        if (TvSystem.ReadDisplay(back.Device) is not { } now)
        {
            return;
        }

        if (back.Mode is { } m && now.Modes.Contains(m))
        {
            // A "for now" change goes back to the saved mode; a saved one is saved back.
            if (back.ModeWasSaved && now.Saved == m)
            {
                TvSystem.RestoreSavedMode(back.Device);
            }
            else
            {
                TvSystem.ApplyMode(back.Device, m, persist: !back.ModeWasSaved);
            }
        }

        if (back.Hdr is { } h && now.HdrSupported)
        {
            TvSystem.SetHdr(back.Device, h);
        }
    }

    // ---- TV mode starting and ending; Omnishelf starting ------------------------------------------

    /// <summary>
    /// Omnishelf starting: a revert file still there means the last run ended (crash, power cut) with a
    /// change in place. Put it all back.
    /// </summary>
    internal void RestoreDisplayAfterCrash()
    {
        if (RevertFile.Load() is { } back)
        {
            PutBack(back);
            RevertFile.Delete();
        }
    }

    /// <summary>TV mode ended: with "only while in TV mode", the desktop's own screen settings come back.</summary>
    internal void RestoreDesktopDisplay()
    {
        if (IsDisplayConfirmOpen)
        {
            RevertDisplay();
        }

        RestoreDisplayAfterCrash();
    }

    /// <summary>TV mode started: the screen choices kept last time come back (only while in TV mode, and only on that screen).</summary>
    private void ApplyTvDisplayChoices()
    {
        if (!OnlyWhileInTv || TvScreenDevice is not { } device || TvSystem.ReadDisplay(device) is not { } d)
        {
            return;
        }

        if (tvChoiceScreens is { } screens && d.ConnectedScreens > 1 && d.Topology is { } now && now != screens
            && RevertFile.Save(new DisplayRevert(device, null, false, null, now)))
        {
            TvSystem.SetTopology(screens);
        }

        if (tvChoiceMode is { } choice && choice.Device == device && choice.Mode != d.Current && d.Modes.Contains(choice.Mode)
            && RevertFile.Save(new DisplayRevert(device, d.Current, true, null, null)))
        {
            TvSystem.ApplyMode(device, choice.Mode, persist: false);
        }

        if (tvChoiceHdr is { } hdr && d.HdrSupported && d.HdrOn != hdr && RevertFile.Save(new DisplayRevert(device, null, false, d.HdrOn, null)))
        {
            TvSystem.SetHdr(device, hdr);
        }
    }

    private (string Device, DisplayMode Mode)? tvChoiceMode;
    private bool? tvChoiceHdr;
    private ScreenTopology? tvChoiceScreens;

    private void SaveTvChoices()
    {
        if (TvScreenDevice is not { } device || TvDisplay is not { } d)
        {
            return;
        }

        var back = RevertFile.Load();
        tvChoiceMode = back?.Mode is not null ? (device, d.Current) : null;
        tvChoiceHdr = back?.Hdr is not null && d.HdrSupported ? d.HdrOn : null;
        tvChoiceScreens = back?.Topology is not null ? d.Topology : null;
        var mode = tvChoiceMode is { } c ? string.Create(CultureInfo.InvariantCulture, $"{c.Device}={c.Mode.Width}x{c.Mode.Height}@{c.Mode.RefreshHz}") : "";
        var hdr = tvChoiceHdr is { } h ? (h ? "1" : "0") : "";
        var screens = tvChoiceScreens?.ToString() ?? "";
        _ = UseStoreAsync(
            st =>
            {
                st.SetSetting(TvModeChoiceSetting, mode);
                st.SetSetting(TvHdrChoiceSetting, hdr);
                st.SetSetting(TvScreensChoiceSetting, screens);
            },
            "Couldn't save the setting: the library file is busy or read-only.");
    }

    private void ClearTvChoices(Omnishelf.Library.LibraryStore st)
    {
        tvChoiceMode = null;
        tvChoiceHdr = null;
        tvChoiceScreens = null;
        st.SetSetting(TvModeChoiceSetting, "");
        st.SetSetting(TvHdrChoiceSetting, "");
        st.SetSetting(TvScreensChoiceSetting, "");
    }

    private void LoadTvSettings(Omnishelf.Library.LibraryStore st)
    {
        OnlyWhileInTv = st.GetSetting(TvOnlyDisplaySetting) != "0";
        tvChoiceMode = ParseTvMode(st.GetSetting(TvModeChoiceSetting));
        tvChoiceHdr = st.GetSetting(TvHdrChoiceSetting) switch
        {
            "1" => true,
            "0" => false,
            _ => null,
        };
        tvChoiceScreens = Enum.TryParse<ScreenTopology>(st.GetSetting(TvScreensChoiceSetting), out var t) && Enum.IsDefined(t)
            && !int.TryParse(st.GetSetting(TvScreensChoiceSetting), out _) ? t : null;
    }

    /// <summary>"\\.\DISPLAY2=3840x2160@120", or null for anything else.</summary>
    internal static (string Device, DisplayMode Mode)? ParseTvMode(string? value)
    {
        var eq = value?.IndexOf('=', StringComparison.Ordinal) ?? -1;
        if (value is null || eq <= 0 || DisplayRevert.Parse($"device={value[..eq]}\nmode={value[(eq + 1)..]}") is not { Mode: { } mode } r)
        {
            return null;
        }

        return (r.Device, mode);
    }

    // ---- Sound and controller --------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAudio), nameof(VolumePercent), nameof(VolumeText), nameof(IsMuted), nameof(AudioName), nameof(SoundOutputCaption), nameof(VolumeBarOpacity))]
    public partial AudioOutput? TvAudio { get; set; }

    public bool HasAudio => TvAudio is not null;

    public int VolumePercent => TvAudio is { } a ? (int)Math.Round(a.Volume * 100) : 0;

    public string VolumeText => TvAudio is { Muted: true } ? Strings.Muted : VolumePercent.ToString(CultureInfo.CurrentCulture);

    public bool IsMuted => TvAudio?.Muted == true;

    public string AudioName => TvAudio?.Name ?? Strings.DefaultSoundOutput;

    /// <summary>"Playing on LG TV (HDMI). Choose another in Windows Settings."</summary>
    public string SoundOutputCaption => Strings.Format(Strings.PlayingOnX, AudioName);

    /// <summary>The volume bar fades while muted.</summary>
    public double VolumeBarOpacity => IsMuted ? 0.4 : 1;

    [RelayCommand]
    private void VolumeUp() => StepVolume(2);

    [RelayCommand]
    private void VolumeDown() => StepVolume(-2);

    private void StepVolume(int step)
    {
        if (TvAudio is not { } a)
        {
            return;
        }

        var level = Math.Clamp(VolumePercent + step, 0, 100) / 100f;
        if (a.Muted && step > 0)
        {
            TvSystem.SetMute(false);
        }

        TvSystem.SetVolume(level);
        TvAudio = TvSystem.ReadAudio();
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (TvAudio is { } a)
        {
            TvSystem.SetMute(!a.Muted);
            TvAudio = TvSystem.ReadAudio();
        }
    }

    /// <summary>TV Settings › TV mode: start at sign-in straight into TV mode (turns on start at sign-in too).</summary>
    public bool IsConsoleStartOn => StartAtSignIn && StartInTvAtSignIn;

    [RelayCommand]
    private void ToggleConsoleStart()
    {
        if (IsConsoleStartOn)
        {
            StartInTvAtSignIn = false;
        }
        else
        {
            StartAtSignIn = true;
            StartInTvAtSignIn = StartAtSignIn;
        }

        OnPropertyChanged(nameof(IsConsoleStartOn));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasController), nameof(BatteryText))]
    public partial ControllerBattery? Battery { get; set; }

    public bool HasController => Battery is not null;

    public string BatteryText => Battery switch
    {
        ControllerBattery.Full => Strings.BatteryFull,
        ControllerBattery.Medium => Strings.BatteryMedium,
        ControllerBattery.Low => Strings.BatteryLow,
        ControllerBattery.Empty => Strings.BatteryEmpty,
        ControllerBattery.Wired => Strings.WiredOrNoBattery,
        _ => Strings.NoControllerFound,
    };
}
