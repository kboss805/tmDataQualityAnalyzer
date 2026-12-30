// Helpers for the native tests that run a stream. Header-only; apart from test_support.h so that only the suites
// that run one pull in the processor and the reader.

#ifndef TMDQ_TEST_RUN_H
#define TMDQ_TEST_RUN_H

#include <algorithm>
#include <cstdint>
#include <fstream>
#include <memory>
#include <string>
#include <thread>
#include <type_traits>
#include <utility>
#include <vector>

#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "frameprocessor.h"
#include "packetqueue.h"
#include "processedstreamdata.h"
#include "streamjobbuilder.h"
#include "test_support.h"

namespace tmdq_test {

/// The dqegen synthetic recording's first packet, 2026-12-18 12:00:00 UTC as IRIG seconds.
constexpr double kSyntheticStart = 1797595200.0;

/// Everything a FrameProcessor reports, in order.
struct Capture
{
    Strings           logs;
    Strings           errors;
    std::vector<bool> finished;
};

/// Records into a Capture, on the processing thread (the test thread in every case that reads one).
class CaptureSink final : public ProcessingEvents
{
public:
    explicit CaptureSink(Capture& c) : m_c(c) {}
    void logMessage(const std::string& m) override { m_c.logs.push_back(m); }
    void errorOccurred(const std::string& m) override { m_c.errors.push_back(m); }
    void processingFinished(bool ok) override { m_c.finished.push_back(ok); }

private:
    Capture& m_c;
};

inline void captureEvents(FrameProcessor& fp, Capture& c)
{
    fp.setEvents(std::make_shared<CaptureSink>(c));
}

/// A run: whether it succeeded, what it produced and what it reported.
struct Ran : Capture
{
    bool                ok = false;
    ProcessedStreamData result;
};

/// Runs the worker over @p packets as one stream, all queued before it starts, the end marker after them.
inline Ran runQueued(ProcessingParams p, const FrameSetup* setup, std::vector<PacketItem> packets)
{
    PacketQueue queue(static_cast<int>(packets.size()) + 1);
    p.packetQueue = &queue;
    for (PacketItem& item : packets)
    {
        REQUIRE(queue.enqueue(std::move(item)));
    }
    PacketItem end;
    end.endOfStream = true;
    REQUIRE(queue.enqueue(end));

    Ran r;
    FrameProcessor processor;
    captureEvents(processor, r);
    r.ok     = processor.process(p, setup);
    r.result = processor.takeResult();
    return r;
}

/// IRIG 106's randomizer, written independently of the processor's derandomizer: a 15-stage register whose stages 14
/// and 15 are XORed into each bit, fed with what it OUTPUTS (the derandomizer is fed with what it receives). @p bits
/// is a sequence of 0 and 1, or of the characters '0' and '1', and comes back as it was given.
template <class Sequence>
Sequence irigRandomized(const Sequence& bits)
{
    constexpr bool kText = std::is_same_v<typename Sequence::value_type, char>;
    unsigned reg = 0;
    Sequence out;
    for (const auto c : bits)
    {
        const unsigned in = kText ? (c == '1' ? 1u : 0u) : static_cast<unsigned>(c);
        const unsigned o = in ^ ((reg >> 13) & 1u) ^ ((reg >> 14) & 1u);
        reg = ((reg << 1) | o) & 0x7FFFu;
        out.push_back(static_cast<typename Sequence::value_type>(kText ? '0' + o : o));
    }
    return out;
}

inline bool anyLineHas(const Strings& lines, const std::string& text)
{
    return std::any_of(lines.begin(), lines.end(), [&](const std::string& l) { return contains(l, text); });
}

/// The parts of @p text between each @p by, carriage returns dropped and an empty last part left out.
inline Strings split(const std::string& text, char by = '\n')
{
    Strings parts;
    std::string part;
    for (const char c : text)
    {
        if (c == by)
        {
            parts.push_back(part);
            part.clear();
        }
        else if (c != '\r')
        {
            part.push_back(c);
        }
    }
    if (!part.empty())
    {
        parts.push_back(part);
    }
    return parts;
}

inline void checkSeries(const std::vector<double>& actual, const std::vector<double>& expected, const char* what = "")
{
    INFO(what);
    REQUIRE(actual.size() == expected.size());
    for (std::size_t i = 0; i < expected.size(); i++)
    {
        INFO("sample " << i);
        CHECK(actual[i] == doctest::Approx(expected[i]).epsilon(1e-12));
    }
}

/// Runs the processor through the whole reader-and-queue pipeline, as PipelineRunner does: the reader resolves
/// the TMATS attributes in prepare(), then reads on its own thread while process() consumes on this one. @p prepared
/// says whether prepare() succeeded, so a broken fixture is reported as itself rather than as a processing result.
inline bool runWithReader(FrameProcessor& fp, const RunSource& source, ProcessingParams& p, FrameSetup* setup,
                          bool* prepared = nullptr)
{
    PacketQueue queue;
    p.packetQueue = &queue;

    Ch10PacketReader reader;
    std::vector<ProcessingParams*> params_list = {&p};
    std::string error;
    const bool ready = reader.prepare(source.filename, source.timeChannelId, params_list, error);
    if (prepared != nullptr)
    {
        *prepared = ready;
    }
    if (!ready)
    {
        MESSAGE("prepare() failed: " << error);
        p.packetQueue = nullptr;
        return false;
    }

    std::thread read([&reader]() { reader.run(); });
    const bool ok = fp.process(p, setup);
    queue.close(); // a run that ended early must not leave the reader blocked on a full queue
    read.join();
    p.packetQueue = nullptr;
    return ok;
}

/// One stream of a recording through the job builder, the reader and the worker, as a run has it.
inline Ran runStream(const fs::path& path, const StreamJobConfig& cfg)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());
    ProcessingParams base;
    StreamJobContext context;
    StreamJob job;
    StreamJobReport report;
    REQUIRE_MESSAGE(buildStreamJob(cfg, base, context, job, report), report.error);

    Ran r;
    FrameProcessor processor;
    captureEvents(processor, r);
    bool prepared = false;
    r.ok = runWithReader(processor, {path, meta.getFirstTimeChannelID()}, job.params, nullptr, &prepared);
    REQUIRE(prepared);
    r.result = processor.takeResult();
    return r;
}

/// One PCM channel's bits as the worker is handed them (every packet's payload in order, its byte pairs swapped), and
/// where each packet's begin and when.
struct ChannelBits
{
    struct Packet
    {
        std::uint64_t firstBit     = 0;
        std::uint64_t relativeTime = 0;   ///< The recorder's 10 MHz clock.
    };
    std::vector<std::uint8_t> bytes;
    std::vector<Packet>       packets;

    [[nodiscard]] std::uint64_t bits() const { return bytes.size() * 8; }
    [[nodiscard]] std::uint8_t bit(std::uint64_t at) const
    {
        return static_cast<std::uint8_t>((bytes[static_cast<std::size_t>(at / 8)] >> (7 - at % 8)) & 1u);
    }
};

inline ChannelBits channelBits(const fs::path& path, int channel)
{
    ChannelBits c;
    std::ifstream in(path, std::ios::binary);
    REQUIRE(in);
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
    {
        if (parsed.header.channelId == channel && parsed.header.dataType == ch10write::kDataTypePcmFormat1)
        {
            c.packets.push_back({c.bits(), parsed.header.relativeTime});
            c.bytes.insert(c.bytes.end(), packet.begin() + 28,
                           packet.begin() + 24 + static_cast<std::ptrdiff_t>(parsed.dataLength));
        }
    }
    ch10write::swapBytePairs(c.bytes);
    return c;
}

} // namespace tmdq_test

#endif // TMDQ_TEST_RUN_H
