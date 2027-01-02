// Strip DQM/DQE Header (version 4.0's plan, phase 7): the headers cut and nothing else.
//
// The strip of one channel is given streams built here, block by block, and must give back every payload bit: through
// damaged headers (cut by spacing), a dropped header (the spacing moves), a stream not on a byte, inverted and byte
// swapped. The committed synthetic recording is stripped and each channel's payload compared bit for bit with the PRN15
// it was made of. The lab recordings are test_dqelab.cpp's.

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <map>
#include <memory>
#include <sstream>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#ifndef NOMINMAX
#  define NOMINMAX
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "doctest.h"
#include "dqe.h"
#include "dqegen.h"
#include "dqestrip.h"
#include "processingevents.h"
#include "test_run.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

enum class Kind { Good, Damaged, Dropped };

/// A stream built block by block: its bytes, and the bits a strip must leave.
struct Built
{
    dqegen::BitBuffer stream;
    dqegen::BitBuffer payload;
};

Built build(std::uint32_t payloadBits, const std::vector<Kind>& blocks, unsigned leadingBits = 0)
{
    Built b;
    dqegen::Prn15 prn;
    for (unsigned i = 0; i < leadingBits; ++i)
    {
        const bool bit = prn.next();
        b.stream.pushBit(bit);
        b.payload.pushBit(bit);
    }
    for (const Kind kind : blocks)
    {
        if (kind != Kind::Dropped)
        {
            dqe::Header header;
            header.dqm = 43690;
            const auto bytes = dqe::encodeHeader(kind == Kind::Good ? header : dqegen::damagedHeader());
            b.stream.pushBytes(bytes);
        }
        for (std::uint32_t i = 0; i < payloadBits; ++i)
        {
            const bool bit = prn.next();
            b.stream.pushBit(bit);
            b.payload.pushBit(bit);
        }
    }
    return b;
}

/// The stream through a ChannelStripper in packets of @p packetBytes, swapped into the recorder's order when
/// @p swap; the packets' data comes back joined, in the stream's order.
std::vector<std::uint8_t> stripStream(dqestrip::ChannelStripper& stripper, std::vector<std::uint8_t> bytes,
                                      std::size_t packetBytes, bool swap)
{
    if (swap)
    {
        ch10write::swapBytePairs(bytes);
    }
    std::vector<std::uint8_t> out;
    const auto takeReady = [&]() {
        while (stripper.ready())
        {
            std::vector<std::uint8_t> data = stripper.take();
            CHECK(data.size() % 2 == 0);
            if (swap)
            {
                ch10write::swapBytePairs(data);
            }
            out.insert(out.end(), data.begin(), data.end());
        }
    };
    for (std::size_t at = 0; at < bytes.size(); at += packetBytes)
    {
        const std::size_t n = std::min(packetBytes, bytes.size() - at);
        stripper.push(std::span<const std::uint8_t>(bytes.data() + at, n));
        takeReady();
    }
    stripper.finish();
    takeReady();
    CHECK(stripper.pending() == 0);
    return out;
}

/// The first @p bits of @p bytes, most significant first, as a string of 0 and 1.
std::string bitsOf(const std::vector<std::uint8_t>& bytes, std::uint64_t bits)
{
    std::string s;
    s.reserve(static_cast<std::size_t>(bits));
    for (std::uint64_t i = 0; i < bits && i / 8 < bytes.size(); ++i)
    {
        s.push_back(((bytes[static_cast<std::size_t>(i / 8)] >> (7 - i % 8)) & 1u) != 0 ? '1' : '0');
    }
    return s;
}

/// Where two bit strings first differ, or "none".
std::string firstDifference(const std::string& a, const std::string& b)
{
    const auto at = std::mismatch(a.begin(), a.end(), b.begin(), b.end());
    if (at.first == a.end() && at.second == b.end())
    {
        return "none";
    }
    return "bit " + std::to_string(at.first - a.begin()) + " of " + std::to_string(a.size()) + " and " +
           std::to_string(b.size());
}

std::vector<Kind> blocksOf(std::size_t count, const std::map<std::size_t, Kind>& except = {})
{
    std::vector<Kind> kinds(count, Kind::Good);
    for (const auto& [index, kind] : except)
    {
        kinds[index] = kind;
    }
    return kinds;
}

/// Every packet of one channel in a recording's bytes: its data type and its data after the channel-specific word.
struct ChannelPackets
{
    std::vector<std::uint8_t> types;
    std::vector<std::uint8_t> data;   ///< Joined.
    std::uint64_t             count = 0;
};

ChannelPackets packetsOf(const std::string& file, int channel)
{
    ChannelPackets c;
    std::size_t at = 0;
    while (at + ch10write::kHeaderBytes <= file.size())
    {
        const auto parsed = ch10write::parseHeader(std::span<const std::uint8_t>(
            reinterpret_cast<const std::uint8_t*>(file.data() + at), file.size() - at));
        REQUIRE(parsed.has_value());
        if (parsed->header.channelId == channel && parsed->dataLength > ch10write::kChanSpecBytes)
        {
            c.types.push_back(parsed->header.dataType);
            const char* data = file.data() + at + ch10write::kHeaderBytes + ch10write::kChanSpecBytes;
            c.data.insert(c.data.end(), data, data + parsed->dataLength - ch10write::kChanSpecBytes);
            ++c.count;
        }
        at += parsed->packetLength;
    }
    CHECK(at == file.size());
    return c;
}

const char* const kTmats =
    "G\\106:23;\r\nR-1\\TK1-11:11;\r\nR-1\\CDLN-11:LINK-11;\r\nR-1\\TK1-12:12;\r\n"
    "R-1\\CDLN-12:LINK-12;\r\nP-1\\DLN:LINK-11;\r\nP-1\\D2:708203;\r\nP-2\\DLN:LINK-12;\r\nP-2\\D2:5000000;\r\n";

} // namespace

TEST_CASE("Strip: the TMATS bit rate scales by N / (N + 48) and back to the bit per second")
{
    std::string tmats = kTmats;
    std::uint32_t oldRate = 0;
    std::uint32_t newRate = 0;
    REQUIRE(dqestrip::scaleTmatsBitRate(tmats, 11, 4096, 4144, oldRate, newRate));
    CHECK(oldRate == 708203);
    CHECK(newRate == 700000);
    CHECK(contains(tmats, "P-1\\D2:700000;"));
    CHECK(contains(tmats, "P-2\\D2:5000000;"));   // another channel's is not touched

    std::string up = tmats;
    REQUIRE(dqestrip::scaleTmatsBitRate(up, 11, 4144, 4096, oldRate, newRate));
    CHECK(newRate == 708203);

    CHECK_FALSE(dqestrip::scaleTmatsBitRate(tmats, 13, 4096, 4144, oldRate, newRate));
}

TEST_CASE("Strip: a TMATS bit rate is read as the analysis reads it, or not at all")
{
    // The analysis reads P-x\D2 as a number (exponent and decimal forms too) and takes no rate from anything else.
    // Reading the digits a rate starts with made "7.08203e5" a rate of 7, and the stripped recording's rate 7 too.
    struct Row { const char* text; bool read; };
    const Row rows[] = {
        {"7.08203e5", true},  {"708203.0", true},  {" 708203", true},    {"+708203", true},
        {"708203 bps", false}, {"7e", false},       {"0", false},         {"-708203", false},
        {"nan", false},        {"inf", false},      {"1e12", false},      {"0.4", false},
    };
    for (const Row& row : rows)
    {
        INFO("D2 is '" << std::string(row.text) << "'");
        std::string tmats = kTmats;
        const std::string was = "P-1\\D2:708203;";
        tmats.replace(tmats.find(was), was.size(), std::string("P-1\\D2:") + row.text + ";");
        const std::string before = tmats;
        std::uint32_t oldRate = 0;
        std::uint32_t newRate = 0;
        CHECK(dqestrip::scaleTmatsBitRate(tmats, 11, 4096, 4144, oldRate, newRate) == row.read);
        if (row.read)
        {
            CHECK(oldRate == 708203);
            CHECK(newRate == 700000);
            CHECK(contains(tmats, "P-1\\D2:700000;"));
        }
        else
        {
            CHECK(tmats == before);
        }
    }
}

TEST_CASE("Strip: a TMATS track number is read as the analysis reads it")
{
    std::string tmats = kTmats;
    tmats.replace(tmats.find("TK1-11:11;"), 10, "TK1-11: 011;");
    std::uint32_t oldRate = 0;
    std::uint32_t newRate = 0;
    REQUIRE(dqestrip::scaleTmatsBitRate(tmats, 11, 4096, 4144, oldRate, newRate));
    CHECK(newRate == 700000);
}

TEST_CASE("Strip: a stream gives back every payload bit, its headers cut")
{
    const std::uint32_t n = 1024;

    SUBCASE("every header good")
    {
        const Built b = build(n, blocksOf(40));
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 1000, false);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(out.size() * 8 == b.payload.size());
        CHECK(s.report().headersCut == 40);
        CHECK(s.report().bySpacing == 0);
        CHECK(s.report().unlockedBits == 0);
    }

    SUBCASE("damaged headers, the first three among them, are cut where the spacing puts them")
    {
        std::map<std::size_t, Kind> damaged{{0, Kind::Damaged}, {1, Kind::Damaged}, {2, Kind::Damaged}};
        for (std::size_t k = 15; k < 35; ++k)
        {
            damaged[k] = Kind::Damaged;
        }
        const Built b = build(n, blocksOf(60, damaged));
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 1000, false);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().headersCut == 60);
        CHECK(s.report().bySpacing == 23);
        CHECK(s.report().moves == 0);
    }

    SUBCASE("a dropped header moves the spacing, and no payload bit is taken for it")
    {
        const Built b = build(n, blocksOf(40, {{10, Kind::Dropped}}));
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 1000, false);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().headersCut == 39);
        CHECK(s.report().bySpacing == 0);
        CHECK(s.report().moves == 1);
    }

    SUBCASE("a stream that does not start on a byte: the bits before the first header kept, the last word filled")
    {
        const Built b = build(n, blocksOf(30), 13);
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 998, false);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().headersCut == 30);
        // The stream's last byte is filled out with zeros too, and they come through as bits of the stream.
        const std::uint64_t streamFill = b.stream.bytes().size() * 8 - b.stream.size();
        CHECK(streamFill > 0);
        CHECK(s.report().padBits == (16 - (b.payload.size() + streamFill) % 16) % 16);
        CHECK(out.size() * 8 == b.payload.size() + streamFill + s.report().padBits);

        // 5 bits before the first header: 30,725 payload bits and 3 of the stream's fill end 8 bits into a word, so 8
        // zero bits finish it and no bit is lost.
        const Built odd = build(n, blocksOf(30), 5);
        dqestrip::ChannelStripper s5({dqe::kSyncWord, n});
        const auto out5 = stripStream(s5, odd.stream.bytes(), 998, false);
        CHECK(s5.report().padBits == 8);
        CHECK(out5.size() * 8 == odd.payload.size() + 3 + 8);
        CHECK(firstDifference(bitsOf(out5, odd.payload.size()), bitsOf(odd.payload.bytes(), odd.payload.size())) ==
              "none");
    }

    SUBCASE("inverted and in the recorder's byte order: found that way, and the data left as it was")
    {
        // 11 bits before the first header: an even number of bytes, so the last packet is swapped too.
        Built b = build(n, blocksOf(30, {{5, Kind::Damaged}}), 11);
        REQUIRE(b.stream.bytes().size() % 2 == 0);
        b.stream.invert();
        b.payload.invert();
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 1000, true);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().inverted);
        CHECK(s.report().swapped);
        CHECK(s.report().bySpacing == 1);
    }

    SUBCASE("headers on every bit of a byte, both ways up and in both byte orders")
    {
        for (unsigned lead = 0; lead < 32; ++lead)
        {
            const bool inverted = lead % 16 >= 8;
            const bool swap     = lead >= 16;
            INFO("leading bits " << lead << ", inverted " << inverted << ", swapped " << swap);
            Built b = build(n, blocksOf(12, {{4, Kind::Damaged}}), lead);
            if (inverted)
            {
                b.stream.invert();
                b.payload.invert();
            }
            // An even number of bytes, so that no packet is an odd length, which is never swapped.
            while (b.stream.bytes().size() % 2 != 0)
            {
                b.stream.pushBit(false);
            }
            dqestrip::ChannelStripper s({dqe::kSyncWord, n});
            const auto out = stripStream(s, b.stream.bytes(), 90, swap);
            CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
                  "none");
            CHECK(s.report().inverted == inverted);
            CHECK(s.report().swapped == swap);
            CHECK(s.report().headersCut == 12);
            CHECK(s.report().bySpacing == 1);
            CHECK(s.report().moves == 0);
        }
    }

    SUBCASE("three bits slipped in: the headers move to another bit of a byte, and every bit is kept")
    {
        Built b = build(n, blocksOf(20));
        const Built after = build(n, blocksOf(20), 3);
        for (const auto& [to, from] : {std::pair{&b.stream, &after.stream}, std::pair{&b.payload, &after.payload}})
        {
            for (const char bit : bitsOf(from->bytes(), from->size()))
            {
                to->pushBit(bit == '1');
            }
        }
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, b.stream.bytes(), 1000, false);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().headersCut == 40);
        CHECK(s.report().bySpacing == 0);
        CHECK(s.report().moves == 1);
    }

    SUBCASE("a stream of two blocks: found at its end, wherever the search had waited for more")
    {
        for (unsigned lead = 0; lead < 8; ++lead)
        {
            INFO("leading bits " << lead);
            const Built b = build(n, blocksOf(2), lead);
            dqestrip::ChannelStripper s({dqe::kSyncWord, n});
            const auto out = stripStream(s, b.stream.bytes(), 90, false);
            CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
                  "none");
            CHECK(s.report().headersCut == 2);
        }
    }

    SUBCASE("no header anywhere: every bit copied as it came")
    {
        dqegen::BitBuffer noise;
        dqegen::Prn15 prn;
        for (int i = 0; i < 80000; ++i)
        {
            noise.pushBit(prn.next());
        }
        dqestrip::ChannelStripper s({dqe::kSyncWord, n});
        const auto out = stripStream(s, noise.bytes(), 1000, false);
        CHECK(out == noise.bytes());
        CHECK_FALSE(s.report().locked);
        CHECK(s.report().headersCut == 0);
        CHECK(s.report().unlockedBits == 80000);
    }
}

TEST_CASE("Strip: a stream with no header is let go of in a few large pieces, never a packet at a time")
{
    // Before the first header the strip holds kHoldBlocks of the stream, and letting go moves all of it: a packet
    // at a time, that was the whole hold moved for every packet of a channel that never locks.
    const std::size_t   hold     = static_cast<std::size_t>(dqestrip::kHoldBlocks * (1024 + dqe::kHeaderBits) / 8);
    const std::size_t   packet   = 512;
    Built b = build(1024, std::vector<Kind>(12 * dqestrip::kHoldBlocks, Kind::Dropped));
    const std::vector<std::uint8_t> bytes = b.stream.bytes();

    dqestrip::ChannelStripper stripper({dqe::kSyncWord, 1024});
    std::vector<std::uint8_t> out;
    std::size_t most = 0;
    int         letGo = 0;
    for (std::size_t at = 0; at < bytes.size(); at += packet)
    {
        const std::size_t n = std::min(packet, bytes.size() - at);
        stripper.push(std::span<const std::uint8_t>(bytes.data() + at, n));
        while (stripper.ready())
        {
            const std::size_t before = stripper.held();
            const std::vector<std::uint8_t> data = stripper.take();
            out.insert(out.end(), data.begin(), data.end());
            letGo += stripper.held() < before ? 1 : 0;
        }
        most = std::max(most, stripper.held());
    }
    stripper.finish();
    while (stripper.ready())
    {
        const std::vector<std::uint8_t> data = stripper.take();
        out.insert(out.end(), data.begin(), data.end());
    }
    CHECK(out == bytes);
    CHECK_FALSE(stripper.report().locked);
    CHECK(letGo >= 5);                       // it is let go of
    CHECK(letGo <= 40);                      // of some 800 packets
    CHECK(most <= 2 * hold + 2 * packet);    // and never more than twice the hold is kept
}

TEST_CASE("Strip: the synthetic recording's DQE channels come back as their PRN15 payloads, bit for bit")
{
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("dqe_synthetic.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}, {3, {dqe::kSyncWord, 1024}}, {4, {dqe::kSyncWord, 16384}},
                        {5, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    std::atomic<bool> cancel{false};
    int lastProgress = -1;
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [&](int p) { lastProgress = p; }), error);
    CHECK(lastProgress == 100);
    REQUIRE(reports.size() == 4);

    // The side file's blocks: every header written is cut, a corrupted one by spacing.
    std::map<int, std::map<std::string, int>> states;
    for (const std::string& row : split(readBytes(recordingFile("dqe_synthetic.blocks.csv")), '\n'))
    {
        const auto cells = split(row, ',');
        if (cells.size() > 4 && cells[0] != "channel")
        {
            ++states[std::stoi(cells[0])][cells[4]];
        }
    }
    for (std::size_t i = 1; i < 4; ++i)
    {
        const dqestrip::ChannelReport& r = reports[i];
        const auto& s = states[r.channelId];
        INFO("channel " << r.channelId);
        CHECK(r.headersCut == static_cast<std::uint64_t>(s.at("good") + s.at("corrupted") +
                                                         (s.contains("partial") ? s.at("partial") : 0)));
        CHECK(r.bySpacing == static_cast<std::uint64_t>(s.at("corrupted")));
        CHECK(r.unlockedBits == 0);
        CHECK(r.moves == 0);
        CHECK(r.inverted == (r.channelId == 5));
    }

    const std::string file = readBytes(request.output);
    for (const int channel : {3, 4, 5})
    {
        INFO("channel " << channel);
        ChannelPackets c = packetsOf(file, channel);
        REQUIRE(c.count > 0);
        CHECK(std::all_of(c.types.begin(), c.types.end(), [](std::uint8_t t) { return t == 0x09; }));
        ch10write::swapBytePairs(c.data);   // the recorder's order
        dqegen::Prn15 prn;
        dqegen::BitBuffer expected;
        for (std::size_t i = 0; i < c.data.size() * 8; ++i)
        {
            expected.pushBit(prn.next());
        }
        if (channel == 5)
        {
            expected.invert();
        }
        const auto& r = reports[static_cast<std::size_t>(channel - 2)];
        const std::uint64_t bits = c.data.size() * 8 - r.padBits;
        CHECK(firstDifference(bitsOf(c.data, bits), bitsOf(expected.bytes(), bits)) == "none");
    }

    // Channel 2: a dropped header, 50,000 bits with no headers, a gap in the recording. The spacing moves to the
    // headers after each, and the stretch with none is cut by spacing (the rule keeps the timing, not those bits).
    const dqestrip::ChannelReport& two = reports[0];
    CHECK(two.moves >= 2);
    CHECK(two.unlockedBits == 0);
    CHECK(two.headersCut >= static_cast<std::uint64_t>(states[2].at("good") + states[2].at("corrupted")));

    // The stripped file reads as plain PCM, and the rates fell.
    Chapter10Reader reader;
    REQUIRE(reader.loadChannels(request.output));
    for (std::size_t i = 0; i < reports.size(); ++i)
    {
        const double n = request.channels[i].settings.payloadBits;
        INFO("channel " << reports[i].channelId);
        CHECK(reports[i].oldRate != 0);
        CHECK(reports[i].newRate == static_cast<std::uint32_t>(std::llround(reports[i].oldRate * n / (n + 48))));
    }
}

TEST_CASE("Strip: a TMATS rate that never counted the headers is kept, whichever channels it is true of")
{
    // The synthetic recording runs at 500,000 bit/s with its headers and says so. Channel 3's rate is rewritten as the
    // recorder in the lab states it, the payload's alone; channel 5's stays.
    TempDir dir;
    std::string bytes = readBytes(recordingFile("dqe_synthetic.ch10"));
    const std::string stated = "P-2\\D2:500000;", payload = "P-2\\D2:477612;";
    const std::size_t at = bytes.find(stated);
    REQUIRE(at != std::string::npos);
    bytes.replace(at, stated.size(), payload);
    dqestrip::Request request;
    request.input  = dir.path() / "recording.ch10";
    request.output = dir.path() / "stripped.ch10";
    std::ofstream(request.input, std::ios::binary) << bytes;
    request.channels = {{3, {dqe::kSyncWord, 1024}}, {5, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
    REQUIRE(reports.size() == 2);
    CHECK(reports[0].oldRate == 477612);
    CHECK(reports[0].newRate == 477612);
    CHECK(reports[0].headersCut > 0);
    CHECK(reports[1].oldRate == 500000);
    CHECK(reports[1].newRate == 494208);
    const std::string file = readBytes(request.output);
    CHECK(contains(file, payload));
    CHECK(contains(file, "P-4\\D2:494208;"));
    Chapter10Reader reader;
    REQUIRE(reader.loadChannels(request.output));
}

TEST_CASE("Strip: a channel's rate is measured from its packets' times, a gap or a clock jump left out")
{
    // 5,000 bits every 1,000 us: 5 Mbit/s.
    dqestrip::RateMeter meter;
    std::uint64_t time = 123'456;
    const auto packets = [&](int count) {
        for (int i = 0; i < count; ++i)
        {
            meter.add(5000, time);
            time += 10'000;
        }
    };
    packets(static_cast<int>(dqestrip::RateMeter::kMinIntervals));
    CHECK(meter.bitsPerSecond() == 0.0);   // one interval short
    packets(1);
    CHECK(meter.bitsPerSecond() == doctest::Approx(5e6));
    time += 50'000'000;   // five seconds not recorded
    packets(20);
    time = 1000;          // the clock back at its start
    packets(20);
    CHECK(meter.bitsPerSecond() == doctest::Approx(5e6));

    // Packets that grow: each has its own bits' time after it, not the next one's.
    dqestrip::RateMeter uneven;
    time = 0;
    for (int i = 0; i < 21; ++i)
    {
        const std::uint64_t bits = 4000 + 100 * static_cast<std::uint64_t>(i);
        uneven.add(bits, time);
        time += 2 * bits;
    }
    CHECK(uneven.bitsPerSecond() == doctest::Approx(5e6));

    // A clock gone back is no interval, so it does not make up the number needed.
    dqestrip::RateMeter back;
    for (std::uint64_t i = 0; i < dqestrip::RateMeter::kMinIntervals; ++i)
    {
        back.add(5000, 1'000'000 + 10'000 * i);
    }
    back.add(5000, 0);
    CHECK(back.bitsPerSecond() == 0.0);
}

TEST_CASE("Strip: a stated rate leaves the headers out only when the measured one is clearly theirs and its own")
{
    for (const std::uint32_t n : {1024u, 4096u, 16384u})
    {
        INFO("payload " << n);
        const double wrapped = 5e6 * (n + 48.0) / n;
        CHECK(dqestrip::rateLeavesHeadersOut(5'000'000, wrapped, n));
        CHECK(dqestrip::rateLeavesHeadersOut(5'000'000, wrapped * (1 + 1e-4), n));   // a receiver's clock 100 ppm off
        CHECK(dqestrip::rateLeavesHeadersOut(5'000'000, wrapped * (1 - 1e-4), n));
        CHECK_FALSE(dqestrip::rateLeavesHeadersOut(5'000'000, 5e6, n));
        CHECK_FALSE(dqestrip::rateLeavesHeadersOut(5'000'000, 5e6 * (1 + 1e-4), n));
        CHECK_FALSE(dqestrip::rateLeavesHeadersOut(5'000'000, 5e6 * (1 + 2 * 48.0 / n), n));   // neither reading
        CHECK_FALSE(dqestrip::rateLeavesHeadersOut(5'000'000, 0.0, n));
        CHECK_FALSE(dqestrip::rateLeavesHeadersOut(0, wrapped, n));
    }
}

TEST_CASE("Strip: a channel with no DQE header is copied as it was, its TMATS rate kept")
{
    // step_cal's PCM channel (26) has no DQE: stripping it finds nothing, so the file comes out as it went in.
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("step_cal, example.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{26, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
    REQUIRE(reports.size() == 1);
    CHECK_FALSE(reports[0].locked);
    CHECK(reports[0].headersCut == 0);
    CHECK(reports[0].unlockedBits > 0);
    CHECK(reports[0].oldRate == 0);
    CHECK(dqestrip::reportLine(reports[0]) == "Channel 26: no DQE header found; its bits are copied as they were.");
    CHECK(readBytes(request.output) == readBytes(request.input));
}

TEST_CASE("Strip: the log line says what was cut, how, and the rate")
{
    dqestrip::ChannelReport r;
    r.channelId    = 3;
    r.locked       = true;
    r.swapped      = true;
    r.headersCut   = 12345;
    r.bySpacing    = 24;
    r.unlockedBits = 5000;
    r.oldRate      = 500000;
    r.newRate      = 488372;
    CHECK(dqestrip::reportLine(r) == "Channel 3: 12,345 headers cut (24 by spacing alone), 5,000 bits copied while "
                                     "unlocked (headers found with bytes swapped); bit rate 500000 -> 488372.");
    r.newRate = r.oldRate;
    CHECK(dqestrip::reportLine(r) == "Channel 3: 12,345 headers cut (24 by spacing alone), 5,000 bits copied while "
                                     "unlocked (headers found with bytes swapped); bit rate 500000 kept, the headers "
                                     "were not counted in it.");
    r.moves    = 2;
    r.inverted = true;
    r.oldRate  = 0;
    CHECK(dqestrip::reportLine(r) == "Channel 3: 12,345 headers cut (24 by spacing alone), 5,000 bits copied while "
                                     "unlocked, the spacing moved 2 times (headers found inverted, bytes swapped); "
                                     "the TMATS gives no bit rate to change.");
}

TEST_CASE("Strip: a canceled or failed strip leaves no file, and the recording is never its own output")
{
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("dqe_synthetic.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const auto quiet = [](int) {};

    std::atomic<bool> cancel{true};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(error.empty());
    CHECK_FALSE(fs::exists(request.output));

    cancel = false;
    request.channels = {{2, {dqe::kSyncWord, 1000}}};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(contains(error, "the DQE payload size must be 1024 to 16384 bits in steps of 32, not 1000."));
    CHECK_FALSE(fs::exists(request.output));

    const fs::path copy = dir.path() / "copy.ch10";
    fs::copy_file(request.input, copy);
    request.input  = copy;
    request.output = copy;
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(contains(error, "cannot replace"));
    CHECK(fs::exists(copy));
}

namespace {

/// A listener that keeps the log's lines.
class KeptLog final : public ProcessingEvents
{
public:
    void logMessage(const std::string& line) override { lines.push_back(line); }
    void errorOccurred(const std::string&) override {}
    void processingFinished(bool) override {}

    std::vector<std::string> lines;
};

} // namespace

TEST_CASE("Strip: bytes between packets that are no packet are left out, and the log says how many")
{
    // As an analysis does (ch10setup::HeaderWalk, whose search the strip uses): up to version 4.0.2 it refused the
    // recording.
    const std::string original = readBytes(recordingFile("dqe_synthetic.ch10"));
    std::istringstream in(original);
    std::vector<std::string> packets;
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
    {
        packets.emplace_back(packet.begin(), packet.end());
    }
    REQUIRE(packets.size() > 10);
    // Junk after the TMATS, part-way (with the sync pattern's two bytes in it) and after the last packet.
    const std::string first(100, 'x');
    const std::string middle = std::string(40, 'x') + "\x25\xEB" + std::string(2000, '\0');
    const std::string last(300, 'x');
    std::string damaged;
    for (std::size_t i = 0; i < packets.size(); ++i)
    {
        damaged += i == 1 ? first : i == 7 ? middle : std::string();
        damaged += packets[i];
    }
    damaged += last;

    TempDir dir;
    dqestrip::Request request;
    request.input    = recordingFile("dqe_synthetic.ch10");
    request.output   = dir.path() / "clean.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    const auto quiet = [](int) {};
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet), error);
    const std::string clean = readBytes(request.output);

    request.input  = dir.path() / "damaged.ch10";
    request.output = dir.path() / "stripped.ch10";
    writeBytes(request.input, damaged);
    std::uint64_t skipped = 0;
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet, &skipped), error);
    CHECK(readBytes(request.output) == clean);
    CHECK(skipped == first.size() + middle.size() + last.size());

    // The log says so, as the strip's last line but one.
    const auto events = std::make_shared<KeptLog>();
    dqestrip::Stripper stripper;
    stripper.start(request, events);
    stripper.wait();
    REQUIRE(events->lines.size() >= 2);
    CHECK(events->lines[events->lines.size() - 2] ==
          "WARNING: " + std::to_string(skipped) + " byte(s) between packets were not a packet and were left "
          "out of the stripped recording: the recording is damaged there.");

    // A header with a bad checksum is where an analysis stops, and so does the strip.
    std::string broken = original;
    broken[packets[0].size() + packets[1].size() + 22] ^= 1;
    writeBytes(request.input, broken);
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(error == "the recording is damaged at byte " + std::to_string(packets[0].size() + packets[1].size()) +
                   ": no packet begins there, where one should");
}

TEST_CASE("Strip: a secondary header is refused on a stripped channel and copied on any other")
{
    // The strip rewrites a stripped channel's packets, and its writer writes no secondary header.
    const std::string original = readBytes(recordingFile("dqe_synthetic.ch10"));
    TempDir dir;
    dqestrip::Request request;
    request.input  = dir.path() / "secondary.ch10";
    request.output = dir.path() / "stripped.ch10";
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    const auto quiet = [](int) {};

    // The recording with the flag set on the first PCM packet of @p channel, the header checksum made right.
    const auto flagged = [&original](std::uint16_t channel)
    {
        std::istringstream in(original);
        std::vector<std::uint8_t> packet;
        ch10write::ParsedHeader parsed;
        std::string bytes;
        bool done = false;
        while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
        {
            if (!done && parsed.header.channelId == channel &&
                parsed.header.dataType == ch10write::kDataTypePcmFormat1)
            {
                packet[14] |= ch10write::kFlagSecondaryHeader;
                unsigned sum = 0;
                for (std::size_t i = 0; i < 22; i += 2)
                {
                    sum += packet[i] | (packet[i + 1] << 8);
                }
                packet[22] = static_cast<std::uint8_t>(sum);
                packet[23] = static_cast<std::uint8_t>(sum >> 8);
                done = true;
            }
            bytes.append(packet.begin(), packet.end());
        }
        REQUIRE(done);
        return bytes;
    };

    writeBytes(request.input, flagged(2));
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(error == "Channel 2: a packet has a secondary header, which the strip does not write");
    CHECK_FALSE(fs::exists(request.output));

    writeBytes(request.input, flagged(3));
    CHECK_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet), error);
}

TEST_CASE("Strip: a channel asked for twice is refused, and no file is left")
{
    // The second request took the channel's packets and the first, left with none, had its "no header found" keep the
    // TMATS rate: stripped bits under the rate of the unstripped ones.
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("dqe_synthetic.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}, {3, {dqe::kSyncWord, 4096}}, {2, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, [](int) {}));
    CHECK(error == "Channel 2: asked for more than once.");
    CHECK_FALSE(fs::exists(request.output));
}

namespace {

/// The files in @p dir the strip writes through: the output's name, sixteen hex digits and ".part".
std::vector<fs::path> workFiles(const fs::path& dir)
{
    std::vector<fs::path> found;
    for (const fs::directory_entry& entry : fs::directory_iterator(dir))
    {
        if (entry.path().extension() == ".part")
        {
            found.push_back(entry.path());
        }
    }
    return found;
}

} // namespace

TEST_CASE("Strip: a canceled strip's file is removed once whatever holds it lets go")
{
    // A virus scanner opens a new file for a moment without sharing its deletion. The hold here is the same, taken
    // from the strip's own progress report, part-way through: the strip is then canceled and has its file to remove.
    TempDir dir;
    dqestrip::Request request;
    request.input    = recordingFile("dqe_synthetic.ch10");
    request.output   = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    std::atomic<bool> cancel{false};
    HANDLE hold = INVALID_HANDLE_VALUE;
    fs::path held;
    const auto holdAndCancel = [&](int) {
        if (hold != INVALID_HANDLE_VALUE)
        {
            return;
        }
        const std::vector<fs::path> files = workFiles(dir.path());
        REQUIRE(files.size() == 1);
        held = files[0];
        CHECK(held.filename().string().starts_with("stripped.ch10."));
        CHECK(held.filename().string().size() == std::string("stripped.ch10.0123456789abcdef.part").size());
        hold = CreateFileW(held.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                           FILE_ATTRIBUTE_NORMAL, nullptr);
        cancel = true;
    };

    SUBCASE("held for a moment: removed")
    {
        std::thread scanner;
        const bool ok = dqestrip::strip(request, reports, error, cancel, [&](int percent) {
            const bool first = hold == INVALID_HANDLE_VALUE;
            holdAndCancel(percent);
            if (first)
            {
                scanner = std::thread([&hold] {
                    std::this_thread::sleep_for(std::chrono::milliseconds(150));
                    CloseHandle(hold);
                });
            }
        });
        REQUIRE(scanner.joinable());
        scanner.join();
        CHECK_FALSE(ok);
        CHECK(workFiles(dir.path()).empty());
    }
    SUBCASE("held throughout: the strip gives up, and the file is left")
    {
        const bool ok = dqestrip::strip(request, reports, error, cancel, holdAndCancel);
        REQUIRE(hold != INVALID_HANDLE_VALUE);
        CHECK_FALSE(ok);
        CHECK(workFiles(dir.path()) == std::vector<fs::path>{held});
        CloseHandle(hold);
    }
    CHECK(error.empty());
    CHECK_FALSE(fs::exists(request.output));   // never made: the recording gets its name only when it is whole
}

TEST_CASE("Strip: a copy it could not finish is removed with the first file")
{
    // When the first TMATS changes length the recording is copied into a second file. The first one is held here
    // against reading, so the copy is made and cannot be filled: it must not be left behind.
    TempDir dir;
    dqestrip::Request request;
    request.output   = dir.path() / "stripped.ch10";
    request.input    = dir.path() / "input.ch10";
    request.channels = {{2, {0x1234, 4096}}};
    // No header is found, so the rate stays 100,000; the first TMATS has it scaled, a digit and with it a word shorter.
    std::string bytes = readBytes(recordingFile("dqe_synthetic.ch10"));
    const std::string stated = "P-1\\D2:500000;";
    REQUIRE(contains(bytes, stated));
    bytes.replace(bytes.find(stated), stated.size(), "P-1\\D2:100000;");
    writeBytes(request.input, bytes);
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};

    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
    CHECK(readBytes(request.output) == bytes);
    CHECK(workFiles(dir.path()).empty());
    fs::remove(request.output);

    HANDLE hold = INVALID_HANDLE_VALUE;
    fs::path held;
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, [&](int) {
        if (hold == INVALID_HANDLE_VALUE)
        {
            const std::vector<fs::path> files = workFiles(dir.path());
            REQUIRE(files.size() == 1);
            held = files[0];
            hold = CreateFileW(held.c_str(), GENERIC_READ, FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                               FILE_ATTRIBUTE_NORMAL, nullptr);
        }
    }));
    REQUIRE(hold != INVALID_HANDLE_VALUE);
    CHECK(contains(error, "would not open: permission denied"));
    CHECK(workFiles(dir.path()) == std::vector<fs::path>{held});
    CloseHandle(hold);
}

TEST_CASE("Strip: a file of the output's name stays as it was until the stripped recording is whole")
{
    // In version 4.0.0 the output was emptied before the recording was opened, and deleted when the strip failed.
    TempDir dir;
    dqestrip::Request request;
    request.input    = recordingFile("dqe_synthetic.ch10");
    request.output   = dir.path() / "there.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    writeBytes(request.output, "someone's file");
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const auto quiet = [](int) {};

    SUBCASE("canceled")
    {
        const std::atomic<bool> cancel{true};
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
        CHECK(readBytes(request.output) == "someone's file");
    }
    SUBCASE("failed")
    {
        const std::atomic<bool> cancel{false};
        request.channels = {{2, {dqe::kSyncWord, 1000}}};
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
        CHECK(readBytes(request.output) == "someone's file");
    }
    SUBCASE("the recording is not one")
    {
        const std::atomic<bool> cancel{false};
        request.input = dir.path() / "text.ch10";
        writeBytes(request.input, std::string(100, 'x'));
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
        CHECK(readBytes(request.output) == "someone's file");
    }
    SUBCASE("done: replaced")
    {
        const std::atomic<bool> cancel{false};
        REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet), error);
        CHECK(fs::file_size(request.output) > 100000);
        Chapter10Reader reader;
        CHECK(reader.loadChannels(request.output));
    }
    CHECK(workFiles(dir.path()).empty());
}

TEST_CASE("Strip: the strip removes no file but its own, whatever its name")
{
    // In version 4.0.0 a cancel or a failure removed "<output>.tmp", its own or not: with the recording named
    // X.tmp and the output X, a canceled strip deleted the recording.
    TempDir dir;
    dqestrip::Request request;
    request.output = dir.path() / "X";
    request.input  = dir.path() / "X.tmp";
    fs::copy_file(recordingFile("dqe_synthetic.ch10"), request.input);
    const std::string recording = readBytes(request.input);
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const auto quiet = [](int) {};

    SUBCASE("canceled")
    {
        request.channels = {{2, {dqe::kSyncWord, 4096}}};
        const std::atomic<bool> cancel{true};
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    }
    SUBCASE("failed")
    {
        request.channels = {{2, {dqe::kSyncWord, 1000}}};
        const std::atomic<bool> cancel{false};
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    }
    SUBCASE("done, every channel at a rate that is put right at the end")
    {
        // Every DQE channel of the recording, so the TMATS is written a second time (its rates are known only then).
        request.channels = {{2, {dqe::kSyncWord, 4096}}, {3, {dqe::kSyncWord, 4096}}};
        const std::atomic<bool> cancel{false};
        (void)dqestrip::strip(request, reports, error, cancel, quiet);
    }
    CHECK(readBytes(request.input) == recording);
    CHECK(workFiles(dir.path()).empty());
}

TEST_CASE("Strip: a stripped channel that stops part-way does not hold the rest of the recording in memory")
{
    // Packets are written in the recording's order, and a stripped channel's last packets are decided only at the
    // end: every packet after them waited in memory. Channel 2's packets are dropped here from a third of the way in.
    const std::string original = readBytes(recordingFile("dqe_synthetic.ch10"));
    std::istringstream in(original);
    std::string cut;
    std::vector<std::uint8_t> packet;
    ch10write::ParsedHeader parsed;
    std::size_t after_the_cut = 0;
    while (ch10write::readPacket(in, packet, parsed) == ch10write::PacketRead::Whole)
    {
        const bool late = cut.size() > original.size() / 3;
        if (late && parsed.header.channelId == 2)
        {
            continue;
        }
        cut.append(packet.begin(), packet.end());
        after_the_cut += late ? packet.size() : 0;
    }
    REQUIRE(after_the_cut > 200000);

    TempDir dir;
    dqestrip::Request request;
    request.input    = dir.path() / "cut.ch10";
    request.output   = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    writeBytes(request.input, cut);
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    const auto quiet = [](int) {};

    SUBCASE("more than may wait: the strip says which channel")
    {
        request.maxQueuedBytes = 128 * 1024;
        CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
        CHECK(error == "Channel 2 stops part-way through the recording, and more than 0 MB of later packets wait "
                       "behind its last ones: the strip keeps the packets in their order and holds no more");
        CHECK_FALSE(fs::exists(request.output));
        CHECK(workFiles(dir.path()).empty());
    }
    SUBCASE("as much as may wait: stripped")
    {
        request.maxQueuedBytes = cut.size();
        CHECK_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet), error);
    }
    SUBCASE("the whole recording waits on nothing like that much")
    {
        request.input = recordingFile("dqe_synthetic.ch10");
        request.maxQueuedBytes = 128 * 1024;
        CHECK_MESSAGE(dqestrip::strip(request, reports, error, cancel, quiet), error);
    }
    CHECK(dqestrip::kMaxQueuedBytes == 1024ull * 1024 * 1024);
}

TEST_CASE("Strip: a TMATS that ends in a million semicolons is read once, not once a semicolon")
{
    // Each attribute's colon was looked for to the end of the text: with none there, the square of the tail's length
    // (fifty seconds for this one).
    std::string tmats = "R-1\\TK1-1:2;R-1\\CDLN-1:L;P-1\\DLN:L;P-1\\D2:1000000;" + std::string(1000000, ';');
    std::uint32_t before = 0;
    std::uint32_t after = 0;
    const auto start = std::chrono::steady_clock::now();
    CHECK(dqestrip::scaleTmatsBitRate(tmats, 2, 1, 2, before, after));
    CHECK(std::chrono::steady_clock::now() - start < std::chrono::seconds(5));
    CHECK(before == 1000000);
    CHECK(after == 500000);
}

namespace {

/// A listener whose log throws, as one that runs out of memory would.
class ThrowingLog final : public ProcessingEvents
{
public:
    void logMessage(const std::string&) override { throw std::runtime_error("the log is full"); }
    void errorOccurred(const std::string& message) override { errors.push_back(message); }
    void processingFinished(bool success) override { finished.push_back(success); }

    std::vector<std::string> errors;
    std::vector<bool>        finished;
};

} // namespace

TEST_CASE("Strip: what is thrown on the strip's thread ends the strip, not the process")
{
    TempDir dir;
    dqestrip::Request request;
    request.input    = recordingFile("dqe_synthetic.ch10");
    request.output   = dir.path() / "stripped.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    const auto events = std::make_shared<ThrowingLog>();
    dqestrip::Stripper stripper;
    stripper.start(request, events);
    stripper.wait();
    CHECK(events->errors == std::vector<std::string>{"Strip DQM/DQE Header: the log is full"});
    CHECK(events->finished == std::vector<bool>{false});
    CHECK_FALSE(stripper.succeeded());
    CHECK_FALSE(stripper.running());
}

TEST_CASE("Strip: a file the strip could not open is not its own to remove")
{
    TempDir dir;
    dqestrip::Request request;
    request.input    = recordingFile("dqe_synthetic.ch10");
    request.output   = dir.path() / "kept.ch10";
    request.channels = {{2, {dqe::kSyncWord, 4096}}};
    std::ofstream(request.output) << "someone's file";
    // Read-only on Windows is every write bit gone, not the owner's alone.
    const fs::perms write = fs::perms::owner_write | fs::perms::group_write | fs::perms::others_write;
    fs::permissions(request.output, write, fs::perm_options::remove);
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, [](int) {}));
    CHECK(contains(error, "the output file would not open: permission denied"));
    REQUIRE(fs::exists(request.output));
    CHECK(fs::file_size(request.output) == 14);
    fs::permissions(request.output, write, fs::perm_options::add);
}
