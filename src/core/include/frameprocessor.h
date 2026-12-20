/**
 * @file frameprocessor.h
 * @brief PCM frame-sync extraction worker.
 *
 * Consumes decoded PCM packets from a per-stream PacketQueue (filled by
 * Ch10PacketReader) and accumulates frame-sync lock / receiver-channel results
 * in memory. The PCM encoding type (NRZ-L or RNRZ-L) is specified by the caller
 * via ProcessingParams::isRandomized. The processor does not open the Ch10
 * file or parse TMATS: the reader does that once, for every stream.
 */

#ifndef FRAMEPROCESSOR_H
#define FRAMEPROCESSOR_H

#include <atomic>
#include <cstdint>
#include <memory>
#include <string>
#include <vector>

#include "processedstreamdata.h"
#include "processingevents.h"
#include "processingparams.h"

class FrameSetup;
struct PacketItem;
struct ParameterInfo;

/**
 * @brief Extracts PCM minor frames from a queue of decoded packets.
 *
 * Created fresh per processing run and run on a worker thread. Pulls PacketItems from
 * params.packetQueue until the end-of-stream sentinel. It is plain C++: what it has to say
 * goes to a ProcessingEvents sink (setEvents()), called on the processing thread.
 */
class FrameProcessor
{
    /// The native tests reach the private bit-level helpers (derandomizeBitstream) through this.
    friend struct FrameProcessorTestAccess;
    /// The DQE test-data generator (tests/tools/dqegen) runs scanBits over a recording a block at a time to learn which
    /// blocks were wholly in lock: what "in lock" means is then the app's own answer.
    friend struct DqeGenScanAccess;

public:
    FrameProcessor();
    ~FrameProcessor();

    FrameProcessor(const FrameProcessor&) = delete;
    FrameProcessor& operator=(const FrameProcessor&) = delete;
    FrameProcessor(FrameProcessor&&) = delete;
    FrameProcessor& operator=(FrameProcessor&&) = delete;

    /**
     * @brief Processes the stream's packets into an in-memory result.
     *
     * Reads PacketItems from @c params.packetQueue, derandomizes/byte-swaps as
     * configured, scans for frame sync, and averages samples at the requested
     * rate. Results accumulate in an in-memory ProcessedStreamData (see result()).
     * Reports processingFinished() on completion.
     *
     * @param[in] params      Validated parameters, including resolvedAttrs and packetQueue.
     * @param[in] frame_setup Frame parameter definitions (word map, calibration), read and never
     *                        changed: the run's running sums are its own (ScanState::channel_sums). May
     *                        be empty/null for FrameSyncLockStats mode.
     * @return true if processing completed without errors.
     */
    bool process(const ProcessingParams& params, const FrameSetup* frame_setup);

    /// @return The accumulated in-memory output of the last process() call.
    const ProcessedStreamData& result() const { return m_result; }
    /// Moves the accumulated output out of the processor (clears the internal buffer).
    ProcessedStreamData takeResult() { return std::move(m_result); }

    /// Requests a cooperative abort of the current processing run.
    void requestAbort();

    /// Where progress, errors and completion are reported. Set before process(); not
    /// safe to change while a run is in flight. Null (the default) reports nowhere.
    void setEvents(std::shared_ptr<ProcessingEvents> events);

private:
    /// @brief Mutable working state of one frame-sync scan, threaded through the
    /// per-bit helpers. Cached frame geometry and the output cadence are set once at
    /// the start of process(); the rest are the sliding sync/word registers, output
    /// windowing, lock-percentage counters, and run totals.
    struct ScanState {
        // Frame geometry (cached from ResolvedPcmAttrs; read-only during the scan).
        // The sync pattern is reported at the end as well as its length: PRN-11 and PRN-15 are both 32 bits, so a
        // stream configured with the wrong one looks the same in the failure report unless the value is printed.
        uint64_t sync_pat = 0, sync_mask = 0, word_mask = 0;
        uint32_t sync_pat_len = 0, bits_in_frame = 0, words_in_frame = 0, word_len = 0, min_syncs = 0;
        // Output cadence (read-only during the scan).
        double sample_period = 0.0;
        // Sliding sync/word registers.
        uint64_t test_word = 0, bits_loaded = 0;
        uint32_t minor_frame_bit_count = 0, minor_frame_word_count = 0, data_word_bit_count = 0;
        int32_t  save_data = 0;            ///< 0=waiting, 1=collecting, 2=frame complete.
        uint64_t sync_count = UINT64_MAX;  ///< No in-phase sync confirmed yet.
        std::vector<uint64_t> frame_words;     ///< Words of the minor frame being collected.
        // Output windowing.
        double current_time_sample = 0.0, next_time_sample = 0.0;
        int    n_samples = 0;
        /// Running sum of RAW counts in the window, one per enabled parameter (index-aligned to them); calibration
        /// is applied once, to the windowed average. The run's own: the word map it is read against is not changed.
        std::vector<double> channel_sums;
        // Lock-percentage counters (reset each output window).
        uint64_t valid_bits_in_window = 0, total_bits_in_window = 0;
        /// This window's lock percentage: the share of its bits seen in lock, 0 when it saw none. The valid bits are
        /// only counted together with the total and only while in lock, so it never exceeds 100 and needs no clamp.
        double lockPercent() const
        {
            return total_bits_in_window > 0
                       ? (static_cast<double>(valid_bits_in_window) / static_cast<double>(total_bits_in_window)) * 100.0
                       : 0.0;
        }
        uint64_t accumulated_missed_frames = 0; ///< Monotonic across the run.
        // DQM/DQE (StreamMode::DqmDqe). A block's DQM is read from the header the scan holds in lock, where the DQM
        // ends (dqe::kAfterSyncBits after the sync word does); its BEP is that of the block's bits from there to the
        // end of the next sync word. Bits out of lock count as BEP 0.5 (closeDqeWindow).
        bool     dqe = false;
        uint32_t dqe_payload_bits = 0;
        double   dqe_block_bep = 0.5;   ///< The BEP of the block being scanned, from its DQM.
        double   dqe_bep_sum = 0.0;     ///< This window: the sum of the BEP of its in-lock bits past a DQM.
        uint64_t dqe_bep_bits = 0;      ///< This window: how many bits that is.
        double   dqe_bit_errors = 0.0;  ///< Monotonic across the run: the payload's estimated bit errors.
        uint64_t dqe_headers = 0, dqe_reserved_set = 0, dqe_unknown_version = 0;
        /// The block grid last held in lock, kept through a search: a block boundary of it is where
        /// (minor_frame_bit_count + dqe_grid_offset) is a whole number of frames. A search that stops on a false sync
        /// in the payload moves the scan's frame; a header found on this grid still locks at once.
        uint32_t dqe_grid_offset = 0;
        bool     dqe_grid_valid  = false;
        // PCM Format 2 (DQE packets): those read, those of them not a whole number of frames, and those left out for a
        // payload size not the standard's or not the first packet's; and, in a stream of another mode, those left out.
        uint64_t dqe_format2_packets = 0, dqe_part_packets = 0, dqe_bad_packets = 0, format2_skipped = 0;
        // Run totals / diagnostics.
        uint64_t total_syncs_found = 0, total_frames_extracted = 0, rows_written = 0;
        uint64_t boundary_syncs = 0;
    };

    /// Closes every output window whose end @p current_time_eval has passed, emitting
    /// one averaged sample per window (or an extrapolated missed-frame count for a
    /// genuine recording gap) and advancing the windowing clock in @p s.
    /// @return false, having closed none, when that would take more than
    ///         PCMConstants::kMaxWindowsPerTimeJump windows (the clock leapt, or is not a number a clock can be): the
    ///         run must stop. True otherwise, however many windows closed.
    [[nodiscard]] bool closeElapsedWindows(ScanState& s, double current_time_eval,
                                           const ProcessingParams& params,
                                           const std::vector<const ParameterInfo*>& enabled_params);

    /// Feeds bits @p from up to (not including) @p to of @p data (MSB first) through the
    /// acquire/lock state machine, one at a time: shifts the sync register, tracks
    /// frame-boundary rollover/missed frames, honors in-phase sync matches (rejecting
    /// off-phase ones while locked), collects data words, and tallies lock-percentage
    /// bits. The caller has already closed every window that ended before these bits and
    /// chosen a run that ends before the next one does: this never looks at time.
    /// In lock, the bits of a frame between its boundaries are taken in one step from the
    /// bits themselves (nothing the machine does in them depends on more than counting),
    /// with the state, the frame's words and every count what the one-at-a-time loop gives.
    void scanBits(ScanState& s, const uint8_t* data, uint64_t from, uint64_t to,
                  const std::vector<const ParameterInfo*>& enabled_params);

    /// DQM/DQE: reads the header whose last bit (the DQM's) has just entered @p sync_register, counts what the log
    /// reports of it, and @return its BEP.
    static double readDqeHeader(ScanState& s, uint64_t sync_register);

    /// DQM/DQE: this window's BEP, the mean of its blocks' (its bits weighted as their share of a block's payload, so
    /// a window of whole blocks reads exactly their mean): a bit in lock past a DQM counts as its block's BEP, a bit
    /// out of lock as 0.5, and a window with no such bits as 0.5. Adds the window's estimated errors to the run's
    /// total.
    static double closeDqeWindow(ScanState& s);

    /// PCM Format 2 (DQE packets): whether @p item's frames are scanned. A stream of another mode leaves them out, and
    /// so does a DQM/DQE stream when the packet's payload size is not the standard's, or not the first packet's. The
    /// first packet's size is the stream's (said in the log when the setting differs).
    bool takeDqePacket(ScanState& s, const PacketItem& item, const ProcessingParams& params);

    /// PCM Format 2: puts the scan where a frame starts, at a packet's first bit, so its sync word is checked where the
    /// packet puts it (no search).
    static void startDqeFrame(ScanState& s);

    /// Caches the enabled parameters for the hot loop and builds the index-aligned
    /// in-memory channel series in m_result. @return the enabled-parameter pointers.
    std::vector<const ParameterInfo*> buildEnabledParams(const FrameSetup* frame_setup, bool receiver_mode);

    /// Identity prefix for every message this worker logs, e.g. "[CH 13 PCM03] ".
    /// Parallel workers share one log, so an unlabeled message cannot be traced
    /// back to the stream that produced it.
    static std::string streamTag(const ProcessingParams& params);

    /// Human-readable description of the sync pattern actually being scanned for.
    static std::string syncSpec(const ScanState& d);

    /// Emits the completion log (or the no-syncs / no-frames error) for a finished
    /// scan @p d and reports processingFinished(). @return true on a successful run.
    bool reportCompletion(const ProcessingParams& params, const ScanState& d, uint64_t total_bytes_processed,
                          double elapsed_sec);
    /// reportCompletion for a DQM/DQE stream: the headers read against the blocks the bits hold, the blocks missed,
    /// and a failure when no sync word or no header in lock was found.
    bool reportDqeCompletion(const std::string& tag, const ScanState& d, uint64_t total_bytes_processed,
                             double elapsed_sec);

    /// @name PCM bit-level helpers
    /// @{
    /**
     * @brief Applies IRIG 106 Appendix D self-synchronizing descrambler.
     * @param[in,out] data       Raw byte buffer to derandomize in-place.
     * @param[in]     total_bits Number of valid bits in the buffer.
     * @param[in,out] lfsr       15-bit LFSR state carried across packets.
     */
    static void derandomizeBitstream(uint8_t* data, uint64_t total_bits, uint16_t& lfsr);
    /**
     * @brief Inverts every bit in the buffer (bitwise NOT on each byte).
     * @param[in,out] data   Raw byte buffer to invert in-place.
     * @param[in]     length Number of bytes in the buffer.
     */
    static void invertBits(uint8_t* data, uint32_t length);
    /// @}

    /**
     * @brief Appends one averaged time sample to the in-memory result, and zeroes the window's @p channel_sums.
     */
    void recordTimeSample(double current_time_sample,
                          int n_samples,
                          double lock_percentage,
                          double accumulated_missed_frames,
                          double bep,
                          double estimated_bit_errors,
                          const std::vector<const ParameterInfo*>& enabled_params,
                          std::vector<double>& channel_sums);

    std::atomic<bool> m_abort_requested; ///< Thread-safe abort flag.
    EventReporter m_report;              ///< All of a run's reporting goes through this; see setEvents().
    ProcessedStreamData m_result;        ///< Accumulated in-memory output of the current run.
};

#endif // FRAMEPROCESSOR_H
