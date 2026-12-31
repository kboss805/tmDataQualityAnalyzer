/**
 * @file processingparams.h
 * @brief Validated parameters bundle for one stream's processing run, whichever its mode.
 */

#ifndef PROCESSINGPARAMS_H
#define PROCESSINGPARAMS_H

#include <cstdint>
#include <filesystem>
#include <string>

#include "constants.h"
#include "streammode.h"

class PacketQueue;

/// The mask meaning "every bit of the pattern": @p patternLength ones. Used wherever no mask is
/// configured, so the reader, the frame sync decode and the failure report agree on it. A
/// pattern of 64 bits or more, or none, gets all 64: a shift by 64 is undefined.
inline uint64_t fullSyncMask(int patternLength)
{
    return (patternLength > 0 && patternLength < 64) ? (uint64_t{1} << patternLength) - 1
                                                     : ~uint64_t{0};
}

/**
 * @brief PCM frame attributes resolved from TMATS + user overrides by the reader.
 *
 * In the single-reader architecture the Ch10 reader parses TMATS once, takes a
 * stream's bit rate from it unless the user gave one, and fills the rest from the
 * user's settings, so the worker never needs the file handle or the irig106 attribute struct.
 */
struct ResolvedPcmAttrs {
    uint64_t syncPat       = 0;     ///< Resolved minor-frame sync pattern.
    uint64_t syncMask      = 0;     ///< Resolved minor-frame sync mask.
    uint32_t syncPatLen    = 0;     ///< Sync pattern length in bits.
    uint32_t bitsInFrame   = 0;     ///< Bits per minor frame.
    uint32_t wordsInFrame  = 0;     ///< Words per minor frame.
    uint32_t wordLen       = 0;     ///< Common word length in bits.
    uint64_t wordMask      = 0;     ///< Common word mask.
    double   delta100ns    = 0.0;   ///< Bit period in 100 ns units (TMATS or user override).
    uint32_t minSyncs      = 0;     ///< Minimum consecutive syncs before frames are saved.
    bool     needsSwap     = true;  ///< True if raw PCM data must be byte-swapped.
                                    ///< Set by the reader from ProcessingParams::swapBytes;
                                    ///< NOT from the irig106 attributes, which never carry it
                                    ///< (see Ch10PacketReader where this is assigned).
    bool     resolved      = false; ///< True once the reader has populated this struct.
};

/// What a run reads, the same for every one of its streams: one reader reads the file once.
struct RunSource
{
    std::filesystem::path filename; ///< Path to the .ch10 input file.
    int timeChannelId = -1;         ///< Resolved time channel ID.
};

/**
 * @brief Validated parameters bundle passed to the worker thread.
 *
 * Plain C++: the core's input, one stream's; the recording it is read from is the run's (RunSource). Text is UTF-8
 * `std::string`; the C ABI fills it in from a host's settings (`abi_run.cpp`, through `buildStreamJob`).
 */
struct ProcessingParams {
    /// Id of the .ch10 file (multi-file session) this job belongs to; 0 for the first/only source. Carried into the
    /// completed ProcessedStreamData by PipelineRunner (mirrors jobIndex).
    int sourceId = 0;
    int pcmChannelId = -1;        ///< Resolved PCM channel ID.
    uint64_t frameSync = 0;       ///< Frame sync pattern as a numeric value.
    uint64_t frameSyncMask = 0;   ///< Frame sync mask. 0 = derive all-ones from syncPatternLength.
    int syncPatternLength = 0;    ///< Sync pattern length in bits.
    int wordsInMinorFrame = 0;    ///< Words per PCM minor frame (data words + 1).
    int bitsInMinorFrame = 0;     ///< Total bits per PCM minor frame.
    double samplePeriodSec = 0.1; ///< Output sample period in seconds (default 100 ms).
    /// The most rows (output windows) the stream's result may hold; a stream that would pass it is stopped. Nothing
    /// in the application sets it: a test lowers it, because fifty million rows are not a test's to write.
    double maxResultRows = PCMConstants::kMaxResultRows;
    bool isRandomized = false;    ///< True if RNRZ-L encoding (user-specified).
    bool isInverted   = false;    ///< True if raw data should be bit-inverted before any other processing.
    /// True if each packet's payload should have its byte pairs swapped before any
    /// other transform. **File-scoped, not per-stream**: byte order is a property of
    /// the recorder that produced the file, so every stream in one recording shares
    /// it. buildStreamJob stamps the run's one value onto every job it builds.
    ///
    /// Defaults true: the swap is what an ordinary Chapter 10 recording needs (three of
    /// the four reference recordings; only a "legacy" file goes without it). Every
    /// production path still stamps it explicitly (buildStreamJob for a run,
    /// CalibrationExtractor for an extraction), because a caller that merely inherits
    /// the default can silently disagree with the run it is meant to match - which is
    /// how the extractor once came to disagree with the run it was calibrating.
    bool swapBytes    = true;

    StreamMode mode = StreamMode::ReceiverChannelInfo; ///< Processing mode for this stream.
    /// DQM/DQE only: the payload bits of each DQE block (the frame is these and the 48-bit header). 0 otherwise.
    uint32_t dqePayloadBits = 0;
    /// Bit Error Rate only: the sequence every bit is compared with. None otherwise.
    PrnPattern prnPattern = PrnPattern::None;
    double dataRateBps = 0.0;     ///< User bit rate in bits/sec. 0 = use TMATS-derived rate.
    std::string streamLabel;      ///< Display label of the source stream (for plot/logs), UTF-8.

    /// Derive the sample-windowing clock from bits processed (data rate) starting
    /// at zero, instead of from IRIG absolute time. Calibration extraction sets
    /// this: it only needs steps measured over elapsed stream time, and a cal
    /// file's IRIG time may be large/absent/non-monotonic (it is a different file
    /// than the one the time channel was selected for), which would otherwise
    /// derail the per-period windowing. The plot path leaves this false because it
    /// genuinely needs wall/IRIG time for the x-axis and cross-stream alignment.
    bool useDataRateClock = false;

    ResolvedPcmAttrs resolvedAttrs; ///< Filled by the reader before the worker starts.
    PacketQueue* packetQueue = nullptr; ///< Worker's input queue (owned by the PipelineRunner or CalibrationExtractor).
};

#endif // PROCESSINGPARAMS_H
