// PRN11 and PRN15 written from their rule alone, and PrnBitCheck's rules one bit at a time: what the checker is held
// to by its native tests (test_prnbitcheck.cpp) and by the fuzzer's prncheck target (tests\fuzz\fuzz_targets.cpp).
// Slow and plain on purpose, and none of the checker's own code.

#ifndef PRN_REFERENCE_H
#define PRN_REFERENCE_H

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <vector>

#include "prnbitcheck.h"
#include "streammode.h"

namespace prn_reference {

using Bits = std::vector<std::uint8_t>;   ///< One bit an element, 0 or 1.

struct Sequence
{
    unsigned      near = 0;
    unsigned      far  = 0;
    std::uint32_t period = 0;
    Bits          bits;                      ///< One period, from a start of all ones.
    std::vector<std::int32_t> placeAfter;    ///< By `far` bits in a row (the oldest highest): the next bit's place.
};

inline Sequence sequenceOf(PrnPattern pattern)
{
    Sequence s;
    s.near   = pattern == PrnPattern::Prn11 ? 9 : 14;
    s.far    = pattern == PrnPattern::Prn11 ? 11 : 15;
    s.period = (1u << s.far) - 1;
    s.bits.assign(s.period, 1);
    for (std::uint32_t k = s.far; k < s.period; ++k)
    {
        s.bits[k] = s.bits[k - s.near] ^ s.bits[k - s.far];
    }
    s.placeAfter.assign(std::size_t{1} << s.far, -1);
    for (std::uint32_t k = 0; k < s.period; ++k)
    {
        std::uint32_t state = 0;
        for (unsigned j = 0; j < s.far; ++j)
        {
            state = (state << 1) | s.bits[(k + j) % s.period];
        }
        s.placeAfter[state] = static_cast<std::int32_t>((k + s.far) % s.period);
    }
    return s;
}

/// The checker's rules, one bit at a time.
class Reference
{
public:
    explicit Reference(const Sequence& s) : m_s(s) {}

    void bit(std::uint8_t b)
    {
        const std::size_t n = m_seen.size();
        const bool obeys = n >= m_s.far && b == (m_seen[n - m_s.near] ^ m_seen[n - m_s.far]);
        if (m_linedUp)
        {
            const bool differs = b != m_s.bits[m_place];
            m_blockErrors += differs ? 1u : 0u;
            ++m_blockBits;
            if (m_comparing)
            {
                m_window.errors += differs ? 1u : 0u;
                ++m_window.compared;
            }
            else
            {
                ++m_window.notCompared;
            }
            m_counted.push_back(m_comparing && differs);
            m_place = (m_place + 1) % m_s.period;
            if (m_blockBits == 1024)
            {
                m_comparing   = m_blockErrors * 8 < 1024 * 3;
                m_blockBits   = 0;
                m_blockErrors = 0;
            }
        }
        else
        {
            ++m_window.beforeLineUp;
            m_counted.push_back(false);
        }
        m_seen.push_back(b);
        m_clean = obeys ? m_clean + 1 : 0;
        if (m_clean == 64)
        {
            lineUp();
        }
    }

    PrnBitCheck::Counts take()
    {
        const PrnBitCheck::Counts window = m_window;
        m_total.errors += window.errors;
        m_total.compared += window.compared;
        m_total.notCompared += window.notCompared;
        m_total.beforeLineUp += window.beforeLineUp;
        m_window = PrnBitCheck::Counts{};
        m_windowStart = m_seen.size();
        return window;
    }

    [[nodiscard]] std::uint64_t lineUps() const { return m_lineUps; }

private:
    void lineUp()
    {
        std::uint32_t state = 0;
        for (std::size_t k = m_seen.size() - m_s.far; k < m_seen.size(); ++k)
        {
            state = (state << 1) | m_seen[k];
        }
        if (state == 0)
        {
            return;
        }
        const auto place = static_cast<std::uint32_t>(m_s.placeAfter[state]);
        if (m_comparing && place == m_place)
        {
            return;
        }
        // The last 64 bits were right: those of them in the open window that were counted wrong no longer are.
        for (std::size_t k = std::max(m_windowStart, m_seen.size() - 64); k < m_seen.size(); ++k)
        {
            m_window.errors -= m_counted[k] ? 1u : 0u;
            m_counted[k] = false;
        }
        m_place       = place;
        m_linedUp     = true;
        m_comparing   = true;
        m_blockBits   = 0;
        m_blockErrors = 0;
        ++m_lineUps;
    }

    const Sequence&   m_s;
    Bits              m_seen;
    std::vector<bool> m_counted;       ///< By bit: counted as an error.
    std::size_t       m_windowStart = 0;
    std::uint32_t     m_place = 0;
    bool              m_linedUp = false, m_comparing = false;
    unsigned          m_clean = 0, m_blockBits = 0, m_blockErrors = 0;
    PrnBitCheck::Counts m_window, m_total;
    std::uint64_t     m_lineUps = 0;
};

} // namespace prn_reference

#endif // PRN_REFERENCE_H
