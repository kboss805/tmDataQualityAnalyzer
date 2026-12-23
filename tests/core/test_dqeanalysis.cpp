// The DQM/DQE analysis (version 4.0, phase 2; docs/future_plans/v4-dqm-dqe.md): a stream's DQE headers found by the
// Frame Sync scan, each block's DQM read in lock and turned into a bit error probability, each window the mean of its
// blocks' BEP (a missed block, a bit out of lock and a window with no bits all 0.5), and the running total of
// estimated bit errors. In-memory streams with answers known beforehand, the committed synthetic recording against
// its side file, the job builder, and the full PRN-AGC twin against its own side file when it is here.

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <memory>
#include <iterator>
#include <string>
#include <thread>
#include <vector>

#include "ch10packetreader.h"
#include "chapter10reader.h"
#include "constants.h"
#include "doctest.h"
#include "dqe.h"
#include "dqegen.h"
#include "frameprocessor.h"
#include "packetqueue.h"
#include "processedstreamdata.h"
#include "streamjobbuilder.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

constexpr double kSyntheticStart = 1797595200.0;  // the synthetic recording's first packet, as IRIG seconds
constexpr double kSyntheticBitPeriod = 1.0 / 500000.0;

/// What a FrameProcessor reported.
struct Heard
{
    Strings logs;
    Strings errors;
};

class HeardSink final : public ProcessingEvents
{
public:
    explicit HeardSink(Heard& h) : m_h(h) {}
    void logMessage(const std::string& m) override { m_h.logs.push_back(m); }
    void errorOccurred(const std::string& m) override { m_h.errors.push_back(m); }
    void processingFinished(bool) override {}

private:
    Heard& m_h;
};

/// The lines of @p text (LF or CR LF), the empty last one left out.
std::vector<std::string> splitLines(const std::string& text)
{
    std::vector<std::string> out;
    std::size_t at = 0;
    while (at < text.size())
    {
        std::size_t end = text.find('\n', at);
        if (end == std::string::npos)
        {
            end = text.size();
        }
        std::string line = text.substr(at, end - at);
        if (!line.empty() && line.back() == '\r')
        {
            line.pop_back();
        }
        out.push_back(std::move(line));
        at = end + 1;
    }
    return out;
}

bool anyContains(const Strings& lines, const std::string& text)
{
    return std::any_of(lines.begin(), lines.end(),
                       [&](const std::string& l) { return l.find(text) != std::string::npos; });
}

// ---------------------------------------------------------------------------
// In-memory streams: 1 Mbps (a bit a microsecond), packets of 8000 bits stamped with their first bit's time.
// ---------------------------------------------------------------------------

struct Block
{
    std::uint16_t dqm = dqe::kMaxDqm;
    bool          sync = true;     ///< false: a damaged sync word, which no search finds
    std::uint16_t reserved = 0;
    std::uint8_t  version = dqe::kVersion106_22;
    std::vector<std::uint32_t> falseSyncWords; ///< 16-bit words of the payload that hold the sync word by chance
};

/// @p startBits zeros (what a recording holds before its first header), the blocks, each a header and an all-zero
/// payload (zeros hold no FAC4, so a search finds the headers alone), then @p deadBlocks blocks' worth of zeros with
/// no header.
dqegen::BitBuffer stream(const std::vector<Block>& blocks, std::uint32_t payload, std::uint32_t deadBlocks = 0,
                         std::uint32_t startBits = 0)
{
    dqegen::BitBuffer bits;
    for (std::uint32_t i = 0; i < startBits; ++i)
    {
        bits.pushBits(0, 1);
    }
    for (const Block& b : blocks)
    {
        dqe::Header h;
        h.sync     = b.sync ? dqe::kSyncWord : dqegen::damagedHeader().sync;
        h.reserved = b.reserved;
        h.version  = b.version;
        h.dqm      = b.dqm;
        bits.pushBytes(dqe::encodeHeader(h));
        for (std::uint32_t i = 0; i < payload / 16; ++i)
        {
            const bool fake = std::find(b.falseSyncWords.begin(), b.falseSyncWords.end(), i) != b.falseSyncWords.end();
            bits.pushBits(fake ? dqe::kSyncWord : 0, 16);
        }
    }
    for (std::uint64_t i = 0; i < std::uint64_t{deadBlocks} * (payload + dqe::kHeaderBits) / 16; ++i)
    {
        bits.pushBits(0, 16);
    }
    return bits;
}

ProcessingParams memoryParams(std::uint32_t payload, double period)
{
    ProcessingParams p;
    p.pcmChannelId    = 9;
    p.streamLabel     = "DQE";
    p.mode            = StreamMode::DqmDqe;
    p.dqePayloadBits  = payload;
    p.samplePeriodSec = period;
    ResolvedPcmAttrs& a = p.resolvedAttrs;
    a.syncPat      = dqe::kSyncWord;
    a.syncMask     = 0xFFFF;
    a.syncPatLen   = dqe::kSyncBits;
    a.bitsInFrame  = payload + dqe::kHeaderBits;
    a.wordsInFrame = (payload + dqe::kHeaderBits) / 16;
    a.wordLen      = 16;
    a.wordMask     = 0xFFFF;
    a.minSyncs     = 1;
    a.delta100ns   = 10.0;   // 1 us a bit
    a.needsSwap    = false;
    a.resolved     = true;
    return p;
}

struct MemoryRun
{
    bool                ok = false;
    ProcessedStreamData result;
    Heard               heard;
};

/// Runs @p bits as packets of 8000 bits from time @p origin; a packet that starts at or after @p gapAt bits is stamped
/// @p gapSeconds later (no bits in between).
MemoryRun run(const ProcessingParams& params, const dqegen::BitBuffer& bits, double origin = 1000.0,
              std::uint64_t gapAt = UINT64_MAX, double gapSeconds = 0.0)
{
    PacketQueue queue;
    ProcessingParams p = params;
    p.packetQueue = &queue;
    constexpr std::uint64_t kPacketBits = 8000;
    const auto& bytes = bits.bytes();
    std::vector<PacketItem> items;
    for (std::uint64_t at = 0; at < bits.size(); at += kPacketBits)
    {
        const std::uint64_t n = std::min(kPacketBits, bits.size() - at);
        PacketItem item;
        item.payload = std::make_shared<const std::vector<std::uint8_t>>(
            bytes.begin() + static_cast<std::ptrdiff_t>(at / 8),
            bytes.begin() + static_cast<std::ptrdiff_t>((at + n + 7) / 8));
        item.packetBits     = n;
        item.baseAbsSeconds = origin + static_cast<double>(at) * 1e-6 + (at >= gapAt ? gapSeconds : 0.0);
        items.push_back(std::move(item));
    }
    MemoryRun r;
    std::thread feeder([&] {
        for (PacketItem& item : items)
        {
            queue.enqueue(std::move(item));
        }
        PacketItem end;
        end.endOfStream = true;
        queue.enqueue(end);
    });
    FrameProcessor fp;
    fp.setEvents(std::make_shared<HeardSink>(r.heard));
    r.ok = fp.process(p, nullptr);
    feeder.join();
    r.result = fp.takeResult();
    return r;
}

/// The share of a payload bit a bit stands for: N / (N + 16) in lock past a DQM, N / (N + 48) out of lock.
double inLockShare(double n) { return n / (n + dqe::kSyncBits); }
double unlockedShare(double n) { return n / (n + dqe::kHeaderBits); }

// ---------------------------------------------------------------------------
// A recording through the app's reader, as a DQM/DQE stream
// ---------------------------------------------------------------------------

struct FileRun
{
    bool                ok = false;
    ProcessedStreamData result;
    Heard               heard;
};

FileRun fileRun(const fs::path& path, int channel, int payload, bool inverted, int periodIndex = 1)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());

    ProcessingParams base;
    base.filename      = path;
    base.timeChannelId = meta.getFirstTimeChannelID();
    StreamJobConfig cfg;
    cfg.pcmChannelId      = channel;
    cfg.mode              = StreamMode::DqmDqe;
    cfg.dqePayloadBits    = payload;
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
    FrameProcessor processor;
    FileRun r;
    processor.setEvents(std::make_shared<HeardSink>(r.heard));
    r.ok = processor.process(job.params, nullptr);
    readerThread.join();
    r.result = processor.takeResult();
    return r;
}

/// Each window's BEP worked out from a side file's blocks alone, by the analysis's rule: a block whose header is good
/// counts its BEP over its bits from the end of its DQM to the end of the next block's sync word (N + 16 bits, each
/// N / (N + 16) of a payload bit), the first block like any other; a block whose header was missed counts 0.5 over its
/// bits from the end of its sync word to the end of the next block's (N + 48, each N / (N + 48) of a payload bit).
/// @p blocks are in stream order with no time gaps between them.
struct SideBlock
{
    double time = 0.0;      ///< the header's first bit
    bool   good = false;
    double bep  = 0.5;
};

std::vector<double> expectedWindows(const std::vector<SideBlock>& blocks, double payload, double bitPeriod,
                                    double start, double period, int windows)
{
    std::vector<double> errors(static_cast<std::size_t>(windows), 0.0);
    std::vector<double> weight(static_cast<std::size_t>(windows), 0.0);
    const double block_time = (payload + dqe::kHeaderBits) * bitPeriod;
    const auto add = [&](double from, double to, double bep, double share) {
        for (int k = 0; k < windows; ++k)
        {
            const double lo = std::max(from, start + k * period);
            const double hi = std::min(to, start + (k + 1) * period);
            if (hi > lo)
            {
                const double bits = (hi - lo) / bitPeriod * share;
                errors[static_cast<std::size_t>(k)] += bep * bits;
                weight[static_cast<std::size_t>(k)] += bits;
            }
        }
    };
    for (std::size_t b = 0; b < blocks.size(); ++b)
    {
        const double t = blocks[b].time;
        const double next_sync_end = t + block_time + dqe::kSyncBits * bitPeriod;
        if (!blocks[b].good)
        {
            add(t + dqe::kSyncBits * bitPeriod, next_sync_end, 0.5, unlockedShare(payload));
        }
        else
        {
            add(t + dqe::kHeaderBits * bitPeriod, next_sync_end, blocks[b].bep, inLockShare(payload));
        }
    }
    std::vector<double> bep;
    for (int k = 0; k < windows; ++k)
    {
        bep.push_back(errors[static_cast<std::size_t>(k)] / weight[static_cast<std::size_t>(k)]);
    }
    return bep;
}

/// Channel @p channel's rows of the synthetic recording's side file, up to @p until seconds:
/// channel,block,time_s,payload_bits,state,dqm,reserved,version.
std::vector<SideBlock> syntheticBlocks(int channel, double until)
{
    std::vector<SideBlock> blocks;
    for (const std::string& row : splitLines(readBytes(recordingFile("dqe_synthetic.blocks.csv"))))
    {
        std::vector<std::string> f;
        std::size_t at = 0;
        for (std::size_t comma; (comma = row.find(',', at)) != std::string::npos; at = comma + 1)
        {
            f.push_back(row.substr(at, comma - at));
        }
        f.push_back(row.substr(at));
        if (f.size() != 8 || f[0] != std::to_string(channel))
        {
            continue;
        }
        SideBlock b;
        b.time = std::stod(f[2]);
        if (b.time >= until)
        {
            break;
        }
        b.good = f[4] == "good";
        b.bep  = dqe::bepFromDqm(static_cast<std::uint16_t>(std::stoul(f[5])));
        blocks.push_back(b);
    }
    return blocks;
}

void checkWindows(const ProcessedStreamData& r, const std::vector<double>& expected, int from)
{
    REQUIRE(r.bep.size() >= expected.size());
    for (std::size_t k = static_cast<std::size_t>(from); k < expected.size(); ++k)
    {
        CHECK_MESSAGE(r.bep[k] == doctest::Approx(expected[k]).epsilon(1e-3), "window " << k);
    }
}

} // namespace

// ---------------------------------------------------------------------------
// In memory
// ---------------------------------------------------------------------------

TEST_CASE("DQE analysis: a stream of one DQM reads that DQM's BEP in every window, the first too")
{
    const std::vector<Block> blocks(50, Block{43690});
    const MemoryRun r = run(memoryParams(1024, 0.01), stream(blocks, 1024));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() >= 4);
    CHECK(r.result.lockPercent.empty());   // no DQE lock % series (decided)
    CHECK(r.result.accumulatedMissedFrames.empty());
    CHECK(r.result.bep.size() == r.result.timesSec.size());
    CHECK(r.result.estimatedBitErrors.size() == r.result.timesSec.size());
    for (std::size_t k = 0; k < r.result.bep.size(); ++k)
    {
        CHECK(r.result.bep[k] == doctest::Approx(dqe::bepFromDqm(43690)).epsilon(1e-9));
    }
    CHECK(std::is_sorted(r.result.estimatedBitErrors.begin(), r.result.estimatedBitErrors.end()));
    // Fifty blocks at 1e-8 over their payload, the last without the 16 bits of a next block's sync word.
    CHECK(r.result.estimatedBitErrors.back() ==
          doctest::Approx((50 * 1040 - 16) * inLockShare(1024) * dqe::bepFromDqm(43690)).epsilon(1e-9));
    CHECK(anyContains(r.heard.logs, "50 DQE headers read in lock of 50 blocks the bits hold, 0 blocks missed."));
}

TEST_CASE("DQE analysis: half the blocks good and half missed reads BEP 0.25, not the mean of their DQM")
{
    // 20 good blocks and 20 blocks of nothing (less the 16 bits where the last good block looks for the next sync
    // word). The mean of the DQM would put it at half the axis, 1e-6.
    const MemoryRun r = run(memoryParams(4096, 1e3), stream(std::vector<Block>(20), 4096, 20));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() == 1);
    const double lost = (20 * (4096 + 48) - 16) * unlockedShare(4096);
    CHECK(r.result.bep[0] == doctest::Approx(0.5 * lost / (20 * 4096 + lost)).epsilon(1e-9));
    CHECK(r.result.bep[0] == doctest::Approx(0.25).epsilon(1e-3));
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(0.5 * lost).epsilon(1e-9));
}

TEST_CASE("DQE analysis: a missed header costs its own block and no more")
{
    // The block grid holds through a missed header, so the next header, where the grid puts it, locks at once.
    std::vector<Block> blocks(40);
    blocks[20].sync = false;
    const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024));
    REQUIRE(r.ok);
    REQUIRE(r.result.estimatedBitErrors.size() == 1);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(0.5 * 1024).epsilon(1e-6));
    CHECK(anyContains(r.heard.logs, "39 DQE headers read in lock of 40 blocks the bits hold, 1 blocks missed."));
}

TEST_CASE("DQE analysis: false syncs in the payloads of missed blocks do not move the block grid")
{
    // Two missed headers, and in each of their payloads the sync word by chance, at different places: the search stops
    // on each, and the header after them, where the block grid puts it, still locks at once. The two missed blocks
    // cost theirs and no more.
    std::vector<Block> blocks(40);
    blocks[20].sync = false;
    blocks[20].falseSyncWords = {10};
    blocks[21].sync = false;
    blocks[21].falseSyncWords = {30};
    const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024));
    REQUIRE(r.ok);
    REQUIRE(r.result.estimatedBitErrors.size() == 1);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(2 * 0.5 * 1024).epsilon(1e-6));
}

TEST_CASE("DQE analysis: the part block a recording starts in is no measurement, and the first whole block has its own")
{
    // The recording starts anywhere from one bit of a block to nearly a whole one before the first header. The first
    // block reads 1e-3 and the rest 1e-8, so the total says whose BEP the first block was given.
    std::vector<Block> blocks(50, Block{43690});
    blocks[0].dqm = 16384;
    const double expected = (1040 * dqe::bepFromDqm(16384) + (49 * 1040 - 16) * dqe::bepFromDqm(43690))
                          * inLockShare(1024);
    for (const std::uint32_t start : {1u, 500u, 1055u, 1056u, 1057u, 1064u})
    {
        INFO("bits before the first header: " << start);
        const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024, 0, start));
        REQUIRE(r.ok);
        REQUIRE(r.result.bep.size() == 1);
        CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(expected).epsilon(1e-9));
        CHECK(r.result.bep[0] == doctest::Approx(expected / ((50 * 1040 - 16) * inLockShare(1024))).epsilon(1e-9));
        CHECK(anyContains(r.heard.logs, "50 DQE headers read in lock of 50 blocks the bits hold, 0 blocks missed."));
    }
}

TEST_CASE("DQE analysis: windows that close before the first lock are given what the headers in them say")
{
    // Blocks of 16,432 us and windows of 10 ms: the second header, which confirms the first, comes in the fourth.
    std::vector<Block> blocks(10, Block{43690});
    blocks[0].dqm = 16384;
    const std::uint32_t n = 16384;
    const MemoryRun r = run(memoryParams(n, 0.01), stream(blocks, n, 0, 12000));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() == 18);
    const double first = dqe::bepFromDqm(16384);
    const double rest  = dqe::bepFromDqm(43690);
    CHECK(r.result.bep[0] == doctest::Approx(first).epsilon(1e-9));   // all part block: the nearest header's
    CHECK(r.result.estimatedBitErrors[0] == 0.0);                     // and no errors of its own
    CHECK(r.result.bep[1] == doctest::Approx(first).epsilon(1e-9));
    // The first block's bits past its DQM are the stream's 12,048 to 28,448.
    CHECK(r.result.estimatedBitErrors[1] == doctest::Approx((20000 - 12048) * inLockShare(n) * first).epsilon(1e-3));
    CHECK(r.result.estimatedBitErrors[2] ==
          doctest::Approx((28448 - 12048) * inLockShare(n) * first).epsilon(1e-3));
    CHECK(r.result.bep[2] == doctest::Approx((8448 * first + 1520 * rest) / 9968).epsilon(1e-3));
    for (std::size_t k = 3; k < r.result.bep.size(); ++k)
    {
        CHECK_MESSAGE(r.result.bep[k] == doctest::Approx(rest).epsilon(1e-9), "window " << k);
    }
    CHECK(std::is_sorted(r.result.estimatedBitErrors.begin(), r.result.estimatedBitErrors.end()));
}

TEST_CASE("DQE analysis: the sync word by chance in the first payloads costs their blocks nothing")
{
    // The search moves to each false sync, so the first two blocks go unconfirmed until later headers make the lock.
    std::vector<Block> blocks(40, Block{43690});
    blocks[0].dqm = 16384;
    blocks[0].falseSyncWords = {10, 11};
    blocks[1].falseSyncWords = {30};
    const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024, 0, 300));
    REQUIRE(r.ok);
    const double expected = (1040 * dqe::bepFromDqm(16384) + (39 * 1040 - 16) * dqe::bepFromDqm(43690))
                          * inLockShare(1024);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(expected).epsilon(1e-9));
    CHECK(anyContains(r.heard.logs, "40 DQE headers read in lock of 40 blocks the bits hold, 0 blocks missed."));
}

TEST_CASE("DQE analysis: whole blocks with no header before the first one are missed blocks")
{
    // More of them than the scan looks back for headers in, and fewer; 300 bits of a part block before them.
    for (const std::uint32_t dead : {3u, 40u})
    {
        INFO("dead blocks: " << dead);
        const MemoryRun r = run(memoryParams(1024, 1e3), stream(std::vector<Block>(30), 1024, 0, dead * 1072 + 300));
        REQUIRE(r.ok);
        CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(0.5 * dead * 1024).epsilon(1e-6));
        // And in 10 ms windows the total comes to the same.
        const MemoryRun w = run(memoryParams(1024, 0.01), stream(std::vector<Block>(30), 1024, 0, dead * 1072 + 300));
        REQUIRE(w.ok);
        CHECK(w.result.estimatedBitErrors.back() == doctest::Approx(0.5 * dead * 1024).epsilon(1e-6));
        CHECK(w.result.bep.back() < 1e-11);
    }
}

TEST_CASE("DQE analysis: the log never counts more headers than blocks")
{
    // Ten whole blocks and an eleventh cut off after its header: eleven headers, in the bits of ten blocks.
    const dqegen::BitBuffer whole = stream(std::vector<Block>(11), 1024);
    dqegen::BitBuffer cut;
    for (std::uint64_t i = 0; i < 10 * 1072 + 64; i += 8)
    {
        cut.pushBits(whole.bytes()[static_cast<std::size_t>(i / 8)], 8);
    }
    const MemoryRun r = run(memoryParams(1024, 1e3), cut);
    REQUIRE(r.ok);
    CHECK(anyContains(r.heard.logs, "11 DQE headers read in lock of 11 blocks the bits hold, 0 blocks missed."));
}

TEST_CASE("DQE analysis: a gap before the first lock stays a gap")
{
    // The first packet is 8000 bits of a part block, then 50 ms with no packets, then the rest and the blocks.
    const std::uint32_t n = 16384;
    const MemoryRun r = run(memoryParams(n, 0.01), stream(std::vector<Block>(8, Block{43690}), n, 0, 9000), 1000.0,
                            8000, 0.05);
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() > 8);
    CHECK(r.result.bep[0] == doctest::Approx(dqe::bepFromDqm(43690)).epsilon(1e-9));
    int gaps = 0;
    for (std::size_t k = 1; k < 5; ++k)
    {
        CHECK(r.result.bep[k] == 0.5);
        const double added = r.result.estimatedBitErrors[k] - r.result.estimatedBitErrors[k - 1];
        CHECK(added == doctest::Approx(0.5 * 0.01 * 1e6 * unlockedShare(n)).epsilon(1e-9));
        ++gaps;
    }
    CHECK(gaps == 4);
    CHECK(r.result.estimatedBitErrors.back() == doctest::Approx(gaps * 5000 * unlockedShare(n)).epsilon(1e-6));
}

TEST_CASE("DQE analysis: a lone sync word a block's length from the first bit is not a lock")
{
    // Nothing confirms it: no header follows. A lock here would read one header and call the stream good.
    std::vector<Block> one(1);
    const MemoryRun r = run(memoryParams(1024, 0.01), stream(one, 1024, 20, 1072 - 16));
    CHECK_FALSE(r.ok);
    CHECK(anyContains(r.heard.errors, "no header read in lock"));
}

TEST_CASE("DQE analysis: a last window with no header in it is still reported, at 0.5")
{
    // 60 blocks of 1,072 bits at 1 Mbps, the last 20 with nothing in them: 64,320 bits fill six 10 ms windows and
    // leave 4,320 bits, all of them lost, for a seventh.
    const MemoryRun r = run(memoryParams(1024, 0.01), stream(std::vector<Block>(40), 1024, 20));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() == 7);
    CHECK(r.result.bep.back() == 0.5);
}

TEST_CASE("DQE analysis: with the wrong payload size no header is read, and every window reads 0.5")
{
    const MemoryRun r = run(memoryParams(2048, 0.01), stream(std::vector<Block>(40), 1024));
    CHECK_FALSE(r.ok);
    CHECK(anyContains(r.heard.errors, "DQE sync word found but no header read in lock"));
    CHECK(anyContains(r.heard.errors, "2048-bit payload"));
    REQUIRE(!r.result.bep.empty());
    for (double bep : r.result.bep)
    {
        CHECK(bep == 0.5);
    }
}

TEST_CASE("DQE analysis: an inverted stream is read with Invert, and not found without it")
{
    dqegen::BitBuffer bits = stream(std::vector<Block>(30, Block{32767}), 1024);
    bits.invert();
    ProcessingParams p = memoryParams(1024, 0.01);
    p.isInverted = true;
    const MemoryRun inverted = run(p, bits);
    REQUIRE(inverted.ok);
    CHECK(inverted.result.bep[1] == doctest::Approx(dqe::bepFromDqm(32767)).epsilon(1e-9));

    const MemoryRun plain = run(memoryParams(1024, 0.01), bits);
    CHECK_FALSE(plain.ok);
    CHECK(anyContains(plain.heard.errors, "no DQE sync word found \xE2\x80\x94 sync word 0xFAC4, 1024-bit payload."));
}

TEST_CASE("DQE analysis: odd reserved and version fields are counted for the log and the DQM still read")
{
    std::vector<Block> blocks(30, Block{21845});
    blocks[10].reserved = 0x123;
    blocks[11].version  = dqe::kVersion106_17;   // known
    blocks[12].version  = 7;                     // not known
    const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024));
    REQUIRE(r.ok);
    CHECK(anyContains(r.heard.logs, "1 DQE headers with reserved bits set, 1 with a version this does not know."));
    CHECK(anyContains(r.heard.logs, "30 DQE headers read in lock"));
}

TEST_CASE("DQE analysis: a window with no bits reads 0.5 and adds half the payload it should have held")
{
    // 20 ms of blocks, 50 ms with no packets, 20 ms more; 10 ms windows at 1 Mbps.
    const std::uint32_t n = 1024;
    const dqegen::BitBuffer bits = stream(std::vector<Block>(38, Block{54613}), n);
    const MemoryRun r = run(memoryParams(n, 0.01), bits, 1000.0, 8000 * 3, 0.05);
    REQUIRE(r.ok);
    int gapWindows = 0;
    for (std::size_t k = 1; k < r.result.bep.size(); ++k)
    {
        if (r.result.timesSec[k] > 1000.025 && r.result.timesSec[k] < 1000.065)   // the windows 30 ms to 60 ms
        {
            ++gapWindows;
            CHECK(r.result.bep[k] == 0.5);
            const double added = r.result.estimatedBitErrors[k] - r.result.estimatedBitErrors[k - 1];
            CHECK(added == doctest::Approx(0.5 * 0.01 * 1e6 * unlockedShare(n)).epsilon(1e-9));
        }
    }
    CHECK(gapWindows >= 3);
}

// ---------------------------------------------------------------------------
// The job builder
// ---------------------------------------------------------------------------

TEST_CASE("DQE analysis: the job is the DQE block's frame, with the standard's defaults")
{
    ProcessingParams base;
    StreamJobContext context;
    StreamJobConfig cfg;
    cfg.pcmChannelId = 4;
    cfg.mode         = StreamMode::DqmDqe;
    cfg.syncPattern  = "nonsense";   // the frame-sync fields are not read for a DQE stream
    cfg.randomized   = true;
    cfg.inverted     = true;
    StreamJob job;
    StreamJobReport report;
    REQUIRE_MESSAGE(buildStreamJob(cfg, base, context, job, report), report.error);
    CHECK(job.params.mode == StreamMode::DqmDqe);
    CHECK(job.params.frameSync == 0xFAC4);
    CHECK(job.params.frameSyncMask == 0xFFFF);
    CHECK(job.params.syncPatternLength == 16);
    CHECK(job.params.dqePayloadBits == 4096);
    CHECK(job.params.bitsInMinorFrame == 4096 + 48);
    CHECK(job.params.wordsInMinorFrame == (4096 + 48) / 16);
    CHECK_FALSE(job.params.isRandomized);   // the header is never randomized
    CHECK(job.params.isInverted);
    CHECK(report.log == std::vector<std::string>{"  Ch 4: DQM/DQE, sync word FAC4, 4096-bit payload."});

    cfg.dqeSyncWord    = "053b";
    cfg.dqePayloadBits = 16384;
    REQUIRE(buildStreamJob(cfg, base, context, job, report));
    CHECK(job.params.frameSync == 0x053B);
    CHECK(job.params.bitsInMinorFrame == 16384 + 48);
}

TEST_CASE("DQE analysis: a sync word or payload size outside the standard's is refused")
{
    ProcessingParams base;
    StreamJobContext context;
    const auto refused = [&](const std::string& sync, int payload) {
        StreamJobConfig cfg;
        cfg.pcmChannelId   = 4;
        cfg.label          = "Link";
        cfg.mode           = StreamMode::DqmDqe;
        cfg.dqeSyncWord    = sync;
        cfg.dqePayloadBits = payload;
        StreamJob job;
        StreamJobReport report;
        return buildStreamJob(cfg, base, context, job, report) ? std::string() : report.error;
    };
    CHECK(refused("FAC", 4096) == "Link: the DQE sync word must be four hex digits (16 bits), not 'FAC'.");
    CHECK(refused("FAC4C", 4096) == "Link: the DQE sync word must be four hex digits (16 bits), not 'FAC4C'.");
    CHECK(refused("FAXX", 4096) == "Link: the DQE sync word must be four hex digits (16 bits), not 'FAXX'.");
    CHECK(refused("0xFA", 4096) == "Link: the DQE sync word must be four hex digits (16 bits), not '0xFA'.");
    CHECK(refused(" FAC", 4096) == "Link: the DQE sync word must be four hex digits (16 bits), not ' FAC'.");
    CHECK(refused("FAC4", 1000) == "Link: the DQE payload size must be 1024 to 16384 bits in steps of 32, not 1000.");
    CHECK(refused("FAC4", 1040) == "Link: the DQE payload size must be 1024 to 16384 bits in steps of 32, not 1040.");
    CHECK(refused("FAC4", 16416) ==
          "Link: the DQE payload size must be 1024 to 16384 bits in steps of 32, not 16416.");
    CHECK(refused("FAC4", -4096) ==
          "Link: the DQE payload size must be 1024 to 16384 bits in steps of 32, not -4096.");
    CHECK(refused("FAC4", 1056).empty());
}

// ---------------------------------------------------------------------------
// The synthetic recording (tests/tools/dqegen), worked out from its side file
// ---------------------------------------------------------------------------

TEST_CASE("DQE analysis: the synthetic recording's windows are what its side file says")
{
    const fs::path path = recordingFile("dqe_synthetic.ch10");

    SUBCASE("channel 2, payload 4096: a spread of DQM values, a corrupted header, odd header fields")
    {
        const FileRun r = fileRun(path, 2, 4096, false);
        REQUIRE(r.ok);
        CHECK(r.result.timesSec.front() == doctest::Approx(kSyntheticStart));
        // Up to block 100 (0.829 s), which has no header at all: the grid moves, and the stream is found again.
        const auto expected = expectedWindows(syntheticBlocks(2, kSyntheticStart + 0.8), 4096, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 8);
        checkWindows(r.result, expected, 0);
        CHECK(r.result.bep[16] == 0.5);   // no packets from 1.504 s to 1.712 s
        CHECK(anyContains(r.heard.logs, "1 DQE headers with reserved bits set, 1 with a version this does not know."));
    }
    SUBCASE("channel 3, payload 1024 (the least)")
    {
        const FileRun r = fileRun(path, 3, 1024, false);
        REQUIRE(r.ok);
        const auto expected = expectedWindows(syntheticBlocks(3, kSyntheticStart + 2.0), 1024, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 19);
        checkWindows(r.result, expected, 0);
    }
    SUBCASE("channel 4, payload 16384 (the most)")
    {
        const FileRun r = fileRun(path, 4, 16384, false);
        REQUIRE(r.ok);
        const auto expected = expectedWindows(syntheticBlocks(4, kSyntheticStart + 2.0), 16384, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 19);
        checkWindows(r.result, expected, 0);
    }
    SUBCASE("channel 5, inverted: read with Invert, not found without")
    {
        const FileRun r = fileRun(path, 5, 4096, true);
        REQUIRE(r.ok);
        const auto expected = expectedWindows(syntheticBlocks(5, kSyntheticStart + 2.0), 4096, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 19);
        checkWindows(r.result, expected, 0);
        CHECK_FALSE(fileRun(path, 5, 4096, false).ok);
    }
    SUBCASE("channel 2 with the wrong payload size reads no header")
    {
        const FileRun r = fileRun(path, 2, 1024, false);
        CHECK_FALSE(r.ok);
        CHECK(anyContains(r.heard.errors, "no header read in lock"));
    }
}

// ---------------------------------------------------------------------------
// The full PRN-AGC twin (eng/make_dqe_twin.ps1), when it is here
// ---------------------------------------------------------------------------

TEST_CASE("DQE analysis: the full PRN-AGC twin reads 1e-8 where its side file has every block good, and dips where "
          "it has one missed"
          * doctest::skip(!fs::exists(repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10")))
{
    const fs::path twin = repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10";
    const FileRun r = fileRun(twin, 11, 4096, false);
    REQUIRE(r.ok);

    // channel,block,time_s,dqm: channel 11's missed blocks' times.
    std::vector<double> missed;
    std::size_t blocks = 0;
    for (const std::string& row : splitLines(readBytes(repoRoot() / "tests" / "data" /
                                                       "prn_agc_testfile, dqe twin.blocks.csv")))
    {
        if (!row.starts_with("11,"))
        {
            continue;
        }
        const std::size_t a = row.find(',', 3);
        const std::size_t b = row.find(',', a + 1);
        if (a == std::string::npos || b == std::string::npos)
        {
            continue;
        }
        ++blocks;
        if (row.substr(b + 1) == "missed")
        {
            missed.push_back(std::stod(row.substr(a + 1, b - a - 1)));
        }
    }
    REQUIRE(blocks == 693834);
    REQUIRE(missed.size() == 3002);

    // A window holding no missed block's bits (from its sync word's end to the next block's) reads the good value; a
    // window that holds the start of one reads far worse. The twin runs at 708,203 bps.
    const double bit = 1.0 / 708203.0;
    // A missed block's bits reach to the next block's sync word; and where a run of them moved the block grid, the
    // next good block is only found, not confirmed, and counts 0.5 too: one block further.
    const double reach = (2 * (4096 + 48) + 16) * bit;
    const double good = dqe::bepFromDqm(43690);
    std::size_t clean = 0, dips = 0;
    for (std::size_t k = 1; k + 1 < r.result.timesSec.size(); ++k)
    {
        const double lo = r.result.timesSec[k];
        const double hi = lo + 0.1;
        const auto first = std::lower_bound(missed.begin(), missed.end(), lo - reach);
        const bool touched = first != missed.end() && *first < hi;
        // A missed block's bits out of lock start where its sync word would have ended.
        const bool starts = std::any_of(first, missed.end(), [&](double t) {
            return t >= lo && t + dqe::kSyncBits * bit < hi;
        });
        if (!touched && r.result.bep[k] != 0.5)
        {
            ++clean;
            CHECK_MESSAGE(r.result.bep[k] == doctest::Approx(good).epsilon(1e-6), "window " << k);
        }
        else if (starts)
        {
            ++dips;
            CHECK_MESSAGE(r.result.bep[k] > 10.0 * good, "window " << k);
        }
    }
    CHECK(clean > 1000);
    CHECK(dips > 10);
    // A missed block's payload counts half its bits as errors; a good block's, 1e-8 of them. The recording ends 3184
    // bits into its last block, a missed one.
    CHECK(r.result.estimatedBitErrors.back() >=
          0.5 * unlockedShare(4096) * (4144.0 * static_cast<double>(missed.size() - 1) + 3184 - 16));
}
