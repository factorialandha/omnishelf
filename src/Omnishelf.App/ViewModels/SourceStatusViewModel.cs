using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>One launcher's row on the Sources page: what it reported, and its on/off switch.</summary>
public sealed partial class SourceStatusViewModel(SourceResult result, bool enabled = true, Action<SourceStatusViewModel, bool>? toggled = null) : ObservableObject
{
    public string Id => result.Source.Id.Value;

    public string Name => result.Source.DisplayName;

    /// <summary>Games the user added have no switch: removing them is how they leave.</summary>
    public bool CanToggle => result.Source.Id != Omnishelf.Core.Sources.SourceId.Manual;

    /// <summary>A launcher (not the user's own added games), for "from 7 launchers".</summary>
    public bool IsLauncher => CanToggle;

    /// <summary>Off: Omnishelf doesn't read this launcher's files at all, and its games leave the library.</summary>
    public bool IsEnabled
    {
        get => enabled;
        set
        {
            if (SetProperty(ref enabled, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(IsProblem));
                OnPropertyChanged(nameof(OwnedNotice));
                OnPropertyChanged(nameof(HasOwnedNotice));
                OnPropertyChanged(nameof(IsPreview));
                OnPropertyChanged(nameof(RowName));
                OnPropertyChanged(nameof(ToggleName));
                toggled?.Invoke(this, value);
            }
        }
    }

    /// <summary>The switch's accessible name, so a screen reader says which launcher it turns off.</summary>
    public string ToggleName => Strings.Format(Strings.LookForXGames, Name);

    public string Summary => !enabled ? Strings.TurnedOff : result.Status switch
    {
        SourceStatus.Ok => result.Games.Count == 1 ? Strings.N1Game : Strings.Format(Strings.XGames, result.Games.Count),
        SourceStatus.NotInstalled => Strings.NotFoundOnThisPc,
        SourceStatus.TimedOut => Strings.TookTooLong,
        _ => Strings.CouldNotRead,
    };

    public string? Detail => result.Error;

    public bool IsProblem => enabled && result.Status is SourceStatus.Failed or SourceStatus.TimedOut;

    /// <summary>The games that aren't installed couldn't be read, and which list shows instead; null when all is well.</summary>
    public string? OwnedNotice => !enabled || result.OwnedLoss == OwnedLoss.None ? null
        : result.OwnedListFrom is { } from ? Strings.Format(Strings.CantReadNotInstalledShowingListFromX, from.ToLocalTime())
        : Strings.CantReadNotInstalled;

    public bool HasOwnedNotice => OwnedNotice is not null;

    /// <summary>Read from launcher files whose format hasn't been checked on a real PC (Epic's new launcher).</summary>
    public bool IsPreview => enabled && result.Probe.IsPreview;

    /// <summary>The row's name as a screen reader says it: "Epic Games, preview".</summary>
    public string RowName => IsPreview ? Strings.Format(Strings.XPreview, Name) : Name;

    public bool IsInstalled => enabled && result.Status != SourceStatus.NotInstalled;

    /// <summary>On, and the launcher isn't on this PC: nothing to act on.</summary>
    public bool IsAbsent => enabled && result.Status == SourceStatus.NotInstalled;

    public int GameCount => enabled && result.Status == SourceStatus.Ok ? result.Games.Count : 0;

    /// <summary>Installed games only (for the usage summary's rough count).</summary>
    public int InstalledCount => enabled && result.Status == SourceStatus.Ok ? result.Games.Count(g => g.IsInstalled) : 0;
}
