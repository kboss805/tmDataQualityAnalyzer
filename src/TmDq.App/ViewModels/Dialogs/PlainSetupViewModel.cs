using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Streams;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// What the setup dialogs without a frame sync have in common (Bit Error Rate's and DQM/DQE's, version 4.0): Data Rate,
/// Average Period and Invert Data as the Frame Sync Lock Rate dialog has them, Apply to all, and OK. No Load or Save: a
/// template keeps a stream's settings. Each edits a copy of the row; OK is available only when
/// <see cref="StreamRules.Problems"/> finds nothing, and the problems are shown as they arise.
/// </summary>
public abstract class PlainSetupViewModel : DialogViewModel
{
    private string _dataRateText;
    private int _periodIndex;
    private bool _inverted;

    /// <param name="edited">What the dialog opens with: <see cref="StreamRules.ForEditing"/> of the row.</param>
    protected PlainSetupViewModel(StreamSetup edited)
    {
        Start = edited;
        _dataRateText = NumberText.FormatNumber(edited.DataRateMbps);
        _periodIndex = (int)edited.SamplePeriod;
        _inverted = edited.Inverted;
        OkCommand = new RelayCommand(() => AcceptIf(CanAccept), () => CanAccept);
    }

    /// <summary>The row as the dialog opened on it.</summary>
    protected StreamSetup Start { get; }

    private string ModeName => StreamRowViewModel.NameOf(Start.Mode);

    public string Title => $"Configure {ModeName} — {Start.Label}";

    public string ApplyToAllText => $"Apply to all {ModeName} streams";

    public string ApplyToAllTip =>
        $"Copy these settings to every other selected stream currently set to {ModeName} mode.";

    /// <summary>The Average Period list, the Frame Sync Lock Rate dialog's.</summary>
    public static IReadOnlyList<string> Periods => StreamSetupViewModel.Periods;

    /// <summary>What a data rate of 0 means for this stream, as in the Frame Sync Lock Rate dialog.</summary>
    public string DataRateHint => StreamRules.DataRateHint(Start.TmatsDataRateMbps);

    public string DataRateText { get => _dataRateText; set => Set(ref _dataRateText, value ?? string.Empty); }

    public double? DataRateMbps => NumberText.ParseNumber(_dataRateText);

    public int PeriodIndex { get => _periodIndex; set => Set(ref _periodIndex, value); }

    public bool Inverted { get => _inverted; set => Set(ref _inverted, value); }

    public bool ApplyToAll { get; set => SetProperty(ref field, value); }

    /// <summary>What stops OK: the fields that are empty or no number, then what <see cref="StreamRules.Problems"/>
    /// gives, in its order.</summary>
    public IReadOnlyList<string> Problems { get; private set => SetProperty(ref field, value); } =
        Array.Empty<string>();

    public string ProblemText => string.Join(Environment.NewLine, Problems);

    public bool CanAccept => Problems.Count == 0;

    public IRelayCommand OkCommand { get; }

    /// <summary>The row as the dialog holds it, every setting the dialog does not show as it opened. A field left empty
    /// or not a number keeps the value it opened with; <see cref="Problems"/> has already said so.</summary>
    public StreamSetup ToSetup() => WithOwnSettings(Start with
    {
        DataRateMbps = DataRateMbps ?? Start.DataRateMbps,
        SamplePeriod = (SamplePeriod)PeriodIndex,
        Inverted = Inverted,
    });

    /// <summary><paramref name="setup"/> with what only this mode's dialog holds.</summary>
    protected abstract StreamSetup WithOwnSettings(StreamSetup setup);

    /// <summary>Adds what is wrong with the text of this mode's own fields.</summary>
    protected virtual void CheckOwnFields(List<string> problems)
    {
    }

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) Recheck();
    }

    /// <summary>Finds what is wrong with the dialog as it stands. A dialog calls it once at the end of its constructor,
    /// when its own fields are set.</summary>
    protected void Recheck()
    {
        var problems = new List<string>();
        CheckOwnFields(problems);
        StreamSetupViewModel.CheckNumber(problems, _dataRateText, "Data Rate");
        problems.AddRange(StreamRules.Problems(ToSetup()));
        Problems = problems;
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(CanAccept));
        OkCommand.NotifyCanExecuteChanged();
    }
}
