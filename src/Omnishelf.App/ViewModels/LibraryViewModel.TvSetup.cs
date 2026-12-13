using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>
/// TV setup, one step at a time: "Step 2 of 4", the step's short summary and its Windows Settings link (A),
/// D-pad left and right (or Previous / Next) between steps, and Done on the last.
/// </summary>
public partial class LibraryViewModel
{
    public const int TvSetupSteps = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TvSetupStepText), nameof(IsTvSetupStep1), nameof(IsTvSetupStep2), nameof(IsTvSetupStep3), nameof(IsTvSetupStep4),
        nameof(IsTvSetupFirstStep), nameof(IsTvSetupLastStep), nameof(IsTvSetupNotLastStep), nameof(IsTvSetupNotFirstStep))]
    public partial int TvSetupStep { get; set; } = 1;

    public string TvSetupStepText => Strings.Format(Strings.StepXOf4, TvSetupStep);

    public bool IsTvSetupStep1 => TvSetupStep == 1;

    public bool IsTvSetupStep2 => TvSetupStep == 2;

    public bool IsTvSetupStep3 => TvSetupStep == 3;

    public bool IsTvSetupStep4 => TvSetupStep == 4;

    public bool IsTvSetupFirstStep => TvSetupStep == 1;

    public bool IsTvSetupNotFirstStep => TvSetupStep > 1;

    public bool IsTvSetupLastStep => TvSetupStep == TvSetupSteps;

    public bool IsTvSetupNotLastStep => TvSetupStep < TvSetupSteps;

    [RelayCommand]
    private void NextTvSetupStep() => TvSetupStep = Math.Min(TvSetupSteps, TvSetupStep + 1);

    [RelayCommand]
    private void PreviousTvSetupStep() => TvSetupStep = Math.Max(1, TvSetupStep - 1);
}
