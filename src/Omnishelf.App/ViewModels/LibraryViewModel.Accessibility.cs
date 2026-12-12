using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// Accessibility display mode (Settings, Display and startup; TV mode too): one switch that turns on a
/// set of display aids, each of which can then be changed. Off, the app still follows Windows contrast
/// themes and Windows "Animation effects".
/// </summary>
public sealed partial class LibraryViewModel
{
    private const string AccessibleModeSetting = "a11yMode";
    private const string UiScaleSetting = "a11yScale";
    private const string HighContrastSetting = "a11yContrast";
    private const string StrongFocusSetting = "a11yFocus";
    private const string ReduceMotionSetting = "a11yMotion";

    /// <summary>The sizes offered, in percent of the normal size.</summary>
    public static readonly int[] UiScaleSteps = [100, 125, 150, 175];

    /// <summary>The master switch. Turning it on the first time picks 125 %, high contrast, bold focus and less motion.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveUiScale), nameof(UseHighContrast), nameof(UseStrongFocus), nameof(UseReducedMotion))]
    public partial bool AccessibleMode { get; set; }

    /// <summary>Everything bigger: 100, 125, 150 or 175 percent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UiScaleText), nameof(EffectiveUiScale), nameof(IsScale100), nameof(IsScale125), nameof(IsScale150), nameof(IsScale175))]
    public partial int UiScalePercent { get; set; } = 125;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseHighContrast))]
    public partial bool HighContrast { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseStrongFocus))]
    public partial bool StrongFocus { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseReducedMotion))]
    public partial bool ReduceMotion { get; set; } = true;

    /// <summary>Windows has a contrast theme on: high contrast follows it even with the mode off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseHighContrast))]
    public partial bool WindowsHighContrast { get; set; }

    /// <summary>Windows "Animation effects" is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseReducedMotion))]
    public partial bool WindowsReducedMotion { get; set; }

    public double EffectiveUiScale => AccessibleMode ? UiScalePercent / 100.0 : 1.0;

    public bool UseHighContrast => WindowsHighContrast || (AccessibleMode && HighContrast);

    public bool UseStrongFocus => AccessibleMode && StrongFocus;

    public bool UseReducedMotion => WindowsReducedMotion || (AccessibleMode && ReduceMotion);

    public bool IsScale100 => UiScalePercent == 100;

    public bool IsScale125 => UiScalePercent == 125;

    public bool IsScale150 => UiScalePercent == 150;

    public bool IsScale175 => UiScalePercent == 175;

    [RelayCommand]
    private void SetUiScale(int percent)
    {
        if (UiScaleSteps.Contains(percent))
        {
            UiScalePercent = percent;
        }
    }

    /// <summary>TV Settings: "125%".</summary>
    public string UiScaleText => UiScalePercent.ToString(System.Globalization.CultureInfo.CurrentCulture) + "%";

    // TV Settings: the same settings from a controller (Left and Right step the size; A flips a switch).
    [RelayCommand]
    private void NextUiScale() => StepUiScale(1);

    [RelayCommand]
    private void PreviousUiScale() => StepUiScale(-1);

    private void StepUiScale(int by)
    {
        var at = Array.IndexOf(UiScaleSteps, UiScalePercent);
        UiScalePercent = UiScaleSteps[Math.Clamp((at < 0 ? 1 : at) + by, 0, UiScaleSteps.Length - 1)];
    }

    [RelayCommand]
    private void ToggleAccessibleMode() => AccessibleMode = !AccessibleMode;

    [RelayCommand]
    private void ToggleHighContrast() => HighContrast = !HighContrast;

    [RelayCommand]
    private void ToggleStrongFocus() => StrongFocus = !StrongFocus;

    [RelayCommand]
    private void ToggleReduceMotion() => ReduceMotion = !ReduceMotion;

    partial void OnAccessibleModeChanged(bool value) => SaveA11y(AccessibleModeSetting, value);

    partial void OnUiScalePercentChanged(int value)
    {
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(UiScaleSetting, value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    partial void OnHighContrastChanged(bool value) => SaveA11y(HighContrastSetting, value);

    partial void OnStrongFocusChanged(bool value) => SaveA11y(StrongFocusSetting, value);

    partial void OnReduceMotionChanged(bool value) => SaveA11y(ReduceMotionSetting, value);

    private void SaveA11y(string key, bool value)
    {
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(key, value ? "1" : "0"), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    private void LoadAccessibility(Omnishelf.Library.LibraryStore st)
    {
        static bool Flag(string? v, bool fallback) => v switch { "1" => true, "0" => false, _ => fallback };
        AccessibleMode = Flag(st.GetSetting(AccessibleModeSetting), false);
        UiScalePercent = int.TryParse(st.GetSetting(UiScaleSetting), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var s) && UiScaleSteps.Contains(s) ? s : 125;
        HighContrast = Flag(st.GetSetting(HighContrastSetting), true);
        StrongFocus = Flag(st.GetSetting(StrongFocusSetting), true);
        ReduceMotion = Flag(st.GetSetting(ReduceMotionSetting), true);
    }
}
