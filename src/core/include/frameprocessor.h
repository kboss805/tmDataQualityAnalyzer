/**
 * @file frameprocessor.h
 * @brief PCM frame-sync extraction worker.
 *
 * Consumes decoded PCM packets from a per-stream PacketQueue (filled by
 * Ch10PacketReader) and accumulates frame-sync lock / receiver-channel results
 * in memory (or a DQM/DQE stream's BEP, or a PRN stream's measured bit error rate).
 * The PCM encoding type (NRZ-L or RNRZ-L) is specified by the caller
 * via ProcessingParams::isRandomized. The processor does not open the Ch10
 * file or parse TMATS: the reader does that once, for every stream.
 */

#ifndef FRAMEPROCESSOR_H
#define FRAMEPROCESSOR_H

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <memory>
#include <optional>
#include <string>
#include <vector>

#include "prnbitcheck.h"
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
    /// ScanState::sync_count when lock is lost, or not yet had.
    static constexpr uint64_t kNoLock = UINT64_MAX;
    /// Where the scan is in the words of the minor frame since its last sync.
    enum class FrameFill : uint8_t
    {
        Waiting,     ///< No sync yet: nothing is collected.
        Collecting,  ///< The frame's words are being read.
        Complete     ///< Every word is in.
    };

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
        FrameFill fill = FrameFill::Waiting;
        /// Consecutive syncs counted towards lock, kNoLock before the first and after a missed one.
        uint64_t sync_count = kNoLock;
        std::vector<uint64_t> frame_words;     ///< Words of the minor frame being collected.
        // Output windowing.
        double current_time_sample = 0.0, next_time_sample = 0.0;
        int    n_samples = 0;
        /// Running sum of RAW counts in the window, one per channel parameter (index-aligned to them); calibration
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
        /// The part of a frame the windows of the present recording gap have not yet counted as missed.
        double   gap_frame_fraction = 0.0;
        // DQM/DQE (StreamMode::DqmDqe). A block's DQM is read from the header the scan holds in lock, where the DQM
        // ends (dqe::kAfterSyncBits after the sync word does); its BEP is that of the block's bits from there to the
        // end of the next sync word. Bits out of lock count as BEP 0.5 (closeDqeWindow), but for those the recording
        // starts with (settleDqeStart).
        bool     dqe = false;
        uint32_t dqe_payload_bits = 0;
        double   dqe_block_bep = 0.5;   ///< The BEP of the block being scanned, from its DQM.
        double   dqe_bep_sum = 0.0;     ///< This window: the sum of the BEP of its in-lock bits past a DQM.
        uint64_t dqe_bep_bits = 0;      ///< This window: how many bits that is.
        double   dqe_bit_errors = 0.0;  ///< Monotonic across the run: the payload's estimated bit errors.
        uint64_t dqe_gap_blocks = 0;    ///< Of the missed blocks, those the windows with no bits should have held.
        uint64_t dqe_headers = 0, dqe_reserved_set = 0, dqe_unknown_version = 0;
        /// The block grid last held in lock, kept through a search: a block boundary of it is where
        /// (minor_frame_bit_count + dqe_grid_offset) is a whole number of frames. A search that stops on a false sync
        /// in the payload moves the scan's frame; a header found on this grid still locks at once.
        uint32_t dqe_grid_offset = 0;
        bool     dqe_grid_valid  = false;
        // DQM/DQE, until the stream's first lock (settleDqeStart, which then empties both).
        /// A sync word found before the first lock, and the 32 bits after it: the rest of a header, if it is one.
        struct DqeCandidate
        {
            uint64_t sync_end = 0;   ///< How many of the stream's bits there are up to the sync word's end.
            uint64_t fields   = 0;
            bool     read     = false;
        };
        std::deque<DqeCandidate> dqe_candidates; ///< The last kDqeStartBlocks blocks' worth, oldest first.
        /// How many of the stream's bits there were when each window recorded so far closed.
        std::vector<uint64_t> dqe_window_ends;
        // Bit Error Rate (StreamMode::BitErrorRate). No frame is searched for: every bit goes to the checker, and a
        // window is what the checker counted in it (closeBerWindow).
        std::optional<PrnBitCheck> prn;
        double ber_bit_errors = 0.0;    ///< Monotonic across the run: the bit errors counted.
        /// The running total of bit errors a window records: counted (Bit Error Rate) or estimated (DQM/DQE).
        double bitErrors() const { return prn ? ber_bit_errors : dqe_bit_errors; }
        // Run totals / diagnostics. A sync found is a match while searching, or in lock on its frame boundary.
        uint64_t total_syncs_found = 0, total_frames_extracted = 0, rows_written = 0;
        uint64_t boundary_syncs = 0;
    };

    /// The scan state a run starts with: the frame geometry and cadence from @p params, and a zeroed raw-count sum for
    /// each of @p channel_count parameters.
    static ScanState makeScanState(const ProcessingParams& params, std::size_t channel_count);

    /// Copies @p item's payload into @p packet_bytes and undoes what the recording did to it (byte-pair swap,
    /// inversion, randomization, whose state @p lfsr_state carries across packets). Counts in @p swap_skipped_packets a
    /// payload that could not be swapped.
    static void preparePacket(const PacketItem& item, const ProcessingParams& params,
                              std::vector<uint8_t>& packet_bytes, uint16_t& lfsr_state, uint64_t& swap_skipped_packets);

    /// Scans one prepared packet: closes the windows its bits pass (@p time_at gives bit k's time) and feeds the bits
    /// between to scanBits (or the bit error checker).
    /// @return false, having reported why and the run's end, when the run was canceled or the time jumped too far.
    template <typename TimeAt>
    [[nodiscard]] bool scanPacket(ScanState& state, const uint8_t* raw_data, uint64_t packet_bits,
                                  const TimeAt& time_at, const ProcessingParams& params,
                                  const std::vector<const ParameterInfo*>& channel_params, uint64_t total_packets);

    /// Logs the cancel and reports the run finished, unsuccessfully.
    void reportCanceled(const ProcessingParams& params);

    /// Logs how many of the @p total_packets payloads could not be byte-swapped, when any could not.
    void reportSwapSkips(const ProcessingParams& params, uint64_t swap_skipped_packets, uint64_t total_packets);

    /// Closes every output window whose end @p current_time_eval has passed, emitting
    /// one averaged sample per window (or an extrapolated missed-frame count for a
    /// genuine recording gap) and advancing the windowing clock in @p s.
    /// @return false, having closed none, when that would take more than
    ///         PCMConstants::kMaxWindowsPerTimeJump windows (the clock leapt, or is not a number a clock can be): the
    ///         run must stop. True otherwise, however many windows closed.
    [[nodiscard]] bool closeElapsedWindows(ScanState& s, double current_time_eval,
                                           const ProcessingParams& params,
                                           const std::vector<const ParameterInfo*>& channel_params);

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
                  const std::vector<const ParameterInfo*>& channel_params);

    /// DQM/DQE: reads the header whose last bit (the DQM's) has just entered @p sync_register, counts what the log
    /// reports of it, and @return its BEP.
    static double readDqeHeader(ScanState& s, uint64_t sync_register);

    /// DQM/DQE: this window's BEP, the mean of its blocks' (its bits weighted as their share of a block's payload, so
    /// a window of whole blocks reads exactly their mean): a bit in lock past a DQM counts as its block's BEP, a bit
    /// out of lock as 0.5, and a window with no such bits as 0.5. Adds the window's estimated errors to the run's
    /// total.
    static double closeDqeWindow(ScanState& s);

    /// Bit Error Rate: this window's measured bit error rate, what the checker counted since the last window closed
    /// (a bit that could not be compared as half an error, and 0.5 for a window with no bit that counts). Adds the
    /// window's bit errors to the run's total.
    double closeBerWindow(ScanState& s);

    /// Closes the window's error rate by the stream's mode (closeDqeWindow, closeBerWindow); 0 for a mode with none.
    double windowErrorRate(ScanState& s);

    /// DQM/DQE: notes a sync word found before the first lock, whose last bit was the stream's bit @p bits_seen, or
    /// gives the last ones noted the header fields that have followed them.
    static void noteDqeCandidate(ScanState& s, uint64_t bits_seen, uint64_t sync_register, bool sync_match);

    /// DQM/DQE: settles the bits before the first lock, made by the header whose sync word ended at the stream's bit
    /// @p lock_bit. A recording starts wherever in a block it starts, and a header is only believed once the next one
    /// is found, so those bits were read out of lock, which says nothing of the signal. The part block the recording
    /// starts in is left out of the mean and of the errors; each whole block after it whose header was found has its
    /// own BEP, and one whose header was not is a missed block. Rewrites the windows already recorded, and hands the
    /// open one, which began at bit @p window_start, its share.
    void settleDqeStart(ScanState& s, uint64_t lock_bit, uint64_t window_start);

    /// Caches the frame's parameters for the hot loop and builds the index-aligned
    /// in-memory channel series in m_result. @return the parameter pointers, none unless @p receiver_mode.
    std::vector<const ParameterInfo*> buildChannelSeries(const FrameSetup* frame_setup, bool receiver_mode);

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
    /// reportCompletion for a Bit Error Rate stream: the bit errors against the bits compared, the bits not compared
    /// and how often the sequence was lined up, and a failure when it never was.
    bool reportBerCompletion(const std::string& tag, const ProcessingParams& params, const ScanState& d,
                             uint64_t total_bytes_processed, double elapsed_sec);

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
                          double error_rate,
                          double bit_errors,
                          const std::vector<const ParameterInfo*>& channel_params,
                          std::vector<double>& channel_sums);

    std::atomic<bool> m_abort_requested; ///< Thread-safe abort flag.
    EventReporter m_report;              ///< All of a run's reporting goes through this; see setEvents().
    ProcessedStreamData m_result;        ///< Accumulated in-memory output of the current run.
};

#endif // FRAMEPROCESSOR_H
