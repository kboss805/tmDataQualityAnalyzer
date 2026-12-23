// dqegen's building blocks: bits and the damaged header (see dqegen.h).

#include "dqegen.h"

namespace dqegen {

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

} // namespace dqegen
