using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TmDq.Core;

namespace TmDq.App.Models.Streams;

/// <summary>
/// The rules of Configure Streams and its setup dialogs (US1.0, US2.0 to US2.2, US7.0), as pure functions over
/// <see cref="StreamSetup"/>. They follow v2.x's Configure Streams except in three places where it was wrong, each
/// a decision recorded in the plan (step 4.1) and pinned by a test:
/// <list type="bullet">
/// <item>a checked row that was never configured is not processed with whatever it holds: Process waits until every
/// checked row is ready (v2.x enabled Process once any row was, and ran the rest on defaults);</item>
/// <item>changing a configured row's Mode makes it unconfigured (v2.x kept it green, holding the other mode's
/// frame sync);</item>
/// <item>opening a row in Frame Sync Lock Rate after Receiver SNR really drops its receiver-parameters file (v2.x
/// cleared it on a copy it then discarded).</item>
/// </list>
/// </summary>
public static class StreamRules
{
    public const int MinBitsInMinorFrame = 64;
    public const int MaxBitsInMinorFrame = 65536;
    public const int MaxSyncHexDigits = 16;   // 64 bits
    public const double MinDataRateMbps = 0;   // 0 is the TMATS rate
    public const double MaxDataRateMbps = 1000;
    public const double MinScaleDdBPerV = 0.001;
    public const double MaxScaleDdBPerV = 999.999;
    public const int MinReceivers = 1;
    public const int MaxReceivers = 100;
    public const int MinReceiverChannels = 1;
    public const int MaxReceiverChannels = 100;
    public const int MaxSlopeIndex = 3;

    /// <summary>The setup dialog's message for an empty pattern, in v2.14.2's words.</summary>
    public const string PatternRequired = "A frame sync pattern is required (e.g. FE6B2840).";

    // --- the Ready column and the Process button ---

    /// <summary>Whether <paramref name="mode"/> decommutates the stream, so that its dialog holds the frame sync: Frame
    /// Sync Lock Rate and Receiver SNR. Bit Error Rate and DQM/DQE find their own place in the stream, and leave a
    /// row's frame sync as it was.</summary>
    public static bool UsesFrameSync(StreamMode mode) =>
        mode is StreamMode.FrameSyncLock or StreamMode.ReceiverChannelInfo;

    /// <summary>A row's Ready column. A Bit Error Rate or DQM/DQE row needs no frame sync pattern: its dialog does not
    /// hold one.</summary>
    public static Readiness ReadinessOf(StreamSetup s)
    {
        if (!s.Process) return Readiness.Idle;
        if (!s.Configured) return Readiness.NeedsConfiguration;
        if (!UsesFrameSync(s.Mode)) return Readiness.Ready;
        return s.SyncPattern.Trim().Length == 0 ? Readiness.MissingPattern : Readiness.Ready;
    }

    /// <summary>The Ready column's tooltip; empty when there is nothing to say.</summary>
    public static string ReadinessTip(Readiness r) => r switch
    {
        Readiness.NeedsConfiguration => "Click the gear icon to configure this stream.",
        Readiness.MissingPattern => "A frame sync pattern is required.",
        _ => string.Empty,
    };

    /// <summary>Process is available when at least one row is checked and every checked row is ready.</summary>
    public static bool CanProcess(IEnumerable<StreamSetup> rows)
    {
        bool any = false;
        foreach (StreamSetup s in rows)
        {
            if (!s.Process) continue;
            if (ReadinessOf(s) != Readiness.Ready) return false;
            any = true;
        }
        return any;
    }

    /// <summary>Why the rows cannot be processed, as the dialog says it; null when they can.</summary>
    public static string? WhyNotProcess(IReadOnlyList<StreamSetup> rows)
    {
        if (!rows.Any(s => s.Process)) return "Check at least one stream to process.";
        foreach (StreamSetup s in rows)
        {
            switch (ReadinessOf(s))
            {
                case Readiness.NeedsConfiguration:
                    return s.Label + ": click the gear icon to configure this stream.";
                case Readiness.MissingPattern:
                    return s.Label +
                           ": a frame sync pattern is required. Click the gear icon to configure this stream.";
            }
        }
        return null;
    }

    // --- the row's controls ---

    /// <summary>The row's Mode set to <paramref name="mode"/>. A change makes the row unconfigured: what it holds
    /// belongs to the other mode until its dialog is accepted again.</summary>
    public static StreamSetup WithMode(StreamSetup s, StreamMode mode) =>
        mode == s.Mode ? s : s with { Mode = mode, Configured = false };

    /// <summary>What the setup dialog opens with: the row as it is, or, when the row's settings belong to the other
    /// mode, that mode's frame-sync defaults first (and, opening in Frame Sync Lock Rate, no receiver-parameters
    /// file). Derandomize, Invert Data, the data rate, the period and the receiver settings are kept. The Bit Error
    /// Rate and DQM/DQE dialogs open on the row as it is: they hold no frame sync, and what else they hold is their
    /// own.</summary>
    public static StreamSetup ForEditing(StreamSetup s, string? appRoot)
    {
        if (s.Mode == s.SettingsMode || !UsesFrameSync(s.Mode)) return s;
        (string pattern, string mask, int bits) = StreamDefaults.FrameSyncFor(s.Mode, appRoot);
        StreamSetup edited = s with { SyncPattern = pattern, SyncMask = mask, BitsInMinorFrame = bits };
        return s.Mode == StreamMode.FrameSyncLock ? edited with { ReceiverParamsToml = string.Empty } : edited;
    }

    /// <summary>The row after its setup dialog is accepted with <paramref name="edited"/> (what
    /// <see cref="ForEditing"/> gave the dialog, as the user left it): configured, its frame-sync settings now this
    /// mode's (a Bit Error Rate or DQM/DQE dialog leaves them the mode they were, as it leaves them as they
    /// were).</summary>
    public static StreamSetup Accept(StreamSetup row, StreamSetup edited) =>
        WithDqe(WithPrn(WithReceiverSettings(WithFrameSync(row, edited), edited), edited), edited) with
        {
            Configured = true,
            SettingsMode = UsesFrameSync(row.Mode) ? row.Mode : row.SettingsMode,
        };

    // The groups of a row's settings, each listed once: Accept copies them all; Apply to all copies the frame sync in
    // Frame Sync Lock Rate and Receiver SNR, the receiver settings too from Receiver SNR, and from Bit Error Rate and
    // DQM/DQE its own group and the settings its dialog shares with the frame sync (WithShared, and Derandomize for Bit
    // Error Rate). A new setting goes in one of them, or neither copies it
    // (StreamRulesTests.TheSourceSetsEverySetting... and the whole-row tests it guards fail until it does).

    /// <summary><paramref name="to"/> with <paramref name="from"/>'s frame sync: pattern, mask, length, Derandomize,
    /// Invert Data, data rate and period.</summary>
    private static StreamSetup WithFrameSync(StreamSetup to, StreamSetup from) => WithShared(to, from) with
    {
        SyncPattern = from.SyncPattern,
        SyncMask = from.SyncMask,
        BitsInMinorFrame = from.BitsInMinorFrame,
        Randomized = from.Randomized,
    };

    /// <summary><paramref name="to"/> with the three settings of <paramref name="from"/>'s that every dialog shows:
    /// Invert Data, data rate and period.</summary>
    private static StreamSetup WithShared(StreamSetup to, StreamSetup from) => to with
    {
        Inverted = from.Inverted,
        DataRateMbps = from.DataRateMbps,
        SamplePeriod = from.SamplePeriod,
    };

    /// <summary><paramref name="to"/> with <paramref name="from"/>'s receiver settings, receiver-parameters file and
    /// calibration.</summary>
    private static StreamSetup WithReceiverSettings(StreamSetup to, StreamSetup from) => to with
    {
        PolarityIndex = from.PolarityIndex,
        SlopeIndex = from.SlopeIndex,
        ScaleDdBPerV = from.ScaleDdBPerV,
        NumReceivers = from.NumReceivers,
        ReceiverChannels = from.ReceiverChannels,
        ReceiverParamsToml = from.ReceiverParamsToml,
        Calibration = from.Calibration,
        CalCh10Path = from.CalCh10Path,
        StepTomlPath = from.StepTomlPath,
        ClipStartSec = from.ClipStartSec,
        ClipEndSec = from.ClipEndSec,
    };

    /// <summary><paramref name="to"/> with <paramref name="from"/>'s Bit Error Rate pattern.</summary>
    private static StreamSetup WithPrn(StreamSetup to, StreamSetup from) => to with { PrnPattern = from.PrnPattern };

    /// <summary><paramref name="to"/> with <paramref name="from"/>'s DQE sync word and payload size.</summary>
    private static StreamSetup WithDqe(StreamSetup to, StreamSetup from) => to with
    {
        DqeSyncWord = from.DqeSyncWord,
        DqePayloadBits = from.DqePayloadBits,
    };

    /// <summary>
    /// Apply to all (US2.2): <paramref name="source"/>'s settings copied to every other checked row in the same mode,
    /// each then configured. Frame Sync Lock Rate copies the frame sync (pattern, mask, length, Derandomize, Invert
    /// Data, data rate, period); Receiver SNR copies that and the receiver settings, the receiver-parameters file and
    /// the calibration; Bit Error Rate copies what its dialog holds (pattern, Derandomize, Invert Data, data rate,
    /// period), and so does DQM/DQE (sync word, payload size, Invert Data, data rate, period), and both leave the rest
    /// of each row's frame sync as it was. A row's own channel, label, Process box and mode are never copied;
    /// unchecked rows and rows in another mode are left alone.
    /// </summary>
    public static IReadOnlyList<StreamSetup> ApplyToAll(IReadOnlyList<StreamSetup> rows, int source)
    {
        StreamSetup from = rows[source];
        var result = new List<StreamSetup>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            StreamSetup to = rows[i];
            if (i == source || !to.Process || to.Mode != from.Mode)
            {
                result.Add(to);
                continue;
            }
            StreamSetup copied = from.Mode switch
            {
                StreamMode.BitErrorRate => WithPrn(WithShared(to, from), from) with { Randomized = from.Randomized },
                StreamMode.DqmDqe => WithDqe(WithShared(to, from), from),
                _ => WithFrameSync(to, from) with { SettingsMode = from.Mode },
            };
            if (from.Mode == StreamMode.ReceiverChannelInfo) copied = WithReceiverSettings(copied, from);
            result.Add(copied with { Configured = true });
        }
        return result;
    }

    /// <summary>The "All" box: every row's Process set to <paramref name="process"/>, nothing else changed.</summary>
    public static IReadOnlyList<StreamSetup> SetAll(IReadOnlyList<StreamSetup> rows, bool process) =>
        rows.Select(s => s with { Process = process }).ToList();

    // --- the setup dialog's fields (US7.0) ---

    /// <summary>Hex digits only, 1 to 16 of them (empty is allowed only where <paramref name="allowEmpty"/>).</summary>
    public static bool IsHexSync(string text, bool allowEmpty)
    {
        string t = text.Trim();
        if (t.Length == 0) return allowEmpty;
        return t.Length <= MaxSyncHexDigits && t.All(Uri.IsHexDigit);
    }

    /// <summary>A DQE sync word: exactly <see cref="DqeDefaults.SyncHexDigits"/> hex digits.</summary>
    public static bool IsDqeSyncWord(string text)
    {
        string t = text.Trim();
        return t.Length == DqeDefaults.SyncHexDigits && t.All(Uri.IsHexDigit);
    }

    /// <summary>A DQE payload size the standard allows: 1024 to 16,384 bits, a whole number of 32-bit words.</summary>
    public static bool IsDqePayloadBits(int bits) =>
        bits >= DqeDefaults.MinPayloadBits && bits <= DqeDefaults.MaxPayloadBits &&
        bits % DqeDefaults.PayloadStepBits == 0;

    /// <summary>What <see cref="IsDqeSyncWord"/> asks for, after "The " or a channel's "the ": the DQM/DQE dialog and
    /// Strip DQM/DQE Header say it the same way.</summary>
    public static string DqeSyncWordRule { get; } = FormattableString.Invariant(
        $"DQE sync word must be {DqeDefaults.SyncHexDigits} hexadecimal digits (16 bits).");

    /// <summary>What <see cref="IsDqePayloadBits"/> asks for, as both dialogs say it.</summary>
    public static string DqePayloadRule { get; } =
        FormattableString.Invariant($"Payload Size must be from {DqeDefaults.MinPayloadBits} to ") +
        FormattableString.Invariant($"{DqeDefaults.MaxPayloadBits} bits, in steps of {DqeDefaults.PayloadStepBits}.");

    /// <summary>What a data rate of 0 means, under Data Rate in the setup dialogs: the rate TMATS declares, or just
    /// "TMATS" when it declares none.</summary>
    public static string DataRateHint(double tmatsMbps) => tmatsMbps > 0
        ? "0 = TMATS (" + tmatsMbps.ToString("F3", CultureInfo.InvariantCulture) + " Mbps)"
        : "0 = TMATS";

    /// <summary>
    /// What is wrong with a setup the user is about to accept, in the order the dialog shows it; empty when it can be
    /// accepted. The frame sync for Frame Sync Lock Rate and Receiver SNR, the receiver settings for Receiver SNR, for
    /// Bit Error Rate its data rate, and for DQM/DQE its sync word, payload size and data rate. Each is a rule v2.x
    /// kept with a validator, a spin box's range or the core's own check; here it is stated, so a value loaded from a
    /// file cannot slip past it.</summary>
    public static IReadOnlyList<string> Problems(StreamSetup s)
    {
        var problems = new List<string>();
        if (!UsesFrameSync(s.Mode))
        {
            if (s.Mode == StreamMode.DqmDqe)
            {
                if (!IsDqeSyncWord(s.DqeSyncWord)) problems.Add("The " + DqeSyncWordRule);
                if (!IsDqePayloadBits(s.DqePayloadBits)) problems.Add(DqePayloadRule);
            }
            AddDataRateProblem(problems, s);
            return problems;
        }
        if (s.SyncPattern.Trim().Length == 0)
            problems.Add(PatternRequired);
        else if (!IsHexSync(s.SyncPattern, allowEmpty: false))
            problems.Add(FormattableString.Invariant(
                $"The frame sync pattern must be 1 to {MaxSyncHexDigits} hexadecimal digits."));
        if (!IsHexSync(s.SyncMask, allowEmpty: true))
            problems.Add(FormattableString.Invariant(
                $"The frame sync mask must be up to {MaxSyncHexDigits} hexadecimal digits."));
        if (s.BitsInMinorFrame < MinBitsInMinorFrame || s.BitsInMinorFrame > MaxBitsInMinorFrame)
            problems.Add(FormattableString.Invariant(
                $"Bits Per Frame must be from {MinBitsInMinorFrame} to {MaxBitsInMinorFrame}."));
        // A pattern cannot be longer than its frame: 16 digits are 64 bits, the shortest frame allowed.
        AddDataRateProblem(problems, s);
        if (s.Mode == StreamMode.ReceiverChannelInfo)
        {
            if (s.PolarityIndex is < 0 or > 1)
                problems.Add("Polarity is invalid.");
            if (s.SlopeIndex < 0 || s.SlopeIndex > MaxSlopeIndex)
                problems.Add("Slope is invalid.");
            if (!(s.ScaleDdBPerV >= MinScaleDdBPerV && s.ScaleDdBPerV <= MaxScaleDdBPerV))
                problems.Add(FormattableString.Invariant(
                    $"Scale (dB/V) must be from {MinScaleDdBPerV} to {MaxScaleDdBPerV}."));
            if (s.NumReceivers < MinReceivers || s.NumReceivers > MaxReceivers)
                problems.Add(FormattableString.Invariant($"Num Rcvrs must be from {MinReceivers} to {MaxReceivers}."));
            if (s.ReceiverChannels < MinReceiverChannels || s.ReceiverChannels > MaxReceiverChannels)
                problems.Add(FormattableString.Invariant(
                    $"Num Channels must be from {MinReceiverChannels} to {MaxReceiverChannels}."));
        }
        return problems;
    }

    private static void AddDataRateProblem(List<string> problems, StreamSetup s)
    {
        if (s.DataRateMbps < MinDataRateMbps || s.DataRateMbps > MaxDataRateMbps || double.IsNaN(s.DataRateMbps))
            problems.Add(FormattableString.Invariant(
                $"Data Rate must be from {MinDataRateMbps} (the TMATS rate) to {MaxDataRateMbps} Mbps."));
    }

    // --- to the core ---

    /// <summary>A sync pattern or mask as it leaves the dialog, for the core or a file: trimmed and upper-cased, as in
    /// v2.x. The main run, the calibration extraction and Save all send it this way.</summary>
    public static string HexForCore(string hex) => hex.Trim().ToUpperInvariant();

    /// <summary>The core's view of a row: the pattern and mask as <see cref="HexForCore"/> gives them.</summary>
    public static StreamConfig ToStreamConfig(StreamSetup s) => new()
    {
        PcmChannelId = s.PcmChannelId,
        Label = s.Label,
        Mode = s.Mode,
        SyncPattern = HexForCore(s.SyncPattern),
        SyncMask = HexForCore(s.SyncMask),
        BitsInMinorFrame = s.BitsInMinorFrame,
        Randomized = s.Randomized,
        Inverted = s.Inverted,
        DataRateMbps = s.DataRateMbps,
        SamplePeriod = s.SamplePeriod,
        PolarityIndex = s.PolarityIndex,
        SlopeIndex = s.SlopeIndex,
        ScaleDdBPerV = s.ScaleDdBPerV,
        NumReceivers = s.NumReceivers,
        ReceiverChannels = s.ReceiverChannels,
        ReceiverParamsToml = s.ReceiverParamsToml.Length == 0 ? null : s.ReceiverParamsToml,
        Calibration = s.Calibration,
        DqeSyncWord = HexForCore(s.DqeSyncWord),
        DqePayloadBits = s.DqePayloadBits,
        PrnPattern = s.PrnPattern,
    };

    /// <summary>The run Process starts: the checked rows, in table order, over <paramref name="recording"/>.</summary>
    /// <param name="legacyChapter10">The "Legacy Chapter 10" box: the recording's words are NOT byte-swapped.</param>
    public static RunRequest ToRunRequest(string recording, int timeChannelId, IReadOnlyList<StreamSetup> rows,
                                          bool legacyChapter10, string? appRoot) =>
        new(recording, timeChannelId, rows.Where(s => s.Process).Select(ToStreamConfig).ToList())
        {
            SwapBytes = !legacyChapter10,
            AppRoot = string.IsNullOrEmpty(appRoot) ? null : appRoot,
        };

    /// <summary>A channel in a list: "&lt;id&gt; - &lt;name&gt;", as v2.x listed the time channels (Configure
    /// Streams' PCM rows show the bare name). Extract Calibration lists the calibration recording's PCM and time
    /// channels the same way.</summary>
    public static string ChannelText(ChannelInfo channel) =>
        channel.Id.ToString(CultureInfo.InvariantCulture) + " - " + channel.Name;

    /// <summary>Where the channel numbered <paramref name="id"/> is in a list of channels; -1 when it is not.
    /// </summary>
    public static int IndexOfChannel(IReadOnlyList<ChannelInfo> channels, int id)
    {
        for (int i = 0; i < channels.Count; i++)
            if (channels[i].Id == id) return i;
        return -1;
    }

    /// <summary>Where <paramref name="file"/>'s default time channel is in its time channels; the first when it is
    /// not one of them.</summary>
    public static int DefaultTimeIndex(Ch10File file) =>
        Math.Max(0, IndexOfChannel(file.TimeChannels, file.DefaultTimeChannel));
}
