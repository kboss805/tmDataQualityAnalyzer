/**
 * @file constants.h
 * @brief Application-wide constants: PCM frame parameters, time, receiver SNR, calibration,
 * the chart and the settings folder.
 */

#ifndef CONSTANTS_H
#define CONSTANTS_H

#include <array>
#include <cstddef>
#include <cstdint>
#include <string>

/// @brief Application version information.
struct AppVersion {
    static constexpr int kMajor = 4;   ///< Major version number.
    static constexpr int kMinor = 0;   ///< Minor version number.
    static constexpr int kPatch = 0;   ///< Patch version number.

    /// @return Version string in "major.minor.patch" format. UTF-8 `std::string`, so this header -
    /// which the whole processing core includes - needs nothing beyond the standard library.
    static std::string toString()
    {
        return std::to_string(kMajor) + "." + std::to_string(kMinor) + "." + std::to_string(kPatch);
    }
};

/// @brief Constants for PCM frame structure and channel type identifiers.
namespace PCMConstants {
    inline constexpr int kCommonWordLen        = 16;    ///< Bits per word.
    /// Syncs a frame must be confirmed by before its words are kept: one (the library offers no setting).
    inline constexpr uint32_t kMinSyncsForLock = 1;
    inline constexpr int kMaxChannelCount      = 0x10000; ///< Maximum channel ID range.
    /// Default frame sync mask (all bits active).
    inline constexpr const char* kDefaultFrameSyncMask          = "FFFFFFFF";
    /// Default Frame Sync Lock pattern (PRN15). Paired with kDefaultFrameSyncLockBits
    /// below - a pattern and a frame length are only meaningful together, and a
    /// PRN15 pattern with a PRN11 frame length can never lock. Change both or neither.
    inline constexpr const char* kDefaultFrameSyncLockPattern   = "334AABBF";
    /// Default Receiver SNR frame sync pattern.
    inline constexpr const char* kDefaultReceiverSNRPattern     = "FE6B2840";

    /// Maximum raw 16-bit sample value for calibration math.
    inline constexpr uint16_t kMaxRawSampleValue = 0xFFFF;

    /// Default initial buffer size for CH10 packet reading (64 KB).
    inline constexpr unsigned long kDefaultBufferSize = 65536;

    /// Maximum allowed packet buffer size to guard against malformed file headers (100 MB).
    inline constexpr std::ptrdiff_t kMaxPacketBufferSize = 100 * 1024 * 1024;

    /// Minimum milliseconds between progress position queries (time-based throttle).
    inline constexpr int kProgressReportIntervalMs = 100;

    /// @name IRIG 106 time units: the 100 ns tick the recording's attributes count in
    /// @{
    inline constexpr double k100NsToSeconds = 1.0e-7; ///< Seconds in one 100 ns unit.
    inline constexpr double k100NsPerSecond = 1.0e7;  ///< 100 ns units in one second.
    /// @}

    /// The most output windows one jump of a recording's clock may close. A window is a row of the result, so a time
    /// channel that leaps years ahead (a corrupt stamp) would otherwise ask for tens of millions of rows per stream and
    /// run the machine out of memory; a stream whose clock leaps further than this is stopped with an error instead.
    /// Eleven days at the default 1 s window, 2.8 hours at the finest, 10 ms: more than any recording's real pauses.
    inline constexpr double kMaxWindowsPerTimeJump = 1.0e6;

    /// The most output windows one stream's result may hold. The limit above is on one jump: a recording made for it,
    /// each small packet stamped just under that far after the last, asked for a million rows a packet, and a few
    /// hundred kilobytes of it for all the memory there is. Fifty million rows is 5.8 days at the finest window
    /// (10 ms) and 1.6 years at 1 s; a stream that would pass it is stopped with an error.
    inline constexpr double kMaxResultRows = 5.0e7;

    /// @name Channel type identifiers from TMATS records
    /// @{
    inline constexpr const char* kChannelTypeTime = "TIMEIN"; ///< TMATS type for time channels.
    inline constexpr const char* kChannelTypePcm  = "PCMIN";  ///< TMATS type for PCM channels.
    /// @}

    /// @name Frame length bounds and defaults (US2.1, US7.0)
    /// @{
    inline constexpr int kMinFrameLengthBits  = 64;    ///< Minimum total frame length in bits.
    /// The longest frame, in bits: the setup dialogs' own ceiling (4,096 words of 16 bits). The dialogs held a stream
    /// to it and the core did not, so a template's row or a caller of the C ABI could ask for a frame of two billion.
    inline constexpr int kMaxFrameLengthBits  = 65536;
    /// Default Frame Sync Lock frame length in bits (PRN15 = 2^15-1). Paired with
    /// kDefaultFrameSyncLockPattern; see the note there.
    inline constexpr int kDefaultFrameSyncLockBits   = 32767;
    inline constexpr int kDefaultReceiverSNRBits     = 800;  ///< Default Receiver SNR frame length in bits.
    /// @}

    /// @name Receiver SNR calibration defaults
    /// @{
    inline constexpr double kDefaultScaleDbPerV      = 20.0; ///< Default calibration scale (dB/V).
    inline constexpr int    kDefaultNumReceivers     = 16;   ///< Default number of receivers.
    inline constexpr int    kDefaultReceiverChannels = 3;    ///< Default receiver channels per receiver.
    /// @}
}

/// @brief Time: the conversions between its units, and the sample periods a stream is processed at.
namespace TimeConstants {
    /// @name Time conversion
    /// @{
    inline constexpr int kSecondsPerDay    = 86400; ///< Seconds in a day.
    inline constexpr int kSecondsPerHour   = 3600;  ///< Seconds in an hour.
    inline constexpr int kSecondsPerMinute = 60;    ///< Seconds in a minute.
    /// @}

    /// @name Sample period options (seconds)
    /// @{
    inline constexpr double kSamplePeriod1s    = 1.0;  ///< 1 second sample period.
    inline constexpr double kSamplePeriod100ms = 0.1;  ///< 100 ms sample period.
    inline constexpr double kSamplePeriod10ms  = 0.01; ///< 10 ms sample period.
    inline constexpr int kDefaultSamplePeriodIndex = 0; ///< Default sample period index (1 s).
    /// @}
}

/// @brief Receiver SNR: the channel prefixes, the voltage scale options and the polarity and slope defaults.
namespace ReceiverConstants {
    inline constexpr std::array<const char*, 3> kChannelPrefixes = {"L", "R", "C"}; ///< Channel prefix labels (L/R/C).
    /// Number of known channel prefixes.
    inline constexpr int kNumKnownPrefixes = static_cast<int>(kChannelPrefixes.size());

    /// @name Voltage scale bounds (indexed by the slope option)
    /// @{
    /// Lower voltage bound per scale option.
    inline constexpr std::array<double, 4> kSlopeVoltageLower = {-10.0, -5.0, 0.0, 0.0};
    /// Upper voltage bound per scale option.
    inline constexpr std::array<double, 4> kSlopeVoltageUpper = {10.0, 5.0, 10.0, 5.0};
    static_assert(kSlopeVoltageLower.size() == kSlopeVoltageUpper.size());
    /// Maximum valid voltage slope index.
    inline constexpr int kMaxSlopeIndex = static_cast<int>(kSlopeVoltageLower.size()) - 1;
    /// @}

    inline constexpr int kDefaultSlopeIndex    = 3; ///< Default voltage slope index (0-5V range).
    inline constexpr int kDefaultPolarityIndex = 0; ///< Default polarity value (0 = Positive).
    inline constexpr int kMaxPolarityIndex = 1;     ///< 1 = Negative; nothing else is a polarity.
}

/// @brief The settings folder and what it holds, named relative to the application's root.
namespace SettingsConstants {
    /// Settings directory name relative to app root.
    inline constexpr const char* kSettingsDirName         = "settings";
    /// Default TOML configuration filename, used in each settings subdirectory below.
    inline constexpr const char* kDefaultTomlFilename     = "default.toml";
    /// Receiver Parameters subdirectory name (relative to settings dir).
    inline constexpr const char* kReceiverParamsDirName   = "receiver_params";
    /// Receiver/SNR step calibration subdirectory name (relative to settings dir).
    inline constexpr const char* kRcvrCalsDirName         = "rcvr_cals";
}

/// @brief Constants for non-linear step calibration extraction (US5.3).
namespace CalibrationConstants {
    /// Output sample period (seconds) assumed for a calibration extraction until
    /// the reader resolves the recording's real bit rate, at which point the
    /// period is sized from the frame rate (see kFramesPerExtractWindow).
    inline constexpr double kExtractSamplePeriodSec = 0.01; // 10 ms (100 Hz)

    /// Decoded frames averaged into each extraction output sample.
    ///
    /// Sampling once per frame sounds strictly better - it is the finest a
    /// recording can give - but it is not: the AGC word updates more slowly than
    /// the frame rate, so consecutive frames repeat the same count and the series
    /// becomes a quantized staircase whose median absolute derivative is exactly
    /// zero. The edge threshold then collapses to kMinEdgeRawCounts and every
    /// real jitter step reads as an edge, shattering every dwell.
    inline constexpr int kFramesPerExtractWindow = 10;

    /// Lower bound (seconds) on the adaptively-sized extraction sample period.
    ///
    /// Finer is NOT better here, which is worth stating because it is the
    /// intuitive assumption. A window smaller than this resolves the settling
    /// ramp at the start of each dwell (~1 s on a real receiver) into sub-plateaus
    /// the detector reads as extra levels. Measured on the step_cal recording, whose
    /// 1 ms frames make every option available: one sample per frame calibrates
    /// 0 of 48 channels, 10 ms calibrates 10, and 100 ms calibrates 12.
    ///
    /// The window is also the resolution of every dwell BOUNDARY - one window
    /// straddles each transition and reads as a level belonging to neither step -
    /// but that costs nothing: those samples are marked unstable and excluded, and
    /// each level is taken from the END of its dwell. The boundary smear an
    /// operator sees BETWEEN plateaus on the plot comes from the main run's own
    /// sample period, not from this.
    inline constexpr double kMinAdaptiveExtractPeriodSec = 0.1; // 100 ms

    /// Upper bound (seconds) on the adaptively-sized extraction sample period,
    /// so that a very low frame rate can not coarsen the window past the point of
    /// leaving enough samples per dwell plateau to confirm a step.
    inline constexpr double kMaxExtractSamplePeriodSec = 0.2; // 200 ms

    /// Edge-detection threshold as a multiple of the robust (MAD-based) standard
    /// deviation of the in-plateau sample-to-sample derivative. A derivative
    /// larger than this is treated as a step transition.
    inline constexpr double kEdgeSigmaMultiple = 6.0;

    /// Absolute floor on the edge threshold in raw counts, so flat/noise-free
    /// data does not produce a degenerate (near-zero) threshold.
    inline constexpr double kMinEdgeRawCounts = 2.0;

    /// The most permissive edge threshold the detector will relax to, as a
    /// multiple of the same robust sigma kEdgeSigmaMultiple scales.
    ///
    /// A receiver far out of tolerance is compressed at one end of its range, so
    /// its small steps move fewer raw counts than kEdgeSigmaMultiple * sigma and
    /// merge into their neighbors — the channel then detects too few plateaus and
    /// loses its profile. StepDetector therefore retries with progressively lower
    /// thresholds and keeps the first that yields a clean sweep. Below roughly
    /// this multiple, ordinary sample-to-sample noise clears the threshold on its
    /// own and plateaus disintegrate instead of merging, so relaxing further
    /// cannot help.
    inline constexpr double kMinEdgeSigmaMultiple = 1.5;

    /// Ratio between successive threshold attempts in that search (each attempt is
    /// this fraction of the previous). Small enough to land near the largest
    /// workable threshold, large enough to reach the floor in a few tries.
    inline constexpr double kEdgeRelaxFactor = 0.7;

    /// Cap on threshold attempts, so a pathological channel cannot spin: with the
    /// factor above this spans roughly a 12x reduction, well past the floor for
    /// any realistic sigma.
    inline constexpr int kMaxEdgeRelaxAttempts = 8;

    /// Adjacent plateau levels closer than this fraction of the channel's median
    /// step are one physical level split by noise, and are merged before sweep
    /// selection. Complements the noise-based edge threshold, which cannot size
    /// itself for noise that grows with signal level. On the step_cal recording the
    /// splits run 0.5-2% of a step and the smallest genuine step ~30%, so 10%
    /// sits well clear of both; a synthetic compressed receiver's smallest real
    /// step is ~16% (test_stepdetector.cpp pins that it survives).
    inline constexpr double kSameLevelFractionOfStep = 0.1;

    /// A plateau within this fraction of either end of the converter's range is
    /// PINNED there rather than measured: a receiver driven onto its rail (or
    /// under its floor) reports the same count whatever the signal does, so such
    /// a dwell carries no calibration information and must not be paired with a
    /// step. 0.98 of full scale is 64224 counts; the real railed dwells on
    /// the step_cal recording sit at 65472.
    inline constexpr double kSaturatedRawFraction = 0.98;

    /// How far (in dwells) the spacing between two step transitions may sit off a
    /// whole number of dwells before the saturated-top fallback refuses to infer
    /// step indices from timing (the dwell grid is built from the transitions).
    /// A recording whose steps were not each held for the same length of time
    /// fails this and keeps the linear fallback, rather than being given a
    /// silently mis-numbered profile.
    inline constexpr double kMaxDwellSlotError = 0.25;

    /// Fewest measured steps a partial (saturated-top) profile may be built from;
    /// it must also cover at least half the expected steps. Below that the
    /// profile would describe so little of the sweep that linear is the more
    /// honest answer.
    inline constexpr int kMinPartialProfileSteps = 3;

    /// A derivative at least this fraction of the channel's median step is a dwell
    /// TRANSITION rather than in-dwell noise. The saturated-top fallback counts
    /// these to number the steps, so it wants a threshold well above the noise
    /// (tens of counts) and well below the smallest real step - including the
    /// compressed ones an out-of-tolerance receiver produces, which on
    /// the step_cal recording run to a third of the median step.
    inline constexpr double kMajorEdgeFractionOfStep = 0.25;

    /// Extra levels a sweep may carry ahead of the step file's before the step file
    /// itself is suspected. One is the ordinary signal-generator turn-on transient,
    /// which the detector drops as lead-in by design. More than that usually means
    /// the step file lists fewer steps than were injected - and then EVERY step is
    /// paired with the wrong level while the channel still reports calibrated.
    /// the step_cal recording's eleven-level sweep extracted with the 8-step RASA file did
    /// exactly that on all twelve channels.
    inline constexpr int kMaxLeadInLevels = 1;

    /// Minimum stable-run duration (seconds) required to confirm a level as a
    /// genuine step rather than a transient/partial-jump blip. The detector
    /// requires a run to be stable for at least this long (in addition to the
    /// kMinConfirmSamples floor below) before it is even considered a candidate
    /// step; the calibration average is then taken from exactly this many
    /// samples at the END of the confirmed run, after any settling that followed
    /// the jump has died out.
    inline constexpr double kStepConfirmSeconds = 1.0;

    /// Absolute floor on the confirmation window, in samples, regardless of
    /// sample period: a run must hold for at least this many consecutive
    /// samples so a single noisy sample can't be mistaken for a settled step.
    /// Matters when samplePeriodSec is coarse enough that kStepConfirmSeconds
    /// alone would be only one or two samples.
    inline constexpr int kMinConfirmSamples = 3;
}


/// @brief Constants for the plot's geometry (chartgeometry.h), which the native core and the Avalonia chart share.
namespace ChartConstants {
    /// Samples per pixel column above which a series is drawn from its envelope
    /// rather than sample by sample. One column can only show one vertical run of
    /// pixels, so beyond a couple of samples per column the extra points cost time
    /// and change nothing on screen. Measured on a 1200 px plot: 12 channels of one
    /// hour at 10 ms (360k samples each) took 102 s per repaint drawing every
    /// point.
    inline constexpr int kMaxSamplesPerPixelColumn = 2;

    /// Samples summarized by one leaf of a series' index (chart::SeriesIndex). A column's envelope walks at most this
    /// many samples at each of its two ends and looks the rest up, so a smaller block walks less and costs more memory:
    /// at 32 the index holds about 1.5 bytes per sample (three doubles per block, the levels above adding as much
    /// again), and a full-view frame of 52 one-hour series at 10 ms walks a tenth of the samples it used to.
    inline constexpr int kIndexBlockSamples = 32;
}


#endif // CONSTANTS_H
