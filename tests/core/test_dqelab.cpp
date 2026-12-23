// The lab recordings: a receiver's own DQE, made on 2026-12-22 for version 4.0's plan
// (docs/future_plans/v4-dqm-dqe.md). In each, channel 13 is a PRN15 link as it is and channel 14 the same link in
// 4096-bit DQE blocks, the signal faded down and back up. Two are local and never committed (tests/data/PRN-15, 5.0M
// DQE.ch10 and PRN-15, 20.0M DQE.ch10), read where they are; the third is three seconds of the first, its signal coming
// back from the fade, committed (tests/data/prn15_dqe_testfile, sample.ch10), so CI reads a receiver's DQE too.
//
// The recording's bytes are read here without the analysis or the strip: every header at its place, its DQM, and the
// stream with the headers cut out. The app's answers are held to those, and to the bit errors in the payload itself,
// which PRN15 lets anyone count.

#include <algorithm>
#include <atomic>
#include <bit>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "doctest.h"
#include "dqe.h"
#include "dqestrip.h"
#include "frameprocessor.h"
#include "packetqueue.h"
#include "processedstreamdata.h"
#include "streamjobbuilder.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

/// A recording, its rate as TMATS gives it, how many DQE headers it holds, and the least a case has to find in it to
/// have tested anything: 100 ms windows, decades of BEP with 100 bit errors or more, and missed frames.
struct Lab
{
    const char*   file;
    double        bitsPerSecond;
    std::uint64_t headers;
    std::size_t   windows;
    int           decades;
    double        missedFrames;
};

constexpr Lab kSample = {"prn15_dqe_testfile, sample.ch10", 5e6, 3637, 25, 3, 10.0};
constexpr Lab kFull[] = {{"PRN-15, 5.0M DQE.ch10", 5e6, 201967, 1000, 4, 100.0},
                         {"PRN-15, 20.0M DQE.ch10", 20e6, 633055, 1000, 4, 100.0}};

constexpr int kPlain = 13;   ///< The link as it is.
constexpr int kDqe   = 14;   ///< The same link in DQE blocks.
constexpr std::uint64_t kPayload = 4096;
constexpr std::uint64_t kBlock   = kPayload + dqe::kHeaderBits;
constexpr std::uint64_t kReach   = 1'000'000;   ///< Bits: the most the two channels start apart.

/// The committed sample, and the full recordings that are here.
std::vector<Lab> labs()
{
    std::vector<Lab> here{kSample};
    std::copy_if(std::begin(kFull), std::end(kFull), std::back_inserter(here),
                 [](const Lab& lab) { return fs::exists(repoRoot() / "tests" / "data" / lab.file); });
    return here;
}

/// One PCM channel's bits, most significant first, and where each packet's begin and when.
struct Stream
{
    struct Packet
    {
        std::uint64_t firstBit = 0;
        double        seconds  = 0.0;   ///< From the channel's first packet, by the recorder's 10 MHz clock.
    };
    std::vector<std::uint8_t> bytes;
    std::vector<Packet>       packets;

    [[nodiscard]] std::uint64_t bits() const { return bytes.size() * 8; }
    /// The 16 bits at @p at.
    [[nodiscard]] std::uint16_t bits16(std::uint64_t at) const
    {
        const auto i = static_cast<std::size_t>(at / 8);
        const std::uint32_t three = (std::uint32_t{bytes[i]} << 16) | (std::uint32_t{bytes[i + 1]} << 8) |
                                    (i + 2 < bytes.size() ? bytes[i + 2] : 0u);
        return static_cast<std::uint16_t>(three >> (8 - at % 8));
    }
};

Stream streamOf(const fs::path& path, int channel)
{
    Stream s;
    std::ifstream in(path, std::ios::binary);
    REQUIRE(in);
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    std::uint64_t first = 0;
    while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
    {
        if (parsed.header.channelId != channel || parsed.header.dataType != ch10write::kDataTypePcmFormat1)
        {
            continue;
        }
        first = s.packets.empty() ? parsed.header.relativeTime : first;
        s.packets.push_back({s.bits(), static_cast<double>(parsed.header.relativeTime - first) / 1e7});
        s.bytes.insert(s.bytes.end(), packet.begin() + 28,
                       packet.begin() + 24 + static_cast<std::ptrdiff_t>(parsed.dataLength));
    }
    ch10write::swapBytePairs(s.bytes);
    return s;
}

/// A DQE block of the recording: its header's first bit, when, and the BEP its DQM gives.
struct LabBlock
{
    std::uint64_t at = 0;
    double        seconds = 0.0;
    double        bep = 0.5;
};

/// Every block of @p s, one each 4,144 bits from the first place four sync words stand that far apart. The recording
/// has a good header at every one of them: anything else fails here.
std::vector<LabBlock> blocksOf(const Stream& s, double bitRate)
{
    std::uint64_t first = 0;
    const auto starts = [&](std::uint64_t at) {
        for (std::uint64_t k = 0; k < 4; ++k)
        {
            if (s.bits16(at + k * kBlock) != dqe::kSyncWord)
            {
                return false;
            }
        }
        return true;
    };
    while (first < kBlock && !starts(first))
    {
        ++first;
    }
    REQUIRE(first < kBlock);
    std::vector<LabBlock> blocks;
    std::size_t packet = 0;
    std::uint64_t badSync = 0;
    for (std::uint64_t at = first; at + dqe::kHeaderBits <= s.bits(); at += kBlock)
    {
        while (packet + 1 < s.packets.size() && s.packets[packet + 1].firstBit <= at)
        {
            ++packet;
        }
        badSync += s.bits16(at) == dqe::kSyncWord ? 0u : 1u;
        blocks.push_back({at,
                          s.packets[packet].seconds +
                              static_cast<double>(at - s.packets[packet].firstBit) / bitRate,
                          dqe::bepFromDqm(s.bits16(at + 32))});
    }
    CHECK(badSync == 0);
    return blocks;
}

/// @p s without the headers of @p blocks. A header is six whole bytes, so each bit keeps its place in its byte.
std::vector<std::uint8_t> withoutHeaders(const Stream& s, const std::vector<LabBlock>& blocks)
{
    std::vector<std::uint8_t> out;
    out.reserve(s.bytes.size());
    std::size_t from = 0;
    std::uint8_t carried = 0;   // the bits of the byte a header cut in two that came before it
    const unsigned phase = static_cast<unsigned>(blocks.front().at % 8);
    const auto high = static_cast<std::uint8_t>(0xFF00u >> phase);
    const auto takeTo = [&](std::size_t to) {
        const std::size_t start = out.size();
        out.insert(out.end(), s.bytes.begin() + static_cast<std::ptrdiff_t>(from),
                   s.bytes.begin() + static_cast<std::ptrdiff_t>(to));
        if (from > 0 && start < out.size())
        {
            out[start] = static_cast<std::uint8_t>((out[start] & ~high) | (carried & high));
        }
    };
    for (const LabBlock& b : blocks)
    {
        const auto cut = static_cast<std::size_t>(b.at / 8);
        takeTo(cut);
        carried = s.bytes[cut];
        from    = cut + 6;
    }
    takeTo(s.bytes.size());
    return out;
}

/// The PRN15 sequence a payload carries, 32,767 bits a period, aligned to payload bit 0. It is run on from the 15
/// bits at @p clean, a place with no bit errors, by its rule (each bit the sum of the 14th and 15th before it).
std::vector<std::uint8_t> prn15Of(const std::vector<std::uint8_t>& payload, std::uint64_t clean)
{
    constexpr std::uint64_t kPeriod = 32767;
    const auto bitAt = [&](std::uint64_t at) {
        return static_cast<std::uint8_t>((payload[static_cast<std::size_t>(at / 8)] >> (7 - at % 8)) & 1u);
    };
    std::vector<std::uint8_t> bits(kPeriod);
    std::uint32_t last = 0;   // the last 15 bits, the newest lowest
    for (std::uint64_t k = 0; k < kPeriod; ++k)
    {
        const std::uint8_t bit =
            k < 15 ? bitAt(clean + k) : static_cast<std::uint8_t>(((last >> 13) ^ (last >> 14)) & 1u);
        last = ((last << 1) | bit) & 0x7FFFu;
        bits[static_cast<std::size_t>((clean + k) % kPeriod)] = bit;
    }
    return bits;
}

/// The 64 bits of @p bytes at @p at.
std::uint64_t bits64(const std::vector<std::uint8_t>& bytes, std::uint64_t at)
{
    const auto i = static_cast<std::size_t>(at / 8);
    const unsigned shift = static_cast<unsigned>(at % 8);
    std::uint64_t w = 0;
    for (std::size_t k = 0; k < 8; ++k)
    {
        w = (w << 8) | bytes[i + k];
    }
    return shift == 0 ? w : (w << shift) | (std::uint64_t{bytes[i + 8]} >> (8 - shift));
}

/// How far on in @p plain the bits of @p payload are, found at payload bit @p anchor: a place with bit errors, which
/// PRN15, the same every 32,767 bits, has nowhere else. The recorder starts its two channels a few packets apart.
std::int64_t offsetInPlain(const std::vector<std::uint8_t>& payload, const std::vector<std::uint8_t>& plain,
                           std::uint64_t anchor)
{
    REQUIRE(anchor > kReach);
    std::vector<std::int64_t> found;
    constexpr auto kMost = static_cast<std::int64_t>(kReach);
    for (std::int64_t offset = -kMost; offset < kMost; ++offset)
    {
        const std::uint64_t at = anchor + static_cast<std::uint64_t>(offset);
        bool same = true;
        for (std::uint64_t k = 0; same && k < 2048; k += 64)
        {
            same = bits64(plain, at + k) == bits64(payload, anchor + k);
        }
        if (same)
        {
            found.push_back(offset);
        }
    }
    REQUIRE(found.size() == 1);
    return found.front();
}

bool anyLineHas(const Strings& lines, const std::string& text)
{
    return std::any_of(lines.begin(), lines.end(), [&](const std::string& l) { return contains(l, text); });
}

struct LabRun
{
    bool                ok = false;
    ProcessedStreamData result;
    Strings             logs;
};

class LogSink final : public ProcessingEvents
{
public:
    explicit LogSink(Strings& logs) : m_logs(logs) {}
    void logMessage(const std::string& m) override { m_logs.push_back(m); }
    void errorOccurred(const std::string& m) override { m_logs.push_back(m); }
    void processingFinished(bool) override {}

private:
    Strings& m_logs;
};

/// One channel through the app's reader and analysis: DQM/DQE, or Frame Sync on PRN15.
LabRun runOf(const fs::path& path, int channel, StreamMode mode, int periodIndex)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());
    ProcessingParams base;
    base.filename      = path;
    base.timeChannelId = meta.getFirstTimeChannelID();
    StreamJobConfig cfg;
    cfg.pcmChannelId      = channel;
    cfg.mode              = mode;
    cfg.syncPattern       = "334AABBF";
    cfg.bitsInMinorFrame  = 32767;
    cfg.dqePayloadBits    = static_cast<int>(kPayload);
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
    LabRun r;
    processor.setEvents(std::make_shared<LogSink>(r.logs));
    r.ok = processor.process(job.params, nullptr);
    readerThread.join();
    r.result = processor.takeResult();
    return r;
}

} // namespace

TEST_CASE("DQE lab: every window's BEP, and the estimated bit errors, are what the recording's headers say")
{
    for (const Lab& lab : labs())
    {
        INFO(std::string(lab.file));
        const Stream s = streamOf(recordingFile(lab.file), kDqe);
        const auto blocks = blocksOf(s, lab.bitsPerSecond);
        CHECK(blocks.size() == lab.headers);
        const LabRun r = runOf(recordingFile(lab.file), kDqe, StreamMode::DqmDqe, 1);   // 100 ms windows
        REQUIRE(r.ok);
        CHECK(anyLineHas(r.logs, ", 0 blocks missed."));

        // The total: each block's BEP over its payload, the part block before the first header counting for nothing.
        // The analysis spreads a payload over the bits from its header to the next header's sync word, so a last block
        // the recording cuts short has the share of them that is there.
        double errors = 0.0;
        for (const LabBlock& b : blocks)
        {
            const double there = static_cast<double>(s.bits() - b.at - dqe::kHeaderBits) /
                                 static_cast<double>(kPayload + dqe::kSyncBits);
            errors += b.bep * static_cast<double>(kPayload) * std::min(1.0, there);
        }
        CHECK(r.result.estimatedBitErrors.back() == doctest::Approx(errors).epsilon(1e-9));

        // Each window: between the mean its blocks give without the few at its ends and with them. A
        // packet's bits are spaced at the rate TMATS gives, a percent under the DQE stream's own, so a block's window
        // is known to a block or two; and the windows are on IRIG time, which the recorder's clock used here drifts
        // from by about 10 parts in a million (a millisecond in 100 s).
        std::size_t from = 0;
        std::size_t checked = 0;
        for (std::size_t w = 0; w + 1 < r.result.bep.size(); ++w)
        {
            const double lo = r.result.timesSec[w] - r.result.timesSec[0];
            const double hi = r.result.timesSec[w + 1] - r.result.timesSec[0];
            const double slack = 3.0 * static_cast<double>(kBlock) / lab.bitsPerSecond + 0.0005 + 1.5e-5 * hi;
            while (blocks[from].seconds < lo - slack)
            {
                ++from;
            }
            double inner = 0.0, outer = 0.0;
            std::size_t innerCount = 0, outerCount = 0;
            for (std::size_t k = from; k < blocks.size() && blocks[k].seconds < hi + slack; ++k)
            {
                outer += blocks[k].bep;
                ++outerCount;
                if (blocks[k].seconds >= lo + slack && blocks[k].seconds < hi - slack)
                {
                    inner += blocks[k].bep;
                    ++innerCount;
                }
            }
            REQUIRE(innerCount > 80);
            CHECK_MESSAGE(r.result.bep[w] >= inner / static_cast<double>(outerCount), "window " << w);
            CHECK_MESSAGE(r.result.bep[w] <= outer / static_cast<double>(innerCount), "window " << w);
            ++checked;
        }
        CHECK(checked >= lab.windows);
    }
}

TEST_CASE("DQE lab: the receiver's BEP is the payload's own bit error rate")
{
    // The payload is PRN15, so its bit errors can be counted. Blocks are gathered by the decade of the BEP their DQM
    // gives; in a decade with enough errors to count, the rate counted is held to the mean BEP the headers gave.
    for (const Lab& lab : labs())
    {
        INFO(std::string(lab.file));
        const Stream s = streamOf(recordingFile(lab.file), kDqe);
        const auto blocks = blocksOf(s, lab.bitsPerSecond);
        const auto payload = withoutHeaders(s, blocks);
        const auto best = std::min_element(blocks.begin(), blocks.end(), [](const LabBlock& a, const LabBlock& b) {
            return a.bep < b.bep;
        });
        const auto prn = prn15Of(payload, blocks.front().at + static_cast<std::uint64_t>(best - blocks.begin()) *
                                                                  kPayload);
        struct Decade
        {
            double        said   = 0.0;
            std::uint64_t errors = 0;
            std::uint64_t bits   = 0;
        };
        std::vector<Decade> decades(16);
        for (std::size_t k = 0; k + 1 < blocks.size(); ++k)
        {
            Decade& d = decades[static_cast<std::size_t>(-std::log10(blocks[k].bep))];
            const std::uint64_t from = blocks.front().at + k * kPayload;
            std::size_t phase = static_cast<std::size_t>(from % prn.size());
            for (std::uint64_t at = from; at < from + kPayload; ++at)
            {
                const unsigned bit = (payload[static_cast<std::size_t>(at / 8)] >> (7 - at % 8)) & 1u;
                d.errors += bit ^ prn[phase];
                phase = phase + 1 == prn.size() ? 0 : phase + 1;
            }
            d.said += blocks[k].bep * static_cast<double>(kPayload);
            d.bits += kPayload;
        }
        int counted = 0;
        for (std::size_t k = 0; k < decades.size(); ++k)
        {
            const Decade& d = decades[k];
            if (d.errors < 100)
            {
                continue;
            }
            const double ratio = static_cast<double>(d.errors) / d.said;
            INFO("BEP 1e-" << k << " to 1e-" << k + 1 << ": " << d.said << " errors said, " << d.errors << " counted");
            CHECK(ratio > 0.5);
            CHECK(ratio < 2.0);
            ++counted;
        }
        CHECK(counted >= lab.decades);
    }
}

TEST_CASE("DQE lab: the stripped DQE channel is the plain channel beside it, bit for bit, and Frame Sync reads the "
          "same")
{
    for (const Lab& lab : labs())
    {
        INFO(std::string(lab.file));
        const fs::path path = recordingFile(lab.file);
        TempDir dir;
        dqestrip::Request request;
        request.input    = path;
        request.output   = dir.path() / "stripped.ch10";
        request.channels = {{kDqe, {dqe::kSyncWord, static_cast<std::uint32_t>(kPayload)}}};
        std::vector<dqestrip::ChannelReport> reports;
        std::string error;
        std::atomic<bool> cancel{false};
        REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
        REQUIRE(reports.size() == 1);
        CHECK(reports[0].headersCut == lab.headers);
        CHECK(reports[0].bySpacing == 0);
        CHECK(reports[0].moves == 0);
        CHECK(reports[0].unlockedBits == 0);
        CHECK(reports[0].oldRate == static_cast<std::uint32_t>(lab.bitsPerSecond));
        // The recorder states the link's rate, the headers not counted: it is the stripped stream's already.
        CHECK(reports[0].newRate == reports[0].oldRate);

        // The headers cut here, without the strip, leave the same bytes.
        const Stream wrapped  = streamOf(path, kDqe);
        const auto   blocks   = blocksOf(wrapped, lab.bitsPerSecond);
        const Stream stripped = streamOf(request.output, kDqe);
        CHECK(stripped.bytes == withoutHeaders(wrapped, blocks));

        // The plain channel is untouched, and the receiver sent the two the same bits, errors and all.
        const Stream plain = streamOf(path, kPlain);
        CHECK(streamOf(request.output, kPlain).bytes == plain.bytes);
        const auto worst = std::max_element(blocks.begin() + kReach / kPayload + 1, blocks.end(),
                                            [](const LabBlock& a, const LabBlock& b) { return a.bep < b.bep; });
        const auto anchor = static_cast<std::uint64_t>(worst - blocks.begin()) * kPayload;
        const std::int64_t offset = offsetInPlain(stripped.bytes, plain.bytes, anchor);
        const std::uint64_t start = offset < 0 ? static_cast<std::uint64_t>(-offset) : 0;
        std::uint64_t compared = 0, different = 0;
        for (std::uint64_t at = start; at + 72 <= stripped.bits() &&
                                       at + static_cast<std::uint64_t>(offset) + 72 <= plain.bits(); at += 64)
        {
            different += static_cast<std::uint64_t>(std::popcount(
                bits64(stripped.bytes, at) ^ bits64(plain.bytes, at + static_cast<std::uint64_t>(offset))));
            compared += 64;
        }
        CHECK(different == 0);
        CHECK(compared + kReach > plain.bits());

        // Frame Sync: the same missed frames, and each second's lock within two percent (the channels start a few
        // milliseconds apart, so a frame at a window's end can fall on either side).
        const LabRun a = runOf(path, kPlain, StreamMode::FrameSyncLockStats, 0);
        const LabRun b = runOf(request.output, kDqe, StreamMode::FrameSyncLockStats, 0);
        REQUIRE(a.ok);
        REQUIRE(b.ok);
        CHECK(a.result.accumulatedMissedFrames.back() == b.result.accumulatedMissedFrames.back());
        CHECK(a.result.accumulatedMissedFrames.back() >= lab.missedFrames);   // the fade is deep enough
        // One channel can run a few milliseconds into a second the other ends before.
        const std::size_t fewer = std::min(a.result.lockPercent.size(), b.result.lockPercent.size());
        const std::size_t more  = std::max(a.result.lockPercent.size(), b.result.lockPercent.size());
        REQUIRE(fewer >= 3);
        REQUIRE(more - fewer <= 1);
        for (std::size_t k = 0; k + 1 < fewer; ++k)
        {
            CHECK_MESSAGE(std::abs(a.result.lockPercent[k] - b.result.lockPercent[k]) < 2.0, "second " << k);
        }
    }
}
