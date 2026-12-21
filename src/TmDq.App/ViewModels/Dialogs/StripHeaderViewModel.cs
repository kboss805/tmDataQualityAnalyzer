using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Streams;
using TmDq.App.Services;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// One PCM channel in Strip DQM/DQE Header (version 4.0, US11.1): checked to strip it, with the DQE sync word and
/// payload size its headers are found by. A channel of DQE packets (PCM Format 2) starts checked and is cut where its
/// packets put the headers, so its sync word is the standard's and its payload size the packets' (editable only when
/// none was found early in the recording).
/// </summary>
public sealed class StripChannelRow : ObservableObject
{
    private bool _checked;
    private string _syncWord;
    private string _payloadBitsText;

    /// <param name="channel">The channel, as the recording's TMATS gives it.</param>
    /// <param name="packetPayloadBits">A Format 2 channel's payload size from its first DQE packet; 0 for none (and
    /// for a Format 1 channel).</param>
    public StripChannelRow(ChannelInfo channel, int packetPayloadBits = 0)
    {
        ArgumentNullException.ThrowIfNull(channel);
        Channel = channel;
        PacketPayloadBits = channel.HoldsDqePackets ? packetPayloadBits : 0;
        _checked = channel.HoldsDqePackets;
        _syncWord = DqeDefaults.SyncWord;
        _payloadBitsText =
            NumberText.FormatInteger(PacketPayloadBits > 0 ? PacketPayloadBits : DqeDefaults.PayloadBits);
    }

    public ChannelInfo Channel { get; }

    /// <summary>A Format 2 channel's payload size from its packets; 0 when none was found, or on Format 1.</summary>
    public int PacketPayloadBits { get; }

    public bool HoldsDqePackets => Channel.HoldsDqePackets;

    /// <summary>"Channel 3: name", with "(DQE packets)" after a Format 2 channel.</summary>
    public string Label => string.Create(CultureInfo.InvariantCulture,
        $"Channel {Channel.Id}: {Channel.Name}{(HoldsDqePackets ? " (DQE packets)" : "")}");

    /// <summary>The sync word box's name for a screen reader: which row it is in.</summary>
    public string SyncWordName => "Sync Word of " + Label;

    /// <summary>The payload size box's name for a screen reader.</summary>
    public string PayloadSizeName => "Payload Size of " + Label;

    public const string SyncWordTip =
        "Hex sync word of each DQE header, 16 bits (the standard's is FAC4). DQE packets put their headers where " +
        "they are cut.";

    public const string PayloadSizeTip =
        "Data bits between two DQE headers, 1024 to 16384 in steps of 32 (the standard's default is 4096). DQE " +
        "packets give their own.";

    /// <summary>Raised when what the row asks for changes (checked, a field typed), for the dialog to check it.
    /// </summary>
    public event EventHandler? Changed;

    public bool IsChecked
    {
        get => _checked;
        set => Set(ref _checked, value);
    }

    /// <summary>The sync word is typed on Format 1; on Format 2 the headers are where the packets put them.</summary>
    public bool CanEditSyncWord => !HoldsDqePackets;

    /// <summary>The payload size is typed unless the packets gave it.</summary>
    public bool CanEditPayloadSize => PacketPayloadBits == 0;

    public string SyncWord
    {
        get => _syncWord;
        set => Set(ref _syncWord, value ?? string.Empty);
    }

    public string PayloadBitsText
    {
        get => _payloadBitsText;
        set => Set(ref _payloadBitsText, value ?? string.Empty);
    }

    /// <summary>The payload size typed, or null when it is not a whole number.</summary>
    public int? PayloadBits => NumberText.ParseInteger(_payloadBitsText);

    /// <summary>Why this row, checked, cannot be stripped as it stands; empty when it can (or is unchecked).</summary>
    public IReadOnlyList<string> Problems()
    {
        if (!IsChecked) return Array.Empty<string>();
        var problems = new List<string>();
        string channel = string.Create(CultureInfo.InvariantCulture, $"Channel {Channel.Id}: ");
        if (CanEditSyncWord && !StreamRules.IsDqeSyncWord(SyncWord))
        {
            problems.Add(channel + string.Create(CultureInfo.InvariantCulture,
                $"the DQE sync word must be {DqeDefaults.SyncHexDigits} hexadecimal digits (16 bits)."));
        }
        if (CanEditPayloadSize && (PayloadBits is not { } bits || !StreamRules.IsDqePayloadBits(bits)))
        {
            problems.Add(channel + string.Create(CultureInfo.InvariantCulture,
                $"Payload Size must be from {DqeDefaults.MinPayloadBits} to {DqeDefaults.MaxPayloadBits} bits, " +
                $"in steps of {DqeDefaults.PayloadStepBits}."));
        }
        return problems;
    }

    /// <summary>What the strip is asked for this row: the payload size the TMATS rate is scaled by (the packets' on
    /// Format 2) and the sync word (the standard's, for the core's count, on Format 2).</summary>
    public StripChannel ToRequest() => new(
        Channel.Id, CanEditSyncWord ? SyncWord.Trim() : DqeDefaults.SyncWord, PayloadBits ?? DqeDefaults.PayloadBits);

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// File &gt; Strip DQM/DQE Header... (version 4.0, US11.1): the recording's PCM channels with a checkbox each (those of
/// DQE packets checked), each with its sync word and payload size, and the file to write, by default the recording's
/// name with <c>_stripped</c> added, beside it. Strip waits for a channel checked, every checked row readable, and an
/// output that is a full path other than the recording.
/// </summary>
public sealed class StripHeaderViewModel : DialogViewModel
{
    public const string Title = "Strip DQM/DQE Header";

    /// <summary>What the dialog says above the list.</summary>
    public const string Explanation =
        "Writes a new Chapter 10 file with the 48-bit DQE headers cut out of each checked channel, every packet " +
        "keeping its time tag. Unchecked channels are copied as they are.";

    private readonly IStripDialogs? _dialogs;
    private string _outputPath;

    public StripHeaderViewModel(string recording, IReadOnlyList<StripChannelRow> rows, IStripDialogs? dialogs = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(rows);
        Recording = recording;
        Rows = rows;
        _dialogs = dialogs;
        _outputPath = DefaultOutput(recording);
        foreach (StripChannelRow row in rows) row.Changed += (_, _) => Check();
        BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => _dialogs is not null);
        StripCommand = new RelayCommand(Strip, () => CanStrip);
        Problems = FindProblems();
    }

    /// <summary>The recording to strip.</summary>
    public string Recording { get; }

    public string RecordingName => Path.GetFileName(Recording);

    public IReadOnlyList<StripChannelRow> Rows { get; }

    /// <summary>The file to write.</summary>
    public string OutputPath
    {
        get => _outputPath;
        set
        {
            if (SetProperty(ref _outputPath, value ?? string.Empty)) Check();
        }
    }

    /// <summary>Said under the output when the file is there already: it will be replaced.</summary>
    public bool OutputExists => File.Exists(OutputPath.Trim());

    /// <summary>What stops Strip, in the order the dialog shows it.</summary>
    public IReadOnlyList<string> Problems { get; private set => SetProperty(ref field, value); }

    public string ProblemText => string.Join(Environment.NewLine, Problems);

    public bool CanStrip => Problems.Count == 0;

    public IAsyncRelayCommand BrowseCommand { get; }

    public IRelayCommand StripCommand { get; }

    /// <summary>The offer once the file is written.</summary>
    public static string OfferText(string path) => "Wrote " + path + ". Open it for analysis?";

    /// <summary>The recording's name with <c>_stripped</c> before its extension, beside it.</summary>
    public static string DefaultOutput(string recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        string folder = Path.GetDirectoryName(recording) ?? string.Empty;
        return Path.Combine(folder, Path.GetFileNameWithoutExtension(recording) + "_stripped" +
                                    Path.GetExtension(recording));
    }

    /// <summary>The strip the dialog asks for: the checked channels, in the list's order.</summary>
    public StripRequest ToRequest() => new(
        Recording, Path.GetFullPath(OutputPath.Trim()),
        Rows.Where(r => r.IsChecked).Select(r => r.ToRequest()).ToList());

    private List<string> FindProblems()
    {
        var problems = new List<string>();
        if (!Rows.Any(r => r.IsChecked)) problems.Add("Check a channel to strip.");
        foreach (StripChannelRow row in Rows) problems.AddRange(row.Problems());
        string output = OutputPath.Trim();
        if (!Path.IsPathFullyQualified(output))
        {
            problems.Add("The output must be a full path to a file (a drive or share, a folder and a name).");
        }
        else if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(Recording),
                               StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("The output cannot be the recording it is made from.");
        }
        return problems;
    }

    private void Check()
    {
        Problems = FindProblems();
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(CanStrip));
        OnPropertyChanged(nameof(OutputExists));
        StripCommand.NotifyCanExecuteChanged();
    }

    private async Task BrowseAsync()
    {
        string output = OutputPath.Trim();
        string? folder = Path.IsPathFullyQualified(output) ? Path.GetDirectoryName(output) : null;
        string name = Path.GetFileName(output);
        string? chosen = await _dialogs!.SaveStrippedAsAsync(
            folder ?? Path.GetDirectoryName(Recording),
            name.Length > 0 ? name : Path.GetFileName(DefaultOutput(Recording)));
        if (!string.IsNullOrEmpty(chosen)) OutputPath = chosen;
    }

    private void Strip() => AcceptIf(CanStrip);
}
