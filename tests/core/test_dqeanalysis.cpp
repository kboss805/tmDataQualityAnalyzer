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

/// The blocks, each a header and an all-zero payload (zeros hold no FAC4, so a search finds the headers alone), then
/// @p deadBlocks blocks' worth of zeros with no header.
dqegen::BitBuffer stream(const std::vector<Block>& blocks, std::uint32_t payload, std::uint32_t deadBlocks = 0)
{
    dqegen::BitBuffer bits;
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

/// Runs @p items through a FrameProcessor as they are, then the end marker.
MemoryRun runItems(const ProcessingParams& params, std::vector<PacketItem> items)
{
    PacketQueue queue;
    ProcessingParams p = params;
    p.packetQueue = &queue;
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

/// A DQE packet (PCM Format 2) as the reader hands it on: frames laid end to end, @p bits of them (a whole number of
/// bytes) from bit @p at of @p bits, its channel-specific word's payload size @p payload, stamped at 1 Mbps from
/// @p origin by its first bit's place in the stream.
PacketItem format2Item(const dqegen::BitBuffer& bits, std::uint64_t at, std::uint64_t n, std::uint32_t payload,
                       double origin = 1000.0)
{
    const auto& bytes = bits.bytes();
    PacketItem item;
    item.payload = std::make_shared<const std::vector<std::uint8_t>>(
        bytes.begin() + static_cast<std::ptrdiff_t>(at / 8), bytes.begin() + static_cast<std::ptrdiff_t>((at + n) / 8));
    item.packetBits     = n;
    item.baseAbsSeconds = origin + static_cast<double>(at) * 1e-6;
    item.dqeFrames      = true;
    item.dqePayloadBits = payload;
    item.dqeWholeFrames = n % (payload + dqe::kHeaderBits) == 0;
    return item;
}

/// @p bits cut into DQE packets of @p framesPerPacket frames of payload @p payload.
std::vector<PacketItem> format2Items(const dqegen::BitBuffer& bits, std::uint32_t payload,
                                     std::uint64_t framesPerPacket)
{
    const std::uint64_t n = framesPerPacket * (payload + dqe::kHeaderBits);
    std::vector<PacketItem> items;
    for (std::uint64_t at = 0; at < bits.size(); at += n)
    {
        items.push_back(format2Item(bits, at, std::min(n, bits.size() - at), payload));
    }
    return items;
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

FileRun fileRun(const fs::path& path, int channel, int payload, bool inverted, int periodIndex = 1,
                StreamMode mode = StreamMode::DqmDqe)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());

    ProcessingParams base;
    base.filename      = path;
    base.timeChannelId = meta.getFirstTimeChannelID();
    StreamJobConfig cfg;
    cfg.pcmChannelId      = channel;
    cfg.mode              = mode;
    cfg.syncPattern       = "FAC4";   // read by a Frame Sync stream alone
    cfg.bitsInMinorFrame  = payload + static_cast<int>(dqe::kHeaderBits);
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
/// N / (N + 16) of a payload bit); a block whose header was missed, and the first block (found, but not yet confirmed
/// by the next), count 0.5 over theirs from the end of their sync word (or the first bit) to the end of the next
/// block's (N + 48, each N / (N + 48) of a payload bit). @p blocks are in stream order with no time gaps between them.
/// With @p atPosition (DQE packets, Format 2) the first block's header is read where its packet puts it, as any
/// other's: only its sync word's 16 bits count 0.5.
struct SideBlock
{
    double time = 0.0;      ///< the header's first bit
    bool   good = false;
    double bep  = 0.5;
};

std::vector<double> expectedWindows(const std::vector<SideBlock>& blocks, double payload, double bitPeriod,
                                    double start, double period, int windows, bool atPosition = false)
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
        if (b == 0 && atPosition)
        {
            add(t, t + dqe::kSyncBits * bitPeriod, 0.5, unlockedShare(payload));
        }
        if ((b == 0 && !atPosition) || !blocks[b].good)
        {
            add(b == 0 && !atPosition ? t : t + dqe::kSyncBits * bitPeriod, next_sync_end, 0.5, unlockedShare(payload));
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

TEST_CASE("DQE analysis: a stream of one DQM reads that DQM's BEP in every window once locked")
{
    const std::vector<Block> blocks(50, Block{43690});
    const MemoryRun r = run(memoryParams(1024, 0.01), stream(blocks, 1024));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() >= 4);
    CHECK(r.result.lockPercent.empty());   // no DQE lock % series (decided)
    CHECK(r.result.accumulatedMissedFrames.empty());
    CHECK(r.result.bep.size() == r.result.timesSec.size());
    CHECK(r.result.estimatedBitErrors.size() == r.result.timesSec.size());
    CHECK(r.result.bep[0] > 1e-3);   // the first block is found and then confirmed: until then, 0.5
    for (std::size_t k = 1; k < r.result.bep.size(); ++k)
    {
        CHECK(r.result.bep[k] == doctest::Approx(dqe::bepFromDqm(43690)).epsilon(1e-9));
    }
    CHECK(std::is_sorted(r.result.estimatedBitErrors.begin(), r.result.estimatedBitErrors.end()));
    // The first block's N + 64 bits out of lock, then 49 blocks at 1e-8 each over their payload.
    CHECK(r.result.estimatedBitErrors.back() ==
          doctest::Approx(0.5 * (1024 + 64) * unlockedShare(1024) + 49 * 1024 * dqe::bepFromDqm(43690)).epsilon(1e-9));
    CHECK(anyContains(r.heard.logs, "49 DQE headers read in lock of 50 blocks the bits hold, 0 blocks missed."));
}

TEST_CASE("DQE analysis: half the blocks good and half missed reads BEP 0.25, not the mean of their DQM")
{
    // 21 good blocks (the first only found, so 20 in lock) and 19 blocks of nothing: 20 blocks' worth of bits at 0.5
    // and 20 at 1e-12. The mean of the DQM would put it at half the axis, 1e-6.
    const MemoryRun r = run(memoryParams(4096, 1e3), stream(std::vector<Block>(21), 4096, 19));
    REQUIRE(r.ok);
    REQUIRE(r.result.bep.size() == 1);
    CHECK(r.result.bep[0] == doctest::Approx(0.25).epsilon(1e-9));
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(0.5 * 20 * 4096).epsilon(1e-9));
}

TEST_CASE("DQE analysis: a missed header costs its own block and no more")
{
    // The block grid holds through a missed header, so the next header, where the grid puts it, locks at once.
    std::vector<Block> blocks(40);
    blocks[20].sync = false;
    const MemoryRun r = run(memoryParams(1024, 1e3), stream(blocks, 1024));
    REQUIRE(r.ok);
    REQUIRE(r.result.estimatedBitErrors.size() == 1);
    const double startup = 0.5 * (1024 + 64) * unlockedShare(1024);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(startup + 0.5 * 1024).epsilon(1e-6));
    CHECK(anyContains(r.heard.logs, "38 DQE headers read in lock of 40 blocks the bits hold, 1 blocks missed."));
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
    const double startup = 0.5 * (1024 + 64) * unlockedShare(1024);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(startup + 2 * 0.5 * 1024).epsilon(1e-6));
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
    CHECK(anyContains(r.heard.logs, "29 DQE headers read in lock"));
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
// DQE packets (PCM Format 2, phase 3): frames cut where the packets put them
// ---------------------------------------------------------------------------

TEST_CASE("DQE packets: each packet's first frame is read where it starts, so a part packet moves nothing")
{
    // Packets of two 1024-bit frames, the sixth with half a third frame after them (the rest of that frame never
    // recorded): the next packet's frame is read where it starts. The same bits as PCM Format 1 lose that block's grid.
    const std::uint32_t n = 1024;
    const std::uint64_t frame = n + dqe::kHeaderBits;
    const dqegen::BitBuffer bits = stream(std::vector<Block>(61, Block{43690}), n);
    std::vector<PacketItem> items;
    std::uint64_t at = 0;
    for (int k = 0; k < 30; ++k)
    {
        const std::uint64_t len = k == 5 ? 2 * frame + frame / 2 : 2 * frame;
        items.push_back(format2Item(bits, at, len, n));
        at += k == 5 ? 3 * frame : len;   // the half frame not recorded is skipped in the stream, not in time
    }
    const MemoryRun r = runItems(memoryParams(n, 0.01), items);
    REQUIRE(r.ok);
    CHECK(anyContains(r.heard.logs, "0 blocks missed."));
    CHECK(anyContains(r.heard.logs, "30 DQE packets (PCM Format 2) read, their frames where the packets put them; "
                                    "1 not a whole number of frames, 0 left out"));
    // Only the first packet's sync word is out of lock: every window after the first is the DQM's.
    for (std::size_t k = 1; k < r.result.bep.size(); ++k)
    {
        CHECK_MESSAGE(r.result.bep[k] == doctest::Approx(dqe::bepFromDqm(43690)).epsilon(1e-9), "window " << k);
    }
    CHECK(r.result.bep[0] < 1e-3);   // no block waits to be confirmed
    CHECK(r.result.estimatedBitErrors.back() ==
          doctest::Approx(0.5 * 16 * unlockedShare(n) + 60.5 * n * dqe::bepFromDqm(43690)).epsilon(1e-6));

    std::vector<PacketItem> format1;
    for (const PacketItem& item : items)
    {
        PacketItem plain = item;
        plain.dqeFrames = false;
        format1.push_back(plain);
    }
    const MemoryRun asFormat1 = runItems(memoryParams(n, 0.01), format1);
    REQUIRE(asFormat1.ok);
    CHECK_FALSE(anyContains(asFormat1.heard.logs, "0 blocks missed."));
}

TEST_CASE("DQE packets: a damaged header costs its own block, the first packet's first included")
{
    // The first frame's header damaged, and the 31st's: each block reads 0.5 and nothing more is lost. Out of lock, the
    // first packet's sync word and its whole block; the 31st's sync word is the 30th block's, in lock.
    const std::uint32_t n = 1024;
    std::vector<Block> blocks(60);
    blocks[0].sync = false;
    blocks[30].sync = false;
    const MemoryRun r = runItems(memoryParams(n, 1e3), format2Items(stream(blocks, n), n, 2));
    REQUIRE(r.ok);
    REQUIRE(r.result.estimatedBitErrors.size() == 1);
    CHECK(r.result.estimatedBitErrors[0] ==
          doctest::Approx(0.5 * (16 + n + 48) * unlockedShare(n) + 0.5 * n).epsilon(1e-6));
    CHECK(anyContains(r.heard.logs, "58 DQE headers read in lock of 60 blocks the bits hold, 2 blocks missed."));
}

TEST_CASE("DQE packets: a search begun in a missed block does not hold up the next packet's header")
{
    // A packet a frame, the TMATS asking three syncs for lock. The 21st header is damaged and its payload holds the
    // sync word by chance, where the search stops (a sync counted, off the grid): the next packet's header is still
    // read where its packet puts it, so the missed block costs its own bits and no more.
    const std::uint32_t n = 1024;
    std::vector<Block> blocks(40);
    blocks[20].sync = false;
    blocks[20].falseSyncWords = {50};
    ProcessingParams p = memoryParams(n, 1e3);
    p.resolvedAttrs.minSyncs = 3;
    const MemoryRun r = runItems(p, format2Items(stream(blocks, n), n, 1));
    REQUIRE(r.ok);
    REQUIRE(r.result.estimatedBitErrors.size() == 1);
    CHECK(r.result.estimatedBitErrors[0] ==
          doctest::Approx(0.5 * 16 * unlockedShare(n) + 0.5 * n).epsilon(1e-6));
    CHECK(anyContains(r.heard.logs, "39 DQE headers read in lock of 40 blocks the bits hold, 1 blocks missed."));
}

TEST_CASE("DQE packets: the packets' payload size is the stream's; a later packet of another size, or of one the "
          "standard does not allow, is left out")
{
    const std::uint32_t n = 1024;
    const dqegen::BitBuffer bits = stream(std::vector<Block>(40, Block{32767}), n);
    std::vector<PacketItem> items = format2Items(bits, n, 2);
    items[7].dqePayloadBits = 2048;
    items[12].dqePayloadBits = 1000;
    const MemoryRun r = runItems(memoryParams(4096, 1e3), items);   // set to 4096
    REQUIRE(r.ok);
    CHECK(anyContains(r.heard.logs, "the DQE packets give a 1024-bit payload; the stream was set to 4096 bits, and the "
                                    "packets' size is used."));
    CHECK(anyContains(r.heard.logs, "18 DQE packets (PCM Format 2) read, their frames where the packets put them; "
                                    "0 not a whole number of frames, 2 left out for a payload size not the standard's "
                                    "or not the first packet's."));
    CHECK(anyContains(r.heard.logs, "1024-bit payload"));
    // The two packets left out are 4 blocks not read: their windows' bits are simply not there.
    CHECK(anyContains(r.heard.logs, "36 DQE headers read in lock"));
    REQUIRE(r.result.bep.size() == 1);
    // 36 blocks at 1e-6 (the last one's without a next sync word's 16 bits) and the 16 bits of the first sync word out
    // of lock; the packet after each one left out starts in lock (its block's grid is its packet's).
    const double errors = 0.5 * 16 * unlockedShare(n) + (36 * n - 16 * inLockShare(n)) * dqe::bepFromDqm(32767);
    CHECK(r.result.estimatedBitErrors[0] == doctest::Approx(errors).epsilon(1e-6));

    // The first packet's size not the standard's: left out, and the next one's is the stream's.
    items = format2Items(bits, n, 2);
    items[0].dqePayloadBits = 1000;
    const MemoryRun first = runItems(memoryParams(4096, 1e3), items);
    REQUIRE(first.ok);
    CHECK(anyContains(first.heard.logs, "the DQE packets give a 1024-bit payload"));
    CHECK(anyContains(first.heard.logs, "19 DQE packets (PCM Format 2) read"));
}

TEST_CASE("DQE packets: a Frame Sync stream leaves them out and says so")
{
    const std::uint32_t n = 1024;
    ProcessingParams p = memoryParams(n, 0.01);
    p.mode = StreamMode::FrameSyncLockStats;
    const MemoryRun r = runItems(p, format2Items(stream(std::vector<Block>(20), n), n, 2));
    CHECK_FALSE(r.ok);
    CHECK(anyContains(r.heard.logs, "10 DQE packets (PCM Format 2) left out: only a DQM/DQE stream reads them."));
    CHECK(anyContains(r.heard.errors, "no frame sync found"));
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
    SUBCASE("channel 6, DQE packets (Format 2): each frame where its packet puts it")
    {
        const FileRun r = fileRun(path, 6, 4096, false);
        REQUIRE(r.ok);
        CHECK(r.result.timesSec.front() == doctest::Approx(kSyntheticStart));
        const auto expected = expectedWindows(syntheticBlocks(6, kSyntheticStart + 2.0), 4096, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 19, true);
        checkWindows(r.result, expected, 0);
        CHECK(anyContains(r.heard.logs, "DQE packets (PCM Format 2) read, their frames where the packets put them; "
                                        "0 not a whole number of frames, 0 left out"));
    }
    SUBCASE("channel 6 set to another payload size: the packets' is used")
    {
        const FileRun r = fileRun(path, 6, 1024, false);
        REQUIRE(r.ok);
        CHECK(anyContains(r.heard.logs, "the DQE packets give a 4096-bit payload; the stream was set to 1024 bits"));
        const auto expected = expectedWindows(syntheticBlocks(6, kSyntheticStart + 2.0), 4096, kSyntheticBitPeriod,
                                              kSyntheticStart, 0.1, 19, true);
        checkWindows(r.result, expected, 0);
    }
    SUBCASE("channel 6 as Frame Sync: its DQE packets are left out")
    {
        const FileRun r = fileRun(path, 6, 4096, false, 1, StreamMode::FrameSyncLockStats);
        CHECK_FALSE(r.ok);
        CHECK(anyContains(r.heard.logs, "DQE packets (PCM Format 2) left out: only a DQM/DQE stream reads them."));
    }
    SUBCASE("TMATS names channel 6's packets DQE (R-x\\PDTF-n 2) and the others PCM Format 1")
    {
        Chapter10Reader reader;
        REQUIRE(reader.loadChannels(path));
        for (int ch = 2; ch <= 5; ++ch)
        {
            CHECK(reader.getTmatsDataTypeFormat(ch) == 1);
        }
        CHECK(reader.getTmatsDataTypeFormat(6) == dqe::kTmatsDataTypeFormatDqe);
        CHECK(reader.getTmatsDataTypeFormat(1) == 0);    // the time channel
        CHECK(reader.getTmatsDataTypeFormat(99) == 0);   // no such channel
        // The recorders of the committed recordings write PDTF 1 for their PCM channels.
        Chapter10Reader recorded;
        REQUIRE(recorded.loadChannels(recordingFile("prn_testfile, sample.ch10")));
        CHECK(recorded.getTmatsDataTypeFormat(recorded.getFirstPCMChannelID()) == 1);
    }
    SUBCASE("channel 2 with the wrong payload size reads no header")    {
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
    // A missed block's payload counts half its bits as errors; a good block's, 1e-8 of them.
    CHECK(r.result.estimatedBitErrors.back() >= 0.5 * 4096.0 * static_cast<double>(missed.size()));
}
