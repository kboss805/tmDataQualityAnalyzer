/**
 * @file ch10packetwriter.cpp
 * @brief Chapter 10 packets written byte for byte (see ch10packetwriter.h).
 */

#include "ch10packetwriter.h"

#include <algorithm>
#include <format>
#include <limits>
#include <stdexcept>
#include <utility>

#include "constants.h"

namespace ch10write {

namespace {

void putLe(std::uint8_t* at, std::uint64_t value, std::size_t bytes)
{
    for (std::size_t i = 0; i < bytes; ++i)
    {
        at[i] = static_cast<std::uint8_t>((value >> (8 * i)) & 0xFFu);
    }
}

std::uint64_t getLe(const std::uint8_t* at, std::size_t bytes)
{
    std::uint64_t value = 0;
    for (std::size_t i = 0; i < bytes; ++i)
    {
        value |= std::uint64_t{at[i]} << (8 * i);
    }
    return value;
}

/// The data checksum's width in bytes for a checksum type.
std::size_t checksumBytes(std::uint8_t checksumType)
{
    switch (checksumType & kChecksumTypeMask)
    {
    case 1:
        return 1;
    case 2:
        return 2;
    case 3:
        return 4;
    default:
        return 0;
    }
}

} // namespace

std::uint16_t headerChecksum(std::span<const std::uint8_t> header)
{
    // The first 22 bytes, as eleven words; bytes a short span lacks count as zero.
    std::uint32_t sum = 0;
    for (std::size_t i = 0; i < kHeaderChecksumBytes; i += 2)
    {
        const std::uint32_t lo = i < header.size() ? header[i] : 0u;
        const std::uint32_t hi = i + 1 < header.size() ? header[i + 1] : 0u;
        sum += lo | (hi << 8);
    }
    return static_cast<std::uint16_t>(sum & 0xFFFFu);
}

std::uint32_t dataChecksum(std::uint8_t checksumType, std::span<const std::uint8_t> data)
{
    const std::size_t unit = checksumBytes(checksumType);
    if (unit == 0)
    {
        return 0;
    }
    std::uint64_t sum = 0;
    for (std::size_t i = 0; i < data.size(); i += unit)
    {
        const std::size_t take = std::min(unit, data.size() - i);
        sum += getLe(data.data() + i, take);
    }
    const std::uint64_t mask = unit == 4 ? 0xFFFFFFFFull : ((std::uint64_t{1} << (8 * unit)) - 1);
    return static_cast<std::uint32_t>(sum & mask);
}

void appendPacket(std::vector<std::uint8_t>& out, const PacketHeader& header, std::span<const std::uint8_t> data)
{
    if ((header.flags & kFlagSecondaryHeader) != 0)
    {
        throw std::invalid_argument("ch10write: a secondary header is not written");
    }
    if (header.relativeTime > kMaxRelativeTime)
    {
        throw std::invalid_argument("ch10write: the relative time is wider than 48 bits");
    }
    const std::size_t trailer = checksumBytes(header.flags);
    // Data, then zero filler so that the packet with its checksum is a multiple of four bytes, then the checksum.
    const std::size_t padded = (data.size() + trailer + 3) / 4 * 4 - trailer;
    const std::size_t packet = kHeaderBytes + padded + trailer;
    if (packet > std::numeric_limits<std::uint32_t>::max())
    {
        throw std::invalid_argument("ch10write: the data is too long for a packet");
    }

    const std::size_t start = out.size();
    out.resize(start + packet, 0);
    std::uint8_t* p = out.data() + start;
    putLe(p + 0, kPacketSync, 2);
    putLe(p + 2, header.channelId, 2);
    putLe(p + 4, packet, 4);
    putLe(p + 8, data.size(), 4);
    p[12] = header.dataTypeVersion;
    p[13] = header.sequence;
    p[14] = header.flags;
    p[15] = header.dataType;
    putLe(p + 16, header.relativeTime, 6);
    putLe(p + 22, headerChecksum(std::span<const std::uint8_t>(p, kHeaderChecksumBytes)), 2);

    std::uint8_t* body = p + kHeaderBytes;
    if (!data.empty())
    {
        std::copy(data.begin(), data.end(), body);
    }
    if (trailer > 0)
    {
        const std::uint32_t checksum = dataChecksum(header.flags, std::span<const std::uint8_t>(body, padded));
        putLe(body + padded, checksum, trailer);
    }
}

std::vector<std::uint8_t> buildPacket(const PacketHeader& header, std::span<const std::uint8_t> data)
{
    std::vector<std::uint8_t> out;
    appendPacket(out, header, data);
    return out;
}

std::vector<std::uint8_t> buildPacket(const PacketHeader& header, std::span<const std::uint8_t> chanSpec,
                                      std::span<const std::uint8_t> data)
{
    std::vector<std::uint8_t> body(chanSpec.begin(), chanSpec.end());
    body.insert(body.end(), data.begin(), data.end());
    return buildPacket(header, body);
}

std::optional<ParsedHeader> parseHeader(std::span<const std::uint8_t> bytes)
{
    if (bytes.size() < kHeaderBytes)
    {
        return std::nullopt;
    }
    const std::uint8_t* p = bytes.data();
    if (getLe(p, 2) != kPacketSync ||
        getLe(p + 22, 2) != headerChecksum(bytes.first(kHeaderChecksumBytes)))
    {
        return std::nullopt;
    }
    ParsedHeader parsed;
    parsed.header.channelId       = static_cast<std::uint16_t>(getLe(p + 2, 2));
    parsed.packetLength           = static_cast<std::uint32_t>(getLe(p + 4, 4));
    parsed.dataLength             = static_cast<std::uint32_t>(getLe(p + 8, 4));
    parsed.header.dataTypeVersion = p[12];
    parsed.header.sequence        = p[13];
    parsed.header.flags           = p[14];
    parsed.header.dataType        = p[15];
    parsed.header.relativeTime    = getLe(p + 16, 6);
    if (parsed.packetLength < kHeaderBytes ||
        parsed.dataLength > parsed.packetLength - kHeaderBytes)
    {
        return std::nullopt;
    }
    return parsed;
}

PacketRead readPacket(std::istream& in, std::vector<std::uint8_t>& packet, ParsedHeader& parsed)
{
    packet.resize(kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data()), static_cast<std::streamsize>(kHeaderBytes));
    const auto got = static_cast<std::size_t>(in.gcount());
    if (got < kHeaderBytes)
    {
        packet.resize(got);
        return got == 0 ? PacketRead::End : PacketRead::Cut;
    }
    const auto header = parseHeader(packet);
    if (!header)
    {
        const std::streamoff at = static_cast<std::streamoff>(in.tellg()) - static_cast<std::streamoff>(got);
        throw NoPacketHeader(at == 0 ? "this is not a Chapter 10 recording"
                                     : std::format("the recording is damaged at byte {}: no packet begins there, "
                                                   "where one should", at),
                             static_cast<std::uint64_t>(at));
    }
    parsed = *header;
    // The analysis's cap (ch10setup::readPacketData): a damaged length is not an allocation of up to 4 GB.
    if (parsed.packetLength > static_cast<std::uint32_t>(PCMConstants::kMaxPacketBufferSize))
    {
        throw std::runtime_error("a packet says it is longer than 100 MB: the recording is damaged");
    }
    packet.resize(parsed.packetLength);
    const auto body = static_cast<std::streamsize>(parsed.packetLength - kHeaderBytes);
    in.read(reinterpret_cast<char*>(packet.data() + kHeaderBytes), body);
    if (in.gcount() != body)
    {
        packet.resize(kHeaderBytes + static_cast<std::size_t>(in.gcount()));
        return PacketRead::Cut;
    }
    return PacketRead::Whole;
}

std::string readTmats(std::istream& in, std::vector<std::uint8_t>& packet, ParsedHeader& parsed)
{
    if (readPacket(in, packet, parsed) != PacketRead::Whole || parsed.header.dataType != kDataTypeTmats ||
        parsed.dataLength < kChanSpecBytes)
    {
        throw std::runtime_error("the recording does not start with TMATS");
    }
    const auto text = packet.begin() + static_cast<std::ptrdiff_t>(kHeaderBytes + kChanSpecBytes);
    return {text, text + static_cast<std::ptrdiff_t>(parsed.dataLength - kChanSpecBytes)};
}

void swapBytePairs(std::span<std::uint8_t> bytes)
{
    for (std::size_t i = 0; i + 1 < bytes.size(); i += 2)
    {
        std::swap(bytes[i], bytes[i + 1]);
    }
}

} // namespace ch10write
