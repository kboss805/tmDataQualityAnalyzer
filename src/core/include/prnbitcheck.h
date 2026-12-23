/**
 * @file prnbitcheck.h
 * @brief Counts the bit errors in a stream that carries PRN11 or PRN15 (StreamMode::BitErrorRate, version 4.0).
 *
 * Each bit of the sequence is the sum of two earlier ones (PRN15: the 14th and 15th back; PRN11: the 9th and 11th),
 * so a stretch of the stream that obeys the rule names its own place in the sequence. The checker keeps a copy of the
 * sequence, lines it up where 64 received bits in a row obey the rule, and from there compares the stream with it bit
 * for bit. Checking each bit against its own two earlier bits instead, with no copy, reads 33% low on a link whose
 * errors come in adjacent pairs (docs/future_plans/v4-prn-bit-errors.md), so that is only how the copy is lined up.
 *
 * What a bit counts as:
 *  - **before the first line-up:** nothing. A recording starts wherever it starts, and its first window is not bad
 *    for it.
 *  - **compared:** an error when it differs from the copy.
 *  - **not compared:** half an error. The copy stays where it is through any number of errors, so "cannot be
 *    compared" has a rule: a block of kBlockBits bits with kBlockWorst or more of them different (three in eight,
 *    where chance gives four and a fade to one bit in twenty gives 51) is no better than chance, and the bits after it
 *    are not compared until a block reads better than that or the stream lines up again. A stream that turns inverted
 *    mid-recording differs in every bit, and reads half wrong, not all wrong.
 *
 * A line-up at a place the copy does not expect is a bit slip (bits lost or added on the way). The 64 bits that made it
 * were right, and were compared with the wrong place: the errors they were counted as are taken back, as far as they
 * are in the window still open.
 *
 * Inverted data never obeys the rule, and all zeros obey it and are nowhere in the sequence: neither lines up.
 *
 * The counts depend only on the bits and on where the windows are cut, never on how the bits are handed over.
 */

#ifndef PRNBITCHECK_H
#define PRNBITCHECK_H

#include <cstdint>
#include <vector>

#include "streammode.h"

class PrnBitCheck
{
public:
    /// How many bits in a row must obey the rule for the copy to be lined up on them.
    static constexpr unsigned kLineUpBits = 64;
    /// The bits of a block, and how many of them different make it no better than chance (three in eight).
    static constexpr unsigned kBlockBits  = 1024;
    static constexpr unsigned kBlockWorst = kBlockBits * 3 / 8;

    /// What a stretch of the stream came to.
    struct Counts
    {
        std::uint64_t errors       = 0;   ///< Compared bits that differ from the copy.
        std::uint64_t compared     = 0;
        std::uint64_t notCompared  = 0;   ///< Bits of a stretch no better than chance: half an error each.
        std::uint64_t beforeLineUp = 0;   ///< Bits before the first line-up: nothing.

        /// The bits that count: all but those before the first line-up.
        [[nodiscard]] std::uint64_t counted() const { return compared + notCompared; }
        /// The bit errors, a bit not compared as half of one.
        [[nodiscard]] double bitErrors() const
        {
            return static_cast<double>(errors) + 0.5 * static_cast<double>(notCompared);
        }
        /// The bit error rate, and 0.5 (the worst) with no bit that counts.
        [[nodiscard]] double errorRate() const
        {
            return counted() > 0 ? bitErrors() / static_cast<double>(counted()) : 0.5;
        }
    };

    /// @p pattern is Prn11 or Prn15; anything else is checked as PRN15 (the job builder refuses it first).
    explicit PrnBitCheck(PrnPattern pattern);

    /// The stream's next bits: bits @p from up to (not including) @p to of @p data, most significant first.
    void feed(const std::uint8_t* data, std::uint64_t from, std::uint64_t to);

    /// What the bits since the last call (or the start) came to, which ends the window they were.
    Counts takeWindow();

    /// What every bit so far came to, the open window's included.
    [[nodiscard]] Counts totals() const;

    /// How many times the copy was lined up: once on a stream with no slip and no stretch lost, never on one that is
    /// not this sequence.
    [[nodiscard]] std::uint64_t lineUps() const { return m_line_ups; }
    [[nodiscard]] bool everLinedUp() const { return m_line_ups > 0; }

    /// The sequence's length in bits before it repeats: 2,047 or 32,767.
    [[nodiscard]] std::uint32_t period() const { return m_period; }

private:
    /// Takes the stream's next @p count bits (1 to 64), the top bits of @p w.
    void take(std::uint64_t w, unsigned count);
    /// Takes as many of them as can be judged in one go (up to a line-up or a block's end). @return how many.
    unsigned step(std::uint64_t w, unsigned count);
    /// The last kLineUpBits bits obeyed the rule: puts the copy where they say, unless it is there.
    void lineUp();
    /// The 64 bits of the sequence from @p phase on.
    [[nodiscard]] std::uint64_t copyAt(std::uint32_t phase) const;

    unsigned      m_near;     ///< How far back the nearer of a bit's two earlier bits is.
    unsigned      m_far;      ///< How far back the farther is: the sequence's order.
    std::uint32_t m_period;
    std::vector<std::uint8_t>  m_copy;          ///< The sequence, and its start again past its end.
    std::vector<std::uint32_t> m_phase_after;   ///< By a stretch's last bits: where in the sequence the next bit is.

    std::uint64_t m_last  = 0;   ///< The stream's last 64 bits, the newest lowest.
    std::uint64_t m_seen  = 0;   ///< How many bits the stream has had.
    unsigned      m_clean = 0;   ///< How many bits in a row have obeyed the rule, up to kLineUpBits.

    bool          m_lined_up     = false;   ///< The copy is somewhere (it stays there once it is).
    bool          m_comparing    = false;   ///< Lined up, and the last block was better than chance.
    std::uint32_t m_phase        = 0;       ///< Where in the sequence the stream's next bit is, by the copy.
    unsigned      m_block_bits   = 0;       ///< The block being filled: its bits so far and those that differ.
    unsigned      m_block_errors = 0;
    /// Which of the last 64 bits were counted as errors in the open window, the newest lowest.
    std::uint64_t m_recent       = 0;

    Counts        m_window;
    Counts        m_closed;   ///< Every window taken so far.
    std::uint64_t m_line_ups = 0;
};

#endif // PRNBITCHECK_H
