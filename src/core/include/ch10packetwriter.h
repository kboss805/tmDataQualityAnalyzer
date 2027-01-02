/**
 * @file ch10packetwriter.h
 * @brief Writes Chapter 10 packets (the header with its checksum, the data, the filler and the data checksum) and reads
 *        them back whole.
 *
 * IRIG 106 Chapter 10 (section 10.6.1). A packet is a 24-byte header, the data, zero filler to a multiple of four
 * bytes, then the data checksum the header's flags name (none, 8, 16 or 32 bits, a sum of the data and filler in
 * little-endian units). Two users: the DQE test-data generator (tests/tools/dqegen), which wraps a recording's PCM in
 * DQE frames, and version 4.0's Strip DQM/DQE Header command, which takes them out again. Both copy every packet they
 * do not change byte for byte, so this writes only the packets they build. What both need to read a recording that way,
 * a packet at a time as it is in the file, is here too.
 *
 * Written here rather than through irig106's writer: the vendored library is not ours to change, and its writer
 * works on a file handle it owns. irig106's reader is what the tests read the written packets back with.
 */

#ifndef CH10PACKETWRITER_H
#define CH10PACKETWRITER_H

#include <cstddef>
#include <cstdint>
#include <istream>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <vector>

namespace ch10write {

/// The first two bytes of every packet.
inline constexpr std::uint16_t kPacketSync = 0xEB25;
/// A packet header's length; its checksum covers the first kHeaderChecksumBytes of it.
inline constexpr std::size_t kHeaderBytes = 24;
inline constexpr std::size_t kHeaderChecksumBytes = 22;
/// The flag of a secondary header, which this writer does not write.
inline constexpr std::uint8_t kFlagSecondaryHeader = 0x80;
/// The flags' two bits that name the data checksum: 0 none, 1 eight bits, 2 sixteen, 3 thirty-two.
inline constexpr std::uint8_t kChecksumTypeMask = 0x03;
/// The relative time counter's width: 48 bits, counted at 10 MHz.
inline constexpr std::uint64_t kMaxRelativeTime = (std::uint64_t{1} << 48) - 1;

/// The data types the strip and the generator know.
inline constexpr std::uint8_t kDataTypeTmats      = 0x01;
inline constexpr std::uint8_t kDataTypePcmFormat1 = 0x09;
/// The channel-specific word that starts a TMATS or a PCM packet's data.
inline constexpr std::size_t kChanSpecBytes = 4;

/// What a packet's header says besides its lengths and checksum, which buildPacket works out.
struct PacketHeader
{
    std::uint16_t channelId       = 0;
    std::uint8_t  dataTypeVersion = 0;
    std::uint8_t  sequence        = 0;
    std::uint8_t  flags           = 0;  ///< The data checksum's type in the low two bits; no secondary header.
    std::uint8_t  dataType        = 0;
    std::uint64_t relativeTime    = 0;  ///< The 48-bit relative time counter.

    friend bool operator==(const PacketHeader&, const PacketHeader&) = default;
};

/// The checksum of a header's first 22 bytes: their sum as little-endian 16-bit words.
[[nodiscard]] std::uint16_t headerChecksum(std::span<const std::uint8_t> header);

/// The data checksum of the given type (the flags' low two bits) over @p data, which is the data and its filler: a
/// sum of little-endian units of 1, 2 or 4 bytes, a short last unit padded with zeros. Type 0 is 0.
[[nodiscard]] std::uint32_t dataChecksum(std::uint8_t checksumType, std::span<const std::uint8_t> data);

/// A whole packet: @p header with lengths and a header checksum worked out, @p data, zero filler and the data
/// checksum its flags name. Throws std::invalid_argument for a secondary header, a relative time past 48 bits, or data
/// too long for a packet's 32-bit length.
[[nodiscard]] std::vector<std::uint8_t> buildPacket(const PacketHeader& header, std::span<const std::uint8_t> data);

/// The same, the data given in two parts: the channel-specific word, then what follows it.
[[nodiscard]] std::vector<std::uint8_t> buildPacket(const PacketHeader& header, std::span<const std::uint8_t> chanSpec,
                                                    std::span<const std::uint8_t> data);

/// buildPacket's packet added to the end of @p out.
void appendPacket(std::vector<std::uint8_t>& out, const PacketHeader& header, std::span<const std::uint8_t> data);

/// A header read back: what it says, and the lengths it gives.
struct ParsedHeader
{
    PacketHeader  header;
    std::uint32_t packetLength = 0;
    std::uint32_t dataLength   = 0;
};

/// The header at the start of @p bytes, or nothing when there are fewer than 24 bytes, the sync is not EB25, the
/// header checksum does not match, or the lengths contradict each other (a packet shorter than its header and data).
[[nodiscard]] std::optional<ParsedHeader> parseHeader(std::span<const std::uint8_t> bytes);

/// What readPacket throws where a header is due and what stands there is not one; @p at is where that is in the file.
struct NoPacketHeader : std::runtime_error
{
    NoPacketHeader(const std::string& what, std::uint64_t where) : std::runtime_error(what), at(where) {}
    std::uint64_t at;
};

/// What readPacket found.
enum class PacketRead
{
    End,    ///< The end of the file: no packet.
    Whole,
    Cut,    ///< The file ends inside the packet: the bytes there are, and @p parsed not to be used.
};

/// Reads the next packet, header and body, as it is in the file. Throws std::runtime_error on a header that does not
/// parse.
[[nodiscard]] PacketRead readPacket(std::istream& in, std::vector<std::uint8_t>& packet, ParsedHeader& parsed);

/// Reads the recording's first packet, which has to be TMATS, and gives its text (after the channel-specific word).
/// Throws std::runtime_error when it is not.
[[nodiscard]] std::string readTmats(std::istream& in, std::vector<std::uint8_t>& packet, ParsedHeader& parsed);

/// Swaps each pair of bytes. A PCM packet's bytes are in the recorder's order, 16-bit words little-endian, so this
/// turns them into the stream's order (the app's Swap Bytes setting, on by default) and back. An odd last byte stays.
void swapBytePairs(std::span<std::uint8_t> bytes);

} // namespace ch10write

#endif // CH10PACKETWRITER_H
