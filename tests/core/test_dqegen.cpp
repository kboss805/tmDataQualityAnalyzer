// dqegen: the DQE test-data generator (tests/tools/dqegen; version 4.0's plan, phase 1).
//
// The committed synthetic recording is built again and compared byte for byte, then read by the app's own reader and
// Frame Sync: a DQE stream is a fixed-length PCM frame with the sync word FAC4, so locking on it with the frame's
// length shows the headers are where the side file says. The twin is made of a small committed recording and taken
// apart again; the full twin, when it is here, is checked against its side file.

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
    CHECK(byChannel == std::map<int, int>{{0, 1}, {1, 3}, {2, 112}, {3, 125}, {4, 125}, {5, 125}, {6, 121}});

    Chapter10Reader meta;
    REQUIRE_MESSAGE(meta.loadChannels(recordingFile("dqe_synthetic.ch10")), meta.lastError());
    CHECK(meta.getFirstTimeChannelID() == 1);
    std::vector<int> pcm;
    for (const auto& [id, name] : meta.getPCMChannelList())
    {
        pcm.push_back(id);
    }
    // Channel 6 is DQE packets (PCM Format 2), which TMATS lists as PCM like the others; reading them is phase 3.
    CHECK(pcm == std::vector<int>{2, 3, 4, 5, 6});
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
                        {"corrupted", 42}, {"dropped", 1}, {"good", 1635}, {"lost", 26}, {"partial", 4}});
}

TEST_CASE("dqegen: the wrapper puts a header before every block, in the packet that holds the block's first bit")
{
    dqegen::Wrapper wrapper(1024);  // 128 bytes a block
    std::vector<std::uint8_t> stream(500);
    for (std::size_t i = 0; i < stream.size(); ++i)
    {
        stream[i] = static_cast<std::uint8_t>(i);
    }
    std::vector<std::uint64_t> asked;
    const auto headerFor = [&](std::uint64_t k) {
        asked.push_back(k);
        dqe::Header h;
        h.dqm = static_cast<std::uint16_t>(k);
        return h;
    };
    std::vector<std::uint8_t> out;
    for (std::size_t at = 0; at < stream.size(); at += 100)  // five packets of 100 bytes, cut across the blocks
    {
        const auto wrapped = wrapper.wrap(std::span<const std::uint8_t>(stream).subspan(at, 100), headerFor);
        // A packet gains six bytes for each block that starts in it: 0, 128, 256 and 384.
        const std::size_t starts = (at == 0 || at == 100 || at == 200 || at == 300) ? 1u : 0u;
        CHECK(wrapped.size() == 100 + 6 * starts);
        out.insert(out.end(), wrapped.begin(), wrapped.end());
    }
    CHECK(wrapper.blocksStarted() == 4);
    CHECK(asked == std::vector<std::uint64_t>{0, 1, 2, 3});
    // Taken out again, the headers leave the stream as it was, and each is block k's.
    std::vector<std::uint8_t> back;
    std::size_t at = 0;
    for (std::uint64_t k = 0; at < out.size(); ++k)
    {
        const auto header = dqe::decodeHeader(std::span<const std::uint8_t, 6>(out.data() + at, 6));
        CHECK(header.sync == dqe::kSyncWord);
        CHECK(header.dqm == k);
        at += 6;
        const std::size_t take = std::min<std::size_t>(128, out.size() - at);
        back.insert(back.end(), out.begin() + static_cast<std::ptrdiff_t>(at),
                    out.begin() + static_cast<std::ptrdiff_t>(at + take));
        at += take;
    }
    CHECK(back == stream);
}

TEST_CASE("dqegen: the TMATS bit rate of a channel rises by (N + 48) / N")
{
    std::string tmats = "R-1\\TK1-12:11;\r\nR-1\\CDLN-12:MrgStream-1;\r\n"
                        "R-1\\TK1-13:12;\r\nR-1\\CDLN-13:MrgStream-2;\r\n"
                        "P-1\\DLN:MrgStream-1;\r\nP-1\\D2:700000;\r\nP-2\\DLN:MrgStream-2;\r\nP-2\\D2:1500000;\r\n";
    std::uint32_t oldRate = 0;
    std::uint32_t newRate = 0;
    REQUIRE(dqegen::scaleTmatsBitRate(tmats, 11, 4096, oldRate, newRate));
    CHECK(oldRate == 700000);
    CHECK(newRate == 708203);  // 708,203.125, rounded: irig106 reads a whole number
    CHECK(contains(tmats, "P-1\\D2:708203;"));
    CHECK(contains(tmats, "P-2\\D2:1500000;"));  // another channel's is left alone

    std::string unchanged = tmats;
    CHECK_FALSE(dqegen::scaleTmatsBitRate(unchanged, 99, 4096, oldRate, newRate));
    CHECK(unchanged == tmats);
}

TEST_CASE("dqegen: a damaged header is found by no search for FAC4, inverted or not")
{
    const auto damaged = dqegen::damagedHeader();
    CHECK(damaged.sync != dqe::kSyncWord);
    CHECK(damaged.sync != static_cast<std::uint16_t>(~dqe::kSyncWord));
}

TEST_CASE("dqegen: a twin is its original with a header before every block, and nothing else changed")
{
    const StepCalFixture fx = loadStepCalFixture();
    TempDir dir;
    dqegen::TwinOptions options;
    options.input        = fx.path;
    options.output       = dir.file("twin.ch10");
    options.blocks       = dir.file("twin.blocks.csv");
    options.channels     = {fx.pcm_id};
    options.pattern      = "FE6B2840";
    options.bitsPerFrame = 800;
    options.payloadBits  = 1024;
    dqegen::TwinReport whole;
    std::string error;
    REQUIRE_MESSAGE(dqegen::makeTwin(options, whole, error, [](const std::string&) {}), error);
    REQUIRE(whole.channels.size() == 1);
    const dqegen::TwinChannelReport& report = whole.channels[0];
    CHECK(report.channel == fx.pcm_id);

    // The two-state rule: this recording is in lock but for its first block, before Frame Sync has found a sync.
    CHECK(report.blocks == 51087);
    CHECK(report.damagedBlocks == 1);
    CHECK(report.goodBlocks == report.blocks - 1);
    CHECK(report.newRate == static_cast<std::uint32_t>(std::llround(report.oldRate * 1072.0 / 1024.0)));

    const auto before = packetsOf(fx.path);
    const auto after  = packetsOf(options.output);
    REQUIRE(before.size() == after.size());
    CHECK(report.packetsWrapped + whole.packetsCopied + 1 == before.size());

    // The side file: a row a block, "missed" for each damaged one.
    const auto rows = lines(readBytes(options.blocks));
    REQUIRE(rows.size() == report.blocks + 1);
    CHECK(rows[0] == "channel,block,time_s,dqm");
    CHECK(rows[1].starts_with(std::format("{},0,", fx.pcm_id)));
    const auto missed = std::count_if(rows.begin(), rows.end(), [](const std::string& r) {
        return r.ends_with(",missed");
    });
    CHECK(static_cast<std::uint64_t>(missed) == report.damagedBlocks);
    CHECK(rows[1].ends_with(",missed"));
    // A block's time is its header's on the twin: inside a packet, blocks are N + 48 bits apart at the twin's rate.
    const double apart = 1072.0 / report.newRate;
    std::size_t spaced = 0;
    double last = 0.0;
    for (std::size_t i = 1; i < rows.size(); ++i)
    {
        const double t = std::stod(rows[i].substr(rows[i].find(',', rows[i].find(',') + 1) + 1));
        CHECK(t > last);
        if (i > 1 && std::abs((t - last) - apart) < 1e-6)
        {
            ++spaced;
        }
        last = t;
    }
    CHECK(spaced > rows.size() * 9 / 10);

    std::vector<std::uint8_t> original;  // the channel's stream, in order, from each file
    std::vector<std::uint8_t> twin;
    for (std::size_t i = 1; i < before.size(); ++i)
    {
        const auto a = ch10write::parseHeader(before[i]);
        const auto b = ch10write::parseHeader(after[i]);
        REQUIRE(a);
        REQUIRE(b);
        CHECK(a->header == b->header);  // the same time tag, sequence, flags and type
        if (a->header.channelId != fx.pcm_id || a->header.dataType != 0x09)
        {
            CHECK(before[i] == after[i]);
            continue;
        }
        const auto take = [](const std::vector<std::uint8_t>& p, std::uint32_t length, std::vector<std::uint8_t>& to) {
            std::vector<std::uint8_t> s(p.begin() + 28, p.begin() + 24 + static_cast<std::ptrdiff_t>(length));
            dqegen::swapBytePairs(s);
            to.insert(to.end(), s.begin(), s.end());
        };
        take(before[i], a->dataLength, original);
        take(after[i], b->dataLength, twin);
    }
    std::vector<std::uint8_t> unwrapped;
    std::uint64_t k = 0;
    std::uint64_t good = 0;
    for (std::size_t at = 0; at < twin.size(); ++k)
    {
        const auto header = dqe::decodeHeader(std::span<const std::uint8_t, 6>(twin.data() + at, 6));
        if (header == dqegen::damagedHeader())
        {
            CHECK(rows[static_cast<std::size_t>(k) + 1].ends_with(",missed"));
        }
        else
        {
            CHECK(header.sync == dqe::kSyncWord);
            CHECK(header.dqm == 43690);
            CHECK(rows[static_cast<std::size_t>(k) + 1].ends_with(",43690"));
            ++good;
        }
        at += 6;
        const std::size_t n = std::min<std::size_t>(128, twin.size() - at);
        unwrapped.insert(unwrapped.end(), twin.begin() + static_cast<std::ptrdiff_t>(at),
                         twin.begin() + static_cast<std::ptrdiff_t>(at + n));
        at += n;
    }
    CHECK(k == report.blocks);
    CHECK(good == report.goodBlocks);
    CHECK(unwrapped == original);
}

TEST_CASE("dqegen: a twin of several channels wraps each with its own blocks and lists each in the side file")
{
    // The PRN sample's channels 13 (PRN15, 334AABBF) and 15 (PRN11, another pattern), both scanned for 334AABBF: 13 is
    // in lock nearly throughout and 15 never is, so each channel's blocks must stay its own.
    TempDir dir;
    dqegen::TwinOptions options;
    options.input       = recordingFile("prn_testfile, sample.ch10");
    options.output      = dir.file("twin.ch10");
    options.blocks      = dir.file("twin.blocks.csv");
    options.channels    = {13, 15};
    options.payloadBits = 4096;
    dqegen::TwinReport report;
    std::string error;
    REQUIRE_MESSAGE(dqegen::makeTwin(options, report, error, [](const std::string&) {}), error);
    REQUIRE(report.channels.size() == 2);
    const dqegen::TwinChannelReport& thirteen = report.channels[0];
    const dqegen::TwinChannelReport& fifteen  = report.channels[1];
    CHECK(thirteen.channel == 13);
    CHECK(fifteen.channel == 15);
    CHECK(thirteen.blocks > 1000);
    CHECK(thirteen.goodBlocks > thirteen.blocks * 9 / 10);
    CHECK(fifteen.blocks > 1000);
    CHECK(fifteen.goodBlocks == 0);
    CHECK(thirteen.packetsWrapped > 0);
    CHECK(fifteen.packetsWrapped > 0);
    CHECK(thirteen.newRate > thirteen.oldRate);
    CHECK(fifteen.newRate > fifteen.oldRate);
    CHECK(thirteen.packetsWrapped + fifteen.packetsWrapped + report.packetsCopied + 1 ==
          packetsOf(options.input).size());
    dqegen::TwinReport refused;
    CHECK_FALSE(dqegen::makeTwin(dqegen::TwinOptions{.input = options.input, .output = dir.file("again.ch10"),
                                                     .blocks = dir.file("again.csv"), .channels = {13, 13}},
                                 refused, error, [](const std::string&) {}));
    CHECK(error == "channel 13 is asked for twice");

    // The side file: channel 13's rows, then channel 15's, each channel's blocks counted from 0.
    const auto rows = lines(readBytes(options.blocks));
    REQUIRE(rows.size() == thirteen.blocks + fifteen.blocks + 1);
    CHECK(rows[0] == "channel,block,time_s,dqm");
    std::uint64_t good13 = 0;
    for (std::size_t i = 1; i <= thirteen.blocks; ++i)
    {
        REQUIRE(rows[i].starts_with(std::format("13,{},", i - 1)));
        good13 += rows[i].ends_with(",43690") ? 1 : 0;
    }
    CHECK(good13 == thirteen.goodBlocks);
    for (std::size_t i = 0; i < fifteen.blocks; ++i)
    {
        const std::string& row = rows[thirteen.blocks + 1 + i];
        REQUIRE(row.starts_with(std::format("15,{},", i)));
        CHECK(row.ends_with(",missed"));
    }
}

TEST_CASE("dqegen: the full PRN-AGC twin, when it is here, has the headers its side file lists, on every DQE channel"
          * doctest::skip(!fs::exists(repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10")))
{
    // Made by eng/make_dqe_twin.ps1, never committed: channels 11 to 14 wrapped, channel 26 (the receivers' AGC)
    // copied.
    // The first blocks of each DQE channel are read back and each header held to its row of the side file.
    const fs::path twin = repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10";
    const auto rows = lines(readBytes(repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.blocks.csv"));
    REQUIRE(rows.size() > 1000);
    CHECK(rows[0] == "channel,block,time_s,dqm");
    std::map<int, std::vector<bool>> missed;  // channel: each block's "missed"
    for (std::size_t i = 1; i < rows.size(); ++i)
    {
        missed[std::stoi(rows[i])].push_back(rows[i].ends_with(",missed"));
    }
    REQUIRE(missed.size() == 4);
    CHECK(missed.begin()->first == 11);
    CHECK(missed.rbegin()->first == 14);

    std::ifstream in(twin, std::ios::binary);
    std::map<int, std::vector<std::uint8_t>> streams;
    std::vector<std::uint8_t> packet(ch10write::kHeaderBytes);
    constexpr std::size_t kBlocks = 2000;
    constexpr std::size_t kBlockBytes = (4096 + 48) / 8;
    const auto enough = [&]() {
        return streams.size() == 4 && std::all_of(streams.begin(), streams.end(), [](const auto& s) {
                   return s.second.size() >= kBlocks * kBlockBytes;
               });
    };
    bool agcSeen = false;
    while (!enough() && in.read(reinterpret_cast<char*>(packet.data()), ch10write::kHeaderBytes))
    {
        const auto parsed = ch10write::parseHeader(std::span<const std::uint8_t>(packet).first(24));
        REQUIRE(parsed);
        packet.resize(parsed->packetLength);
        REQUIRE(in.read(reinterpret_cast<char*>(packet.data() + 24), parsed->packetLength - 24));
        const int id = parsed->header.channelId;
        agcSeen = agcSeen || (id == 26 && parsed->header.dataType == 0x09);
        if (missed.contains(id) && parsed->header.dataType == 0x09 && parsed->dataLength > 4)
        {
            std::vector<std::uint8_t> s(packet.begin() + 28, packet.begin() + 24 + parsed->dataLength);
            dqegen::swapBytePairs(s);
            streams[id].insert(streams[id].end(), s.begin(), s.end());
        }
        packet.resize(ch10write::kHeaderBytes);
    }
    REQUIRE(enough());
    CHECK(agcSeen);
    for (const auto& [id, stream] : streams)
    {
        for (std::size_t k = 0; k < kBlocks; ++k)
        {
            const auto header =
                dqe::decodeHeader(std::span<const std::uint8_t, 6>(stream.data() + k * kBlockBytes, 6));
            CHECK_MESSAGE((missed[id][k] ? header == dqegen::damagedHeader() : header.dqm == 43690),
                          "channel " << id << " block " << k);
        }
    }
}
