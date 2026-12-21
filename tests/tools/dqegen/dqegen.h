// dqegen: the DQE test-data generator (version 4.0, phase 1; docs/future_plans/v4-dqm-dqe.md).
//
// Two kinds of test data for the DQM/DQE analysis, before any recording made with DQE exists:
//
// - buildSynthetic(): a small recording, committed as tests/data/dqe_synthetic.ch10, whose every DQE block is known
//   beforehand: a spread of DQM values, chosen headers corrupted or dropped, a stretch with no headers, a gap with no
//   packets, payload sizes at the standard's limits, inverted polarity, and a channel of DQE packets (PCM Format 2).
//   A native test builds it again and compares it byte for byte, so the generator cannot drift unnoticed.
// - makeTwin(): a DQE "twin" of a real recording (tests/data/prn_agc_testfile, full.ch10, made by
//   eng/make_dqe_twin.ps1 and never committed): the PCM bits of the channels asked for wrapped in DQE frames, every
//   other packet copied as it is. Each block's DQM follows the two-state rule: a block whose every bit the app's own
//   Frame Sync scan saw in lock on the original gets one good value, any other gets a damaged header.
//
// Each writes a side file listing every block, from which a check works out the expected values on its own.
//
// Compiled into the native tests as well as into dqegen.exe (tests/tools/dqegen/dqegen.vcxproj).

#ifndef DQEGEN_H
#define DQEGEN_H

#include <cstdint>
#include <filesystem>
#include <functional>
#include <span>
#include <string>
#include <vector>

#include "dqe.h"

namespace dqegen {

/// The order of a PCM packet's bytes is the recorder's: 16-bit words, little-endian, so each pair of bytes is swapped
/// against the stream's order (the app's Swap Bytes setting, on by default, undoes it). An odd last byte stays put.
void swapBytePairs(std::span<std::uint8_t> bytes);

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

/// A recording and the side file that lists its blocks.
struct Recording
{
    std::vector<std::uint8_t> bytes;
    std::string               blocks;
};

/// The committed synthetic recording, made the same way every time (no clock, no randomness).
[[nodiscard]] Recording buildSynthetic();

/// Wraps a stream's bits in DQE frames one packet at a time: before every payload-size bits of the stream it puts a
/// 48-bit header. The bits arrive in packets in the stream's order (bytes most significant bit first); a header goes
/// into the packet that holds its block's first payload bit, so every packet keeps its own bits and gains only the
/// headers of the blocks that start in it.
class Wrapper
{
public:
    explicit Wrapper(std::uint32_t payloadBits);

    /// @p stream with a header inserted before each block's first bit; @p headerFor gives block n's header (n from 0
    /// across every packet). The payload size is a multiple of 32 bits, so every header starts on a byte.
    [[nodiscard]] std::vector<std::uint8_t> wrap(std::span<const std::uint8_t> stream,
                                                 const std::function<dqe::Header(std::uint64_t)>& headerFor);

    [[nodiscard]] std::uint64_t blocksStarted() const { return m_blocks; }

private:
    std::uint32_t m_payloadBytes;
    std::uint64_t m_bytesSeen = 0;
    std::uint64_t m_blocks    = 0;
};

/// The TMATS text with channel @p channelId's bit rate (the P-x\D2 its data link names) raised by (N + 48) / N for a
/// payload of N bits, rounded to a whole number (irig106 reads the field as one). False, the text unchanged, when the
/// channel, its data link or its bit rate is not there.
[[nodiscard]] bool scaleTmatsBitRate(std::string& tmats, int channelId, std::uint32_t payloadBits,
                                     std::uint32_t& oldRate, std::uint32_t& newRate);

/// A damaged header: the sync word with bits flipped (0xF5CB), so that no search for FAC4, inverted or not, finds it.
[[nodiscard]] dqe::Header damagedHeader();

/// What makeTwin is given.
struct TwinOptions
{
    std::filesystem::path input;
    std::filesystem::path output;
    std::filesystem::path blocks;
    std::vector<int> channels  = {11};        ///< The channels wrapped; all share the Frame Sync settings below.
    std::string   pattern      = "334AABBF";  ///< The original's Frame Sync settings, as the app takes them.
    std::string   mask;                       ///< Empty: every bit of the pattern.
    int           bitsPerFrame = 32767;
    bool          swapBytes    = true;
    std::uint32_t payloadBits  = dqe::kDefaultPayloadBits;
    std::uint16_t goodDqm      = 43690;       ///< BEP 1e-8: the two-state rule's good value.
};

/// What makeTwin did to one channel.
struct TwinChannelReport
{
    int           channel        = 0;
    std::uint64_t blocks         = 0;
    std::uint64_t goodBlocks     = 0;
    std::uint64_t damagedBlocks  = 0;
    std::uint64_t packetsWrapped = 0;
    std::uint32_t oldRate        = 0;
    std::uint32_t newRate        = 0;
};

/// What makeTwin did: a report a channel, in the order asked for, and the packets copied as they were.
struct TwinReport
{
    std::vector<TwinChannelReport> channels;
    std::uint64_t                  packetsCopied = 0;
};

/// Writes the twin of @p options.input and its side file (channel,block,time_s,dqm: a row a block, channel by
/// channel). Two passes over the input: the first runs the app's reader once and a Frame Sync scan a channel, keeping,
/// block by block, whether every bit was in lock; the second copies the recording, wrapping those channels' packets.
/// False with @p error on failure; @p log hears progress.
[[nodiscard]] bool makeTwin(const TwinOptions& options, TwinReport& report, std::string& error,
                            const std::function<void(const std::string&)>& log);

} // namespace dqegen

#endif // DQEGEN_H
