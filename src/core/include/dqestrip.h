/**
 * @file dqestrip.h
 * @brief Strip DQM/DQE Header: a recording written again without its DQE headers (version 4.0, phase 7).
 *
 * The inverse of the test-data
 * generator's wrapping (tests/tools/dqegen): every packet keeps its own time tag and loses only the 48-bit headers it
 * held, so every bit left keeps its time. The TMATS bit rate falls by N / (N + 48) to match, unless it never counted
 * the headers (rateLeavesHeadersOut), when it is already the stripped stream's. Nothing is analyzed.
 *
 * - A channel of DQE frames, recorded as PCM Format 1 throughput, is cut by spacing (decided 2026-12-20, for the
 *   timing: "whatever we need to do to keep the timing synchronized and provide the most accurate data"). The headers
 *   are found by a search for the sync word, plain or inverted, in either byte order, confirmed at three headers a
 *   block apart.
 *   From there every expected place is cut, damaged or not: misses never end the lock. The spacing moves only when
 *   the sync word is confirmed off it within half a block of where a header was due (a slip, a gap in the
 *   recording), or a payload after it (a dropped header: nothing is cut there), and then that header is cut instead,
 *   so no payload bit is taken for a header. The stretch
 *   before the first header found is cut on the same spacing, back as far as the strip still holds it (kHoldBlocks).
 * - Every other packet is copied byte for byte, in the order it came.
 */

#ifndef DQESTRIP_H
#define DQESTRIP_H

#include <atomic>
#include <cstdint>
#include <deque>
#include <filesystem>
#include <functional>
#include <memory>
#include <mutex>
#include <span>
#include <string>
#include <thread>
#include <vector>

#include "dqe.h"

class ProcessingEvents;

namespace dqestrip {

/// How many blocks of a channel the strip holds before its first header is found, so that the stretch
/// before it can be cut on the same spacing. Bits older than that are copied as they are.
inline constexpr std::uint64_t kHoldBlocks = 256;

/// The TMATS text with channel @p channelId's bit rate (the P-x\D2 its data link names) multiplied by
/// @p numerator / @p denominator and rounded to a whole number (irig106 reads the field as one). False, the text
/// unchanged, when the channel, its data link or its bit rate is not there.
[[nodiscard]] bool scaleTmatsBitRate(std::string& tmats, int channelId, std::uint32_t numerator,
                                     std::uint32_t denominator, std::uint32_t& oldRate, std::uint32_t& newRate);

/// A channel's real bit rate, from its packets' time tags: a packet's bits over the time to the next packet.
class RateMeter
{
public:
    /// The next packet: its data bits and its relative time (10 MHz).
    void add(std::uint64_t bits, std::uint64_t relativeTime);
    /// Bits per second over every packet interval within half of the median one's rate, so that a gap in the recording
    /// or a clock that jumps counts for nothing. 0 with too few packets to say (kMinIntervals).
    [[nodiscard]] double bitsPerSecond() const;

    static constexpr std::size_t kMinIntervals = 8;

private:
    struct Interval
    {
        std::uint64_t bits  = 0;
        std::uint64_t ticks = 0;
    };
    std::vector<Interval> m_intervals;
    std::uint64_t         m_bits = 0;  ///< The last packet's.
    std::uint64_t         m_time = 0;
    bool                  m_any  = false;
};

/// Whether a TMATS bit rate is the payload's alone, the 48-bit headers not counted: @p measuredRate, the stream's own
/// with its headers, is then (N + 48) / N of it. A recorder set up with the link's rate states it so (the lab
/// recordings of 2026-12-22). False when it is not clearly so, an unmeasured rate (0) included.
[[nodiscard]] bool rateLeavesHeadersOut(std::uint32_t statedRate, double measuredRate, std::uint32_t payloadBits);

/// What the strip did to one channel.
struct ChannelReport
{
    int           channelId    = 0;
    bool          locked       = false;  ///< A header was found.
    bool          swapped      = false;  ///< The headers were found with each pair of bytes swapped.
    bool          inverted     = false;  ///< The headers were found inverted.
    std::uint64_t headersCut   = 0;
    std::uint64_t bySpacing    = 0;      ///< Of those, cut where the spacing put them, no sync word there.
    std::uint64_t moves        = 0;      ///< Times the spacing moved to a header found off it.
    std::uint64_t unlockedBits = 0;      ///< Bits copied as they were, no header found near them.
    std::uint64_t padBits      = 0;      ///< Zero bits that end the channel's last packet on a word.
    std::uint32_t oldRate      = 0;      ///< The TMATS bit rate before and after (the same when it never counted the
                                         ///< headers); 0 when the TMATS gives none.
    std::uint32_t newRate      = 0;
};

/// A channel's headers found and cut, one packet at a time. Packets go in with push() in the order they
/// come, their data in the recording's byte order; each comes out with take() once every cut that touches it is
/// decided, a little later (about three blocks, or kHoldBlocks before the first header).
class ChannelStripper
{
public:
    explicit ChannelStripper(const dqe::Settings& settings);

    /// A packet's data, after its channel-specific word.
    void push(std::span<const std::uint8_t> data);
    /// No more packets: every cut is decided with the bits there are.
    void finish();
    /// Whether the oldest packet not yet taken can be taken.
    [[nodiscard]] bool ready() const;
    /// The oldest packet's data without the headers it held, in the recording's byte order, a whole number of
    /// 16-bit words (bits that do not fill one go into the next packet; the last is filled with zeros).
    [[nodiscard]] std::vector<std::uint8_t> take();
    [[nodiscard]] std::size_t pending() const { return m_packets.size(); }
    /// The bytes of the stream held now, in one order.
    [[nodiscard]] std::size_t held() const { return active().size(); }

    /// What the cutting has counted so far: every field but the channel and the rates.
    [[nodiscard]] const ChannelReport& report() const { return m_report; }

private:
    struct Packet
    {
        std::uint64_t start = 0;  ///< Its first and one past its last bit in the stream.
        std::uint64_t end   = 0;
        bool          swap  = false;  ///< Swapped into the stream's order on the way in (an even length).
    };

    /// The stream in the order the headers were found in (before then, both orders are the same length).
    [[nodiscard]] const std::vector<std::uint8_t>& active() const { return m_stream[m_locked ? m_order : 0]; }
    [[nodiscard]] std::uint64_t streamEnd() const { return m_base + 8 * active().size(); }
    [[nodiscard]] bool bits16(int order, std::uint64_t at, std::uint16_t& value) const;
    [[nodiscard]] bool syncAt(int order, bool inverted, std::uint64_t at) const;
    [[nodiscard]] bool confirmed(int order, bool inverted, std::uint64_t at, bool final) const;
    void advance(bool final);
    [[nodiscard]] bool tryLock(bool final);
    void lockAt(int order, bool inverted, std::uint64_t at);
    void cut(std::uint64_t at, bool bySpacing);
    void appendBits(std::uint64_t from, std::uint64_t to);
    void trim();

    std::uint16_t m_sync;
    std::uint64_t m_period;  ///< A block: payload and header.

    std::vector<std::uint8_t> m_stream[2];  ///< The stream as read, and with each pair of bytes swapped.
    std::uint64_t             m_base = 0;   ///< The stream bit m_stream[x][0] holds: up to half is let go of already.
    std::deque<Packet>        m_packets;
    std::deque<std::uint64_t> m_cuts;       ///< Where each header decided and not yet taken starts.

    bool          m_locked   = false;
    bool          m_finished = false;
    int           m_order    = 0;  ///< 1: swapped. Before the lock both orders are kept.
    bool          m_inverted = false;
    std::uint64_t m_expected = 0;  ///< Where the next header is due.
    std::uint64_t m_decided  = 0;  ///< Every cut before this bit is decided.
    std::uint64_t m_scan_from = 0;  ///< Before the lock: where the search goes on.

    std::vector<std::uint8_t> m_out;       ///< Stripped bits not yet in a packet, most significant first.
    std::uint64_t             m_out_bits = 0;
    ChannelReport             m_report;
};

/// The most bytes of packets the strip holds while they wait their turn. Packets are written in the recording's order,
/// and a stripped channel's packet is decided a few blocks late, so the packets behind it wait: a megabyte or two.
/// When the channel stops part-way through the recording its last packets are decided only at the end, and everything
/// after them waited in memory, a whole recording's worth. Past this the strip fails and says which channel.
inline constexpr std::uint64_t kMaxQueuedBytes = 1024ull * 1024ull * 1024ull;

/// A channel to strip, as the dialog gives it.
struct ChannelRequest
{
    int           channelId = 0;
    dqe::Settings settings;  ///< The sync word its headers are found by, and their spacing.
};

/// Why @p channels cannot be stripped together, or empty: "Channel 2: asked for more than once." One channel has one
/// sync word and one payload size, and its packets would go to one request only.
[[nodiscard]] std::string repeatedChannelError(const std::vector<ChannelRequest>& channels);

struct Request
{
    std::filesystem::path       input;
    std::filesystem::path       output;
    std::vector<ChannelRequest> channels;
    /// The most bytes of packets that may wait to be written (see kMaxQueuedBytes). A test lowers it.
    std::uint64_t               maxQueuedBytes = kMaxQueuedBytes;
};

/// Strips @p request.input into @p request.output on the calling thread. @p cancel is read between packets. False
/// with @p error on failure or a cancel (whose error is empty). The recording is written beside the output under a
/// name of its own (the output's, sixteen random hex digits and ".part") and given the output's once it is whole: a
/// cancel or a failure removes that file and leaves a file that had the output's name as it was. @p progress hears 0
/// to 100. Bytes between packets that are no packet are left out, as an analysis steps over them, and counted in
/// @p skippedBytes when it is given.
[[nodiscard]] bool strip(const Request& request, std::vector<ChannelReport>& reports, std::string& error,
                         const std::atomic<bool>& cancel, const std::function<void(int)>& progress,
                         std::uint64_t* skippedBytes = nullptr);

/// The log line a channel's report gives.
[[nodiscard]] std::string reportLine(const ChannelReport& report);

/// strip() on a thread of its own, reporting through ProcessingEvents: a log line per channel and one naming the
/// output, progress, an error, and processingFinished last.
class Stripper
{
public:
    Stripper() = default;
    ~Stripper();
    Stripper(const Stripper&)            = delete;
    Stripper& operator=(const Stripper&) = delete;

    void start(Request request, std::shared_ptr<ProcessingEvents> events);
    void cancel() { m_cancel = true; }
    void wait();
    [[nodiscard]] bool running() const { return m_running; }

    /// After the strip has finished.
    [[nodiscard]] const std::vector<ChannelReport>& reports() const { return m_reports; }
    [[nodiscard]] const std::string& error() const { return m_error; }
    [[nodiscard]] bool canceled() const { return m_was_canceled; }
    [[nodiscard]] bool succeeded() const { return m_succeeded; }

private:
    std::thread               m_thread;
    std::mutex                m_join;
    std::atomic<bool>         m_cancel{false};
    std::atomic<bool>         m_running{false};
    std::vector<ChannelReport> m_reports;
    std::string               m_error;
    bool                      m_was_canceled = false;
    bool                      m_succeeded   = false;
};

} // namespace dqestrip

#endif // DQESTRIP_H
