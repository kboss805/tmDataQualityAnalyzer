/**
 * @file processedstreamdata.h
 * @brief In-memory result of processing a single PCM stream.
 *
 * FrameProcessor accumulates one of these per stream of a run; the ABI hands it
 * to the host as a stream result (tmdq_abi.h), and the series the plot draws are
 * built from it in the core (seriesbuilder.h).
 *
 * Plain C++, like ProcessingParams: text is UTF-8 `std::string`.
 */

#ifndef PROCESSEDSTREAMDATA_H
#define PROCESSEDSTREAMDATA_H

#include <string>
#include <vector>

#include "streammode.h"

/**
 * @brief One receiver-channel (SNR) series within a processed stream.
 *
 * @c values is parallel to ProcessedStreamData::timesSec.
 */
struct ProcessedChannelSeries
{
    std::string     name;   ///< Parameter name, e.g. "L_RCVR1" (UTF-8).
    int             word = -1; ///< Zero-based word index within the minor frame.
    std::vector<double> values; ///< Calibrated value per output time sample.
};

/**
 * @brief All in-memory output for a single processed PCM stream.
 *
 * Time-sample vectors are parallel: @c timesSec[i], @c lockPercent[i], and
 * each ProcessedChannelSeries::values[i] all describe output sample @c i.
 * For FrameSyncLockStats mode, @c channels is empty (lock percentage only).
 */
struct ProcessedStreamData
{
    std::string streamLabel;        ///< Display label of the source stream, e.g. "Ch 32" (UTF-8).
    int        pcmChannelId = -1;   ///< Source PCM channel ID.
    /// 0-based position of this stream in the original job list; used to preserve legend order regardless of parallel
    /// completion order.
    int        jobIndex     = 0;
    /// Id of the .ch10 file (multi-file session) this stream came from; 0 for the first/only source. Two sources can
    /// legitimately reuse the same pcmChannelId, so identity checks that key on pcmChannelId must also key on sourceId
    /// to avoid cross-source collisions.
    int        sourceId     = 0;
    StreamMode mode = StreamMode::ReceiverChannelInfo; ///< Mode used to produce this data.

    std::vector<double> timesSec;       ///< Absolute IRIG seconds per output sample.
    std::vector<double> lockPercent;    ///< Frame-sync lock percentage (0..100) per output sample.
    /// Cumulative missed frames count per output sample (monotonic, parallel to timesSec).
    std::vector<double> accumulatedMissedFrames;
    std::vector<ProcessedChannelSeries> channels; ///< SNR channel series (empty in lock-only mode).
    /// DQM/DQE only: each window's bit error probability, the mean of its blocks' (0.5 for a window of missed blocks
    /// or of no bits). Parallel to timesSec; empty in the other modes.
    std::vector<double> bep;
    /// DQM/DQE only: the running total of estimated bit errors in the payload, each block's BEP times its payload
    /// bits (monotonic, parallel to timesSec); empty in the other modes.
    std::vector<double> estimatedBitErrors;
    /// Bit Error Rate only: each window's measured bit error rate, its bits that differ from the PRN sequence over its
    /// bits compared, a bit that could not be compared as half an error (0.5 for a window with no bit that counts).
    /// Parallel to timesSec; empty in the other modes.
    std::vector<double> bitErrorRate;
    /// Bit Error Rate only: the running total of bit errors counted (monotonic, parallel to timesSec; a bit that could
    /// not be compared adds a half, so it is not a whole number); empty in the other modes.
    std::vector<double> countedBitErrors;
    /// Bit Error Rate only: the most bits any one window counted. One over it is the least rate a window can show,
    /// which is where the plot puts a window with no bit errors; 0 in the other modes.
    double mostBitsCounted = 0.0;

    /// @return true if at least one output sample was recorded.
    bool hasSamples() const { return !timesSec.empty(); }
};

#endif // PROCESSEDSTREAMDATA_H
