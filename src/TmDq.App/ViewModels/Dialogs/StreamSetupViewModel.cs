using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Export;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Models.Streams;
using TmDq.App.Services;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// One stream's setup dialog (US1.0, US2.0, US2.1, US2.2): the Frame Sync Lock Rate dialog, or the Receiver SNR one,
/// which adds the receiver settings (Bit Error Rate and DQM/DQE have their own). What every setup dialog has is
/// <see cref="SetupDialogViewModel"/>'s; this one adds the frame sync, Load and Save, and Apply Calibration. A value
/// v2.x's validators would have refused, or a file would have slipped past them, is named as a problem instead.
/// </summary>
public sealed class StreamSetupViewModel : SetupDialogViewModel
{
    public static readonly IReadOnlyList<string> Polarities = new[] { "Positive", "Negative" };
    public static readonly IReadOnlyList<string> Slopes = new[] { "±10 V", "±5 V", "0–10 V", "0–5 V" };

    private readonly ISettingsFilePicker? _files;
    private readonly string? _appRoot;
    private readonly DialogFolders _folders;
    private string _receiverParamsToml;

    private string _syncPattern;
    private string _syncMask;
    private string _bitsPerFrameText;
    private bool _randomized;
    private int _polarityIndex;
    private int _slopeIndex;
    private string _scaleText;
    private string _numReceiversText;
    private string _receiverChannelsText;

    private readonly int _timeChannelId;
    private readonly bool _swapBytes;
    private readonly IStreamDialogs? _dialogs;
    private readonly ICalibrationFilePicker? _calibrationFiles;
    private IReadOnlyList<CalibrationProfile> _calibration;
    private string _calCh10Path, _stepTomlPath;
    private double _clipStartSec, _clipEndSec;

    /// <param name="edited">What the dialog opens with: <see cref="StreamRules.ForEditing"/> of the row.</param>
    /// <param name="folders">Where Load, Save and Extract Calibration's dialogs start, and where they are remembered;
    /// null keeps them for this dialog alone.</param>
    /// <param name="timeChannelId">The time channel chosen in Configure Streams, which a calibration is extracted with;
    /// -1 when the recording has none.</param>
    /// <param name="swapBytes">The recording's byte order (Legacy Chapter 10 off), which a calibration is read
    /// with.</param>
    /// <param name="dialogs">Shows Extract Calibration and its report; null leaves Apply Calibration
    /// unavailable.</param>
    public StreamSetupViewModel(StreamSetup edited, ISettingsFilePicker? files, string? appRoot, DialogFolders? folders,
                                int timeChannelId = -1, bool swapBytes = true, IStreamDialogs? dialogs = null,
                                ICalibrationFilePicker? calibrationFiles = null)
        : base(edited)
    {
        _files = files;
        _appRoot = appRoot;
        _folders = folders ?? new DialogFolders();
        _timeChannelId = timeChannelId;
        _swapBytes = swapBytes;
        _dialogs = dialogs;
        _calibrationFiles = calibrationFiles;
        _calibration = edited.Calibration;
        _calCh10Path = edited.CalCh10Path;
        _stepTomlPath = edited.StepTomlPath;
        _clipStartSec = edited.ClipStartSec;
        _clipEndSec = edited.ClipEndSec;
        ApplyCalCommand = new AsyncRelayCommand(ApplyCalAsync, () => CanApplyCal);
        _receiverParamsToml = edited.ReceiverParamsToml;
        _syncPattern = edited.SyncPattern;
        _syncMask = edited.SyncMask;
        _bitsPerFrameText = NumberText.FormatInteger(edited.BitsInMinorFrame);
        _randomized = edited.Randomized;
        _polarityIndex = edited.PolarityIndex;
        _slopeIndex = edited.SlopeIndex;
        _scaleText = NumberText.FormatNumber(edited.ScaleDdBPerV);
        _numReceiversText = NumberText.FormatInteger(edited.NumReceivers);
        _receiverChannelsText = NumberText.FormatInteger(edited.ReceiverChannels);

        LoadFrameSyncCommand = new AsyncRelayCommand(LoadFrameSyncAsync, () => _files is not null);
        SaveFrameSyncCommand = new AsyncRelayCommand(SaveFrameSyncAsync, () => _files is not null);
        LoadReceiverParamsCommand = new AsyncRelayCommand(LoadReceiverParamsAsync, () => _files is not null);
        SaveReceiverParamsCommand = new AsyncRelayCommand(SaveReceiverParamsAsync, () => _files is not null);
        Recheck();
    }

    public bool IsReceiverSnr => Start.Mode == StreamMode.ReceiverChannelInfo;

    public string SyncPlaceholder => IsReceiverSnr ? "e.g. FE6B2840" : "e.g. A345CA5C";

    public string SyncPattern { get => _syncPattern; set => Set(ref _syncPattern, value); }

    public string SyncMask { get => _syncMask; set => Set(ref _syncMask, value); }

    // The number fields (Data Rate is the base's) are plain text boxes (no up/down arrows): what is typed is what the
    // dialog holds, and a value that is not an integer (Bits Per Frame, Num Rcvrs, Num Channels) or not a number
    // (Data Rate, Scale) is a problem that holds OK, as an out-of-range one is. The parsed value is null until the
    // text is one.

    public string BitsPerFrameText
    {
        get => _bitsPerFrameText;
        set => Set(ref _bitsPerFrameText, value ?? string.Empty);
    }

    public string ScaleText { get => _scaleText; set => Set(ref _scaleText, value ?? string.Empty); }

    public string NumReceiversText
    {
        get => _numReceiversText;
        set => Set(ref _numReceiversText, value ?? string.Empty);
    }

    public string ReceiverChannelsText
    {
        get => _receiverChannelsText;
        set => Set(ref _receiverChannelsText, value ?? string.Empty);
    }

    public int? BitsInMinorFrame => NumberText.ParseInteger(_bitsPerFrameText);

    public double? ScaleDdBPerV => NumberText.ParseNumber(_scaleText);

    public int? NumReceivers => NumberText.ParseInteger(_numReceiversText);

    public int? ReceiverChannels => NumberText.ParseInteger(_receiverChannelsText);

    public bool Randomized { get => _randomized; set => Set(ref _randomized, value); }

    public int PolarityIndex { get => _polarityIndex; set => Set(ref _polarityIndex, value); }

    public int SlopeIndex { get => _slopeIndex; set => Set(ref _slopeIndex, value); }

    /// <summary>The receiver-parameters file the word map comes from, as a file name; empty for the shipped
    /// default.</summary>
    public string ReceiverParamsName =>
        _receiverParamsToml.Length == 0 ? "(default word map)" : Path.GetFileName(_receiverParamsToml);

    /// <summary>What the last Load or Save did, or why it failed; empty before either.</summary>
    public string FileMessage { get; private set => SetProperty(ref field, value); } = string.Empty;

    /// <summary>Where Load, Save and Extract Calibration's dialogs start, each its own.</summary>
    public DialogFolders Folders => _folders;

    public IAsyncRelayCommand LoadFrameSyncCommand { get; }

    public IAsyncRelayCommand SaveFrameSyncCommand { get; }

    public IAsyncRelayCommand LoadReceiverParamsCommand { get; }

    public IAsyncRelayCommand SaveReceiverParamsCommand { get; }

    // ---- non-linear step calibration (plan step 4.6, US5.3) ---------------------------------------------------------

    public const string ApplyCalTipText =
        "Build a non-linear calibration profile from a calibration Chapter 10 file and a step-config TOML. Uses the " +
        "word map, frame sync, and polarity above plus the time channel from the main dialog. Runtime-only; the " +
        "profile itself is not saved to disk.";

    /// <summary>Apply Calibration opens Extract Calibration: for a Receiver SNR stream whose settings have no problem,
    /// in a recording with a time channel.</summary>
    public bool CanApplyCal => _dialogs is not null && IsReceiverSnr && _timeChannelId >= 0 && CanAccept;

    /// <summary>What Apply Calibration does, or why it is not available.</summary>
    public string ApplyCalTip =>
        !IsReceiverSnr || _dialogs is null ? ApplyCalTipText
        : _timeChannelId < 0 ? "Select a Time Channel in the Configure Streams dialog before extracting calibration."
        : !CanAccept ? "Correct the settings above before extracting calibration."
        : ApplyCalTipText;

    public IAsyncRelayCommand ApplyCalCommand { get; }

    /// <summary>The profiles Apply Calibration gave, carried to the row on OK.</summary>
    public IReadOnlyList<CalibrationProfile> Calibration => _calibration;

    public int CalibratedChannels => _calibration.Count(p => p.Valid);

    /// <summary>Beside Apply Calibration, in v2.14.2's words.</summary>
    public string CalibrationText => CalibratedChannels == 0
        ? "(none — using linear calibration)"
        : string.Create(CultureInfo.InvariantCulture, $"{CalibratedChannels} channel(s) calibrated (non-linear)");

    public bool IsCalibrated => CalibratedChannels > 0;

    /// <summary>Extract Calibration with the settings as they stand, the time channel and the byte order; on OK, its
    /// profiles and references are the dialog's, and its report is shown, as v2.x showed it.</summary>
    private async Task ApplyCalAsync()
    {
        if (!CanApplyCal) return;
        StreamSetup s = ToSetup();
        var calibrationBase = new CalibrationBase(_timeChannelId, s.PcmChannelId,
                                                  StreamRules.HexForCore(s.SyncPattern),
                                                  StreamRules.HexForCore(s.SyncMask), s.BitsInMinorFrame,
                                                  s.Randomized, s.Inverted, s.DataRateMbps, _swapBytes,
                                                  s.ReceiverParamsToml, s.NumReceivers, s.ReceiverChannels);
        var extract = new ExtractCalibrationViewModel(calibrationBase, _appRoot, _stepTomlPath, _calibrationFiles,
                                                      _folders);
        await _dialogs!.ExtractCalibrationAsync(extract);
        if (!extract.Accepted) return;

        _calibration = extract.Profiles;
        _calCh10Path = extract.CalPath;
        _stepTomlPath = extract.StepPath;
        _clipStartSec = extract.ClipStartSec;
        _clipEndSec = extract.ClipEndSec;
        OnPropertyChanged(nameof(Calibration));
        OnPropertyChanged(nameof(CalibratedChannels));
        OnPropertyChanged(nameof(CalibrationText));
        OnPropertyChanged(nameof(IsCalibrated));
        await _dialogs.ShowReportAsync("Calibration Extracted", extract.Report.Length > 0
            ? extract.Report
            : string.Create(CultureInfo.InvariantCulture,
                            $"Applied non-linear calibration to {_calibration.Count} channel(s)."));
    }

    protected override StreamSetup WithOwnSettings(StreamSetup setup) => setup with
    {
        SyncPattern = SyncPattern ?? string.Empty,
        SyncMask = SyncMask ?? string.Empty,
        BitsInMinorFrame = BitsInMinorFrame ?? Start.BitsInMinorFrame,
        Randomized = Randomized,
        PolarityIndex = PolarityIndex,
        SlopeIndex = SlopeIndex,
        ScaleDdBPerV = ScaleDdBPerV ?? Start.ScaleDdBPerV,
        NumReceivers = NumReceivers ?? Start.NumReceivers,
        ReceiverChannels = ReceiverChannels ?? Start.ReceiverChannels,
        ReceiverParamsToml = _receiverParamsToml,
        Calibration = _calibration,
        CalCh10Path = _calCh10Path,
        StepTomlPath = _stepTomlPath,
        ClipStartSec = _clipStartSec,
        ClipEndSec = _clipEndSec,
    };

    protected override void CheckFields(List<string> problems)
    {
        CheckInteger(problems, _bitsPerFrameText, "Bits Per Frame");
        base.CheckFields(problems);
        if (!IsReceiverSnr) return;
        CheckNumber(problems, _scaleText, "Scale (dB/V)");
        CheckInteger(problems, _numReceiversText, "Num Rcvrs");
        CheckInteger(problems, _receiverChannelsText, "Num Channels");
    }

    /// <summary>Apply Calibration waits for settings with no problem.</summary>
    protected override void OnRechecked()
    {
        OnPropertyChanged(nameof(CanApplyCal));
        OnPropertyChanged(nameof(ApplyCalTip));
        ApplyCalCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Puts a row's fields back on the dialog (after a Load).</summary>
    private void Show(StreamSetup s)
    {
        SyncPattern = s.SyncPattern;
        SyncMask = s.SyncMask;
        BitsPerFrameText = NumberText.FormatInteger(s.BitsInMinorFrame);
        Randomized = s.Randomized;
        Inverted = s.Inverted;
        PolarityIndex = s.PolarityIndex;
        SlopeIndex = s.SlopeIndex;
        ScaleText = NumberText.FormatNumber(s.ScaleDdBPerV);
        NumReceiversText = NumberText.FormatInteger(s.NumReceivers);
        ReceiverChannelsText = NumberText.FormatInteger(s.ReceiverChannels);
        _receiverParamsToml = s.ReceiverParamsToml;
        OnPropertyChanged(nameof(ReceiverParamsName));
        Recheck();
    }

    private Task LoadFrameSyncAsync() =>
        LoadAsync("Load Frame Sync Parameters", StreamFiles.FrameSyncFolder, FileDialog.FrameSyncFile,
                  StreamFiles.LoadFrameSync);

    private Task SaveFrameSyncAsync() =>
        SaveAsync("Save Frame Sync Parameters", FileDialog.FrameSyncFile, StreamFiles.SaveFrameSync);

    private Task LoadReceiverParamsAsync() =>
        LoadAsync("Load Receiver Parameters", StreamFiles.ReceiverParamsFolder, FileDialog.ReceiverParamsFile,
                  StreamFiles.LoadReceiverParams);

    private Task SaveReceiverParamsAsync() =>
        SaveAsync("Save Receiver Parameters", FileDialog.ReceiverParamsFile, StreamFiles.SaveReceiverParams);

    /// <summary>The two Load buttons' shared body: ask for a file (opening where that kind was last loaded or saved,
    /// else in the shipped settings subfolder), put what it holds on the dialog, and say so; or, when it set nothing
    /// the dialog did not already hold (a file that is empty or of other settings, or one that says what is shown),
    /// say that instead. A file that cannot be read (gone, or held by another program) is said so with the reason and
    /// changes nothing: the core's readers take one for a file that says nothing, which unchecked Invert Data and made
    /// the file the row's word map under "Loaded". The file's folder is remembered once it was read.</summary>
    private async Task LoadAsync(string title, string folder, FileDialog dialog,
                                 Func<StreamSetup, string, StreamSetup> load)
    {
        string? path = await _files!.OpenAsync(title,
                                               StreamFiles.LoadFolder(_appRoot, folder, _folders.FolderFor(dialog)));
        if (path is null) return;
        // Off the UI thread: a share that cannot be reached would hold the window.
        if (await Task.Run(() => FileRead.UnreadableBecause(path)) is { } why)
        {
            FileMessage = "Could not load " + Path.GetFileName(path) + ": " + why;
            return;
        }
        StreamSetup shown = ToSetup(), loaded = load(shown, path);
        _folders.RememberFolderOf(dialog, path);
        Show(loaded);
        FileMessage = loaded == shown
            ? "Nothing changed: " + Path.GetFileName(path) + " holds no setting that differs from these."
            : "Loaded " + Path.GetFileName(path) + ".";
    }

    /// <summary>The two Save buttons' shared body: ask where (where that kind was last loaded or saved), write the
    /// dialog's fields there, and say what was written, or why it could not be. The folder is remembered once the file
    /// was written.</summary>
    private async Task SaveAsync(string title, FileDialog dialog, Func<StreamSetup, string, string> save)
    {
        string? path = await _files!.SaveAsync(title, _folders.FolderFor(dialog));
        if (path is null) return;
        try
        {
            string written = save(ToSetup(), path);
            _folders.RememberFolderOf(dialog, written);
            FileMessage = "Saved " + Path.GetFileName(written) + ".";
        }
        catch (TmdqException e)
        {
            FileMessage = "Could not save: " + e.Message;
        }
    }
}
