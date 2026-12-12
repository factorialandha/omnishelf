using CommunityToolkit.Mvvm.ComponentModel;
using Omnishelf.App.Resources;
using Omnishelf.Core.Detection;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// One launcher on the start screen while the first scan runs: its name in text2, then, once it has
/// answered, the name in bold with what it found ("27 games"), or faded with "not found". Launchers are
/// read at the same time, so there is no queue to show.
/// </summary>
public sealed partial class ScanRowViewModel(string id, string name) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsDone { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string? Detail { get; private set; }

    /// <summary>"Steam, 27 games" or "Epic Games…" for screen readers.</summary>
    public string AccessibleName => IsDone ? $"{Name}, {Detail}" : Name;

    /// <summary>Answered with no games (or isn't on this PC): faded, so the list settles on what was found.</summary>
    [ObservableProperty]
    public partial bool IsNotFound { get; private set; }

    /// <summary>Answered with games: the name in bold, with its count.</summary>
    public bool IsFound => IsDone && !IsNotFound;

    internal void Finish(SourceResult result)
    {
        Detail = result.Status switch
        {
            SourceStatus.Failed or SourceStatus.TimedOut => Strings.NotReadShort,
            _ when result.Games.Count == 0 => Strings.NoneFoundShort,
            _ when result.Games.Count == 1 => Strings.N1Game,
            _ => Strings.Format(Strings.XGames, result.Games.Count),
        };
        IsNotFound = result.Status is SourceStatus.NotInstalled or SourceStatus.Ok && result.Games.Count == 0;
        IsDone = true;
        OnPropertyChanged(nameof(IsFound));
    }
}
