// Strip DQM/DQE Header (version 4.0's plan, phase 7): the headers cut and nothing else.
//
// The Format 1 engine is given streams built here, block by block, and must give back every payload bit: through
// damaged headers (cut by spacing), a dropped header (the spacing moves), a stream not on a byte, inverted and byte
// swapped. The committed synthetic recording is stripped and each channel's payload compared bit for bit with the PRN15
// it was made of; the full PRN-AGC twin, when it is here, must strip back to the recording it was made from, byte for
// byte.

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <map>
#include <string>
#include <vector>

#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "doctest.h"
#include "dqe.h"
#include "dqegen.h"
#include "dqestrip.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

/// The PRN15 sequence (x^15 + x^14 + 1) from all ones, as the synthetic recording's payloads are.
struct Prn15
{
    std::uint16_t state = 0x7FFF;
    bool next()
    {
        const bool bit = (((state >> 14) ^ (state >> 13)) & 1u) != 0;
        state = static_cast<std::uint16_t>(((state << 1) | (bit ? 1u : 0u)) & 0x7FFFu);
        return bit;
    }
};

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
    Prn15 prn;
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

/// The stream through a Format1Stripper in packets of @p packetBytes, swapped into the recorder's order when
/// @p swap; the packets' data comes back joined, in the stream's order.
std::vector<std::uint8_t> stripStream(dqestrip::Format1Stripper& stripper, std::vector<std::uint8_t> bytes,
                                      std::size_t packetBytes, bool swap)
{
    if (swap)
    {
        dqegen::swapBytePairs(bytes);
    }
    std::vector<std::uint8_t> out;
    const auto takeReady = [&]() {
        while (stripper.ready())
        {
            std::vector<std::uint8_t> data = stripper.take();
            CHECK(data.size() % 2 == 0);
            if (swap)
            {
                dqegen::swapBytePairs(data);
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
        if (parsed->header.channelId == channel && parsed->dataLength > dqestrip::kChanSpecBytes)
        {
            c.types.push_back(parsed->header.dataType);
            const char* data = file.data() + at + ch10write::kHeaderBytes + dqestrip::kChanSpecBytes;
            c.data.insert(c.data.end(), data, data + parsed->dataLength - dqestrip::kChanSpecBytes);
            ++c.count;
        }
        at += parsed->packetLength;
    }
    CHECK(at == file.size());
    return c;
}

/// A text's lines, and a line's comma-separated cells.
std::vector<std::string> split(const std::string& text, char by)
{
    std::vector<std::string> parts;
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

const char* const kTmats =
    "G\\106:23;\r\nR-1\\TK1-11:11;\r\nR-1\\CDLN-11:LINK-11;\r\nR-1\\PDTF-11:2;\r\nR-1\\TK1-12:12;\r\n"
    "R-1\\CDLN-12:LINK-12;\r\nP-1\\DLN:LINK-11;\r\nP-1\\D2:708203;\r\nP-2\\DLN:LINK-12;\r\nP-2\\D2:5000000;\r\n";

} // namespace

TEST_CASE("Strip: the TMATS bit rate scales by N / (N + 48) and back to the bit per second, and the DQE marker goes")
{
    std::string tmats = kTmats;
    std::uint32_t oldRate = 0;
    std::uint32_t newRate = 0;
    REQUIRE(dqestrip::scaleTmatsBitRate(tmats, 11, 4096, 4144, oldRate, newRate));
    CHECK(oldRate == 708203);
    CHECK(newRate == 700000);
    CHECK(contains(tmats, "P-1\\D2:700000;"));
    CHECK(contains(tmats, "P-2\\D2:5000000;"));   // another channel's is not touched

    // The generator's scaling is this one the other way: the twin's rate came from 700000.
    std::string up = tmats;
    REQUIRE(dqegen::scaleTmatsBitRate(up, 11, 4096, oldRate, newRate));
    CHECK(newRate == 708203);

    CHECK_FALSE(dqestrip::removeTmatsDataTypeFormat(tmats, 12));   // no marker
    std::string plain = tmats;
    plain.replace(plain.find("PDTF-11:2"), 9, "PDTF-11:1");
    CHECK_FALSE(dqestrip::removeTmatsDataTypeFormat(plain, 11));   // a Format 1 marker stays
    CHECK(contains(plain, "PDTF-11:1;"));
    REQUIRE(dqestrip::removeTmatsDataTypeFormat(tmats, 11));
    CHECK_FALSE(contains(tmats, "PDTF"));
    CHECK(contains(tmats, "R-1\\CDLN-11:LINK-11;\r\nR-1\\TK1-12:12;"));
    CHECK_FALSE(dqestrip::removeTmatsDataTypeFormat(tmats, 11));
    CHECK_FALSE(dqestrip::scaleTmatsBitRate(tmats, 13, 4096, 4144, oldRate, newRate));
}

TEST_CASE("Strip: a Format 1 stream gives back every payload bit, its headers cut")
{
    const std::uint32_t n = 1024;

    SUBCASE("every header good")
    {
        const Built b = build(n, blocksOf(40));
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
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
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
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
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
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
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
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
        dqestrip::Format1Stripper s5(dqe::kSyncWord, n);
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
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
        const auto out = stripStream(s, b.stream.bytes(), 1000, true);
        CHECK(firstDifference(bitsOf(out, b.payload.size()), bitsOf(b.payload.bytes(), b.payload.size())) ==
              "none");
        CHECK(s.report().inverted);
        CHECK(s.report().swapped);
        CHECK(s.report().bySpacing == 1);
    }

    SUBCASE("no header anywhere: every bit copied as it came")
    {
        dqegen::BitBuffer noise;
        Prn15 prn;
        for (int i = 0; i < 80000; ++i)
        {
            noise.pushBit(prn.next());
        }
        dqestrip::Format1Stripper s(dqe::kSyncWord, n);
        const auto out = stripStream(s, noise.bytes(), 1000, false);
        CHECK(out == noise.bytes());
        CHECK_FALSE(s.report().locked);
        CHECK(s.report().headersCut == 0);
        CHECK(s.report().unlockedBits == 80000);
    }
}

TEST_CASE("Strip: the synthetic recording's DQE channels come back as their PRN15 payloads, bit for bit")
{
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("dqe_synthetic.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{2, dqe::kSyncWord, 4096}, {3, dqe::kSyncWord, 1024}, {4, dqe::kSyncWord, 16384},
                        {5, dqe::kSyncWord, 4096}, {6, dqe::kSyncWord, 4096}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    std::atomic<bool> cancel{false};
    int lastProgress = -1;
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [&](int p) { lastProgress = p; }), error);
    CHECK(lastProgress == 100);
    REQUIRE(reports.size() == 5);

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
    for (std::size_t i = 1; i < 5; ++i)
    {
        const dqestrip::ChannelReport& r = reports[i];
        const auto& s = states[r.channelId];
        INFO("channel " << r.channelId);
        CHECK(r.headersCut == static_cast<std::uint64_t>(s.at("good") + s.at("corrupted") +
                                                         (s.contains("partial") ? s.at("partial") : 0)));
        CHECK(r.bySpacing == static_cast<std::uint64_t>(s.at("corrupted")));
        CHECK(r.unlockedBits == 0);
        CHECK(r.moves == 0);
        CHECK(r.format2 == (r.channelId == 6));
        CHECK(r.inverted == (r.channelId == 5));
    }

    const std::string file = readBytes(request.output);
    for (const int channel : {3, 4, 5, 6})
    {
        INFO("channel " << channel);
        ChannelPackets c = packetsOf(file, channel);
        REQUIRE(c.count > 0);
        CHECK(std::all_of(c.types.begin(), c.types.end(), [](std::uint8_t t) { return t == 0x09; }));
        dqegen::swapBytePairs(c.data);   // the recorder's order
        Prn15 prn;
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

    // The stripped file reads as plain PCM: channel 6 is Format 1, no channel is DQE, and the rates fell.
    Chapter10Reader reader;
    REQUIRE(reader.loadChannels(request.output));
    const std::string head = readBytes(recordingFile("dqe_synthetic.ch10")).substr(0, 20000);
    CHECK(contains(head, "PDTF-6:2;"));   // the original marks channel 6 as DQE packets
    CHECK_FALSE(contains(file.substr(0, 20000), "PDTF-6"));
    CHECK(contains(file.substr(0, 20000), "PDTF-5:1;"));
    for (std::size_t i = 0; i < reports.size(); ++i)
    {
        const double n = request.channels[i].payloadBits;
        INFO("channel " << reports[i].channelId);
        CHECK(reports[i].oldRate != 0);
        CHECK(reports[i].newRate == static_cast<std::uint32_t>(std::llround(reports[i].oldRate * n / (n + 48))));
    }

    // Channel 6's packets, DQE packets before, are PCM Format 1 now, each with the throughput mode's
    // channel-specific word.
    const auto le = [&](std::size_t at, int bytes) {
        std::uint32_t v = 0;
        for (int k = bytes - 1; k >= 0; --k)
        {
            v = (v << 8) | static_cast<std::uint8_t>(file[at + static_cast<std::size_t>(k)]);
        }
        return v;
    };
    int six = 0;
    for (std::size_t at = 0; at + 28 <= file.size(); at += le(at + 4, 4))
    {
        REQUIRE(le(at, 2) == 0xEB25);
        if (le(at + 2, 2) == 6)
        {
            ++six;
            CHECK(le(at + 15, 1) == dqestrip::kDataTypePcmFormat1);
            CHECK(le(at + 24, 4) == dqestrip::kFormat1ThroughputSpec);
        }
    }
    CHECK(six > 0);
}

TEST_CASE("Strip: a channel with no DQE header is copied as it was, its TMATS rate kept")
{
    // step_cal's PCM channel (26) has no DQE: stripping it finds nothing, so the file comes out as it went in.
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("step_cal, example.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{26, dqe::kSyncWord, 4096}};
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
    r.moves    = 2;
    r.inverted = true;
    r.oldRate  = 0;
    CHECK(dqestrip::reportLine(r) == "Channel 3: 12,345 headers cut (24 by spacing alone), 5,000 bits copied while "
                                     "unlocked, the spacing moved 2 times (headers found inverted, bytes swapped); "
                                     "the TMATS gives no bit rate to change.");
    dqestrip::ChannelReport f2;
    f2.channelId  = 6;
    f2.format2    = true;
    f2.headersCut = 242;
    f2.bySpacing  = 5;
    f2.oldRate    = 500000;
    f2.newRate    = 494208;
    CHECK(dqestrip::reportLine(f2) == "Channel 6 (DQE packets, written as PCM Format 1): 242 headers cut (5 by spacing "
                                      "alone); bit rate 500000 -> 494208.");
}

TEST_CASE("Strip: a channel of DQE packets gives its payload size from its first packet")
{
    CHECK(dqestrip::format2PayloadBits(recordingFile("dqe_synthetic.ch10"), 6) == 4096);
    CHECK(dqestrip::format2PayloadBits(recordingFile("dqe_synthetic.ch10"), 2) == 0);   // Format 1
    CHECK(dqestrip::format2PayloadBits(recordingFile("dqe_synthetic.ch10"), 99) == 0);
    CHECK_THROWS((void)dqestrip::format2PayloadBits(repoRoot() / "tests" / "data" / "no such recording.ch10", 6));

    // A packet header that does not parse ends the scan: the dialog's starting value only, so 0 rather than a refusal
    // (the strip says what is wrong). The fuzzer's first find, 2026-12-20.
    TempDir dir;
    std::ifstream in(recordingFile("dqe_synthetic.ch10"), std::ios::binary);
    std::vector<char> head(2168);   // the TMATS packet
    in.read(head.data(), static_cast<std::streamsize>(head.size()));
    for (const std::string junk : {std::string(24, 'x'), std::string(100, '\0')})
    {
        const fs::path file = dir.path() / "bad header.ch10";
        {
            std::ofstream out(file, std::ios::binary | std::ios::trunc);
            out.write(head.data(), static_cast<std::streamsize>(head.size()));
            out.write(junk.data(), static_cast<std::streamsize>(junk.size()));
        }
        CHECK(dqestrip::format2PayloadBits(file, 6) == 0);
    }
}

TEST_CASE("Strip: a canceled or failed strip leaves no file, and the recording is never its own output")
{
    TempDir dir;
    dqestrip::Request request;
    request.input  = recordingFile("dqe_synthetic.ch10");
    request.output = dir.path() / "stripped.ch10";
    request.channels = {{2, dqe::kSyncWord, 4096}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const auto quiet = [](int) {};

    std::atomic<bool> cancel{true};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(error.empty());
    CHECK_FALSE(fs::exists(request.output));

    cancel = false;
    request.channels = {{2, dqe::kSyncWord, 1000}};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(contains(error, "not one the standard allows"));
    CHECK_FALSE(fs::exists(request.output));

    const fs::path copy = dir.path() / "copy.ch10";
    fs::copy_file(request.input, copy);
    request.input  = copy;
    request.output = copy;
    request.channels = {{2, dqe::kSyncWord, 4096}};
    CHECK_FALSE(dqestrip::strip(request, reports, error, cancel, quiet));
    CHECK(contains(error, "cannot replace"));
    CHECK(fs::exists(copy));
}

TEST_CASE("Strip: the full PRN-AGC twin strips back to the recording it was made from, byte for byte"
          * doctest::skip(!fs::exists(repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10")))
{
    TempDir dir;
    dqestrip::Request request;
    request.input  = repoRoot() / "tests" / "data" / "prn_agc_testfile, dqe twin.ch10";
    request.output = dir.path() / "stripped.ch10";
    // Channels 11 to 14 are its DQE streams (channel 26, the receivers' AGC, was copied); each header cut where its
    // sync word was damaged on purpose is one cut by spacing: the twin's side file counts them.
    request.channels = {{11, dqe::kSyncWord, 4096}, {12, dqe::kSyncWord, 4096}, {13, dqe::kSyncWord, 4096},
                        {14, dqe::kSyncWord, 4096}};
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    std::atomic<bool> cancel{false};
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
    REQUIRE(reports.size() == 4);
    const std::uint64_t cut[]    = {693834, 1486794, 1486778, 4955942};
    const std::uint64_t missed[] = {3002, 27329, 39692, 100874};
    for (std::size_t i = 0; i < 4; ++i)
    {
        INFO("channel " << reports[i].channelId);
        CHECK(reports[i].headersCut == cut[i]);
        CHECK(reports[i].bySpacing == missed[i]);
        CHECK(reports[i].moves == 0);
        CHECK(reports[i].unlockedBits == 0);
        CHECK(reports[i].padBits == 0);
        const double n = 4096;
        CHECK(reports[i].newRate == static_cast<std::uint32_t>(std::llround(reports[i].oldRate * n / (n + 48))));
    }
    CHECK(reports[0].oldRate == 708203);
    CHECK(reports[0].newRate == 700000);

    const fs::path original = repoRoot() / "tests" / "data" / "prn_agc_testfile, full.ch10";
    REQUIRE(fs::file_size(request.output) == fs::file_size(original));
    std::ifstream a(request.output, std::ios::binary);
    std::ifstream b(original, std::ios::binary);
    std::vector<char> x(1 << 20);
    std::vector<char> y(1 << 20);
    std::uint64_t offset = 0;
    bool same = true;
    while (a && b && same)
    {
        a.read(x.data(), static_cast<std::streamsize>(x.size()));
        b.read(y.data(), static_cast<std::streamsize>(y.size()));
        same = a.gcount() == b.gcount() && std::equal(x.begin(), x.begin() + a.gcount(), y.begin());
        if (!same)
        {
            const auto at = std::mismatch(x.begin(), x.begin() + a.gcount(), y.begin()).first - x.begin();
            MESSAGE("first difference at byte " << offset + static_cast<std::uint64_t>(at));
        }
        offset += static_cast<std::uint64_t>(a.gcount());
    }
    CHECK(same);
}
