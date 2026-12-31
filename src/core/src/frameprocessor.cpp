/**
 * @file frameprocessor.cpp
 * @brief Implementation of FrameProcessor — PCM frame extraction into memory.
 */

#include "frameprocessor.h"

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <format>
#include <utility>
#include <vector>

#include "irig106ch10.h"       // IWYU pragma: keep
#include "i106_time.h"         // IWYU pragma: keep
#include "i106_decode_tmats.h" // IWYU pragma: keep
#include "i106_decode_pcmf1.h"

#include "constants.h"
#include "containerutil.h"
#include "dqe.h"
#include "framesetup.h"
#include "packetqueue.h"

using namespace Irig106;

namespace {

/// Where a run of bits starting at @p from ends: the first bit after it whose time is past @p window_end (the bit that
/// would close the window), or @p limit when no bit before that is. The result is in (@p from, @p limit]. @p time_at
/// gives a bit's time. The caller has closed every window that ended before bit @p from, so that bit is no later than
/// the end.
///
/// The answer must be exactly the bit a per-bit check ("has this bit's time passed the end?") would stop at, because a
/// window's contents depend on which bit closes it. So it is searched for with that same check, never computed: time
/// does not decrease along a packet (a bit count times a period, plus a base), so the bits past the end are a tail, and
/// the first of them is found by doubling the step until one is past the end and then halving back. That costs a few
/// checks per window however long the window is, and a run of a few bits costs a few. Where time does not grow (a
/// period of zero or less, or a time that is not a number) no bit is past the end, and the run is the whole stretch, as
/// the per-bit check would have left it.
template <typename TimeAt>
uint64_t firstBitPastWindow(double window_end, uint64_t from, uint64_t limit, const TimeAt& time_at)
{
    uint64_t not_past = from;  // every bit up to and including this one is known not to be past the end
    uint64_t past     = limit; // the first bit known to be past the end, or the limit
    for (uint64_t step = 1; not_past + step < limit; step *= 2)
    {
        if (time_at(not_past + step) > window_end)
        {
            past = not_past + step;
            break;
        }
        not_past += step;
    }

    // The first bit past the end is in (not_past, past].
    uint64_t first = not_past + 1;
    while (first < past)
    {
        const uint64_t middle = first + (past - first) / 2;
        if (time_at(middle) > window_end)
        {
            past = middle;
        }
        else
        {
            first = middle + 1;
        }
    }
    return first;
}

/// A DQM/DQE stream's least syncs in a row for lock: the header found, then the next a block's length on.
constexpr uint32_t kDqeMinSyncs = 2;

/// How many blocks back from the first lock a DQM/DQE stream's headers are looked for (settleDqeStart). A header goes
/// unconfirmed only while each block's payload holds the sync word by chance, at most one in four of the longest.
constexpr uint64_t kDqeStartBlocks = 16;

/// The highest bit position within a byte, and the mask of a bit position's place in its byte.
constexpr unsigned kLastBitOfByte = 7;

/// Bit @p pos of @p data, counting from the most significant bit of byte 0.
uint64_t bitAt(const uint8_t* data, uint64_t pos)
{
    return (data[pos >> 3] >> (kLastBitOfByte - (pos & kLastBitOfByte))) & 1u;
}

/// The 64 bits of @p data that end just before bit @p end (MSB first): what the scan's sync register holds after bit
/// @p end - 1. Needs @p end >= 64, and reads the byte holding bit @p end - 1 at most.
uint64_t bitsBefore(const uint8_t* data, uint64_t end)
{
    const uint64_t first = end - 64;
    const uint8_t* p = data + (first >> 3);
    uint64_t v = 0;
    for (int i = 0; i < 8; i++)
    {
        v = (v << 8) | p[i];
    }
    const unsigned shift = static_cast<unsigned>(first & 7);
    if (shift != 0)
    {
        v = (v << shift) | (static_cast<uint64_t>(p[8]) >> (8 - shift));
    }
    return v;
}

} // namespace

////////////////////////////////////////////////////////////////////////////////
//                          PCM BIT-LEVEL HELPERS                             //
////////////////////////////////////////////////////////////////////////////////

void FrameProcessor::derandomizeBitstream(uint8_t* data, uint64_t total_bits, uint16_t& lfsr)
{
    // Constants for RNRZ-L derandomization
    const uint16_t kLfsrMask = 0x7FFF;
    const int kTap1 = 13;
    const int kTap2 = 14;

    // Whole bytes at once. With the register above the byte in one word, the bit that is 14 (15) places above an input
    // bit is what tap 1 (tap 2) holds when that bit's turn comes: an earlier input bit, from the register or from this
    // byte. So the byte's eight output bits are one XOR of the word with itself shifted, and the register afterwards is
    // the word's low fifteen bits. Same bits out as the loop below, which is left the bits of a last part byte.
    const uint64_t whole_bytes = total_bits >> 3;
    uint32_t reg = lfsr;
    for (uint64_t b = 0; b < whole_bytes; b++)
    {
        const uint32_t word = (reg << 8) | data[b];
        data[b] = static_cast<uint8_t>(word ^ (word >> (kTap1 + 1)) ^ (word >> (kTap2 + 1)));
        reg = word & kLfsrMask;
    }
    lfsr = static_cast<uint16_t>(reg);

    for (uint64_t i = whole_bytes << 3; i < total_bits; i++)
    {
        uint32_t byte_idx = static_cast<uint32_t>(i >> 3);
        uint8_t bit_idx = static_cast<uint8_t>(kLastBitOfByte - (i & kLastBitOfByte));

        int in_bit  = (data[byte_idx] >> bit_idx) & 1;
        int lfsr_out_bit = ((lfsr >> kTap1) & 1) ^ ((lfsr >> kTap2) & 1);
        int descrambled_bit = in_bit ^ lfsr_out_bit;
        lfsr = ((lfsr << 1) | in_bit) & kLfsrMask;

        if (descrambled_bit != 0)
        {
            data[byte_idx] |= static_cast<uint8_t>(1 << bit_idx);
        }
        else
        {
            data[byte_idx] &= static_cast<uint8_t>(~(1 << bit_idx));
        }
    }
}

void FrameProcessor::invertBits(uint8_t* data, uint32_t length)
{
    for (uint32_t i = 0; i < length; i++)
    {
        data[i] = ~data[i];
    }
}

////////////////////////////////////////////////////////////////////////////////
//                       CONSTRUCTOR / DESTRUCTOR                             //
////////////////////////////////////////////////////////////////////////////////

FrameProcessor::FrameProcessor()
    : m_abort_requested(false)
{
}

FrameProcessor::~FrameProcessor() = default;

void FrameProcessor::requestAbort()
{
    m_abort_requested.store(true, std::memory_order_relaxed);
}

void FrameProcessor::setEvents(std::shared_ptr<ProcessingEvents> events)
{
    m_report.setSink(std::move(events));
}

////////////////////////////////////////////////////////////////////////////////
//                          PROCESSING                                        //
////////////////////////////////////////////////////////////////////////////////

bool FrameProcessor::process(const ProcessingParams& params, const FrameSetup* frame_setup)
{
    const bool receiver_mode = (params.mode == StreamMode::ReceiverChannelInfo);

    PacketQueue* queue = params.packetQueue;
    if (queue == nullptr)
    {
        m_report.error(streamTag(params) + "Internal error: no packet queue for stream.");
        m_report.finished(false);
        return false;
    }

    const ResolvedPcmAttrs& attrs = params.resolvedAttrs;
    if (!attrs.resolved)
    {
        m_report.error(streamTag(params) + "Internal error: PCM attributes not resolved.");
        m_report.finished(false);
        return false;
    }

    // Monotonic, so a wall-clock adjustment mid-run cannot report a negative duration.
    const auto run_start = std::chrono::steady_clock::now();

    // Initialize the in-memory result bundle for this run.
    m_result = ProcessedStreamData();
    m_result.streamLabel  = params.streamLabel;
    m_result.pcmChannelId = params.pcmChannelId;
    m_result.mode         = params.mode;

    // Cache the parameters for the hot loop and build the index-aligned
    // in-memory channel series (see buildChannelSeries).
    std::vector<const ParameterInfo*> channel_params = buildChannelSeries(frame_setup, receiver_mode);

    ScanState state = makeScanState(params, channel_params.size());

    const double delta_100ns    = attrs.delta100ns;
    // When set, the windowing clock is derived from bits processed (data rate)
    // starting at zero, rather than IRIG absolute time. See ProcessingParams.
    const bool   use_rate_clock = params.useDataRateClock;

    // Per-bit diagnostics the scan helpers don't touch.
    uint64_t total_bytes_processed = 0;
    // Byte-swap bookkeeping, reported once after the drain. See preparePacket for why a skip is possible at all.
    uint64_t total_packets         = 0;
    uint64_t swap_skipped_packets  = 0;
    bool     time_seeded           = false;

    // Bits consumed so far: the data-rate clock's time base.
    uint64_t global_bit_offset = 0;

    // This worker's private, mutable copy of the packet in flight. Queue payloads are shared
    // with every other stream on the channel and are const, but swap / invert / derandomize
    // modify in place. Reused across packets, so it settles at the largest packet and stops
    // allocating.
    std::vector<uint8_t> packet_bytes;

    // Derandomization state carried across packets.
    uint16_t lfsr_state = 0;

    m_report.log(streamTag(params) + "processing...");

    // -----------------------------------------------------------------------
    // Consume packets from the queue until the end-of-stream sentinel.
    // -----------------------------------------------------------------------
    while (true)
    {
        if (m_abort_requested.load(std::memory_order_relaxed))
        {
            reportCanceled(params);
            return false;
        }

        PacketItem item = queue->dequeue();
        if (item.endOfStream)
        {
            break;
        }

        preparePacket(item, params, packet_bytes, lfsr_state, swap_skipped_packets);
        total_packets++;

        if (!time_seeded && !use_rate_clock)
        {
            // A time before the epoch, which a valid recording cannot carry, seeds at zero.
            double seed = item.baseAbsSeconds > 0.0 ? item.baseAbsSeconds : 0.0;
            state.current_time_sample = seed;
            state.next_time_sample = seed + state.sample_period;
            time_seeded = true;
        }

        const double time_per_bit = delta_100ns * PCMConstants::k100NsToSeconds;
        // The time of bit k of this packet, on whichever clock the run uses.
        const auto time_at = [&](uint64_t k) {
            return use_rate_clock
                ? static_cast<double>(global_bit_offset + k) * time_per_bit
                : item.baseAbsSeconds + (static_cast<double>(k) * time_per_bit);
        };

        if (!scanPacket(state, packet_bytes.data(), item.packetBits, time_at, params, channel_params, total_packets))
        {
            return false;
        }

        global_bit_offset += item.packetBits;
        total_bytes_processed += static_cast<uint32_t>(packet_bytes.size());
    }

    reportSwapSkips(params, swap_skipped_packets, total_packets);

    // Flush the last set of accumulated samples.
    if (state.total_bits_in_window > 0)
    {
        const double error_rate = windowErrorRate(state);
        recordTimeSample(state.current_time_sample, state.n_samples, state.lockPercent(),
                         static_cast<double>(state.accumulated_missed_frames), error_rate, state.bitErrors(),
                         channel_params, state.channel_sums);
        state.rows_written++;
    }

    // duration_cast truncates to whole milliseconds; the completion log shows the result
    // as seconds to one decimal.
    const int64_t elapsed_ms = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - run_start).count();
    constexpr double kMsPerSec = 1000.0;

    return reportCompletion(params, state, total_bytes_processed, static_cast<double>(elapsed_ms) / kMsPerSec);
}

FrameProcessor::ScanState FrameProcessor::makeScanState(const ProcessingParams& params, std::size_t channel_count)
{
    // ---- Scan working state, seeded from the reader-resolved frame attributes ----
    const ResolvedPcmAttrs& attrs = params.resolvedAttrs;
    ScanState state;
    state.channel_sums.assign(channel_count, 0.0);
    state.sync_pat        = attrs.syncPat;
    state.sync_mask       = attrs.syncMask;
    state.word_mask       = attrs.wordMask;
    state.sync_pat_len    = attrs.syncPatLen;
    state.bits_in_frame   = attrs.bitsInFrame;
    state.words_in_frame  = attrs.wordsInFrame;
    state.word_len        = attrs.wordLen;
    state.min_syncs       = attrs.minSyncs;
    // Output windowing clock. Seeded lazily from the first packet's actual IRIG
    // timestamp by process() (not from zero) so the clock doesn't have to "catch up"
    // sample-by-sample from the IRIG day epoch to wherever the data actually starts.
    state.sample_period       = params.samplePeriodSec;
    state.current_time_sample = 0.0;
    state.next_time_sample    = state.current_time_sample + state.sample_period;
    state.frame_words = std::vector<uint64_t>(state.words_in_frame, 0);
    state.dqe              = params.mode == StreamMode::DqmDqe;
    state.dqe_payload_bits = params.dqePayloadBits;
    if (params.mode == StreamMode::BitErrorRate)
    {
        state.prn.emplace(params.prnPattern);
    }
    if (state.dqe)
    {
        // A DQE header found by search is taken only once the next is found a block's length on: with a wrong payload
        // size none ever is, and the stream reads BEP 0.5, where a single sync would
        // lock on every header the search stumbles on. What was read before the first lock is settled at it
        // (settleDqeStart).
        state.min_syncs = std::max(state.min_syncs, kDqeMinSyncs);
    }
    return state;
}

void FrameProcessor::preparePacket(const PacketItem& item, const ProcessingParams& params,
                                   std::vector<uint8_t>& packet_bytes, uint16_t& lfsr_state,
                                   uint64_t& swap_skipped_packets)
{
    if (item.payload)
    {
        packet_bytes.assign(item.payload->begin(), item.payload->end());
    }
    else
    {
        packet_bytes.clear();
    }
    uint8_t* raw_data = packet_bytes.data();
    uint32_t raw_len = static_cast<uint32_t>(packet_bytes.size());

    if (params.resolvedAttrs.needsSwap)
    {
        // SwapBytes_PcmF1 returns I106_BUFFER_OVERRUN on an odd byte count and
        // returns BEFORE touching the buffer, so that packet stays unswapped while
        // its even-length neighbors are swapped. Discarding the return - which is
        // what this did - left one stream silently carrying two different byte
        // orders, and the operator no way to see it. Count them and say so after
        // the drain (reportSwapSkips) rather than per packet, which would flood the log.
        if (SwapBytes_PcmF1(raw_data, static_cast<long>(raw_len)) != I106_OK)
        {
            swap_skipped_packets++;
        }
    }
    if (params.isInverted)
    {
        invertBits(raw_data, raw_len);
    }
    if (params.isRandomized)
    {
        derandomizeBitstream(raw_data, item.packetBits, lfsr_state);
    }
}

template <typename TimeAt>
bool FrameProcessor::scanPacket(ScanState& state, const uint8_t* raw_data, uint64_t packet_bits, const TimeAt& time_at,
                                const ProcessingParams& params,
                                const std::vector<const ParameterInfo*>& channel_params, uint64_t total_packets)
{
    // The packet is scanned in runs of bits that cannot close a window, so the per-bit work is the state machine
    // alone. A window closes when a bit's time passes its end, and time only grows along a packet, so the first
    // bit that does is found once per window instead of asked of every bit.
    constexpr uint64_t kAbortCheckMask = 0xFFFF;
    uint64_t bit_pos = 0;
    while (bit_pos < packet_bits)
    {
        if ((bit_pos & kAbortCheckMask) == 0 && m_abort_requested.load(std::memory_order_relaxed))
        {
            reportCanceled(params);
            return false;
        }

        // Time only delimits the averaging windows: every bit of the recording is counted.
        const double bit_time = time_at(bit_pos);
        // Every window is a row of the result. One leap is held to a limit below; small leaps, packet after packet,
        // add up to any number, so the rows are counted too.
        const double windows_due = (bit_time - state.next_time_sample) / state.sample_period;
        if (windows_due <= PCMConstants::kMaxWindowsPerTimeJump &&
            static_cast<double>(state.rows_written) + windows_due > params.maxResultRows)
        {
            m_report.error(streamTag(params)
                           + std::format("the stream would have more than {:.0f} windows of {} s (at packet {}): more "
                                         "than a result holds, so this stream was stopped. A recording this long "
                                         "needs a longer Average Period; otherwise its time channel is corrupt.",
                                         params.maxResultRows, state.sample_period, total_packets));
            m_report.finished(false);
            return false;
        }
        if (!closeElapsedWindows(state, bit_time, params, channel_params))
        {
            const double leap = bit_time - state.next_time_sample;
            m_report.error(streamTag(params)
                           + std::format("the recording's time jumps ahead by {:.0f} s ({:.1f} days) at packet {}, "
                                         "which is more than {:.0f} windows of {} s: the time channel looks "
                                         "corrupt, so this stream was stopped.",
                                         leap, leap / TimeConstants::kSecondsPerDay, total_packets,
                                         PCMConstants::kMaxWindowsPerTimeJump, state.sample_period));
            m_report.finished(false);
            return false;
        }

        // A run ends at the next abort check, the packet's end, or the first bit past this window's end.
        const uint64_t limit = std::min(packet_bits, (bit_pos | kAbortCheckMask) + 1);
        const uint64_t run_end = firstBitPastWindow(state.next_time_sample, bit_pos, limit, time_at);
        if (state.prn)
        {
            // Bit Error Rate: no frame, every bit compared with the sequence.
            state.prn->feed(raw_data, bit_pos, run_end);
            state.total_bits_in_window += run_end - bit_pos;
        }
        else
        {
            scanBits(state, raw_data, bit_pos, run_end, channel_params);
        }
        bit_pos = run_end;
    }
    return true;
}

void FrameProcessor::reportCanceled(const ProcessingParams& params)
{
    m_report.log(streamTag(params) + "processing canceled by user.");
    m_report.finished(false);
}

void FrameProcessor::reportSwapSkips(const ProcessingParams& params, uint64_t swap_skipped_packets,
                                     uint64_t total_packets)
{
    // Silence here is what made this hard to diagnose: the stream simply failed to sync, with nothing to distinguish
    // "wrong pattern" from "half this stream was not transformed the way you asked".
    if (swap_skipped_packets == 0)
    {
        return;
    }
    if (swap_skipped_packets == total_packets)
    {
        // Every packet skipped: the setting is inert for this stream, which is
        // worth saying plainly - the operator's choice had no effect at all.
        m_report.log(streamTag(params)
                     + std::format("all {} payloads are odd-length and cannot be "
                                   "byte-pair swapped — processed as Legacy Chapter 10 "
                                   "regardless of the setting.",
                                   swap_skipped_packets));
    }
    else
    {
        // The genuinely corrupting case: one stream, two byte orders.
        m_report.log(streamTag(params)
                     + std::format("warning: byte swap skipped on {} of {} packets "
                                   "(odd length) — mixed byte order, sync may be unreliable.",
                                   swap_skipped_packets, total_packets));
    }
}

bool FrameProcessor::closeElapsedWindows(ScanState& s, double current_time_eval,
                                         const ProcessingParams& params,
                                         const std::vector<const ParameterInfo*>& channel_params)
{
    // How many windows this closes, asked before the first is: each is a row of the result, so a clock that leaps years
    // ahead would otherwise write tens of millions of them (and an infinite time would never stop). A time that is not
    // a number closes none, as it always has.
    if ((current_time_eval - s.next_time_sample) / s.sample_period > PCMConstants::kMaxWindowsPerTimeJump)
    {
        return false;
    }

    while (s.next_time_sample < current_time_eval)
    {
        if (s.total_bits_in_window > 0)
        {
            // Bits were processed for this window — real data, whether or not any
            // frame locked. If the window was entirely out of lock (n_samples == 0)
            // its missed frames were ALREADY counted bit-by-bit by the in-stream
            // rollover in scanBits(), so we must NOT extrapolate here. Extrapolating
            // data-present dropouts double-counts and biases long-frame streams,
            // whose windows more often contain zero locked frames than short-frame
            // streams with many more frames per window.
            s.gap_frame_fraction = 0.0;
            const double error_rate = windowErrorRate(s);
            recordTimeSample(s.current_time_sample, s.n_samples, s.lockPercent(),
                             static_cast<double>(s.accumulated_missed_frames), error_rate, s.bitErrors(),
                             channel_params, s.channel_sums);
        }
        else
        {
            // Genuine recording gap: no packets at all spanned this window, so the
            // in-stream counter never ran. Extrapolate the frames that would have
            // been received from the expected data rate.
            double bit_rate = params.dataRateBps;
            if (bit_rate <= 0.0 && params.resolvedAttrs.delta100ns > 0.0)
            {
                bit_rate = PCMConstants::k100NsPerSecond / params.resolvedAttrs.delta100ns;
            }

            if (bit_rate > 0.0 && s.prn)
            {
                // Bit Error Rate: half the bits the window should have held, as bits that could not be compared, once
                // the stream has lined up (before that nothing counts).
                if (s.prn->everLinedUp())
                {
                    s.ber_bit_errors += 0.5 * s.sample_period * bit_rate;
                }
            }
            else if (bit_rate > 0.0)
            {
                double expected_bits = s.sample_period * bit_rate;
                // The part of a frame a window leaves over goes to the gap's next one, so a gap's total does not
                // depend on the window length. The tolerance keeps a sum such as ten tenths from falling short.
                const double due = s.gap_frame_fraction + expected_bits / s.bits_in_frame;
                const uint64_t extrapolated_frames = static_cast<uint64_t>(due + 1e-6);
                s.gap_frame_fraction = due - static_cast<double>(extrapolated_frames);
                s.accumulated_missed_frames += extrapolated_frames;
                s.sync_count = kNoLock; // Ensure lock is dropped during gap
                // A frame the gap cut in two is not sampled.
                if (s.minor_frame_bit_count > 0)
                {
                    s.fill = FrameFill::Waiting;
                }
                if (s.dqe)
                {
                    // Half the payload bits the window should have held: BEP 0.5, as a missed block's.
                    s.dqe_gap_blocks += extrapolated_frames;
                    s.dqe_bit_errors += 0.5 * expected_bits * dqe::unlockedShare(s.dqe_payload_bits);
                }
            }

            // Lock % is 0 during a gap, and a DQM/DQE window's BEP or a Bit Error Rate window's rate 0.5 (the worst),
            // as Frame Sync's 0% lock.
            recordTimeSample(s.current_time_sample, 0, 0.0, static_cast<double>(s.accumulated_missed_frames), 0.5,
                             s.bitErrors(), channel_params, s.channel_sums);
        }

        s.rows_written++;
        if (s.dqe && !s.dqe_grid_valid)
        {
            s.dqe_window_ends.push_back(s.bits_loaded);
        }
        s.n_samples = 0;
        s.valid_bits_in_window = 0;
        s.total_bits_in_window = 0;
        s.dqe_bep_sum = 0.0;
        s.dqe_bep_bits = 0;

        s.current_time_sample += s.sample_period;
        s.next_time_sample += s.sample_period;
    }
    return true;
}

void FrameProcessor::scanBits(ScanState& s, const uint8_t* data, uint64_t from, uint64_t to,
                              const std::vector<const ParameterInfo*>& channel_params)
{
    // The state machine runs on copies of its registers, written back once at the end. Through @p s every register is
    // a memory location the compiler must assume the frame-word store below can change, so each bit would load and
    // store them all; as locals they stay in CPU registers, which is most of what this costs.
    const uint64_t sync_pat      = s.sync_pat;
    const uint64_t sync_mask     = s.sync_mask;
    const uint64_t word_mask     = s.word_mask;
    const uint64_t sync_pat_len  = s.sync_pat_len;
    const uint32_t bits_in_frame = s.bits_in_frame;
    const uint32_t words_in_frame = s.words_in_frame;
    const uint32_t word_len      = s.word_len;
    const uint32_t min_syncs     = s.min_syncs;
    uint64_t* const frame_words  = s.frame_words.data();

    uint64_t test_word                = s.test_word;
    uint64_t bits_loaded              = s.bits_loaded;
    uint32_t minor_frame_bit_count    = s.minor_frame_bit_count;
    uint32_t minor_frame_word_count   = s.minor_frame_word_count;
    uint32_t data_word_bit_count      = s.data_word_bit_count;
    FrameFill fill                    = s.fill;
    uint64_t sync_count               = s.sync_count;
    uint64_t accumulated_missed       = s.accumulated_missed_frames;
    uint64_t valid_bits               = s.valid_bits_in_window;
    const bool dqe                    = s.dqe;
    double   block_bep                = s.dqe_block_bep;
    double   bep_sum                  = s.dqe_bep_sum;
    uint64_t bep_bits                 = s.dqe_bep_bits;
    uint32_t grid_offset              = s.dqe_grid_offset;
    bool     grid_valid               = s.dqe_grid_valid;
    uint64_t first_lock_bit           = 0;   // the stream's bit that made its first DQE lock, when these bits hold it
    constexpr uint32_t kDqmEnd        = dqe::kAfterSyncBits;   // where in a frame the DQM's last bit is

    // Skipping through a frame is done for words the 64-bit register holds whole.
    const bool can_skip = word_len >= 1 && word_len <= 64;
    // A frame's words are read only for the parameters taken from them (Receiver SNR). With none (Frame Sync Lock) the
    // words are counted as ever, since the count drives the frame's state, and not stored.
    const bool keep_words = !channel_params.empty();
    constexpr uint64_t kSmallestSkip = 16;

    uint64_t pos = from;
    while (pos < to)
    {
        // In lock, a frame's bits between one boundary and the next change nothing a bit at a time would: a match
        // there is off phase, so it is ignored and not counted as a sync found, and no lock decision falls there. Each
        // such bit only counts (as in lock, as a bit), moves the frame position, and shifts into the register, from
        // which the frame's words are taken as they complete. Everything but the last bit before the boundary is done
        // here at once, from the bits themselves. The boundary bit and what follows it go through the loop below as
        // ever. At a run's start the frame is wherever it was, and at a packet's too: its first 64 bits go through the
        // loop, since the register before them is not in this data, and the frame they are in is skipped from there.
        if (can_skip && (minor_frame_bit_count == 0 || pos == from || pos == 64)
            && pos >= 64 && sync_count != kNoLock
            && sync_count >= min_syncs && bits_loaded >= sync_pat_len && minor_frame_bit_count + 1 < bits_in_frame
            && data_word_bit_count < word_len
            && (fill != FrameFill::Collecting || minor_frame_word_count < words_in_frame))
        {
            const uint64_t n = std::min<uint64_t>(bits_in_frame - 1 - minor_frame_bit_count, to - pos);
            if (n >= kSmallestSkip)
            {
                valid_bits += n;
                bits_loaded += n;

                if (fill == FrameFill::Collecting)
                {
                    // Words complete every word_len bits until the frame has them all (then collecting stops).
                    const uint64_t words_left = words_in_frame - minor_frame_word_count;
                    const uint64_t bits_seen  = data_word_bit_count + n;
                    const uint64_t completed  = std::min<uint64_t>(words_left, bits_seen / word_len);
                    for (uint64_t t = 0; keep_words && t < completed; t++)
                    {
                        frame_words[minor_frame_word_count - 1 + t] =
                            bitsBefore(data, pos + (word_len - data_word_bit_count) + t * word_len);
                    }
                    if (completed == words_left)
                    {
                        minor_frame_word_count = words_in_frame;
                        data_word_bit_count    = 0;
                        fill                   = FrameFill::Complete;
                    }
                    else
                    {
                        minor_frame_word_count += static_cast<uint32_t>(completed);
                        data_word_bit_count = static_cast<uint32_t>(bits_seen - completed * word_len);
                    }
                }

                if (dqe)
                {
                    // The frame positions these bits take are minor_frame_bit_count + 1 to + n.
                    const uint64_t first = uint64_t{minor_frame_bit_count} + 1;
                    const uint64_t last  = uint64_t{minor_frame_bit_count} + n;
                    if (first <= kDqmEnd && kDqmEnd <= last)
                    {
                        block_bep = readDqeHeader(s, bitsBefore(data, pos + (kDqmEnd - minor_frame_bit_count)));
                    }
                    const uint64_t weighted_from = std::max<uint64_t>(first, kDqmEnd + 1);
                    if (last >= weighted_from)
                    {
                        bep_sum  += block_bep * static_cast<double>(last - weighted_from + 1);
                        bep_bits += last - weighted_from + 1;
                    }
                }

                minor_frame_bit_count += static_cast<uint32_t>(n);
                test_word = bitsBefore(data, pos + n);
                pos += n;
                continue;
            }
        }

        const uint64_t bit_val = bitAt(data, pos);

        test_word = (test_word << 1) | bit_val;
        bits_loaded++;
        minor_frame_bit_count++;

        if (minor_frame_bit_count > bits_in_frame)
        {
            accumulated_missed++;
            sync_count = kNoLock; // Loss of lock
            minor_frame_bit_count = 1; // Roll over to continuously track missed frames
            // The words are collected afresh from here: the sync that ends this frame may lock at once, and its
            // words must be its own, not the ones read before the sync that was missed.
            if (fill != FrameFill::Waiting)
            {
                fill                   = FrameFill::Collecting;
                minor_frame_word_count = 1;
                data_word_bit_count    = 0;
            }
        }

        const bool in_lock = (sync_count != kNoLock) && (sync_count >= min_syncs);

        // DQM/DQE: in lock, the header is read where its DQM ends, and every later bit of the frame is its block's.
        if (dqe && in_lock)
        {
            if (minor_frame_bit_count == kDqmEnd)
            {
                block_bep = readDqeHeader(s, test_word);
            }
            else if (minor_frame_bit_count > kDqmEnd)
            {
                bep_sum += block_bep;
                bep_bits++;
            }
        }

        // Check for sync word
        const bool sync_match = bits_loaded >= sync_pat_len && (test_word & sync_mask) == sync_pat;
        if (dqe && !grid_valid)
        {
            noteDqeCandidate(s, bits_loaded, test_word, sync_match);
        }

        // In LOCK state, ignore false positives (off-phase matches). Only process
        // sync matches at the exact expected frame boundary so that PRN data patterns
        // cannot disrupt word collection.
        const bool at_boundary = (minor_frame_bit_count == bits_in_frame);
        // DQM/DQE: out of lock, a header on the block grid last held is a block boundary however the search has moved
        // the frame since (dqe_grid_offset).
        const bool on_held_grid = dqe && grid_valid && !in_lock && !at_boundary &&
                                  (uint64_t{minor_frame_bit_count} + grid_offset) % bits_in_frame == 0;
        if (sync_match && (!in_lock || at_boundary))
        {
            // Every match of the search, and in lock the ones on their frame boundary.
            s.total_syncs_found++;
            if (on_held_grid)
            {
                sync_count  = min_syncs;
                grid_offset = 0;
                s.boundary_syncs++;
            }
            else if (at_boundary)
            {
                // DQE blocks are all one length, so a header where the last lost one's spacing puts the next is as
                // good as confirmed: it locks at once, and a missed header costs its own block alone. Otherwise the
                // first sync after a loss counts as one, as an off-phase one does, so a stream that needs one is in
                // lock again at once. Before the first DQE lock there is no spacing to go by, only a count from the
                // stream's first bit: there it is a first header, to be confirmed.
                sync_count = sync_count != kNoLock ? sync_count + 1 : (dqe && grid_valid ? min_syncs : 1);
                s.boundary_syncs++;
                if (dqe && sync_count >= min_syncs)
                {
                    grid_offset = 0;
                    if (!grid_valid)
                    {
                        first_lock_bit = bits_loaded;
                    }
                    grid_valid  = true;
                }
            }
            else
            {
                if (dqe)
                {
                    // The frame restarts here; the held grid is where it was.
                    grid_offset =
                        static_cast<uint32_t>((uint64_t{minor_frame_bit_count} + grid_offset) % bits_in_frame);
                }
                // Off-phase acquisition: a sync match that is NOT on a frame boundary.
                // boundary_syncs is deliberately not incremented here - it used to be,
                // which made the failure diagnostic report an off-phase match as
                // "boundary-aligned" and told operators the opposite of the truth.
                sync_count = 1;
            }

            // Only extract a sample once the sync match is boundary-aligned; an
            // off-phase match (re-acquiring lock) must not be treated as a confirmed
            // frame, or PRN data can be sampled as if it were locked.
            if (at_boundary && sync_count >= min_syncs && fill == FrameFill::Complete)
            {
                for (std::size_t i = 0; i < channel_params.size(); i++)
                {
                    const ParameterInfo* param = channel_params[i];
                    if (param->word >= 0 &&
                        param->word < static_cast<int>(words_in_frame))
                    {
                        int64_t raw_value = static_cast<int64_t>(frame_words[param->word] & word_mask);
                        // Accumulate RAW counts; calibration (linear or non-linear)
                        // is applied once to the windowed average in
                        // recordTimeSample(). Averaging raw first is required for
                        // the non-linear profile: the profile maps averaged-raw ->
                        // true dB, so mean(interpolate(raw)) would bias each plateau
                        // off the true step value. For linear cal the two orders are
                        // identical.
                        s.channel_sums[i] += static_cast<double>(raw_value);
                    }
                }

                s.n_samples++;
                s.total_frames_extracted++;
            }

            minor_frame_bit_count = 0;
            minor_frame_word_count = 1;
            data_word_bit_count = 0;
            fill = FrameFill::Collecting;
        }
        else
        {
            // Accumulate data word bits between sync patterns. A match ignored in lock is one of them: it is data that
            // happens to look like the sync, and its bit belongs to the word being read. Leaving it out (as this did)
            // read every later word of the frame one bit late.
            if (fill == FrameFill::Collecting)
            {
                data_word_bit_count++;
                if (data_word_bit_count >= word_len)
                {
                    if (keep_words && minor_frame_word_count - 1 < words_in_frame)
                    {
                        frame_words[minor_frame_word_count - 1] = test_word;
                    }
                    data_word_bit_count = 0;
                    minor_frame_word_count++;
                }

                if (minor_frame_word_count >= words_in_frame)
                {
                    fill = FrameFill::Complete;
                }
            }
        }

        if (in_lock) {
            valid_bits++;
        }
        pos++;
    }

    s.test_word                = test_word;
    s.bits_loaded               = bits_loaded;
    s.minor_frame_bit_count     = minor_frame_bit_count;
    s.minor_frame_word_count    = minor_frame_word_count;
    s.data_word_bit_count       = data_word_bit_count;
    s.fill                      = fill;
    s.sync_count                = sync_count;
    s.accumulated_missed_frames = accumulated_missed;
    s.valid_bits_in_window      = valid_bits;
    s.total_bits_in_window     += to - from;
    s.dqe_block_bep             = block_bep;
    s.dqe_bep_sum               = bep_sum;
    s.dqe_bep_bits              = bep_bits;
    s.dqe_grid_offset           = grid_offset;
    s.dqe_grid_valid            = grid_valid;
    if (first_lock_bit != 0)
    {
        settleDqeStart(s, first_lock_bit, s.bits_loaded - s.total_bits_in_window);
    }
}

void FrameProcessor::noteDqeCandidate(ScanState& s, uint64_t bits_seen, uint64_t sync_register, bool sync_match)
{
    // Candidates are in order, so the ones still without their fields are the last few.
    for (auto c = s.dqe_candidates.rbegin(); c != s.dqe_candidates.rend() && !c->read; ++c)
    {
        if (bits_seen == c->sync_end + dqe::kAfterSyncBits)
        {
            c->fields = sync_register;
            c->read   = true;
        }
    }
    if (sync_match)
    {
        s.dqe_candidates.push_back({.sync_end = bits_seen});
        while (s.dqe_candidates.front().sync_end + kDqeStartBlocks * s.bits_in_frame < bits_seen)
        {
            s.dqe_candidates.pop_front();
        }
    }
}

void FrameProcessor::settleDqeStart(ScanState& s, uint64_t lock_bit, uint64_t window_start)
{
    // A stretch of the stream's bits, and what each stands for: a missed block's bit or a read block's bit past its
    // DQM, weighted as closeDqeWindow does. The bits in no stretch (the part block at the start, and a read header's
    // fields) stand for nothing.
    struct Stretch
    {
        uint64_t from = 0, to = 0;
        double   bep = 0.5;
        bool     read = false;
    };
    const uint64_t frame = s.bits_in_frame;
    // The blocks run back from the lock, each here from its sync word's end to the next's.
    const uint64_t whole_blocks = (lock_bit - dqe::kSyncBits) / frame;
    const uint64_t looked_at    = std::min(whole_blocks, kDqeStartBlocks);
    const uint64_t looked_from  = lock_bit - looked_at * frame;
    uint64_t blocks_missed       = whole_blocks - looked_at;
    std::vector<Stretch> stretches;
    if (looked_at < whole_blocks)
    {
        stretches.push_back({.from = lock_bit - whole_blocks * frame, .to = looked_from});
    }
    for (uint64_t start = looked_from; start < lock_bit; start += frame)
    {
        const auto header = std::find_if(s.dqe_candidates.begin(), s.dqe_candidates.end(),
                                         [start](const auto& c) { return c.sync_end == start; });
        if (header == s.dqe_candidates.end())
        {
            stretches.push_back({.from = start, .to = start + frame});
            blocks_missed++;
            continue;
        }
        stretches.push_back({.from = start + dqe::kAfterSyncBits, .to = start + frame,
                             .bep = readDqeHeader(s, header->fields), .read = true});
    }
    // The block that made the lock has its header read, always: what a window with nothing but the part block reads.
    const double nearest = stretches.back().bep;

    const double in_lock_share  = dqe::inLockShare(s.dqe_payload_bits);
    const double unlocked_share = dqe::unlockedShare(s.dqe_payload_bits);

    // The windows already recorded, their running total built again from the first.
    double   old_total = 0.0;
    double   total     = 0.0;
    uint64_t from      = 0;
    for (std::size_t k = 0; k < s.dqe_window_ends.size(); k++)
    {
        const uint64_t to    = s.dqe_window_ends[k];
        const double   added = m_result.estimatedBitErrors[k] - old_total;
        old_total            = m_result.estimatedBitErrors[k];
        if (to == from)
        {
            total += added;   // a window with no bits: a gap, as it was
        }
        else
        {
            double errors = 0.0;
            double weight = 0.0;
            for (const Stretch& r : stretches)
            {
                const uint64_t first = std::max(from, r.from);
                const uint64_t last  = std::min(to, r.to);
                if (first < last)
                {
                    const double bits = static_cast<double>(last - first) * (r.read ? in_lock_share : unlocked_share);
                    errors += r.bep * bits;
                    weight += bits;
                }
            }
            m_result.bep[k] = weight > 0.0 ? errors / weight : nearest;
            total += errors;
        }
        m_result.estimatedBitErrors[k] = total;
        from = to;
    }
    s.dqe_bit_errors = total;

    // The open window: what is not a missed block's is no longer out of lock.
    uint64_t missed = 0;
    for (const Stretch& r : stretches)
    {
        const uint64_t first = std::max(window_start, r.from);
        if (first >= r.to)
        {
            continue;
        }
        if (r.read)
        {
            s.dqe_bep_sum += r.bep * static_cast<double>(r.to - first);
            s.dqe_bep_bits += r.to - first;
        }
        else
        {
            missed += r.to - first;
        }
    }
    s.valid_bits_in_window += lock_bit - window_start - missed;

    // The scan counted frame lengths from the stream's first bit, not from a block's.
    s.accumulated_missed_frames = s.dqe_gap_blocks + blocks_missed;

    s.dqe_candidates.clear();
    s.dqe_window_ends.clear();
}

double FrameProcessor::readDqeHeader(ScanState& s, uint64_t sync_register)
{
    // The register's low 32 bits are the header's after the sync word: reserved and version, then the DQM.
    std::array<std::uint8_t, dqe::kHeaderBytes> bytes{};
    for (std::size_t i = 0; i < 4; i++)
    {
        bytes[2 + i] = static_cast<std::uint8_t>(sync_register >> (8 * (3 - i)));
    }
    const dqe::Header header = dqe::decodeHeader(bytes);
    s.dqe_headers++;
    if (header.reserved != 0)
    {
        s.dqe_reserved_set++;
    }
    if (header.version > dqe::kVersion106_22)
    {
        s.dqe_unknown_version++;
    }
    return dqe::bepFromDqm(header.dqm);
}

double FrameProcessor::closeDqeWindow(ScanState& s)
{
    // A bit in lock past a DQM stands for part of a payload bit, and a bit out of lock for a smaller part (dqe.h).
    const double in_lock_share = dqe::inLockShare(s.dqe_payload_bits);
    const double unlocked_share = dqe::unlockedShare(s.dqe_payload_bits);
    const double unlocked_payload =
        static_cast<double>(s.total_bits_in_window - s.valid_bits_in_window) * unlocked_share;
    const double errors = s.dqe_bep_sum * in_lock_share + 0.5 * unlocked_payload;
    const double weight = static_cast<double>(s.dqe_bep_bits) * in_lock_share + unlocked_payload;
    s.dqe_bit_errors += errors;
    if (weight > 0.0)
    {
        return errors / weight;
    }
    // In lock, but none of its bits past a DQM (a window shorter than a header): the block's own BEP.
    return s.valid_bits_in_window > 0 ? s.dqe_block_bep : 0.5;
}

double FrameProcessor::closeBerWindow(ScanState& s)
{
    const PrnBitCheck::Counts window = s.prn->takeWindow();
    s.ber_bit_errors += window.bitErrors();
    m_result.mostBitsCounted = std::max(m_result.mostBitsCounted, static_cast<double>(window.counted()));
    return window.errorRate();
}

double FrameProcessor::windowErrorRate(ScanState& s)
{
    if (s.dqe)
    {
        return closeDqeWindow(s);
    }
    return s.prn ? closeBerWindow(s) : 0.0;
}

std::vector<const ParameterInfo*> FrameProcessor::buildChannelSeries(const FrameSetup* frame_setup, bool receiver_mode)
{
    std::vector<const ParameterInfo*> channel_params;
    if (receiver_mode && frame_setup != nullptr)
    {
        channel_params.reserve(frame_setup->length());
        for (int i = 0; i < frame_setup->length(); i++)
        {
            channel_params.push_back(frame_setup->getParameter(i));
        }
    }

    // Build the in-memory channel series, index-aligned to channel_params.
    m_result.channels.reserve(channel_params.size());
    for (const auto* param : channel_params)
    {
        ProcessedChannelSeries series;
        series.name = param->name;
        series.word = param->word;
        m_result.channels.push_back(std::move(series));
    }
    return channel_params;
}

std::string FrameProcessor::streamTag(const ProcessingParams& params)
{
    // Every message a worker emits carries this. Streams are processed by parallel
    // workers writing into one shared log, so their output interleaves in an order
    // that is not even deterministic between runs; without an identity, four
    // failure reports are indistinguishable from each other.
    //
    // The channel ID leads because that is what the operator configured the stream
    // by. The label is appended only when it adds something - buildStreamJob falls
    // back to "Ch <id>" when TMATS gives no name, and "[CH 13 Ch 13]" is noise.
    const std::string& label = params.streamLabel;
    const std::string fallback = "Ch " + std::to_string(params.pcmChannelId);
    if (label.empty() || label == fallback)
        return std::format("[CH {}] ", params.pcmChannelId);
    return std::format("[CH {} {}] ", params.pcmChannelId, label);
}

std::string FrameProcessor::syncSpec(const ScanState& d)
{
    // The pattern is printed (ScanState says why); the mask is all-ones on every ordinary configuration, so it appears
    // only when it is actually constraining something.
    if (d.sync_mask == fullSyncMask(static_cast<int>(d.sync_pat_len)))
    {
        return std::format("pattern 0x{:X} ({} bits)", d.sync_pat, d.sync_pat_len);
    }
    return std::format("pattern 0x{:X} ({} bits, mask 0x{:X})", d.sync_pat, d.sync_pat_len,
                       d.sync_mask);
}

bool FrameProcessor::reportCompletion(const ProcessingParams& params, const ScanState& d,
                                      uint64_t total_bytes_processed, double elapsed_sec)
{
    const std::string tag = streamTag(params);
    if (d.dqe)
    {
        return reportDqeCompletion(tag, d, total_bytes_processed, elapsed_sec);
    }
    if (d.prn)
    {
        return reportBerCompletion(tag, params, d, total_bytes_processed, elapsed_sec);
    }

    m_report.log(tag + std::format("{} bytes processed, {} syncs found, {} frames extracted.",
                                   total_bytes_processed, d.total_syncs_found,
                                   d.total_frames_extracted));

    // Both failures report on ONE line. The operators of this application know their
    // own formats, so the log's job is to state what was configured and what came of
    // it - not to explain frame sync or to go looking for a setting that might work.
    // syncSpec() is kept because the pattern is the one field that distinguishes two
    // otherwise identical-looking configurations (PRN-11 and PRN-15 are both 32 bits).
    if (d.total_syncs_found == 0)
    {
        m_report.error(tag + std::format("no frame sync found — {}, {} bits/frame.",
                                         syncSpec(d), d.bits_in_frame));
        m_report.finished(false);
        return false;
    }

    if (d.total_frames_extracted == 0)
    {
        m_report.error(tag + std::format("sync found but no frames extracted — {}, {} "
                                         "bits/frame; {} syncs, {} boundary-aligned.",
                                         syncSpec(d), d.bits_in_frame, d.total_syncs_found,
                                         d.boundary_syncs));
        m_report.finished(false);
        return false;
    }

    m_report.log(tag + std::format("complete — {} samples extracted, elapsed {:.1f}s.",
                                   d.rows_written, elapsed_sec));

    m_report.finished(true);
    return true;
}

bool FrameProcessor::reportDqeCompletion(const std::string& tag, const ScanState& d, uint64_t total_bytes_processed,
                                         double elapsed_sec)
{
    // Headers read against the blocks the bits could hold: with a wrong payload size no second header is where one is
    // expected, the whole stream reads BEP 0.5, and nothing but this line says why.
    // The bits may end in a part block whose header was read: it is a block of theirs too.
    const uint64_t blocks_expected =
        std::max(total_bytes_processed * 8 / (d.dqe_payload_bits + dqe::kHeaderBits), d.dqe_headers);
    const std::string spec = std::format("sync word 0x{:04X}, {}-bit payload", d.sync_pat, d.dqe_payload_bits);
    m_report.log(tag + std::format("{} bytes processed: {} DQE headers read in lock of {} blocks the bits hold, {} "
                                   "blocks missed.",
                                   total_bytes_processed, d.dqe_headers, blocks_expected,
                                   d.accumulated_missed_frames));
    if (d.dqe_reserved_set > 0 || d.dqe_unknown_version > 0)
    {
        m_report.log(tag + std::format("{} DQE headers with reserved bits set, {} with a version this does not know.",
                                       d.dqe_reserved_set, d.dqe_unknown_version));
    }
    if (d.total_syncs_found == 0)
    {
        m_report.error(tag + std::format("no DQE sync word found — {}.", spec));
        m_report.finished(false);
        return false;
    }
    if (d.dqe_headers == 0)
    {
        m_report.error(tag + std::format("DQE sync word found but no header read in lock — {}; {} syncs, "
                                         "{} a block apart. Is the payload size right?",
                                         spec, d.total_syncs_found, d.boundary_syncs));
        m_report.finished(false);
        return false;
    }
    m_report.log(tag + std::format("complete — {} samples extracted, elapsed {:.1f}s.", d.rows_written,
                                   elapsed_sec));
    m_report.finished(true);
    return true;
}

bool FrameProcessor::reportBerCompletion(const std::string& tag, const ProcessingParams& params, const ScanState& d,
                                         uint64_t total_bytes_processed, double elapsed_sec)
{
    const char* const pattern = params.prnPattern == PrnPattern::Prn11 ? "PRN11" : "PRN15";
    const PrnBitCheck::Counts all = d.prn->totals();
    m_report.log(tag + std::format("{} bytes processed: {} bit errors in {} bits compared with {}, {} bits not "
                                   "compared, lined up {} time(s).",
                                   total_bytes_processed, all.errors, all.compared, pattern, all.notCompared,
                                   d.prn->lineUps()));
    if (!d.prn->everLinedUp())
    {
        // Nothing was compared, so there is no rate to give. Inverted data never obeys the sequence's rule, which is
        // the likeliest reason on a link that does carry it.
        m_report.error(tag + std::format("no stretch of the stream follows {}, so no bit was compared. Is the data "
                                         "inverted or randomized, or another pattern?",
                                         pattern));
        m_report.finished(false);
        return false;
    }
    m_report.log(tag + std::format("complete — {} samples extracted, elapsed {:.1f}s.", d.rows_written,
                                   elapsed_sec));
    m_report.finished(true);
    return true;
}

void FrameProcessor::recordTimeSample(double current_time_sample,
                                      int n_samples,
                                      double lock_percentage,
                                      double accumulated_missed_frames,
                                      double error_rate,
                                      double bit_errors,
                                      const std::vector<const ParameterInfo*>& channel_params,
                                      std::vector<double>& channel_sums)
{
    // Store the absolute IRIG seconds; the plot derives DOY/HH:MM:SS from this.
    m_result.timesSec.push_back(current_time_sample);

    // Frame-sync lock percentage and missed-frame accumulation are only
    // meaningful for FrameSyncLockStats streams. Receiver (SNR) streams are
    // fed from a separate piece of equipment and are always considered
    // locked, so no lock series is produced for them.
    if (m_result.mode == StreamMode::FrameSyncLockStats)
    {
        m_result.lockPercent.push_back(lock_percentage);
        m_result.accumulatedMissedFrames.push_back(accumulated_missed_frames);
    }
    // A DQM/DQE stream has its BEP and its running total of estimated errors instead (no lock % of its own).
    if (m_result.mode == StreamMode::DqmDqe)
    {
        m_result.bep.push_back(error_rate);
        m_result.estimatedBitErrors.push_back(bit_errors);
    }
    // A Bit Error Rate stream has its measured rate and its running total of counted errors.
    if (m_result.mode == StreamMode::BitErrorRate)
    {
        m_result.bitErrorRate.push_back(error_rate);
        m_result.countedBitErrors.push_back(bit_errors);
    }

    // channel_params is index-aligned to m_result.channels (built by buildChannelSeries()).
    // channel_sums holds the running sum of RAW counts for this window; calibration
    // is applied here, once, to the windowed average — see the sampling loop for
    // why averaging precedes calibration (required for non-linear profiles).
    // n_samples can be 0 for a window that produced no extracted frames (a
    // recording gap, or an SNR window entirely out of lock); emit 0 in that case
    // rather than calibrating a meaningless zero average.
    for (int i = 0; i < intSize(channel_params); i++)
    {
        const ParameterInfo* param = channel_params[i];
        double value = 0.0;
        if (n_samples > 0)
        {
            const double mean_raw = channel_sums[i] / n_samples;
            value = param->profile.valid
                ? interpolateCalibration(mean_raw, param->profile)
                : (mean_raw + param->scale) * param->slope;
        }
        m_result.channels[i].values.push_back(value);
        channel_sums[i] = 0;
    }
}
