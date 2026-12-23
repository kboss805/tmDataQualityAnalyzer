/**
 * @file dqe.cpp
 * @brief The DQE header's encoding and the DQM's conversion to and from a bit error probability (see dqe.h).
 */

#include "dqe.h"

#include <algorithm>
#include <charconv>
#include <cmath>
#include <cstddef>
#include <format>
#include <system_error>

namespace dqe {

namespace {

/// DQM counts per decade of the likelihood ratio: 65536 / 12.
constexpr double kCountsPerDecade = 65536.0 / 12.0;

/// Exactly four hex digits as a sync word, or false.
bool parseSyncWord(const std::string& hex, std::uint16_t& out)
{
    const char* const end = hex.data() + hex.size();
    const auto [stopped, ec] = std::from_chars(hex.data(), end, out, 16);
    return hex.size() == kSyncBits / 4 && ec == std::errc() && stopped == end;
}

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

std::string payloadBitsError(std::int64_t bits)
{
    if (bits >= 0 && bits <= kMaxPayloadBits && isValidPayloadBits(static_cast<std::uint32_t>(bits)))
    {
        return {};
    }
    return std::format("the DQE payload size must be {} to {} bits in steps of {}, not {}.", kMinPayloadBits,
                       kMaxPayloadBits, kPayloadStepBits, bits);
}

bool resolveSettings(const std::string& syncWordHex, int payloadBits, Settings& out, std::string& error)
{
    Settings settings;
    if (!syncWordHex.empty() && !parseSyncWord(syncWordHex, settings.syncWord))
    {
        error = "the DQE sync word must be four hex digits (16 bits), not '" + syncWordHex + "'.";
        return false;
    }
    if (payloadBits != 0)
    {
        error = payloadBitsError(payloadBits);
        if (!error.empty())
        {
            return false;
        }
        settings.payloadBits = static_cast<std::uint32_t>(payloadBits);
    }
    out = settings;
    return true;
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

} // namespace dqe
