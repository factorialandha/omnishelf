using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>The five groups of the Settings page, in list order.</summary>
public enum SettingsGroup
{
    Library,
    Launchers,
    Display,
    Privacy,
    About,
}

/// <summary>The app's colours: follow Windows, or always light or dark (TV mode is dark either way).</summary>
public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public sealed partial class LibraryViewModel
{
    private const string SettingsGroupSetting = "settingsGroup";
    private const string ThemeSetting = "theme";

    // ---- Settings groups: a side list on desktop; below 720 px a list that opens one group at a time ----

    /// <summary>The open group (remembered between runs).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryGroup), nameof(IsLaunchersGroup), nameof(IsDisplayGroup), nameof(IsPrivacyGroup), nameof(IsAboutGroup))]
    public partial SettingsGroup SettingsGroup { get; set; }

    partial void OnSettingsGroupChanged(SettingsGroup value)
    {
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(SettingsGroupSetting, value.ToString()), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    public bool IsLibraryGroup => SettingsGroup == SettingsGroup.Library;

    public bool IsLaunchersGroup => SettingsGroup == SettingsGroup.Launchers;

    public bool IsDisplayGroup => SettingsGroup == SettingsGroup.Display;

    public bool IsPrivacyGroup => SettingsGroup == SettingsGroup.Privacy;

    public bool IsAboutGroup => SettingsGroup == SettingsGroup.About;

    /// <summary>Below 720 px: the window sets it. Settings then shows the list or one group, not both.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSettingsList), nameof(ShowSettingsPane), nameof(ShowSettingsBack))]
    public partial bool IsNarrowLayout { get; set; }

    /// <summary>Narrow only: the list is showing rather than a group. Opening Settings starts on the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSettingsList), nameof(ShowSettingsPane), nameof(ShowSettingsBack))]
    public partial bool IsSettingsListOpen { get; set; } = true;

    public bool ShowSettingsList => !IsNarrowLayout || IsSettingsListOpen;

    public bool ShowSettingsPane => !IsNarrowLayout || !IsSettingsListOpen;

    public bool ShowSettingsBack => IsNarrowLayout && !IsSettingsListOpen;

    [RelayCommand]
    private void OpenSettingsGroup(SettingsGroup group)
    {
        SettingsGroup = group;
        IsSettingsListOpen = false;
    }

    [RelayCommand]
    private void BackToSettingsList() => IsSettingsListOpen = true;

    // The summary line under each group's name.
    public static string LibraryGroupSummary => Strings.SettingsLibrarySummary;

    public string LaunchersGroupSummary
    {
        get
        {
            var found = Sources.Count(s => s.IsInstalled && s.IsLauncher);
            var text = found == 1 ? Strings.SettingsLaunchersOneFound : Strings.Format(Strings.SettingsLaunchersXFound, found);
            var signedIn = Accounts.Count(a => a.IsImported);
            return signedIn == 0 ? text : Strings.Format(Strings.SettingsXImported, text, signedIn);
        }
    }

    public static string DisplayGroupSummary => Strings.SettingsDisplaySummary;

    public static string PrivacyGroupSummary => Strings.SettingsPrivacySummary;

    public static string AboutGroupSummary => AppVersionText;

    /// <summary>Settings, Library group: "3 games hidden from the library".</summary>
    partial void OnHasHiddenChanged(bool value) => OnPropertyChanged(nameof(HiddenGamesText));

    public string HiddenGamesText => HiddenCount == 1 ? Strings.HiddenGamesOne : Strings.Format(Strings.HiddenGamesX, HiddenCount);

    // ---- Theme ----------------------------------------------------------------------------------

    /// <summary>Match Windows (the default), Light or Dark.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemTheme), nameof(IsLightTheme), nameof(IsDarkTheme), nameof(ThemeVariant))]
    public partial ThemeChoice Theme { get; set; }

    partial void OnThemeChanged(ThemeChoice value)
    {
        if (!loadingSetting)
        {
            _ = UseStoreAsync(st => st.SetSetting(ThemeSetting, value.ToString()), "Couldn't save the setting: the library file is busy or read-only.");
        }
    }

    public bool IsSystemTheme => Theme == ThemeChoice.System;

    public bool IsLightTheme => Theme == ThemeChoice.Light;

    public bool IsDarkTheme => Theme == ThemeChoice.Dark;

    /// <summary>What the window asks for outside TV mode.</summary>
    public ThemeVariant ThemeVariant => Theme switch
    {
        ThemeChoice.Light => ThemeVariant.Light,
        ThemeChoice.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    [RelayCommand]
    private void SetTheme(ThemeChoice choice) => Theme = choice;

    private void LoadSettingsGroups(Omnishelf.Library.LibraryStore st)
    {
        SettingsGroup = Enum.TryParse<SettingsGroup>(st.GetSetting(SettingsGroupSetting), out var g) && Enum.IsDefined(g) ? g : SettingsGroup.Library;
        Theme = Enum.TryParse<ThemeChoice>(st.GetSetting(ThemeSetting), out var t) && Enum.IsDefined(t) ? t : ThemeChoice.System;
    }
}
