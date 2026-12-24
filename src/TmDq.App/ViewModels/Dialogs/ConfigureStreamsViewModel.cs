using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Settings;
using TmDq.App.Models.Streams;
using TmDq.App.Services;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// The Configure Streams dialog (US1.0): a row per PCM channel, the time channel and Legacy Chapter 10 for the whole
/// recording, and Process. Every rule is <see cref="StreamRules"/>'s; this holds the rows and opens a row's setup
/// dialog through <see cref="IStreamDialogs"/>.
/// </summary>
public sealed class ConfigureStreamsViewModel : DialogViewModel
{
    private readonly IStreamDialogs? _dialogs;
    private readonly ISettingsFilePicker? _files;
    private readonly string? _appRoot;
    private readonly IReadOnlyList<ChannelInfo> _timeChannels;
    private int _timeChannelIndex;
    private readonly DialogFolders _folders;
    private readonly ICalibrationFilePicker? _calibrationFiles;

    /// <param name="calibrationFiles">Extract Calibration's file dialogs (plan step 4.6).</param>
    /// <param name="folders">Where each setup dialog's Load, Save and Extract Calibration start, and where they are
    /// remembered (the preferences, so between sessions too); null keeps them for this dialog alone.</param>
    public ConfigureStreamsViewModel(string recording, Ch10File file, IStreamDialogs? dialogs,
                                     ISettingsFilePicker? files, string? appRoot,
                                     ICalibrationFilePicker? calibrationFiles = null, DialogFolders? folders = null)
    {
        Recording = recording;
        _dialogs = dialogs;
        _files = files;
        _appRoot = appRoot;
        _calibrationFiles = calibrationFiles;
        _folders = folders ?? new DialogFolders();
        _timeChannels = file.TimeChannels;
        TimeChannelItems = _timeChannels.Select(StreamRules.ChannelText).ToList();
        _timeChannelIndex = StreamRules.DefaultTimeIndex(file);
        Rows = new ObservableCollection<StreamRowViewModel>(
            file.PcmChannels.Select(c => new StreamRowViewModel(this, StreamDefaults.NewStream(c))));
        ProcessCommand = new RelayCommand(Process, () => CanProcess);
    }

    public string Recording { get; }

    public const string Title = "Configure Streams";

    public ObservableCollection<StreamRowViewModel> Rows { get; }

    /// <summary>"&lt;id&gt; - &lt;name&gt;" for each time channel, as v2.x listed them.</summary>
    public IReadOnlyList<string> TimeChannelItems { get; }

    public bool HasTimeChannels => _timeChannels.Count > 0;

    public int TimeChannelIndex { get => _timeChannelIndex; set => SetProperty(ref _timeChannelIndex, value); }

    /// <summary>The selected time channel's id, or -1 when the recording has none.</summary>
    public int TimeChannelId => HasTimeChannels && TimeChannelIndex >= 0 && TimeChannelIndex < _timeChannels.Count
        ? _timeChannels[TimeChannelIndex].Id
        : -1;

    /// <summary>The recording's words are not byte-swapped (older equipment). File-wide, like the time
    /// channel.</summary>
    public bool LegacyChapter10 { get; set => SetProperty(ref field, value); }

    /// <summary>The "All" box: setting it sets every row's Process. Rows changed one at a time do not change it, as in
    /// v2.x.</summary>
    public bool All
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;
            IReadOnlyList<StreamSetup> set = StreamRules.SetAll(Setups, value);
            for (int i = 0; i < Rows.Count; i++) Rows[i].Setup = set[i];
        }
    }

    public bool CanProcess => StreamRules.CanProcess(Setups);

    /// <summary>Why Process is not available, as the dialog says it; empty when it is.</summary>
    public string WhyNotProcess => StreamRules.WhyNotProcess(Setups) ?? string.Empty;

    /// <summary>Where each setup dialog's Load, Save and Extract Calibration start, each its own.</summary>
    public DialogFolders Folders => _folders;

    public IRelayCommand ProcessCommand { get; }

    public IReadOnlyList<StreamSetup> Setups => Rows.Select(r => r.Setup).ToList();

    /// <summary>The run Process starts.</summary>
    public RunRequest ToRunRequest() =>
        StreamRules.ToRunRequest(Recording, TimeChannelId, Setups, LegacyChapter10, _appRoot);

    /// <summary>Opens <paramref name="row"/>'s setup dialog in its current mode (Bit Error Rate's or DQM/DQE's own, or
    /// the Frame Sync Lock Rate and Receiver SNR one), and keeps what OK gives it (and, with Apply to all, copies it to
    /// every other checked row in the same mode).</summary>
    public async Task ConfigureAsync(StreamRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || !row.Setup.Process || _dialogs is null) return;
        StreamSetup edited = StreamRules.ForEditing(row.Setup, _appRoot);
        SetupDialogViewModel setup;
        switch (row.Setup.Mode)
        {
            case StreamMode.BitErrorRate:
                var ber = new BerSetupViewModel(edited);
                await _dialogs.EditBerStreamAsync(ber);
                setup = ber;
                break;
            case StreamMode.DqmDqe:
                var dqe = new DqeSetupViewModel(edited);
                await _dialogs.EditDqeStreamAsync(dqe);
                setup = dqe;
                break;
            default:
                // A calibration is extracted with the time channel selected here and the recording's byte order, as
                // the run will read the data it calibrates (v2.x used the recording's first time channel whatever was
                // chosen).
                var frameSync = new StreamSetupViewModel(edited, _files, _appRoot, _folders, TimeChannelId,
                                                         !LegacyChapter10, _dialogs, _calibrationFiles);
                await _dialogs.EditStreamAsync(frameSync);
                setup = frameSync;
                break;
        }
        if (setup.Accepted) Keep(row, index, setup.ToSetup(), setup.ApplyToAll);
    }

    /// <summary>What an accepted setup dialog leaves: the row, and with Apply to all the others in its mode.</summary>
    private void Keep(StreamRowViewModel row, int index, StreamSetup edited, bool applyToAll)
    {
        row.Setup = StreamRules.Accept(row.Setup, edited);
        if (!applyToAll) return;
        IReadOnlyList<StreamSetup> applied = StreamRules.ApplyToAll(Setups, index);
        for (int i = 0; i < Rows.Count; i++) Rows[i].Setup = applied[i];
    }

    internal void RowChanged()
    {
        OnPropertyChanged(nameof(CanProcess));
        OnPropertyChanged(nameof(WhyNotProcess));
        ProcessCommand.NotifyCanExecuteChanged();
    }

    private void Process() => AcceptIf(CanProcess);
}

/// <summary>One row of Configure Streams.</summary>
public sealed class StreamRowViewModel : ObservableObject
{
    /// <summary>Each mode's name, in the Mode list and in the stream's own dialog.</summary>
    public static string NameOf(StreamMode mode) => mode switch
    {
        StreamMode.FrameSyncLock => "Frame Sync Lock Rate",
        StreamMode.BitErrorRate => "Bit Error Rate",
        StreamMode.DqmDqe => "DQM/DQE",
        _ => "Receiver SNR",
    };

    /// <summary>The modes, in the Mode list's order (version 4.0's: Frame Sync Lock Rate, Bit Error Rate, DQM/DQE,
    /// Receiver SNR; v2.x listed Receiver SNR first).</summary>
    private static readonly StreamMode[] ModeOrder =
        { StreamMode.FrameSyncLock, StreamMode.BitErrorRate, StreamMode.DqmDqe, StreamMode.ReceiverChannelInfo };

    /// <summary>The Mode list, in <see cref="ModeIndex"/>'s order.</summary>
    public static readonly IReadOnlyList<string> Modes = ModeOrder.Select(NameOf).ToList();

    private readonly ConfigureStreamsViewModel _owner;
    private StreamSetup _setup;

    public StreamRowViewModel(ConfigureStreamsViewModel owner, StreamSetup setup)
    {
        _owner = owner;
        _setup = setup;
        ConfigureCommand = new AsyncRelayCommand(() => _owner.ConfigureAsync(this), () => CanConfigure);
    }

    public StreamSetup Setup
    {
        get => _setup;
        set
        {
            if (ReferenceEquals(_setup, value)) return;
            _setup = value;
            OnPropertyChanged(string.Empty);   // every derived property
            ConfigureCommand.NotifyCanExecuteChanged();
            _owner.RowChanged();
        }
    }

    public string Label => Setup.Label;

    public bool Process { get => Setup.Process; set => Setup = Setup with { Process = value }; }

    /// <summary>The Mode list's index: 0 Frame Sync Lock Rate, 1 Bit Error Rate, 2 DQM/DQE, 3 Receiver SNR. An index
    /// outside the list (the combo box's -1 while it is rebuilt) changes nothing.</summary>
    public int ModeIndex
    {
        get => Array.IndexOf(ModeOrder, Setup.Mode);
        set
        {
            if (value >= 0 && value < ModeOrder.Length) Setup = StreamRules.WithMode(Setup, ModeOrder[value]);
        }
    }

    /// <summary>The gear is available only on a checked row, as in v2.x.</summary>
    public bool CanConfigure => Setup.Process;

    public Readiness Readiness => StreamRules.ReadinessOf(Setup);

    public bool IsReady => Readiness == Readiness.Ready;

    public string ReadyGlyph => IsReady ? Glyphs.Ok : Glyphs.Fail;

    public string ReadyTip => StreamRules.ReadinessTip(Readiness);

    public IAsyncRelayCommand ConfigureCommand { get; }
}
