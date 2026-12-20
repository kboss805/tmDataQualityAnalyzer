/**
 * @file dqe.cpp
 * @brief The DQE header's encoding and the DQM's conversion to and from a bit error probability (see dqe.h).
 */

#include "dqe.h"

#include <algorithm>
#include <cmath>
#include <cstddef>

namespace dqe {

namespace {

/// DQM counts per decade of the likelihood ratio: 65536 / 12.
constexpr double kCountsPerDecade = 65536.0 / 12.0;

} // namespace

double bepFromDqm(std::uint16_t dqm)
{
    const double lr = std::pow(10.0, -static_cast<double>(dqm) / kCountsPerDecade);
    return lr / (1.0 + lr);
}

std::uint16_t dqmFromBep(double bep)
{
    if (!(bep < 0.5))
    {
        return 0; // 0.5 or worse, or not a number
    }
    if (bep <= 0.0)
    {
        return kMaxDqm;
    }
    const double counts = std::floor(-std::log10(bep / (1.0 - bep)) * kCountsPerDecade);
    if (counts >= static_cast<double>(kMaxDqm))
    {
        return kMaxDqm;
    }
    return counts <= 0.0 ? std::uint16_t{0} : static_cast<std::uint16_t>(counts);
}

double axisFromBep(double bep)
{
    if (std::isnan(bep))
    {
        return bep; // a gap stays a gap
    }
    if (bep >= 0.5)
    {
        return 0.0; // 0.5 or worse
    }
    if (bep <= 0.0)
    {
        return 100.0;
    }
    const double percent = -std::log10(bep / (1.0 - bep)) / kAxisDecades * 100.0;
    return std::clamp(percent, 0.0, 100.0);
}

double bepFromAxis(double percent)
{
    if (std::isnan(percent))
    {
        return percent;
    }
    if (percent <= 0.0)
    {
        return 0.5; // at or below the bottom
    }
    const double lr = std::pow(10.0, -std::min(percent, 100.0) / 100.0 * kAxisDecades);
    return lr / (1.0 + lr);
}

bool isValidPayloadBits(std::uint32_t bits)
{
    return bits >= kMinPayloadBits && bits <= kMaxPayloadBits && bits % kPayloadStepBits == 0;
}

std::array<std::uint8_t, kHeaderBytes> encodeHeader(const Header& header)
{
    const std::uint16_t reserved = header.reserved & 0x0FFFu;
    const std::uint8_t  version  = header.version & 0x0Fu;
    return {static_cast<std::uint8_t>(header.sync >> 8),
            static_cast<std::uint8_t>(header.sync & 0xFFu),
            static_cast<std::uint8_t>(reserved >> 4),
            static_cast<std::uint8_t>(((reserved & 0x0Fu) << 4) | version),
            static_cast<std::uint8_t>(header.dqm >> 8),
            static_cast<std::uint8_t>(header.dqm & 0xFFu)};
}

Header decodeHeader(std::span<const std::uint8_t, kHeaderBytes> bytes)
{
    Header header;
    header.sync     = static_cast<std::uint16_t>((bytes[0] << 8) | bytes[1]);
    header.reserved = static_cast<std::uint16_t>((bytes[2] << 4) | (bytes[3] >> 4));
    header.version  = static_cast<std::uint8_t>(bytes[3] & 0x0Fu);
    header.dqm      = static_cast<std::uint16_t>((bytes[4] << 8) | bytes[5]);
    return header;
}

Format2Spec decodeFormat2Spec(std::uint32_t word)
{
    Format2Spec spec;
    spec.payloadBits = word & 0xFFFFu;
    spec.ldpcRate    = static_cast<std::uint8_t>((word >> 16) & 0x0Fu);
    spec.ldpcBlock   = static_cast<std::uint8_t>((word >> 20) & 0x0Fu);
    spec.stc         = ((word >> 24) & 1u) != 0;
    spec.align32     = ((word >> 25) & 1u) != 0;
    return spec;
}

Format2Frames unpackFormat2(const Format2Spec& spec, std::span<const std::uint8_t> data, std::vector<std::uint8_t>& out)
{
    Format2Frames result;
    if (!isValidPayloadBits(spec.payloadBits))
    {
        return result;
    }
    result.ok = true;
    const std::size_t pad = spec.align32 ? kFormat2PadBytes : 0;
    const std::size_t frame = (kHeaderBits + spec.payloadBits) / 8 + pad;
    result.wholeFrames = data.size() % frame == 0;
    if (pad == 0)
    {
        out.insert(out.end(), data.begin(), data.end());
        return result;
    }
    constexpr std::size_t kSyncBytes = kSyncBits / 8;
    out.reserve(out.size() + data.size());
    for (std::size_t at = 0; at < data.size(); at += frame)
    {
        const std::size_t end = std::min(data.size(), at + frame);
        const std::size_t padStart = at + kSyncBytes;
        const std::size_t padEnd = padStart + pad;
        out.insert(out.end(), data.begin() + static_cast<std::ptrdiff_t>(at),
                   data.begin() + static_cast<std::ptrdiff_t>(std::min(end, padStart)));
        if (padEnd < end)
        {
            out.insert(out.end(), data.begin() + static_cast<std::ptrdiff_t>(padEnd),
                       data.begin() + static_cast<std::ptrdiff_t>(end));
        }
    }
    return result;
}

} // namespace dqe
