// dqegen: the DQE test-data generator (version 4.0, phase 1; docs/future_plans/v4-dqm-dqe.md).
//
// buildSynthetic(): a small recording, committed as tests/data/dqe_synthetic.ch10, whose every DQE block is known
// beforehand: a spread of DQM values, chosen headers corrupted or dropped, a stretch with no headers, a gap with no
// packets, payload sizes at the standard's limits and inverted polarity, every channel PCM Format 1 throughput. A side
// file lists every block, from which a check works out the expected values on its own. A native test builds both again
// and compares them byte for byte, so the generator cannot drift unnoticed.
//
// The lab recordings (tests/data/PRN-15, ... DQE.ch10, local) are the real data; they have one payload size, no
// damaged header and no gap, which is what this one adds.
//
// Compiled into the native tests as well as into dqegen.exe (tests/tools/dqegen/dqegen.vcxproj).

#ifndef DQEGEN_H
#define DQEGEN_H

#include <cstdint>
#include <span>
#include <string>
#include <vector>

#include "dqe.h"

namespace dqegen {

/// Bits appended most significant first, packed into bytes.
class BitBuffer
{
public:
    void pushBit(bool bit);
    /// The low @p count bits of @p value, the highest of them first.
    void pushBits(std::uint64_t value, unsigned count);
    void pushBytes(std::span<const std::uint8_t> bytes);
    [[nodiscard]] std::uint64_t size() const { return m_bits; }
    [[nodiscard]] const std::vector<std::uint8_t>& bytes() const { return m_bytes; }
    /// Every bit inverted, the padding of a last partial byte included.
    void invert();
    /// Drops the bits past @p bits.
    void truncate(std::uint64_t bits);

private:
    std::vector<std::uint8_t> m_bytes;
    std::uint64_t             m_bits = 0;
};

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

/// A recording and the side file that lists its blocks.
struct Recording
{
    std::vector<std::uint8_t> bytes;
    std::string               blocks;
};

/// The committed synthetic recording, made the same way every time (no clock, no randomness).
[[nodiscard]] Recording buildSynthetic();

/// A damaged header: the sync word with bits flipped (0xF5CB), so that no search for FAC4, inverted or not, finds it.
[[nodiscard]] dqe::Header damagedHeader();

} // namespace dqegen

#endif // DQEGEN_H
