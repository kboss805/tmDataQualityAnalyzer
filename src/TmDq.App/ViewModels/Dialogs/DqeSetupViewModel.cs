using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Streams;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// A DQM/DQE stream's setup dialog (version 4.0): only what that analysis needs. The DQE sync word and the payload
/// size are entered (nothing is detected), starting from the standard's FAC4 and 4096 bits; Data Rate, Average Period
/// and Invert Data are the Frame Sync Lock dialog's. No Derandomize (the DQE header is never randomized), no frame sync
/// pattern, and no Load or Save: a template keeps a stream's settings. It edits a copy of the row; OK is available only
/// when <see cref="StreamRules.Problems"/> finds nothing, and the problems are shown as they arise.
/// </summary>
public sealed class DqeSetupViewModel : DialogViewModel
{
    private readonly StreamSetup _start;
    private string _syncWord;
    private string _payloadBitsText;
    private string _dataRateText;
    private int _periodIndex;
    private bool _inverted;

    /// <param name="edited">What the dialog opens with: <see cref="StreamRules.ForEditing"/> of the row.</param>
    public DqeSetupViewModel(StreamSetup edited)
    {
        _start = edited;
        _syncWord = edited.DqeSyncWord;
        _payloadBitsText = NumberText.FormatInteger(edited.DqePayloadBits);
        _dataRateText = NumberText.FormatNumber(edited.DataRateMbps);
        _periodIndex = (int)edited.SamplePeriod;
        _inverted = edited.Inverted;
        OkCommand = new RelayCommand(Ok, () => CanAccept);
        Recheck();
    }

    public static string ModeName => StreamRowViewModel.NameOf(StreamMode.DqmDqe);

    public string Title => $"Configure {ModeName} — {_start.Label}";

    public static string ApplyToAllText => $"Apply to all {ModeName} streams";

    public static string ApplyToAllTip =>
        $"Copy these settings to every other selected stream currently set to {ModeName} mode.";

    /// <summary>The Average Period list, the Frame Sync Lock dialog's.</summary>
    public static IReadOnlyList<string> Periods => StreamSetupViewModel.Periods;

    /// <summary>What a data rate of 0 means for this stream, as in the Frame Sync Lock dialog.</summary>
    public string DataRateHint => _start.TmatsDataRateMbps > 0
        ? "0 = TMATS (" + _start.TmatsDataRateMbps.ToString("F3", CultureInfo.InvariantCulture) + " Mbps)"
        : "0 = TMATS";

    /// <summary>The channel's packets are DQE packets (PCM Format 2): each gives its payload size, so the field is not
    /// used and cannot be changed.</summary>
    public bool PayloadSizeFromPackets => _start.HoldsDqePackets;

    public bool CanEditPayloadSize => !PayloadSizeFromPackets;

    /// <summary>Under Payload Size: its range, or where the size comes from instead.</summary>
    public string PayloadSizeHint => PayloadSizeFromPackets
        ? "Set by each DQE packet"
        : string.Create(CultureInfo.InvariantCulture, $"{DqeDefaults.MinPayloadBits}–{DqeDefaults.MaxPayloadBits}, " +
                                                      $"steps of {DqeDefaults.PayloadStepBits}");

    public string SyncWord { get => _syncWord; set => Set(ref _syncWord, value ?? string.Empty); }

    public string PayloadBitsText
    {
        get => _payloadBitsText;
        set => Set(ref _payloadBitsText, value ?? string.Empty);
    }

    public string DataRateText { get => _dataRateText; set => Set(ref _dataRateText, value ?? string.Empty); }

    public int? PayloadBits => NumberText.ParseInteger(_payloadBitsText);

    public double? DataRateMbps => NumberText.ParseNumber(_dataRateText);

    public int PeriodIndex { get => _periodIndex; set => Set(ref _periodIndex, value); }

    public bool Inverted { get => _inverted; set => Set(ref _inverted, value); }

    public bool ApplyToAll { get; set => SetProperty(ref field, value); }

    /// <summary>What stops OK, in the order <see cref="StreamRules.Problems"/> gives it.</summary>
    public IReadOnlyList<string> Problems { get; private set => SetProperty(ref field, value); } =
        Array.Empty<string>();

    public string ProblemText => string.Join(Environment.NewLine, Problems);

    public bool CanAccept => Problems.Count == 0;

    public IRelayCommand OkCommand { get; }

    /// <summary>The row as the dialog holds it: the DQE settings and the three it shares with Frame Sync Lock, every
    /// other setting as it opened. A field left empty or not a number keeps the value it opened with;
    /// <see cref="Problems"/> has already said so.</summary>
    public StreamSetup ToSetup() => _start with
    {
        DqeSyncWord = SyncWord,
        DqePayloadBits = PayloadBits ?? _start.DqePayloadBits,
        DataRateMbps = DataRateMbps ?? _start.DataRateMbps,
        SamplePeriod = (SamplePeriod)PeriodIndex,
        Inverted = Inverted,
    };

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) Recheck();
    }

    private void Recheck()
    {
        var problems = new List<string>();
        StreamSetupViewModel.CheckInteger(problems, _payloadBitsText, "Payload Size");
        StreamSetupViewModel.CheckNumber(problems, _dataRateText, "Data Rate");
        problems.AddRange(StreamRules.Problems(ToSetup()));
        Problems = problems;
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(CanAccept));
        OkCommand.NotifyCanExecuteChanged();
    }

    private void Ok() => AcceptIf(CanAccept);
}
