// dqegen's building blocks: bits, byte order, the wrapper and the TMATS bit rate (see dqegen.h).

#include "dqegen.h"

#include <cmath>
#include <cstdlib>
#include <map>
#include <utility>

namespace dqegen {

void swapBytePairs(std::span<std::uint8_t> bytes)
{
    for (std::size_t i = 0; i + 1 < bytes.size(); i += 2)
    {
        std::swap(bytes[i], bytes[i + 1]);
    }
}

void BitBuffer::pushBit(bool bit)
{
    if (m_bits % 8 == 0)
    {
        m_bytes.push_back(0);
    }
    if (bit)
    {
        m_bytes.back() = static_cast<std::uint8_t>(m_bytes.back() | (0x80u >> (m_bits % 8)));
    }
    ++m_bits;
}

void BitBuffer::pushBits(std::uint64_t value, unsigned count)
{
    for (unsigned i = count; i > 0; --i)
    {
        pushBit(((value >> (i - 1)) & 1u) != 0);
    }
}

void BitBuffer::pushBytes(std::span<const std::uint8_t> bytes)
{
    if (m_bits % 8 == 0)
    {
        m_bytes.insert(m_bytes.end(), bytes.begin(), bytes.end());
        m_bits += 8 * static_cast<std::uint64_t>(bytes.size());
        return;
    }
    for (const std::uint8_t b : bytes)
    {
        pushBits(b, 8);
    }
}

void BitBuffer::invert()
{
    for (std::uint8_t& b : m_bytes)
    {
        b = static_cast<std::uint8_t>(~b);
    }
}

void BitBuffer::truncate(std::uint64_t bits)
{
    if (bits >= m_bits)
    {
        return;
    }
    m_bits = bits;
    m_bytes.resize(static_cast<std::size_t>((bits + 7) / 8));
    if (bits % 8 != 0)
    {
        m_bytes.back() = static_cast<std::uint8_t>(m_bytes.back() & (0xFF00u >> (bits % 8)));
    }
}

dqe::Header damagedHeader()
{
    dqe::Header header;
    header.sync = static_cast<std::uint16_t>(dqe::kSyncWord ^ 0x0F0Fu);
    header.dqm  = 0;
    return header;
}

Wrapper::Wrapper(std::uint32_t payloadBits) : m_payloadBytes(payloadBits / 8) {}

std::vector<std::uint8_t> Wrapper::wrap(std::span<const std::uint8_t> stream,
                                        const std::function<dqe::Header(std::uint64_t)>& headerFor)
{
    std::vector<std::uint8_t> out;
    out.reserve(stream.size() + (stream.size() / m_payloadBytes + 1) * dqe::kHeaderBytes);
    for (std::size_t i = 0; i < stream.size(); ++i)
    {
        if ((m_bytesSeen + i) % m_payloadBytes == 0)
        {
            const auto header = dqe::encodeHeader(headerFor(m_blocks));
            out.insert(out.end(), header.begin(), header.end());
            ++m_blocks;
        }
        out.push_back(stream[i]);
    }
    m_bytesSeen += stream.size();
    return out;
}

namespace {

/// The TMATS attributes as "code" -> value, in the order they come; codes are unique in a well-formed TMATS.
std::map<std::string, std::pair<std::size_t, std::size_t>> attributeSpans(const std::string& tmats)
{
    // code -> (offset of the value, its length)
    std::map<std::string, std::pair<std::size_t, std::size_t>> spans;
    std::size_t at = 0;
    while (at < tmats.size())
    {
        const std::size_t end = tmats.find(';', at);
        if (end == std::string::npos)
        {
            break;
        }
        const std::size_t colon = tmats.find(':', at);
        if (colon != std::string::npos && colon < end)
        {
            std::size_t start = at;
            while (start < colon && (tmats[start] == '\r' || tmats[start] == '\n' || tmats[start] == ' '))
            {
                ++start;
            }
            spans[tmats.substr(start, colon - start)] = {colon + 1, end - colon - 1};
        }
        at = end + 1;
    }
    return spans;
}

} // namespace

bool scaleTmatsBitRate(std::string& tmats, int channelId, std::uint32_t payloadBits, std::uint32_t& oldRate,
                       std::uint32_t& newRate)
{
    const auto spans = attributeSpans(tmats);
    const auto value = [&](const std::string& code) -> std::string {
        const auto it = spans.find(code);
        return it == spans.end() ? std::string() : tmats.substr(it->second.first, it->second.second);
    };

    // The data source whose track number is the channel (R-x\TK1-n), then its data link name (R-x\CDLN-n), then the
    // P record of that name (P-y\DLN) and its bit rate (P-y\D2).
    std::string link;
    for (const auto& [code, span] : spans)
    {
        if (code.starts_with("R-") && code.find("\\TK1-") != std::string::npos &&
            tmats.substr(span.first, span.second) == std::to_string(channelId))
        {
            const std::size_t slash = code.find('\\');
            const std::string record = code.substr(0, slash);
            const std::string index = code.substr(code.find("\\TK1-") + 5);
            link = value(record + "\\CDLN-" + index);
            break;
        }
    }
    if (link.empty())
    {
        return false;
    }
    std::string rateCode;
    for (const auto& [code, span] : spans)
    {
        if (code.starts_with("P-") && code.ends_with("\\DLN") && tmats.substr(span.first, span.second) == link)
        {
            rateCode = code.substr(0, code.size() - 4) + "\\D2";
            break;
        }
    }
    const auto rate = spans.find(rateCode);
    if (rateCode.empty() || rate == spans.end())
    {
        return false;
    }
    const std::string text = tmats.substr(rate->second.first, rate->second.second);
    char* end = nullptr;
    const unsigned long parsed = std::strtoul(text.c_str(), &end, 10);
    if (end == text.c_str() || parsed == 0)
    {
        return false;
    }
    oldRate = static_cast<std::uint32_t>(parsed);
    newRate = static_cast<std::uint32_t>(std::llround(static_cast<double>(oldRate) *
                                                      (payloadBits + dqe::kHeaderBits) / payloadBits));
    tmats.replace(rate->second.first, rate->second.second, std::to_string(newRate));
    return true;
}

} // namespace dqegen
