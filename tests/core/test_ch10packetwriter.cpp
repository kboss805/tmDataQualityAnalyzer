// ch10packetwriter: Chapter 10 packets written byte for byte, held to irig106's own checksums and to a real recording.
//
// The DQE test-data generator writes its packets with it, and version 4.0's Strip DQM/DQE Header command will. The
// strongest check is the last case: every packet of a committed recording, parsed and built again, comes out the
// same bytes the recorder wrote.

#include <cstdint>
#include <cstring>
#include <fstream>
#include <stdexcept>
#include <vector>

#include "ch10packetwriter.h"
#include "doctest.h"
#include "irig106ch10.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

ch10write::PacketHeader sampleHeader(std::uint8_t flags)
{
    ch10write::PacketHeader h;
    h.channelId       = 0x1234;
    h.dataTypeVersion = 0x0B;
    h.sequence        = 0xFE;
    h.flags           = flags;
    h.dataType        = 0x09;
    h.relativeTime    = 0x0000'A1B2'C3D4'E5F6ull;
    return h;
}

} // namespace

TEST_CASE("ch10packetwriter: lengths, filler and both checksums are what irig106 computes")
{
    for (std::uint8_t type = 0; type <= 3; ++type)
    {
        for (std::size_t size = 0; size <= 9; ++size)
        {
            CAPTURE(type);
            CAPTURE(size);
            std::vector<std::uint8_t> data(size);
            for (std::size_t i = 0; i < size; ++i)
            {
                data[i] = static_cast<std::uint8_t>(0xF0 + i);
            }
            const auto packet = ch10write::buildPacket(sampleHeader(type), data);

            Irig106::SuI106Ch10Header h{};
            std::memcpy(&h, packet.data(), ch10write::kHeaderBytes);
            CHECK(h.uSync == 0xEB25);
            CHECK(h.uChID == 0x1234);
            CHECK(h.ulPacketLen == packet.size());
            CHECK(h.ulPacketLen % 4 == 0);
            CHECK(h.ulDataLen == size);
            CHECK(h.ubySeqNum == 0xFE);
            CHECK(h.uChecksum == Irig106::uCalcHeaderChecksum(&h));
            // irig106's size for data and checksum with filler to four bytes is the packet's body.
            CHECK(h.ulPacketLen - ch10write::kHeaderBytes == Irig106::uCalcDataBuffReqSize(
                                                                 static_cast<std::uint32_t>(size), type));

            const std::size_t trailer = type == 0 ? 0 : type == 1 ? 1 : type == 2 ? 2 : 4;
            const std::size_t padded  = packet.size() - ch10write::kHeaderBytes - trailer;
            for (std::size_t i = size; i < padded; ++i)
            {
                CHECK(packet[ch10write::kHeaderBytes + i] == 0);  // zero filler
            }
            if (trailer > 0)
            {
                std::uint32_t stored = 0;
                std::memcpy(&stored, packet.data() + ch10write::kHeaderBytes + padded, trailer);
                CHECK(stored == Irig106::uCalcDataChecksum(type, packet.data() + ch10write::kHeaderBytes,
                                                           static_cast<std::uint32_t>(padded), 0));
            }
        }
    }
}

TEST_CASE("ch10packetwriter: a header reads back as it was written")
{
    const std::vector<std::uint8_t> data{1, 2, 3, 4, 5};
    const auto packet = ch10write::buildPacket(sampleHeader(3), data);
    const auto parsed = ch10write::parseHeader(packet);
    REQUIRE(parsed);
    CHECK(parsed->header == sampleHeader(3));
    CHECK(parsed->packetLength == packet.size());
    CHECK(parsed->dataLength == data.size());
}

TEST_CASE("ch10packetwriter: a header that is not one is refused")
{
    const auto packet = ch10write::buildPacket(sampleHeader(0), std::vector<std::uint8_t>{9, 9});

    CHECK_FALSE(ch10write::parseHeader(std::span<const std::uint8_t>(packet).first(23)));  // too short

    auto badSync = packet;
    badSync[0] = 0x26;
    CHECK_FALSE(ch10write::parseHeader(badSync));

    auto badChecksum = packet;
    badChecksum[13] ^= 0x01;  // the sequence number, under the checksum
    CHECK_FALSE(ch10write::parseHeader(badChecksum));

    // A data length past the packet: rewritten with a matching checksum, so only the lengths are wrong.
    auto badLengths = packet;
    badLengths[8] = 0xFF;
    const std::uint16_t sum = ch10write::headerChecksum(badLengths);
    badLengths[22] = static_cast<std::uint8_t>(sum & 0xFF);
    badLengths[23] = static_cast<std::uint8_t>(sum >> 8);
    CHECK_FALSE(ch10write::parseHeader(badLengths));
}

TEST_CASE("ch10packetwriter: what it does not write is refused")
{
    const std::vector<std::uint8_t> data{1};
    auto secondary = sampleHeader(0);
    secondary.flags = ch10write::kFlagSecondaryHeader;
    CHECK_THROWS_AS((void)ch10write::buildPacket(secondary, data), std::invalid_argument);

    auto late = sampleHeader(0);
    late.relativeTime = ch10write::kMaxRelativeTime + 1;
    CHECK_THROWS_AS((void)ch10write::buildPacket(late, data), std::invalid_argument);
    late.relativeTime = ch10write::kMaxRelativeTime;
    CHECK_NOTHROW((void)ch10write::buildPacket(late, data));
}

TEST_CASE("ch10packetwriter: every packet of a real recording is built again byte for byte")
{
    // A recorder's own TMATS, time and PCM packets, with their checksum types (none, 16 and 32 bits): parsed, then
    // built from what the header says and the data, they must be the very bytes the recorder wrote.
    std::ifstream in(recordingFile("step_cal, example.ch10"), std::ios::binary);
    REQUIRE(in);
    std::vector<std::uint8_t> packet(ch10write::kHeaderBytes);
    int packets = 0;
    int differing = 0;
    while (in.read(reinterpret_cast<char*>(packet.data()), ch10write::kHeaderBytes))
    {
        const auto parsed = ch10write::parseHeader(std::span<const std::uint8_t>(packet).first(24));
        REQUIRE_MESSAGE(parsed, "packet " << packets << " does not parse");
        packet.resize(parsed->packetLength);
        REQUIRE(in.read(reinterpret_cast<char*>(packet.data() + ch10write::kHeaderBytes),
                        static_cast<std::streamsize>(parsed->packetLength - ch10write::kHeaderBytes)));
        const auto rebuilt = ch10write::buildPacket(
            parsed->header,
            std::span<const std::uint8_t>(packet.data() + ch10write::kHeaderBytes, parsed->dataLength));
        if (rebuilt != packet)
        {
            ++differing;
        }
        ++packets;
        packet.resize(ch10write::kHeaderBytes);
    }
    CHECK(packets > 1000);
    CHECK(differing == 0);
}
