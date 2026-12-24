// Bit Error Rate (version 4.0, docs/future_plans/v4-prn-bit-errors.md): PrnBitCheck, which lines a copy of PRN11 or
// PRN15 up on a stream and compares it bit for bit, and the stream mode that runs it with no frame search.
//
// The checker is held three ways: to counts worked out by hand on streams built here from the sequences' own rule; to
// a reference written one bit at a time, over random streams with errors, slips, noise and inverted stretches, cut
// into windows and fed in pieces at random; and to a count made here from the bytes of the committed recordings (and
// of the lab recordings, where they are).

#include <algorithm>
#include <cstdint>
#include <format>
#include <fstream>
#include <initializer_list>
#include <memory>
#include <random>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "constants.h"
#include "doctest.h"
#include "frameprocessor.h"
#include "framesetup.h"
#include "packetqueue.h"
#include "prnbitcheck.h"
#include "processedstreamdata.h"
#include "processingparams.h"
#include "streamjobbuilder.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

using Bits   = std::vector<std::uint8_t>;   ///< One bit an element, 0 or 1.
using Counts = PrnBitCheck::Counts;

// ---------------------------------------------------------------------------
// The sequences, written here from their rule alone
// ---------------------------------------------------------------------------

struct Sequence
{
    unsigned      near = 0;
    unsigned      far  = 0;
    std::uint32_t period = 0;
    Bits          bits;                      ///< One period, from a start of all ones.
    std::vector<std::int32_t> placeAfter;    ///< By `far` bits in a row (the oldest highest): the next bit's place.
};

Sequence sequenceOf(PrnPattern pattern)
{
    Sequence s;
    s.near   = pattern == PrnPattern::Prn11 ? 9 : 14;
    s.far    = pattern == PrnPattern::Prn11 ? 11 : 15;
    s.period = (1u << s.far) - 1;
    s.bits.assign(s.period, 1);
    for (std::uint32_t k = s.far; k < s.period; ++k)
    {
        s.bits[k] = s.bits[k - s.near] ^ s.bits[k - s.far];
    }
    s.placeAfter.assign(std::size_t{1} << s.far, -1);
    for (std::uint32_t k = 0; k < s.period; ++k)
    {
        std::uint32_t state = 0;
        for (unsigned j = 0; j < s.far; ++j)
        {
            state = (state << 1) | s.bits[(k + j) % s.period];
        }
        s.placeAfter[state] = static_cast<std::int32_t>((k + s.far) % s.period);
    }
    return s;
}

/// @p count bits of the sequence from place @p from on.
Bits run(const Sequence& s, std::uint64_t from, std::uint64_t count)
{
    Bits out(count);
    for (std::uint64_t k = 0; k < count; ++k)
    {
        out[k] = s.bits[(from + k) % s.period];
    }
    return out;
}

void flip(Bits& bits, std::uint64_t at) { bits[at] ^= 1u; }

void invert(Bits& bits, std::uint64_t from, std::uint64_t to)
{
    for (std::uint64_t k = from; k < to; ++k)
    {
        bits[k] ^= 1u;
    }
}

/// @p bits packed most significant first, after @p lead bits of ones (so that a stream need not start on a byte).
std::vector<std::uint8_t> packed(const Bits& bits, unsigned lead = 0)
{
    std::vector<std::uint8_t> bytes((bits.size() + lead + 7) / 8, 0);
    for (std::uint64_t k = 0; k < bits.size() + lead; ++k)
    {
        const std::uint8_t bit = k < lead ? 1 : bits[k - lead];
        bytes[k / 8] = static_cast<std::uint8_t>(bytes[k / 8] | (bit << (7 - k % 8)));
    }
    return bytes;
}

/// The checker's counts for @p bits, fed at once.
Counts checked(PrnPattern pattern, const Bits& bits, std::uint64_t* lineUps = nullptr)
{
    const auto bytes = packed(bits);
    PrnBitCheck check(pattern);
    check.feed(bytes.data(), 0, bits.size());
    if (lineUps != nullptr)
    {
        *lineUps = check.lineUps();
    }
    return check.totals();
}

void checkSame(const Counts& got, const Counts& want)
{
    CHECK(got.errors == want.errors);
    CHECK(got.compared == want.compared);
    CHECK(got.notCompared == want.notCompared);
    CHECK(got.beforeLineUp == want.beforeLineUp);
}

// ---------------------------------------------------------------------------
// The reference: the same rules, one bit at a time
// ---------------------------------------------------------------------------

class Reference
{
public:
    explicit Reference(const Sequence& s) : m_s(s) {}

    void bit(std::uint8_t b)
    {
        const std::size_t n = m_seen.size();
        const bool obeys = n >= m_s.far && b == (m_seen[n - m_s.near] ^ m_seen[n - m_s.far]);
        if (m_linedUp)
        {
            const bool differs = b != m_s.bits[m_place];
            m_blockErrors += differs ? 1u : 0u;
            ++m_blockBits;
            if (m_comparing)
            {
                m_window.errors += differs ? 1u : 0u;
                ++m_window.compared;
            }
            else
            {
                ++m_window.notCompared;
            }
            m_counted.push_back(m_comparing && differs);
            m_place = (m_place + 1) % m_s.period;
            if (m_blockBits == 1024)
            {
                m_comparing   = m_blockErrors * 8 < 1024 * 3;
                m_blockBits   = 0;
                m_blockErrors = 0;
            }
        }
        else
        {
            ++m_window.beforeLineUp;
            m_counted.push_back(false);
        }
        m_seen.push_back(b);
        m_clean = obeys ? m_clean + 1 : 0;
        if (m_clean == 64)
        {
            lineUp();
        }
    }

    Counts take()
    {
        const Counts window = m_window;
        m_total.errors += window.errors;
        m_total.compared += window.compared;
        m_total.notCompared += window.notCompared;
        m_total.beforeLineUp += window.beforeLineUp;
        m_window = Counts{};
        m_windowStart = m_seen.size();
        return window;
    }

    [[nodiscard]] std::uint64_t lineUps() const { return m_lineUps; }

private:
    void lineUp()
    {
        std::uint32_t state = 0;
        for (std::size_t k = m_seen.size() - m_s.far; k < m_seen.size(); ++k)
        {
            state = (state << 1) | m_seen[k];
        }
        if (state == 0)
        {
            return;
        }
        const auto place = static_cast<std::uint32_t>(m_s.placeAfter[state]);
        if (m_comparing && place == m_place)
        {
            return;
        }
        // The last 64 bits were right: those of them in the open window that were counted wrong no longer are.
        for (std::size_t k = std::max(m_windowStart, m_seen.size() - 64); k < m_seen.size(); ++k)
        {
            m_window.errors -= m_counted[k] ? 1u : 0u;
            m_counted[k] = false;
        }
        m_place       = place;
        m_linedUp     = true;
        m_comparing   = true;
        m_blockBits   = 0;
        m_blockErrors = 0;
        ++m_lineUps;
    }

    const Sequence&   m_s;
    Bits              m_seen;
    std::vector<bool> m_counted;       ///< By bit: counted as an error.
    std::size_t       m_windowStart = 0;
    std::uint32_t     m_place = 0;
    bool              m_linedUp = false, m_comparing = false;
    unsigned          m_clean = 0, m_blockBits = 0, m_blockErrors = 0;
    Counts            m_window, m_total;
    std::uint64_t     m_lineUps = 0;
};

/// A stream's last place where its own rule breaks at or after @p from: where a slip's disorder ends.
std::uint64_t lastBreak(const Sequence& s, const Bits& bits, std::uint64_t from, std::uint64_t to)
{
    std::uint64_t last = from;
    for (std::uint64_t k = from; k < to; ++k)
    {
        if (bits[k] != (bits[k - s.near] ^ bits[k - s.far]))
        {
            last = k;
        }
    }
    return last;
}

// ---------------------------------------------------------------------------
// The mode, over synthetic packets
// ---------------------------------------------------------------------------

struct Packet
{
    Bits   bits;
    double base = 0.0;
};

struct Ran
{
    bool                ok = false;
    ProcessedStreamData result;
    Strings             logs, errors;
    std::vector<bool>   finished;
};

class Sink final : public ProcessingEvents
{
public:
    explicit Sink(Ran& r) : m_r(r) {}
    void logMessage(const std::string& m) override { m_r.logs.push_back(m); }
    void errorOccurred(const std::string& m) override { m_r.errors.push_back(m); }
    void processingFinished(bool ok) override { m_r.finished.push_back(ok); }

private:
    Ran& m_r;
};

/// A Bit Error Rate stream at one second a bit, in 1000 s windows: on the bit clock the first holds bits 0 to 1000
/// and each one after it the next thousand.
ProcessingParams berParams(PrnPattern pattern)
{
    ProcessingParams p;
    p.pcmChannelId     = 13;
    p.streamLabel      = "Ch 13";
    p.mode             = StreamMode::BitErrorRate;
    p.prnPattern       = pattern;
    p.samplePeriodSec  = 1000.0;
    p.useDataRateClock = true;
    p.resolvedAttrs.bitsInFrame  = 32767;
    p.resolvedAttrs.wordsInFrame = 2047;
    p.resolvedAttrs.wordLen      = 16;
    p.resolvedAttrs.syncPatLen   = 32;
    p.resolvedAttrs.syncMask     = 0xFFFFFFFF;
    p.resolvedAttrs.minSyncs     = 1;
    p.resolvedAttrs.delta100ns   = 1e7;
    p.resolvedAttrs.needsSwap    = false;
    p.resolvedAttrs.resolved     = true;
    return p;
}

Ran runPackets(ProcessingParams p, const std::vector<Packet>& packets)
{
    PacketQueue queue(static_cast<int>(packets.size()) + 1);   // every packet and the end, queued before the run
    p.packetQueue = &queue;
    for (const Packet& packet : packets)
    {
        PacketItem item;
        item.payload        = std::make_shared<const std::vector<std::uint8_t>>(packed(packet.bits));
        item.baseAbsSeconds = packet.base;
        item.packetBits     = packet.bits.size();
        REQUIRE(queue.enqueue(item));
    }
    PacketItem eos;
    eos.endOfStream = true;
    REQUIRE(queue.enqueue(eos));

    Ran r;
    FrameProcessor fp;
    fp.setEvents(std::make_shared<Sink>(r));
    r.ok     = fp.process(p, nullptr);
    r.result = fp.takeResult();
    return r;
}

Ran runBits(const ProcessingParams& p, const Bits& bits) { return runPackets(p, {{bits, 0.0}}); }

void checkDoubles(const std::vector<double>& got, const std::vector<double>& want)
{
    REQUIRE(got.size() == want.size());
    for (std::size_t k = 0; k < want.size(); ++k)
    {
        INFO("sample " << k);
        CHECK(got[k] == doctest::Approx(want[k]).epsilon(1e-12));
    }
}

/// IRIG 106's randomizer (as test_frameprocessor.cpp has it): stages 14 and 15 of what it has put out, into each bit.
Bits randomized(const Bits& bits)
{
    unsigned reg = 0;
    Bits out;
    for (const std::uint8_t b : bits)
    {
        const unsigned o = b ^ ((reg >> 13) & 1u) ^ ((reg >> 14) & 1u);
        reg = ((reg << 1) | o) & 0x7FFFu;
        out.push_back(static_cast<std::uint8_t>(o));
    }
    return out;
}

// ---------------------------------------------------------------------------
// The mode, over recordings
// ---------------------------------------------------------------------------

/// One PCM channel's bits as the worker is handed them (every packet's payload in order, its byte pairs swapped), and
/// the first bit after each place the recording stops for a second or more.
struct Channel
{
    std::vector<std::uint8_t>  bytes;
    std::vector<std::uint64_t> resumes;

    [[nodiscard]] std::uint64_t bits() const { return bytes.size() * 8; }
    [[nodiscard]] std::uint8_t bit(std::uint64_t at) const
    {
        return static_cast<std::uint8_t>((bytes[static_cast<std::size_t>(at / 8)] >> (7 - at % 8)) & 1u);
    }
};

Channel channelOf(const fs::path& path, int channel)
{
    Channel c;
    std::ifstream in(path, std::ios::binary);
    REQUIRE(in);
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    std::uint64_t last_time = 0;
    constexpr std::uint64_t kOneSecond = 10'000'000;   // the relative time counts 100 ns
    while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
    {
        if (parsed.header.channelId == channel && parsed.header.dataType == ch10write::kDataTypePcmFormat1)
        {
            if (!c.bytes.empty() && parsed.header.relativeTime > last_time + kOneSecond)
            {
                c.resumes.push_back(c.bits());
            }
            last_time = parsed.header.relativeTime;
            c.bytes.insert(c.bytes.end(), packet.begin() + 28,
                           packet.begin() + 24 + static_cast<std::ptrdiff_t>(parsed.dataLength));
        }
    }
    ch10write::swapBytePairs(c.bytes);
    return c;
}

/// The sequence as the stream has it from bit @p from on, by the stream's bit number (bit k is element k % period):
/// run on by its rule from the first 4096 bits in a row there that obey it.
Bits sequenceAlong(const Sequence& s, const Channel& c, std::uint64_t from)
{
    std::uint64_t clean = 0;
    std::uint64_t in_a_row = 0;
    for (std::uint64_t k = from + s.far; k < c.bits() && in_a_row < 4096; ++k)
    {
        in_a_row = c.bit(k) == (c.bit(k - s.near) ^ c.bit(k - s.far)) ? in_a_row + 1 : 0;
        clean    = k + 1 - in_a_row;
    }
    REQUIRE(in_a_row == 4096);
    Bits period(s.period);
    for (std::uint64_t k = 0; k < s.period; ++k)
    {
        const std::uint64_t at = (clean + k) % s.period;
        period[at] = k < s.far ? c.bit(clean + k)
                               : static_cast<std::uint8_t>(period[(at + s.period - s.near) % s.period] ^
                                                           period[(at + s.period - s.far) % s.period]);
    }
    return period;
}

/// How many of the stream's bits from @p from up to @p to differ from @p period laid along it.
std::uint64_t differing(const Channel& c, const Bits& period, std::uint64_t from, std::uint64_t to)
{
    std::uint64_t errors = 0;
    auto place = static_cast<std::size_t>(from % period.size());
    for (std::uint64_t k = from; k < to; ++k)
    {
        errors += c.bit(k) != period[place] ? 1u : 0u;
        place = place + 1 == period.size() ? 0 : place + 1;
    }
    return errors;
}

/// What a recorded stream's bytes come to, counted here.
struct CountedHere
{
    std::uint64_t errors  = 0;
    std::uint64_t lineUps = 1;
};

/// The bit errors of a recorded stream, the count made here from its bytes: every bit from the first line-up on
/// against the sequence laid along the stream. Where the recording stops and resumes the link is somewhere else in
/// its sequence, and the committed sample's last bits before it stops are of neither place: the 4096 bits each side
/// of a resume are counted by the reference instead (which the cases on streams built here hold to counts worked out
/// by hand), with a window closing at the resume as the run's does.
CountedHere errorsCountedHere(const Sequence& s, const Channel& c)
{
    constexpr std::uint64_t kAround = 4096;
    constexpr std::uint64_t kLeadIn = 1000;
    const std::uint64_t start = s.far + PrnBitCheck::kLineUpBits;
    Bits along = sequenceAlong(s, c, 0);
    REQUIRE(differing(c, along, 0, start) == 0);   // the stream lines up on its very first bits
    CountedHere counted;
    std::uint64_t from = start;
    for (const std::uint64_t resume : c.resumes)
    {
        REQUIRE(resume > from + kAround + kLeadIn);
        REQUIRE(resume + kAround + kAround < c.bits());
        counted.errors += differing(c, along, from, resume - kAround);
        Reference reference(s);
        for (std::uint64_t k = resume - kAround - kLeadIn; k < resume - kAround; ++k)
        {
            reference.bit(c.bit(k));
        }
        REQUIRE(reference.take().compared > 0);   // lined up on the lead-in, which is counted above
        for (std::uint64_t k = resume - kAround; k < resume + kAround; ++k)
        {
            if (k == resume)
            {
                const Counts before = reference.take();
                REQUIRE(before.counted() == kAround);
                counted.errors += before.errors;
            }
            reference.bit(c.bit(k));
        }
        const Counts after = reference.take();
        REQUIRE(after.compared == kAround);
        counted.errors += after.errors;
        counted.lineUps += reference.lineUps() - 1;
        from  = resume + kAround;
        along = sequenceAlong(s, c, from);
    }
    counted.errors += differing(c, along, from, c.bits());
    return counted;
}

/// One channel of a recording through the job builder, the reader and the worker, as a run has it.
Ran runRecording(const fs::path& path, int channel, int pattern, int periodIndex, bool inverted = false)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());
    ProcessingParams base;
    base.filename      = path;
    base.timeChannelId = meta.getFirstTimeChannelID();
    StreamJobConfig cfg;
    cfg.pcmChannelId      = channel;
    cfg.mode              = StreamMode::BitErrorRate;
    cfg.prnPattern        = pattern;
    cfg.inverted          = inverted;
    cfg.samplePeriodIndex = periodIndex;
    StreamJobContext context;
    StreamJob job;
    StreamJobReport report;
    REQUIRE_MESSAGE(buildStreamJob(cfg, base, context, job, report), report.error);

    PacketQueue queue;
    job.params.packetQueue = &queue;
    Ch10PacketReader reader;
    std::vector<ProcessingParams*> list{&job.params};
    std::string error;
    REQUIRE_MESSAGE(reader.prepare(path, base.timeChannelId, list, error), error);
    std::thread readerThread([&reader]() { reader.run(); });
    Ran r;
    FrameProcessor processor;
    processor.setEvents(std::make_shared<Sink>(r));
    r.ok = processor.process(job.params, nullptr);
    queue.close();
    readerThread.join();
    r.result = processor.takeResult();
    return r;
}

bool anyLineHas(const Strings& lines, const std::string& text)
{
    return std::any_of(lines.begin(), lines.end(), [&](const std::string& l) { return contains(l, text); });
}

/// A recording's plain PRN channel: the run's bit errors are the count made here, every bit stays compared, and the
/// windows add up to the total. @p gapWindows is how many 100 ms windows the recording has no bits for (each reads a
/// half and adds half the bits it should have held).
void checkRecording(const char* file, int channel, PrnPattern pattern, std::size_t gapWindows)
{
    INFO(std::string(file) << ", channel " << channel);
    const fs::path path = recordingFile(file);
    const Sequence s = sequenceOf(pattern);
    const Channel c = channelOf(path, channel);
    REQUIRE(c.bytes.size() > 100000);
    REQUIRE(c.resumes.size() == (gapWindows > 0 ? 1u : 0u));
    const CountedHere here = errorsCountedHere(s, c);
    const std::uint64_t errors = here.errors;
    CHECK(errors > 1000);   // or it shows little

    const Ran r = runRecording(path, channel, static_cast<int>(pattern), 1);   // 100 ms windows
    REQUIRE(r.ok);
    INFO("counted here: " << errors << " bit errors; the run's log: " << (r.logs.size() > 1 ? r.logs[1] : ""));
    CHECK(r.result.mode == StreamMode::BitErrorRate);
    CHECK(anyLineHas(r.logs,
                     std::format("{} bytes processed: {} bit errors in {} bits compared with PRN{}, 0 bits not "
                                 "compared, lined up {} time(s).",
                                 c.bytes.size(), errors, c.bits() - s.far - PrnBitCheck::kLineUpBits,
                                 static_cast<int>(pattern), here.lineUps)));
    REQUIRE(r.result.bitErrorRate.size() == r.result.timesSec.size());
    REQUIRE(r.result.countedBitErrors.size() == r.result.timesSec.size());
    REQUIRE(r.result.timesSec.size() > 10);
    CHECK(r.result.lockPercent.empty());
    CHECK(r.result.accumulatedMissedFrames.empty());
    CHECK(r.result.bep.empty());
    CHECK(r.result.estimatedBitErrors.empty());
    CHECK(r.result.channels.empty());

    // A window with no bits adds half of what a tenth of a second holds at the rate TMATS gives.
    Chapter10Reader meta;
    REQUIRE(meta.loadChannels(path));
    const double half_window = 0.5 * 0.1 * meta.getTmatsDataRateBps(channel);
    REQUIRE(half_window > 1000.0);
    double before = 0.0;
    std::size_t gaps = 0;
    for (std::size_t w = 0; w < r.result.bitErrorRate.size(); ++w)
    {
        const double added = r.result.countedBitErrors[w] - before;
        before = r.result.countedBitErrors[w];
        if (r.result.bitErrorRate[w] == 0.5)
        {
            ++gaps;
            CHECK(added == doctest::Approx(half_window).epsilon(1e-9));
            continue;
        }
        // A window with errors has a rate above zero, one with none is zero, and none is as bad as chance.
        CHECK(added >= 0.0);
        CHECK((r.result.bitErrorRate[w] > 0.0) == (added > 0.0));
        CHECK(r.result.bitErrorRate[w] < 0.375);
    }
    CHECK(gaps == gapWindows);
    CHECK(r.result.countedBitErrors.back() ==
          doctest::Approx(static_cast<double>(errors) + static_cast<double>(gapWindows) * half_window).epsilon(1e-12));
}

} // namespace

// ---------------------------------------------------------------------------
// PrnBitCheck
// ---------------------------------------------------------------------------

TEST_CASE("PrnBitCheck: a clean stream lines up once, on its first bits, and has no error")
{
    for (const PrnPattern pattern : {PrnPattern::Prn11, PrnPattern::Prn15})
    {
        const Sequence s = sequenceOf(pattern);
        INFO("PRN" << s.far);
        std::uint64_t lineUps = 0;
        // From a place that is not the checker's own start, for three periods and a part.
        const Counts c = checked(pattern, run(s, 1234, 3 * std::uint64_t{s.period} + 777), &lineUps);
        // Its first far bits have nothing before them, and the 64 after them are the ones that line it up.
        checkSame(c, {.errors = 0, .compared = 3 * std::uint64_t{s.period} + 777 - s.far - 64,
                      .notCompared = 0, .beforeLineUp = s.far + 64});
        CHECK(lineUps == 1);
        CHECK(PrnBitCheck(pattern).period() == s.period);
        CHECK(s.period == (pattern == PrnPattern::Prn11 ? 2047u : 32767u));
    }
}

TEST_CASE("PrnBitCheck: the sequences are the ones the standard names, each bit the sum of its two taps")
{
    // PRN11 is x^11 + x^9 + 1 and PRN15 x^15 + x^14 + 1. A stream made with the other pattern's taps, or with one tap
    // off by one, never lines up.
    const auto made = [](unsigned near, unsigned far, std::uint64_t count) {
        Bits bits(count, 1);
        for (std::uint64_t k = far; k < count; ++k)
        {
            bits[k] = bits[k - near] ^ bits[k - far];
        }
        return bits;
    };
    std::uint64_t lineUps = 0;
    CHECK(checked(PrnPattern::Prn11, made(9, 11, 5000), &lineUps).errors == 0);
    CHECK(lineUps == 1);
    CHECK(checked(PrnPattern::Prn15, made(14, 15, 70000), &lineUps).errors == 0);
    CHECK(lineUps == 1);
    for (const auto& [near, far] : {std::pair{2u, 11u}, std::pair{8u, 11u}, std::pair{10u, 11u}})
    {
        checked(PrnPattern::Prn11, made(near, far, 5000), &lineUps);
        CHECK(lineUps == 0);
    }
    for (const auto& [near, far] : {std::pair{1u, 15u}, std::pair{13u, 15u}, std::pair{14u, 16u}})
    {
        checked(PrnPattern::Prn15, made(near, far, 70000), &lineUps);
        CHECK(lineUps == 0);
    }
    // And each pattern is not the other.
    checked(PrnPattern::Prn15, made(9, 11, 70000), &lineUps);
    CHECK(lineUps == 0);
    checked(PrnPattern::Prn11, made(14, 15, 70000), &lineUps);
    CHECK(lineUps == 0);
}

TEST_CASE("PrnBitCheck: every wrong bit is one error, alone or in an adjacent pair")
{
    // The lab link's errors come in adjacent pairs: checking each bit against its own two earlier bits reads those a
    // third low (four rule breaks a pair, not six). Against the copy a pair is two errors.
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    Bits bits = run(s, 0, 40000);
    for (const std::uint64_t at : {200u, 5000u, 5001u, 9000u, 9001u, 9002u, 20000u, 20014u, 20015u, 39999u})
    {
        flip(bits, at);
    }
    std::uint64_t lineUps = 0;
    const Counts c = checked(PrnPattern::Prn15, bits, &lineUps);
    checkSame(c, {.errors = 10, .compared = 40000 - 79, .notCompared = 0, .beforeLineUp = 79});
    CHECK(lineUps == 1);
    CHECK(c.errorRate() == doctest::Approx(10.0 / 39921.0).epsilon(1e-12));
}

TEST_CASE("PrnBitCheck: an error among the first bits only moves the line-up, and counts for nothing")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    Bits bits = run(s, 0, 4000);
    flip(bits, 40);
    // Bit 40 breaks the rule itself and again as each of the two bits it is an earlier bit of, the last at 40 + 15:
    // the 64 in a row start after that.
    checkSame(checked(PrnPattern::Prn15, bits), {.errors = 0, .compared = 4000 - 120, .notCompared = 0,
                                                 .beforeLineUp = 40 + 15 + 1 + 64});
    // 63 in a row are not enough: with the error one bit sooner than the first 64's end, the line-up waits.
    Bits late = run(s, 0, 4000);
    flip(late, 15 + 63);
    CHECK(checked(PrnPattern::Prn15, late).beforeLineUp == 78 + 15 + 1 + 64);
    Bits after = run(s, 0, 4000);
    flip(after, 15 + 64);   // the first bit compared
    checkSame(checked(PrnPattern::Prn15, after), {.errors = 1, .compared = 4000 - 79, .notCompared = 0,
                                                  .beforeLineUp = 79});
}

TEST_CASE("PrnBitCheck: a slip lines the copy up again, and the bits that say so are not errors")
{
    for (const PrnPattern pattern : {PrnPattern::Prn11, PrnPattern::Prn15})
    {
        const Sequence s = sequenceOf(pattern);
        INFO("PRN" << s.far);
        // 3000 bits, then the stream goes on 500 places further along: bits lost on the way.
        Bits bits = run(s, 100, 3000);
        const Bits rest = run(s, 100 + 3000 + 500, 3000);
        bits.insert(bits.end(), rest.begin(), rest.end());

        // The stream's own rule breaks for a few bits at the slip and never again. Up to the last break and 64 bits
        // more the stream is compared with the copy's old place; the 64 were right, and are taken back.
        const std::uint64_t last = lastBreak(s, bits, 3000, 6000);
        REQUIRE(last < 3000 + s.far);
        const Bits old = run(s, 100 + 3000, 3000);
        std::uint64_t wrong = 0;
        for (std::uint64_t k = 3000; k <= last; ++k)
        {
            wrong += bits[k] != old[k - 3000] ? 1u : 0u;
        }
        std::uint64_t in_the_64 = 0;
        for (std::uint64_t k = last + 1; k <= last + 64; ++k)
        {
            in_the_64 += bits[k] != old[k - 3000] ? 1u : 0u;
        }
        REQUIRE(in_the_64 > 10);   // or taking them back is not shown

        std::uint64_t lineUps = 0;
        const Counts c = checked(pattern, bits, &lineUps);
        checkSame(c, {.errors = wrong, .compared = 6000 - s.far - 64, .notCompared = 0, .beforeLineUp = s.far + 64});
        CHECK(lineUps == 2);

        // A window that closes among the 64 keeps what it counted: only the open window's are taken back.
        const auto bytes = packed(bits);
        PrnBitCheck check(pattern);
        check.feed(bytes.data(), 0, last + 33);
        const Counts first = check.takeWindow();
        check.feed(bytes.data(), last + 33, 6000);
        const Counts second = check.takeWindow();
        std::uint64_t kept = 0;
        for (std::uint64_t k = last + 1; k < last + 33; ++k)
        {
            kept += bits[k] != old[k - 3000] ? 1u : 0u;
        }
        CHECK(first.errors == wrong + kept);
        CHECK(second.errors == 0);
        CHECK(check.totals().errors == wrong + kept);
        CHECK(check.lineUps() == 2);
    }
}

TEST_CASE("PrnBitCheck: inverted data, all zeros and all ones never line up")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    Bits inverted = run(s, 0, 70000);
    invert(inverted, 0, inverted.size());
    for (const Bits& bits : {inverted, Bits(70000, 0), Bits(70000, 1)})
    {
        std::uint64_t lineUps = 1;
        const Counts c = checked(PrnPattern::Prn15, bits, &lineUps);
        checkSame(c, {.errors = 0, .compared = 0, .notCompared = 0, .beforeLineUp = 70000});
        CHECK(lineUps == 0);
        CHECK(c.errorRate() == 0.5);
        CHECK(c.bitErrors() == 0.0);
    }
    // Zeros, then the sequence: the zeros obey the rule for as long as they last and name no place; the sequence's
    // first one breaks it, and the line-up is 64 bits after the last break.
    Bits late(500, 0);
    const Bits rest = run(s, 0, 3000);   // 15 ones first
    late.insert(late.end(), rest.begin(), rest.end());
    const std::uint64_t last = lastBreak(s, late, 500, 3500);
    std::uint64_t lineUps = 0;
    checkSame(checked(PrnPattern::Prn15, late, &lineUps),
              {.errors = 0, .compared = 3500 - last - 65, .notCompared = 0, .beforeLineUp = last + 65});
    CHECK(lineUps == 1);
}

TEST_CASE("PrnBitCheck: a stretch no better than chance is not compared, and each of its bits is half an error")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    // The copy lines up after bit 78, so its blocks of 1024 end at 79 + 1024 k. The stream turns inverted at the end
    // of the second and back at the end of the sixth: every bit of the third block differs.
    const std::uint64_t turns = 79 + 2 * 1024;
    const std::uint64_t back  = 79 + 6 * 1024;
    Bits bits = run(s, 0, 79 + 10 * 1024);
    invert(bits, turns, back);

    const auto bytes = packed(bits);
    PrnBitCheck check(PrnPattern::Prn15);
    check.feed(bytes.data(), 0, turns);
    checkSame(check.takeWindow(), {.errors = 0, .compared = 2048, .notCompared = 0, .beforeLineUp = 79});
    // The block that shows it is compared, all of it wrong; the bits after it are not compared.
    check.feed(bytes.data(), turns, back);
    const Counts lost = check.takeWindow();
    checkSame(lost, {.errors = 1024, .compared = 1024, .notCompared = 3 * 1024, .beforeLineUp = 0});
    CHECK(lost.bitErrors() == 1024.0 + 0.5 * 3072.0);
    CHECK(lost.errorRate() == doctest::Approx(2560.0 / 4096.0).epsilon(1e-12));
    // Back the right way up, the stream obeys its rule again but for the bit whose two earlier bits are one of each
    // (the 15th): 64 bits after that it lines up, where the copy already is, and is compared from the next bit on.
    check.feed(bytes.data(), back, bits.size());
    checkSame(check.takeWindow(), {.errors = 0, .compared = 4 * 1024 - 79, .notCompared = 79, .beforeLineUp = 0});
    CHECK(check.lineUps() == 2);
    checkSame(check.totals(), {.errors = 1024, .compared = 79 + 10 * 1024 - 79 - 3 * 1024 - 79,
                               .notCompared = 3 * 1024 + 79, .beforeLineUp = 79});

    // A window all of bits not compared reads exactly a half.
    PrnBitCheck again(PrnPattern::Prn15);
    again.feed(bytes.data(), 0, turns + 1024);
    again.takeWindow();
    again.feed(bytes.data(), turns + 1024, turns + 2048);
    const Counts half = again.takeWindow();
    checkSame(half, {.errors = 0, .compared = 0, .notCompared = 1024, .beforeLineUp = 0});
    CHECK(half.errorRate() == 0.5);
    CHECK(half.bitErrors() == 512.0);
}

TEST_CASE("PrnBitCheck: three bits in eight wrong in a block is the line, and one fewer is still compared")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    for (const unsigned wrong : {383u, 384u})
    {
        INFO(wrong << " wrong in the block");
        Bits bits = run(s, 0, 79 + 3 * 1024);
        // In the second block, every other bit from its start (no 64 in a row survive, so nothing lines up again).
        for (unsigned k = 0; k < wrong; ++k)
        {
            flip(bits, 79 + 1024 + 2 * k);
        }
        std::uint64_t lineUps = 0;
        const Counts c = checked(PrnPattern::Prn15, bits, &lineUps);
        if (wrong < PrnBitCheck::kBlockWorst)
        {
            checkSame(c, {.errors = 383, .compared = 3 * 1024, .notCompared = 0, .beforeLineUp = 79});
        }
        else
        {
            // The block after it is not compared. It has no bit wrong, which at its end is better than chance: a
            // fourth block would be compared again. (The stream never stopped obeying its rule for long enough after
            // the last wrong bit to line up anew, and the copy never left its place.)
            checkSame(c, {.errors = 384, .compared = 2 * 1024, .notCompared = 1024, .beforeLineUp = 79});
        }
        CHECK(lineUps == 1);
    }
    CHECK(PrnBitCheck::kBlockBits == 1024u);
    CHECK(PrnBitCheck::kBlockWorst == 384u);
    CHECK(PrnBitCheck::kLineUpBits == 64u);

    // 384 wrong, spread to the block's last bit: the next block is not compared, and with every eighth bit of it wrong
    // (far better than chance, and never 64 in a row right) the one after it is compared again, the copy where it was.
    Bits bits = run(s, 0, 79 + 4 * 1024);
    for (unsigned k = 0; k < 384; ++k)
    {
        flip(bits, 79 + 1024 + 1023 - 2 * k);
    }
    for (std::uint64_t k = 79 + 2 * 1024; k < 79 + 4 * 1024; k += 8)
    {
        flip(bits, k);
    }
    std::uint64_t lineUps = 0;
    const Counts c = checked(PrnPattern::Prn15, bits, &lineUps);
    checkSame(c, {.errors = 384 + 128, .compared = 3 * 1024, .notCompared = 1024, .beforeLineUp = 79});
    CHECK(lineUps == 1);
    CHECK(c.bitErrors() == 512.0 + 512.0);
}

TEST_CASE("PrnBitCheck: a deep fade stays compared throughout")
{
    // One bit in twenty wrong, in adjacent pairs, as the lab recordings' fade is at its deepest; and one in four,
    // far worse than any link in use. Neither is taken for no signal.
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    std::mt19937 rng(20261223);
    for (const double rate : {0.05, 0.25})
    {
        INFO("rate " << rate);
        Bits bits = run(s, 777, 400000);
        std::uint64_t flipped = 0;
        std::bernoulli_distribution pair(rate);   // of each two bits
        for (std::uint64_t k = 200; k + 1 < bits.size(); k += 2)
        {
            if (pair(rng))
            {
                flip(bits, k);
                flip(bits, k + 1);
                flipped += 2;
            }
        }
        std::uint64_t lineUps = 0;
        const Counts c = checked(PrnPattern::Prn15, bits, &lineUps);
        checkSame(c, {.errors = flipped, .compared = 400000 - 79, .notCompared = 0, .beforeLineUp = 79});
        CHECK(lineUps == 1);
        CHECK(c.errorRate() == doctest::Approx(rate).epsilon(0.03));
    }
}

TEST_CASE("PrnBitCheck: noise reads a half, and the stream is compared again when it comes back")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    std::mt19937 rng(7);
    Bits bits = run(s, 0, 79 + 4 * 1024);
    Bits noise(50 * 1024);
    for (std::uint8_t& b : noise)
    {
        b = static_cast<std::uint8_t>(rng() & 1u);
    }
    bits.insert(bits.end(), noise.begin(), noise.end());
    // The link comes back at another place in the sequence, as it does when bits were lost.
    const Bits rest = run(s, 12345, 8 * 1024);
    bits.insert(bits.end(), rest.begin(), rest.end());

    const auto bytes = packed(bits);
    PrnBitCheck check(PrnPattern::Prn15);
    check.feed(bytes.data(), 0, 79 + 4 * 1024);
    check.takeWindow();
    check.feed(bytes.data(), 79 + 4 * 1024, 79 + 54 * 1024);
    const Counts in_noise = check.takeWindow();
    // The first block of noise is compared (and near half wrong); the 49 after it are not.
    CHECK(in_noise.compared == 1024);
    CHECK(in_noise.notCompared == 49 * 1024);
    CHECK(in_noise.errors > 384);
    CHECK(in_noise.errors < 640);
    CHECK(in_noise.errorRate() == doctest::Approx(0.5).epsilon(0.01));
    check.feed(bytes.data(), 79 + 54 * 1024, bits.size());
    const Counts back = check.takeWindow();
    CHECK(back.errors == 0);
    CHECK(back.notCompared <= 15 + 64);
    CHECK(back.compared + back.notCompared == 8 * 1024);
    CHECK(check.lineUps() == 2);
}

TEST_CASE("PrnBitCheck: the counts are a reference's, one bit at a time, however the stream is cut and handed over")
{
    std::mt19937 rng(424242);
    const auto upTo = [&](std::uint64_t most) { return std::uniform_int_distribution<std::uint64_t>(0, most)(rng); };
    std::uint64_t slips = 0, lost = 0, errors = 0;
    for (int trial = 0; trial < 60; ++trial)
    {
        const PrnPattern pattern = trial % 2 == 0 ? PrnPattern::Prn15 : PrnPattern::Prn11;
        const Sequence s = sequenceOf(pattern);
        // A stream of stretches: the sequence going on, with now and then bits lost or repeated, noise, an inverted
        // stretch, zeros, and errors alone, in pairs and in bursts.
        Bits bits;
        std::uint64_t place = upTo(s.period);
        const int stretches = 3 + static_cast<int>(upTo(8));
        for (int k = 0; k < stretches; ++k)
        {
            const std::uint64_t length = 1 + upTo(k == 0 ? 300 : 6000);
            Bits part = run(s, place, length);
            place += length;
            switch (upTo(9))
            {
                case 0: place += 1 + upTo(40); break;                       // bits lost after it
                case 1: place += s.period - 1 - upTo(40); break;            // bits repeated after it
                case 2: for (auto& b : part) b = static_cast<std::uint8_t>(rng() & 1u); break;
                case 3: invert(part, 0, part.size()); break;
                case 4: part.assign(part.size(), 0); break;
                case 5:
                    for (std::uint64_t at = upTo(30); at + 1 < part.size(); at += 2 + upTo(400))
                    {
                        flip(part, at);
                        flip(part, at + 1);
                    }
                    break;
                case 6:
                    for (std::uint64_t at = upTo(30); at < part.size(); at += 1 + upTo(5))
                    {
                        flip(part, at);
                    }
                    break;
                default: break;                                             // clean
            }
            bits.insert(bits.end(), part.begin(), part.end());
        }

        const unsigned lead = static_cast<unsigned>(upTo(23));
        const auto bytes = packed(bits, lead);
        PrnBitCheck check(pattern);
        Reference reference(s);
        std::uint64_t at = 0;
        std::uint64_t window_end = upTo(3000);
        while (at < bits.size())
        {
            // A piece of 1 to 200 bits, ending at the window's end if that comes first.
            const std::uint64_t piece = std::min({1 + upTo(199), bits.size() - at, std::max<std::uint64_t>(
                                                                                       window_end - at, 1)});
            check.feed(bytes.data(), lead + at, lead + at + piece);
            for (std::uint64_t k = at; k < at + piece; ++k)
            {
                reference.bit(bits[k]);
            }
            at += piece;
            if (at >= window_end)
            {
                const Counts got = check.takeWindow();
                INFO("trial " << trial << ", window ending at bit " << at);
                checkSame(got, reference.take());
                lost   += got.notCompared;
                errors += got.errors;
                window_end = at + upTo(3000);
            }
        }
        checkSame(check.takeWindow(), reference.take());
        CHECK(check.lineUps() == reference.lineUps());
        slips += check.lineUps() > 1 ? check.lineUps() - 1 : 0;

        // And the same stream handed over at once, in one window: the same totals but for what a window's end keeps.
        PrnBitCheck whole(pattern);
        Reference whole_reference(s);
        whole.feed(bytes.data(), lead, lead + bits.size());
        for (const std::uint8_t b : bits)
        {
            whole_reference.bit(b);
        }
        checkSame(whole.totals(), whole_reference.take());
        CHECK(whole.lineUps() == check.lineUps());
    }
    // The trials did hold what they are for.
    CHECK(slips > 20);
    CHECK(lost > 20000);
    CHECK(errors > 20000);
}

TEST_CASE("PrnBitCheck: no byte past the stream's last bit is read")
{
    // Each buffer is exactly as long as its bits need (AddressSanitizer's run stops on a read beyond it), with the
    // stream ending anywhere in its last byte and starting anywhere in its first.
    const Sequence s = sequenceOf(PrnPattern::Prn11);
    for (unsigned lead = 0; lead < 8; ++lead)
    {
        for (std::uint64_t count = 1; count < 200; ++count)
        {
            const Bits bits = run(s, 5, count);
            const auto bytes = packed(bits, lead);
            REQUIRE(bytes.size() == (lead + count + 7) / 8);
            PrnBitCheck check(PrnPattern::Prn11);
            check.feed(bytes.data(), lead, lead + count);
            const Counts c = check.totals();
            CHECK(c.errors == 0);
            CHECK(c.beforeLineUp == std::min<std::uint64_t>(count, 75));
            CHECK(c.compared == count - c.beforeLineUp);
        }
    }
    // Nothing fed is nothing counted.
    PrnBitCheck check(PrnPattern::Prn11);
    check.feed(nullptr, 0, 0);
    checkSame(check.totals(), Counts{});
    checkSame(check.takeWindow(), Counts{});
}

TEST_CASE("PrnBitCheck: a window's rate is its errors and half its bits not compared, over the bits that count")
{
    const Counts c{.errors = 3, .compared = 100, .notCompared = 50, .beforeLineUp = 1000};
    CHECK(c.counted() == 150);
    CHECK(c.bitErrors() == 28.0);
    CHECK(c.errorRate() == doctest::Approx(28.0 / 150.0).epsilon(1e-15));
    CHECK(Counts{}.errorRate() == 0.5);                      // a window with no bit that counts
    CHECK(Counts{.beforeLineUp = 500}.errorRate() == 0.5);
    CHECK(Counts{.compared = 500}.errorRate() == 0.0);
    CHECK(Counts{.notCompared = 500}.errorRate() == 0.5);
}

// ---------------------------------------------------------------------------
// The mode: FrameProcessor with no frame search
// ---------------------------------------------------------------------------

TEST_CASE("Bit Error Rate: each window is its own bit errors over its bits compared, and the total runs on")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    Bits bits = run(s, 4321, 5003);   // the last word is a part word
    for (const std::uint64_t at : {500u, 1500u, 1501u, 2600u, 5002u})
    {
        flip(bits, at);
    }
    const Ran r = runBits(berParams(PrnPattern::Prn15), bits);
    REQUIRE(r.ok);
    CHECK(r.result.mode == StreamMode::BitErrorRate);
    checkDoubles(r.result.timesSec, {0.0, 1000.0, 2000.0, 3000.0, 4000.0, 5000.0});
    // The first window holds bits 0 to 1000, of which the first 79 line the copy up.
    checkDoubles(r.result.bitErrorRate, {1.0 / 922.0, 2.0 / 1000.0, 1.0 / 1000.0, 0.0, 0.0, 1.0 / 2.0});
    checkDoubles(r.result.countedBitErrors, {1.0, 3.0, 4.0, 4.0, 4.0, 5.0});
    CHECK(r.result.mostBitsCounted == 1000.0);   // a whole window's, not the first's 922 or the last's 2
    CHECK(r.result.lockPercent.empty());
    CHECK(r.result.accumulatedMissedFrames.empty());
    CHECK(r.result.bep.empty());
    CHECK(r.result.estimatedBitErrors.empty());
    CHECK(r.result.channels.empty());
    CHECK(r.errors.empty());
    REQUIRE(r.logs.size() == 3);
    CHECK(r.logs[0] == "[CH 13] processing...");
    CHECK(r.logs[1] == "[CH 13] 626 bytes processed: 5 bit errors in 4924 bits compared with PRN15, 0 bits not "
                       "compared, lined up 1 time(s).");
    CHECK(r.logs[2].starts_with("[CH 13] complete \xE2\x80\x94 6 samples extracted, elapsed "));
    CHECK(r.finished == std::vector<bool>{true});
}

TEST_CASE("Bit Error Rate: PRN11 is checked as PRN11, and the wrong pattern compares nothing")
{
    const Sequence s = sequenceOf(PrnPattern::Prn11);
    Bits bits = run(s, 99, 3000);
    flip(bits, 2500);
    const Ran r = runBits(berParams(PrnPattern::Prn11), bits);
    REQUIRE(r.ok);
    checkDoubles(r.result.bitErrorRate, {0.0, 0.0, 1.0 / 999.0});
    checkDoubles(r.result.countedBitErrors, {0.0, 0.0, 1.0});
    CHECK(anyLineHas(r.logs, "1 bit errors in 2925 bits compared with PRN11, 0 bits not compared, lined up 1 "
                             "time(s)."));

    const Ran wrong = runBits(berParams(PrnPattern::Prn15), bits);
    CHECK(!wrong.ok);
    CHECK(wrong.errors == Strings{"[CH 13] no stretch of the stream follows PRN15, so no bit was compared. Is the "
                                  "data inverted or randomized, or another pattern?"});
    CHECK(wrong.finished == std::vector<bool>{false});
    CHECK(anyLineHas(wrong.logs, "0 bit errors in 0 bits compared with PRN15, 0 bits not compared, lined up 0 "
                                 "time(s)."));
    CHECK(!anyLineHas(wrong.logs, "complete"));
}

TEST_CASE("Bit Error Rate: inverted data compares nothing until Invert is set, and a randomized stream is derandomized")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    const Bits clean = run(s, 5, 4000);
    Bits upside_down = clean;
    invert(upside_down, 0, upside_down.size());

    const Ran refused = runBits(berParams(PrnPattern::Prn15), upside_down);
    CHECK(!refused.ok);
    REQUIRE(refused.errors.size() == 1);
    CHECK(contains(refused.errors[0], "Is the data inverted"));

    ProcessingParams inverted = berParams(PrnPattern::Prn15);
    inverted.isInverted = true;
    const Ran r = runBits(inverted, upside_down);
    REQUIRE(r.ok);
    checkDoubles(r.result.bitErrorRate, {0.0, 0.0, 0.0, 0.0});
    CHECK(anyLineHas(r.logs, "0 bit errors in 3921 bits compared with PRN15"));

    // Randomized: nothing lines up as it is, and all of it does once derandomized.
    const Bits scrambled = randomized(clean);
    CHECK(!runBits(berParams(PrnPattern::Prn15), scrambled).ok);
    ProcessingParams derandomize = berParams(PrnPattern::Prn15);
    derandomize.isRandomized = true;
    const Ran d = runBits(derandomize, scrambled);
    REQUIRE(d.ok);
    checkDoubles(d.result.countedBitErrors, {0.0, 0.0, 0.0, 0.0});
    CHECK(anyLineHas(d.logs, "0 bit errors in 3921 bits compared with PRN15"));
}

TEST_CASE("Bit Error Rate: bits that cannot be compared count half wrong, in the window and in the total")
{
    // The stream turns inverted at the end of its second block of 1024 and stays so: the third block shows it (every
    // bit of it an error), and from bit 3151 on nothing is compared.
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    Bits bits = run(s, 0, 7001);
    invert(bits, 79 + 2048, bits.size());
    const Ran r = runBits(berParams(PrnPattern::Prn15), bits);
    REQUIRE(r.ok);
    // Windows: bits 0-1000, 1001-2000, 2001-3000, 3001-4000 and so on. The inverted stretch starts at 2127.
    checkDoubles(r.result.bitErrorRate,
                 {0.0, 0.0, 874.0 / 1000.0, (150.0 + 0.5 * 850.0) / 1000.0, 0.5, 0.5, 0.5});
    checkDoubles(r.result.countedBitErrors, {0.0, 0.0, 874.0, 1449.0, 1949.0, 2449.0, 2949.0});
    CHECK(anyLineHas(r.logs, "1024 bit errors in 3072 bits compared with PRN15, 3850 bits not compared, lined up 1 "
                             "time(s)."));
}

TEST_CASE("Bit Error Rate: a window with no bits reads a half, and adds half the bits it should have held")
{
    // On the recording's clock, one second a bit: 3000 bits from second 5000, then nothing until second 11500, where
    // the link is further along its sequence. The windows from 8000 to 11000 have no bits.
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    ProcessingParams p = berParams(PrnPattern::Prn15);
    p.useDataRateClock = false;
    const Bits first  = run(s, 0, 3000);
    const Bits second = run(s, 3000 + 6500, 2000);
    const Ran r = runPackets(p, {{first, 5000.0}, {second, 11500.0}});
    REQUIRE(r.ok);
    checkDoubles(r.result.timesSec, {5000.0, 6000.0, 7000.0, 8000.0, 9000.0, 10000.0, 11000.0, 12000.0, 13000.0});

    // What the bits after the gap come to, by the reference: compared with the copy's old place until they have
    // lined up again. Their windows hold bits 0 to 500, 501 to 1500 and the rest.
    Reference reference(s);
    for (const std::uint8_t b : first)
    {
        reference.bit(b);
    }
    reference.take();
    std::vector<Counts> after;
    for (std::uint64_t k = 0; k < second.size(); ++k)
    {
        reference.bit(second[k]);
        if (k == 500 || k == 1500 || k + 1 == second.size())
        {
            after.push_back(reference.take());
        }
    }
    REQUIRE(after[0].errors > 0);
    REQUIRE(after[0].errors < 20);
    CHECK(reference.lineUps() == 2);
    const double e = static_cast<double>(after[0].errors);
    checkDoubles(r.result.bitErrorRate, {0.0, 0.0, 0.0, 0.5, 0.5, 0.5, e / 501.0, 0.0, 0.0});
    // Each window with no bits: half of 1000 s at one bit a second.
    checkDoubles(r.result.countedBitErrors, {0.0, 0.0, 0.0, 500.0, 1000.0, 1500.0, 1500.0 + e, 1500.0 + e,
                                             1500.0 + e});
    CHECK(anyLineHas(r.logs, "lined up 2 time(s)."));

    // The rate the operator gives is the rate the missing bits are counted at.
    ProcessingParams faster = p;
    faster.dataRateBps = 4.0;
    const Ran f = runPackets(faster, {{first, 5000.0}, {second, 11500.0}});
    REQUIRE(f.ok);
    CHECK(f.result.countedBitErrors[5] == 6000.0);

    // Before the stream has ever lined up, nothing counts: 50 bits, then the gap.
    const Ran early = runPackets(p, {{run(s, 0, 50), 5000.0}, {second, 11500.0}});
    REQUIRE(early.ok);
    REQUIRE(early.result.bitErrorRate.size() == 9);
    checkDoubles({early.result.bitErrorRate.begin(), early.result.bitErrorRate.begin() + 6},
                 {0.5, 0.5, 0.5, 0.5, 0.5, 0.5});
    checkDoubles(early.result.countedBitErrors, {0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0});
    CHECK(early.result.bitErrorRate[6] == 0.0);   // 501 bits, the first of them the line-up and the rest compared
    Reference early_reference(s);
    for (std::uint64_t k = 0; k < 50 + second.size(); ++k)
    {
        early_reference.bit(k < 50 ? s.bits[k] : second[k - 50]);
    }
    const Counts early_counts = early_reference.take();
    CHECK(early_counts.beforeLineUp > 50 + 64);
    CHECK(anyLineHas(early.logs, std::format("0 bit errors in {} bits compared with PRN15, 0 bits not compared, "
                                             "lined up 1 time(s).",
                                             early_counts.compared)));
}

TEST_CASE("Bit Error Rate: the result does not depend on how the stream is cut into packets")
{
    const Sequence s = sequenceOf(PrnPattern::Prn15);
    std::mt19937 rng(99);
    Bits bits = run(s, 0, 20000);
    for (int k = 0; k < 300; ++k)
    {
        flip(bits, 100 + rng() % 19900);
    }
    invert(bits, 9000, 13000);
    const Ran whole = runBits(berParams(PrnPattern::Prn15), bits);
    REQUIRE(whole.ok);
    for (const std::size_t size : {std::size_t{8}, std::size_t{24}, std::size_t{1000}, std::size_t{4096}})
    {
        INFO("packets of " << size << " bits");
        std::vector<Packet> packets;
        for (std::size_t at = 0; at < bits.size(); at += size)
        {
            packets.push_back({Bits(bits.begin() + static_cast<std::ptrdiff_t>(at),
                                    bits.begin() + static_cast<std::ptrdiff_t>(std::min(at + size, bits.size()))),
                               0.0});
        }
        const Ran cut = runPackets(berParams(PrnPattern::Prn15), packets);
        REQUIRE(cut.ok);
        CHECK(cut.result.timesSec == whole.result.timesSec);
        CHECK(cut.result.bitErrorRate == whole.result.bitErrorRate);
        CHECK(cut.result.countedBitErrors == whole.result.countedBitErrors);
    }
    CHECK(whole.result.countedBitErrors.back() > 1000.0);
}

// ---------------------------------------------------------------------------
// The job
// ---------------------------------------------------------------------------

TEST_CASE("Bit Error Rate: the job needs a pattern and a sample period, and no sync pattern or frame length")
{
    ProcessingParams base;
    base.timeChannelId = 1;
    StreamJobContext context;
    context.swapBytes = false;
    StreamJobConfig cfg;
    cfg.pcmChannelId = 13;
    cfg.mode         = StreamMode::BitErrorRate;
    cfg.syncPattern.clear();
    cfg.bitsInMinorFrame  = 0;
    cfg.prnPattern        = 11;
    cfg.randomized        = true;
    cfg.inverted          = true;
    cfg.dataRateMbps      = 2.5;
    cfg.samplePeriodIndex = 2;

    StreamJob job;
    StreamJobReport report;
    REQUIRE_MESSAGE(buildStreamJob(cfg, base, context, job, report), report.error);
    CHECK(job.params.mode == StreamMode::BitErrorRate);
    CHECK(job.params.prnPattern == PrnPattern::Prn11);
    CHECK(job.params.pcmChannelId == 13);
    CHECK(job.params.timeChannelId == 1);
    CHECK(job.params.isRandomized);
    CHECK(job.params.isInverted);
    CHECK(!job.params.swapBytes);
    CHECK(job.params.dataRateBps == 2.5e6);
    CHECK(job.params.samplePeriodSec == TimeConstants::kSamplePeriod10ms);
    CHECK(job.params.streamLabel == "Ch 13");
    CHECK(job.params.dqePayloadBits == 0u);
    REQUIRE(job.frameSetup != nullptr);
    CHECK(job.frameSetup->length() == 0);
    CHECK(report.log == Strings{"  Ch 13: Bit Error Rate, PRN11."});
    // What the recording's reader is handed in place of a frame: a frame's shape, which the worker never reads.
    CHECK(job.params.bitsInMinorFrame == 32767);
    CHECK(job.params.syncPatternLength == 32);
    CHECK(job.params.frameSyncMask == 0xFFFFFFFFu);

    cfg.prnPattern = 15;
    cfg.label      = "PRN link";
    cfg.randomized = false;
    cfg.inverted   = false;
    report = {};
    REQUIRE(buildStreamJob(cfg, base, context, job, report));
    CHECK(job.params.prnPattern == PrnPattern::Prn15);
    CHECK(!job.params.isRandomized);
    CHECK(!job.params.isInverted);
    CHECK(report.log == Strings{"  PRN link: Bit Error Rate, PRN15."});

    for (const int pattern : {0, 9, 12, 14, 16, 23, -15})
    {
        cfg.prnPattern = pattern;
        report = {};
        CHECK(!buildStreamJob(cfg, base, context, job, report));
        CHECK(report.error == "PRN link: A PRN pattern is required: PRN11 or PRN15.");
        CHECK(report.log.empty());
    }
    cfg.prnPattern        = 15;
    cfg.samplePeriodIndex = 3;
    report = {};
    CHECK(!buildStreamJob(cfg, base, context, job, report));
    CHECK(report.error == "PRN link: Sample period index is invalid.");
    CHECK(report.log.empty());

    // The other modes' jobs carry no pattern.
    StreamJobConfig lock;
    lock.pcmChannelId = 13;
    lock.syncPattern  = "FE6B2840";
    lock.prnPattern   = 15;
    report = {};
    REQUIRE(buildStreamJob(lock, base, context, job, report));
    CHECK(job.params.mode == StreamMode::FrameSyncLockStats);
    CHECK(job.params.prnPattern == PrnPattern::None);
}

// ---------------------------------------------------------------------------
// Recordings
// ---------------------------------------------------------------------------

TEST_CASE("Bit Error Rate: the committed PRN sample's bit errors are the count made from its bytes, PRN15 and PRN11")
{
    // Channel 13 is PRN15 and stops for eight seconds part way (the sample is two pieces of a recording): 80 windows
    // with no bits, and the stream lined up again after them. Channel 15 is PRN11, with no gap.
    checkRecording("prn_testfile, sample.ch10", 13, PrnPattern::Prn15, 80);
    checkRecording("prn_testfile, sample.ch10", 15, PrnPattern::Prn11, 0);

    // Each with the other's pattern, and channel 13 inverted, compares nothing and fails.
    const fs::path path = recordingFile("prn_testfile, sample.ch10");
    for (const Ran& r : {runRecording(path, 13, 11, 0), runRecording(path, 15, 15, 0), runRecording(path, 13, 15, 0,
                                                                                                    true)})
    {
        CHECK(!r.ok);
        REQUIRE(r.errors.size() == 1);
        CHECK(contains(r.errors[0], "so no bit was compared"));
        CHECK(r.finished == std::vector<bool>{false});
    }
}

TEST_CASE("Bit Error Rate: the committed lab sample's bit errors are the count made from its bytes")
{
    checkRecording("prn15_dqe_testfile, sample.ch10", 13, PrnPattern::Prn15, 0);
}

TEST_CASE("Bit Error Rate: the lab recordings' bit errors are the count made from their bytes, through the fade")
{
    for (const char* file : {"PRN-15, 5.0M DQE.ch10", "PRN-15, 20.0M DQE.ch10"})
    {
        if (!fs::exists(repoRoot() / "tests" / "data" / file))
        {
            MESSAGE("not here, so not checked: " << file);
            continue;
        }
        checkRecording(file, 13, PrnPattern::Prn15, 0);
    }
}
