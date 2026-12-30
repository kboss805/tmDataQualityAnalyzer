using System.Collections.Generic;
using System.Globalization;
using TmDq.App.Models.Streams;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// A DQM/DQE stream's setup dialog (version 4.0): only what that analysis needs. The DQE sync word and the payload
/// size are entered (nothing is detected), starting from the standard's FAC4 and 4096 bits; the rest is
/// <see cref="SetupDialogViewModel"/>'s. No Derandomize: the DQE header is never randomized.
/// </summary>
public sealed class DqeSetupViewModel : SetupDialogViewModel
{
    private string _syncWord;
    private string _payloadBitsText;

    /// <param name="edited">What the dialog opens with: <see cref="StreamRules.ForEditing"/> of the row.</param>
    public DqeSetupViewModel(StreamSetup edited) : base(edited)
    {
        _syncWord = edited.DqeSyncWord;
        _payloadBitsText = NumberText.FormatInteger(edited.DqePayloadBits);
        Recheck();
    }

    /// <summary>Under Sync Word: how it is written.</summary>
    public static string SyncWordHint => string.Create(CultureInfo.InvariantCulture,
        $"{DqeDefaults.SyncHexDigits} hex digits");

    /// <summary>Under Payload Size: its range.</summary>
    public static string PayloadSizeHint => string.Create(CultureInfo.InvariantCulture,
        $"{DqeDefaults.MinPayloadBits}–{DqeDefaults.MaxPayloadBits}, steps of {DqeDefaults.PayloadStepBits}");

    public string SyncWord { get => _syncWord; set => Set(ref _syncWord, value ?? string.Empty); }

    public string PayloadBitsText
    {
        get => _payloadBitsText;
        set => Set(ref _payloadBitsText, value ?? string.Empty);
    }

    public int? PayloadBits => NumberText.ParseInteger(_payloadBitsText);

    protected override StreamSetup WithOwnSettings(StreamSetup setup) => setup with
    {
        DqeSyncWord = SyncWord,
        DqePayloadBits = PayloadBits ?? Start.DqePayloadBits,
    };

    protected override void CheckFields(List<string> problems)
    {
        CheckInteger(problems, _payloadBitsText, "Payload Size");
        base.CheckFields(problems);
    }
}
