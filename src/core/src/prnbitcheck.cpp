/**
 * @file prnbitcheck.cpp
 * @brief Implementation of PrnBitCheck: a copy of a PRN sequence, lined up on the stream and compared bit for bit.
 */

#include "prnbitcheck.h"

#include <algorithm>
#include <bit>
#include <cstdlib>
#include <cstring>

namespace {

constexpr std::uint64_t kAllBits = ~std::uint64_t{0};

/// The mask of a word's top @p count bits (0 to 64).
constexpr std::uint64_t topBits(unsigned count)
{
    return count == 0 ? 0 : count >= 64 ? kAllBits : ~(kAllBits >> count);
}

/// The 64 bits of @p data from bit @p at on, most significant first. Reads the bytes those bits are in and no other.
std::uint64_t wordAt(const std::uint8_t* data, std::uint64_t at)
{
    const std::uint8_t* p = data + (at >> 3);
    std::uint64_t w;
    std::memcpy(&w, p, sizeof w);
    w = _byteswap_uint64(w);
    const unsigned shift = static_cast<unsigned>(at & 7);
    return shift == 0 ? w : (w << shift) | (std::uint64_t{p[8]} >> (8 - shift));
}

/// The @p count bits (1 to 63) of @p data from bit @p at on, as a word's top bits. The same care for the bytes.
std::uint64_t partWordAt(const std::uint8_t* data, std::uint64_t at, unsigned count)
{
    const std::uint64_t first = at >> 3;
    const std::uint64_t last  = (at + count - 1) >> 3;
    const unsigned shift = static_cast<unsigned>(at & 7);
    std::uint64_t w = 0;
    for (std::uint64_t k = 0; k < 8 && first + k <= last; ++k)
    {
        w |= std::uint64_t{data[first + k]} << (56 - 8 * k);
    }
    w <<= shift;
    if (last - first == 8)
    {
        w |= std::uint64_t{data[last]} >> (8 - shift);
    }
    return w & topBits(count);
}

} // namespace

PrnBitCheck::PrnBitCheck(PrnPattern pattern)
    : m_near(pattern == PrnPattern::Prn11 ? 9u : 14u), m_far(pattern == PrnPattern::Prn11 ? 11u : 15u),
      m_period((1u << m_far) - 1), m_copy((m_period + kLineUpBits) / 8 + 2, 0),
      m_phase_after(std::size_t{1} << m_far, 0)
{
    // The sequence from any place that is not all zeros (the one state it never passes through), written out a period
    // long and 64 bits more, so that 64 bits from any place in it are read without wrapping. `state` is the last
    // m_far bits written, the newest lowest: after each, where the next is.
    const std::uint32_t state_mask = (1u << m_far) - 1;
    std::uint32_t state = 1;
    for (std::uint32_t k = 0; k < m_period + kLineUpBits; ++k)
    {
        std::uint32_t bit = 0;
        if (k < m_far)
        {
            bit = (state >> (m_far - 1 - k)) & 1u;   // the first m_far bits are the starting state itself
        }
        else
        {
            bit   = ((state >> (m_near - 1)) ^ (state >> (m_far - 1))) & 1u;
            state = ((state << 1) | bit) & state_mask;
        }
        m_copy[k / 8] = static_cast<std::uint8_t>(m_copy[k / 8] | (bit << (7 - k % 8)));
        if (k >= m_far - 1)
        {
            m_phase_after[state] = (k + 1) % m_period;
        }
    }
}

std::uint64_t PrnBitCheck::copyAt(std::uint32_t phase) const
{
    return wordAt(m_copy.data(), phase);
}

void PrnBitCheck::feed(const std::uint8_t* data, std::uint64_t from, std::uint64_t to)
{
    std::uint64_t at = from;
    for (; at + 64 <= to; at += 64)
    {
        take(wordAt(data, at), 64);
    }
    if (at < to)
    {
        const unsigned left = static_cast<unsigned>(to - at);
        take(partWordAt(data, at, left), left);
    }
}

void PrnBitCheck::take(std::uint64_t w, unsigned count)
{
    while (count > 0)
    {
        const unsigned done = step(w, count);
        count -= done;
        if (count > 0)
        {
            w <<= done;   // done is below 64 whenever bits are left
        }
    }
}

unsigned PrnBitCheck::step(std::uint64_t w, unsigned count)
{
    // Which of the bits break the rule: each against the two before it, which are in this word or in the last. The
    // stream's first m_far bits have nothing before them to obey.
    const std::uint64_t near_bits = (m_last << (64 - m_near)) | (w >> m_near);
    const std::uint64_t far_bits  = (m_last << (64 - m_far)) | (w >> m_far);
    std::uint64_t breaks = (w ^ near_bits ^ far_bits) & topBits(count);
    if (m_seen < m_far)
    {
        breaks |= topBits(std::min(count, static_cast<unsigned>(m_far - m_seen)));
    }

    // The bits are judged as one only up to where something is decided: the bit that makes kLineUpBits in a row, and
    // a block's last bit. What is left of them comes back as the next step.
    unsigned n = count;
    bool lines_up = false;
    const unsigned leading = std::min(count, static_cast<unsigned>(std::countl_zero(breaks)));
    if (m_clean < kLineUpBits && m_clean + leading >= kLineUpBits)
    {
        n = kLineUpBits - m_clean;
        lines_up = true;
    }
    if (m_lined_up && kBlockBits - m_block_bits < n)
    {
        n = kBlockBits - m_block_bits;
        lines_up = false;
    }
    const std::uint64_t taken = topBits(n);
    breaks &= taken;

    if (m_lined_up)
    {
        const std::uint64_t differ = (w ^ copyAt(m_phase)) & taken;
        const unsigned errors = static_cast<unsigned>(std::popcount(differ));
        if (m_comparing)
        {
            m_window.errors   += errors;
            m_window.compared += n;
            m_recent = n == 64 ? differ : (m_recent << n) | (differ >> (64 - n));
        }
        else
        {
            m_window.notCompared += n;
            m_recent = n == 64 ? 0 : m_recent << n;
        }
        m_phase += n;
        m_phase -= m_phase >= m_period ? m_period : 0;

        // The copy is compared in a stretch that does not count, too: a block of it that reads better than chance is
        // how the stream comes back with the copy where it was.
        m_block_errors += errors;
        m_block_bits   += n;
        if (m_block_bits == kBlockBits)
        {
            m_comparing    = m_block_errors < kBlockWorst;
            m_block_bits   = 0;
            m_block_errors = 0;
        }
    }
    else
    {
        m_window.beforeLineUp += n;
    }

    m_last = n == 64 ? w : (m_last << n) | (w >> (64 - n));
    m_seen += n;
    m_clean = breaks == 0 ? std::min(kLineUpBits, m_clean + n)
                          : static_cast<unsigned>(std::countr_zero(breaks >> (64 - n)));
    if (lines_up)
    {
        lineUp();
    }
    return n;
}

void PrnBitCheck::lineUp()
{
    const std::uint32_t state = static_cast<std::uint32_t>(m_last) & ((1u << m_far) - 1);
    if (state == 0)
    {
        return;   // all zeros obey the rule, and are nowhere in the sequence
    }
    const std::uint32_t next = m_phase_after[state];
    if (m_comparing && next == m_phase)
    {
        return;   // the copy is where the stream says it is
    }
    // A slip, or a stretch not compared that ends here. The bits that say so were right: what they were counted as
    // wrong against the copy's old place is taken back (m_recent holds only the open window's).
    m_window.errors -= static_cast<std::uint64_t>(std::popcount(m_recent));
    m_recent        = 0;
    m_phase         = next;
    m_lined_up      = true;
    m_comparing     = true;
    m_block_bits    = 0;
    m_block_errors  = 0;
    ++m_line_ups;
}

PrnBitCheck::Counts PrnBitCheck::takeWindow()
{
    const Counts window = m_window;
    m_closed.errors       += window.errors;
    m_closed.compared     += window.compared;
    m_closed.notCompared  += window.notCompared;
    m_closed.beforeLineUp += window.beforeLineUp;
    m_window = Counts{};
    m_recent = 0;   // an error of a window that is closed stays counted
    return window;
}

PrnBitCheck::Counts PrnBitCheck::totals() const
{
    Counts all = m_closed;
    all.errors       += m_window.errors;
    all.compared     += m_window.compared;
    all.notCompared  += m_window.notCompared;
    all.beforeLineUp += m_window.beforeLineUp;
    return all;
}
