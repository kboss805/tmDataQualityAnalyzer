// dqegen's building blocks: bits, byte order, the wrapper and the TMATS bit rate (see dqegen.h).

#include "dqegen.h"
#include "dqestrip.h"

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

bool scaleTmatsBitRate(std::string& tmats, int channelId, std::uint32_t payloadBits, std::uint32_t& oldRate,
                       std::uint32_t& newRate)
{
    // The strip's own scaling, the other way: the two must agree to the bit per second.
    return dqestrip::scaleTmatsBitRate(tmats, channelId, payloadBits + dqe::kHeaderBits, payloadBits, oldRate, newRate);
}

} // namespace dqegen
