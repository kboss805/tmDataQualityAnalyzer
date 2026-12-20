using System;
using System.Collections.Generic;
using TmDq.Core;

namespace TmDq.App.Models.Streams;

/// <summary>
/// One stream's settings in Configure Streams: what the core's <c>StreamConfig</c> carries (US1.0, US2.0, US2.1),
/// plus the row state the dialog keeps beside it. Immutable: every rule in <see cref="StreamRules"/> takes a setup
/// and returns a new one, so each can be tested on its own. The core's view of it is
/// <see cref="StreamRules.ToStreamConfig"/>.
/// </summary>
public sealed record StreamSetup
{
    /// <summary>The PCM channel, as TMATS numbers it.</summary>
    public required int PcmChannelId { get; init; }

    /// <summary>The bare TMATS channel name (the channel number is not part of it).</summary>
    public required string Label { get; init; }

    /// <summary>The rate TMATS declares, in Mbps; 0 if it declares none. Shown where the data rate is left at
    /// 0.</summary>
    public double TmatsDataRateMbps { get; init; }

    /// <summary>TMATS marks the channel's packets DQE packets (PCM Format 2, its data type format 2): the row starts in
    /// DQM/DQE, and each packet gives the payload size, so the dialog's Payload Size is not used. A fact of the
    /// recording, like the TMATS rate; a template does not carry it.</summary>
    public bool HoldsDqePackets { get; init; }

    /// <summary>The row's Process box.</summary>
    public bool Process { get; init; }

    public StreamMode Mode { get; init; } = StreamMode.FrameSyncLock;

    /// <summary>The setup dialog was accepted for this row (or it received an Apply to all) in its current mode.
    /// Unlike v2.x, a Mode change clears it: the row then holds the other mode's settings.</summary>
    public bool Configured { get; init; }

    /// <summary>The mode the frame-sync settings below belong to: Frame Sync Lock or Receiver SNR, never DQM/DQE, whose
    /// dialog leaves them alone. When the Frame Sync Lock or Receiver SNR dialog opens in the other mode, that mode's
    /// defaults replace them first (<see cref="StreamRules.ForEditing"/>).</summary>
    public StreamMode SettingsMode { get; init; } = StreamMode.FrameSyncLock;

    // --- frame sync (Frame Sync Lock and Receiver SNR; DQM/DQE shares Invert Data, the data rate and the period) ---

    /// <summary>Hex, as typed; up to 16 characters (64 bits).</summary>
    public string SyncPattern { get; init; } = FrameSyncDefaults.Pattern;

    /// <summary>Hex; empty means every bit of the pattern.</summary>
    public string SyncMask { get; init; } = FrameSyncDefaults.Mask;

    public int BitsInMinorFrame { get; init; } = FrameSyncDefaults.BitsInMinorFrame;

    /// <summary>Derandomize (RNRZ-L).</summary>
    public bool Randomized { get; init; }

    /// <summary>Invert Data.</summary>
    public bool Inverted { get; init; }

    /// <summary>0 means the rate TMATS declares.</summary>
    public double DataRateMbps { get; init; }

    /// <summary>Average Period.</summary>
    public SamplePeriod SamplePeriod { get; init; } = FrameSyncDefaults.Period;

    // --- DQM/DQE (version 4.0) ---

    /// <summary>The DQE sync word, four hex digits as typed.</summary>
    public string DqeSyncWord { get; init; } = DqeDefaults.SyncWord;

    /// <summary>The bits of a DQE block's payload: 1024 to 16,384 in steps of 32.</summary>
    public int DqePayloadBits { get; init; } = DqeDefaults.PayloadBits;

    // --- Receiver SNR ---

    public int PolarityIndex { get; init; }

    public int SlopeIndex { get; init; } = 3;

    public double ScaleDdBPerV { get; init; } = 20.0;

    public int NumReceivers { get; init; } = 16;

    public int ReceiverChannels { get; init; } = 3;

    /// <summary>The receiver-parameters file the word map comes from; empty means the shipped default.</summary>
    public string ReceiverParamsToml { get; init; } = string.Empty;

    // --- the calibration Apply Calibration gave (Extract Calibration, plan step 4.6) and what it was extracted
    // from ---

    public IReadOnlyList<CalibrationProfile> Calibration { get; init; } = Array.Empty<CalibrationProfile>();

    public string CalCh10Path { get; init; } = string.Empty;

    public string StepTomlPath { get; init; } = string.Empty;

    public double ClipStartSec { get; init; }

    public double ClipEndSec { get; init; }
}

/// <summary>What a row's Ready column shows.</summary>
public enum Readiness
{
    /// <summary>Process unchecked: a gray cross, nothing to say.</summary>
    Idle,

    /// <summary>Checked but never configured in its mode: a red cross.</summary>
    NeedsConfiguration,

    /// <summary>Checked and configured, but without a frame sync pattern: a red cross.</summary>
    MissingPattern,

    /// <summary>A green check mark: the row will be processed.</summary>
    Ready,
}
