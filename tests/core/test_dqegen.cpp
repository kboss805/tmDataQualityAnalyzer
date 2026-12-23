// dqegen: the DQE test-data generator (tests/tools/dqegen; version 4.0's plan, phase 1).
//
// The committed synthetic recording is built again and compared byte for byte, then read by the app's own reader and
// Frame Sync: a DQE stream is a fixed-length PCM frame with the sync word FAC4, so locking on it with the frame's
// length shows the headers are where the side file says.

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <format>
#include <fstream>
#include <map>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "doctest.h"
#include "dqe.h"
#include "dqegen.h"
#include "frameprocessor.h"
#include "framesync.h"
#include "irig106lock.h"
#include "packetqueue.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

constexpr double kSyntheticStart = 1797595200.0;  // 2026-12-18 12:00:00 UTC, as IRIG seconds

std::vector<std::uint8_t> fileBytes(const fs::path& path)
{
    const std::string bytes = readBytes(path);
    return std::vector<std::uint8_t>(bytes.begin(), bytes.end());
}

/// One stream of a recording through the app's reader and Frame Sync, 100 ms windows.
struct LockRun
{
    bool                ok = false;
    ProcessedStreamData result;
};

LockRun lockRun(const fs::path& path, int channel, const std::string& pattern, int bits, bool inverted)
{
    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(path), meta.lastError());
    const int timeChannel = meta.getFirstTimeChannelID();

    Acquisition acquisition;
    REQUIRE(resolveFrameSync(pattern, "", acquisition.sync) == FrameSyncError::None);
    acquisition.bitsInMinorFrame = bits;
    acquisition.inverted         = inverted;
    acquisition.swapBytes        = true;

    PacketQueue queue;
    ProcessingParams params;
    params.filename      = path;
    params.timeChannelId = timeChannel;
    params.pcmChannelId  = channel;
    applyAcquisition(params, acquisition);
    params.mode            = StreamMode::FrameSyncLockStats;
    params.samplePeriodSec = 0.1;
    params.packetQueue     = &queue;
    params.streamLabel     = "Ch " + std::to_string(channel);

    Ch10PacketReader reader;
    std::vector<ProcessingParams*> list{&params};
    std::string error;
    REQUIRE_MESSAGE(reader.prepare(path, timeChannel, list, error), error);
    std::thread readerThread([&reader]() { reader.run(); });
    FrameProcessor processor;
    LockRun run;
    run.ok = processor.process(params, nullptr);
    readerThread.join();
    run.result = processor.takeResult();
    return run;
}

/// The window [start + k/10, start + (k+1)/10) of a run's 100 ms windows: its lock percentage.
double windowLock(const ProcessedStreamData& r, int k)
{
    for (std::size_t i = 0; i < r.timesSec.size(); ++i)
    {
        if (std::abs(r.timesSec[i] - (kSyntheticStart + 0.1 * k)) < 0.01)
        {
            return r.lockPercent[i];
        }
    }
    FAIL("no window at " << k);
    return -1.0;
}

/// The packets of a recording, whole, in file order.
std::vector<std::vector<std::uint8_t>> packetsOf(const fs::path& path)
{
    const auto bytes = fileBytes(path);
    std::vector<std::vector<std::uint8_t>> packets;
    std::size_t at = 0;
    while (at < bytes.size())
    {
        const auto parsed = ch10write::parseHeader(std::span<const std::uint8_t>(bytes).subspan(at));
        REQUIRE(parsed);
        packets.emplace_back(bytes.begin() + static_cast<std::ptrdiff_t>(at),
                             bytes.begin() + static_cast<std::ptrdiff_t>(at + parsed->packetLength));
        at += parsed->packetLength;
    }
    return packets;
}

std::vector<std::string> lines(const std::string& text)
{
    std::vector<std::string> out;
    std::istringstream in(text);
    for (std::string line; std::getline(in, line);)
    {
        out.push_back(line);
    }
    return out;
}

} // namespace

TEST_CASE("dqegen: the committed synthetic recording is what the generator makes")
{
    // A change to the generator that changes the recording has to commit the new one with it (dqegen synth).
    const dqegen::Recording r = dqegen::buildSynthetic();
    CHECK(r.bytes == fileBytes(recordingFile("dqe_synthetic.ch10")));
    CHECK(r.blocks == readBytes(recordingFile("dqe_synthetic.blocks.csv")));
    // Made the same way twice.
    CHECK(dqegen::buildSynthetic().bytes == r.bytes);
}

TEST_CASE("dqegen: the synthetic recording's every packet reads back, checksums and all")
{
    const auto packets = packetsOf(recordingFile("dqe_synthetic.ch10"));
    std::map<int, int> byChannel;
    for (const auto& packet : packets)
    {
        const auto parsed = ch10write::parseHeader(packet);
        REQUIRE(parsed);
        const auto data = std::span<const std::uint8_t>(packet).subspan(ch10write::kHeaderBytes, parsed->dataLength);
        CHECK(ch10write::buildPacket(parsed->header, data) == packet);
        ++byChannel[parsed->header.channelId];
    }
    CHECK(byChannel == std::map<int, int>{{0, 1}, {1, 3}, {2, 112}, {3, 125}, {4, 125}, {5, 125}});

    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(recordingFile("dqe_synthetic.ch10")), meta.lastError());
    CHECK(meta.getFirstTimeChannelID() == 1);
    std::vector<int> pcm;
    for (const auto& [id, name] : meta.getPCMChannelList())
    {
        pcm.push_back(id);
    }
    CHECK(pcm == std::vector<int>{2, 3, 4, 5});
    CHECK(meta.getTmatsDataRateBps(2) == doctest::Approx(500000.0));
}

TEST_CASE("dqegen: Frame Sync locks on the synthetic DQE frames where the side file says")
{
    // FAC4 with the frame's length (payload + 48) is an ordinary Frame Sync: a good header is a sync in place, a
    // corrupted or dropped one a missed frame, the stretch with no headers and the gap a loss of lock.
    const fs::path path = recordingFile("dqe_synthetic.ch10");

    SUBCASE("channel 2, payload 4096")
    {
        const LockRun run = lockRun(path, 2, "FAC4", 4096 + 48, false);
        REQUIRE(run.ok);
        CHECK(run.result.timesSec.front() == doctest::Approx(kSyntheticStart));
        CHECK(windowLock(run.result, 1) < 100.0);   // block 17's header is corrupted (0.141 s)
        CHECK(windowLock(run.result, 2) == 100.0);  // blocks 30 to 32: odd reserved and version fields, good syncs
        CHECK(windowLock(run.result, 8) < 100.0);   // block 100 has no header (0.829 s)
        CHECK(windowLock(run.result, 11) == 100.0);
        CHECK(windowLock(run.result, 12) < 25.0);   // no headers from 1.2 s for 0.1 s
        CHECK(windowLock(run.result, 16) == 0.0);   // no packets from 1.504 s to 1.712 s: a window with no bits
    }
    SUBCASE("channel 3, payload 1024 (the least)")
    {
        const LockRun run = lockRun(path, 3, "FAC4", 1024 + 48, false);
        REQUIRE(run.ok);
        for (int k = 1; k < 19; ++k)
        {
            CHECK(windowLock(run.result, k) > 90.0);  // a corrupted header every 40 blocks
        }
    }
    SUBCASE("channel 4, payload 16384 (the most)")
    {
        const LockRun run = lockRun(path, 4, "FAC4", 16384 + 48, false);
        REQUIRE(run.ok);
        CHECK(windowLock(run.result, 1) == 100.0);
        CHECK(windowLock(run.result, 2) < 100.0);  // block 7's header is corrupted (0.230 s)
    }
    SUBCASE("channel 5, inverted: found with Invert, not without")
    {
        const LockRun inverted = lockRun(path, 5, "FAC4", 4096 + 48, true);
        REQUIRE(inverted.ok);
        CHECK(windowLock(inverted.result, 2) == 100.0);
        const LockRun plain = lockRun(path, 5, "FAC4", 4096 + 48, false);
        CHECK_FALSE(plain.ok);  // no syncs: the header reads 053B
    }
}

TEST_CASE("dqegen: the side file's times are the app's")
{
    // The first block of channel 2 starts the recording; the app's first window starts there too (above).
    const auto rows = lines(readBytes(recordingFile("dqe_synthetic.blocks.csv")));
    REQUIRE(rows.size() > 1);
    CHECK(rows[0] == "channel,block,time_s,payload_bits,state,dqm,reserved,version");
    CHECK(rows[1] == "2,0,1797595200.0000000,4096,good,65535,0,1");
    std::map<std::string, int> states;
    for (std::size_t i = 1; i < rows.size(); ++i)
    {
        const auto first = rows[i].find(',', rows[i].find(',', rows[i].find(',', rows[i].find(',') + 1) + 1) + 1);
        ++states[rows[i].substr(first + 1, rows[i].find(',', first + 1) - first - 1)];
    }
    CHECK(states == std::map<std::string, int>{
                        {"corrupted", 37}, {"dropped", 1}, {"good", 1398}, {"lost", 26}, {"partial", 4}});
}

TEST_CASE("dqegen: a damaged header is found by no search for FAC4, inverted or not")
{
    const auto damaged = dqegen::damagedHeader();
    CHECK(damaged.sync != dqe::kSyncWord);
    CHECK(damaged.sync != static_cast<std::uint16_t>(~dqe::kSyncWord));
}
