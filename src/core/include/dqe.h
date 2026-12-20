/**
 * @file dqe.h
 * @brief IRIG 106 Data Quality Encapsulation (DQE): the frame's header, and the Data Quality Metric (DQM) it carries.
 *
 * IRIG 106 Chapter 2, Appendix 2-G. A receiver can wrap its output in DQE frames: a 48-bit header (the 16-bit sync
 * word `FAC4`, 12 reserved bits, a 4-bit version and the 16-bit DQM), then a payload of 1024 to 16,384 bits in steps
 * of 32. The DQM is the receiver's estimate of the bit error probability (BEP) of that payload, as a count of the
 * exponent: DQM = floor(-log10(LR) x 65536 / 12), capped at 65535, where LR = BEP / (1 - BEP). 0 is a BEP of 0.5,
 * 65535 is 1e-12 or better.
 *
 * Version 4.0's DQM/DQE analysis reads these frames; the test-data generator (tests/tools/dqegen) writes them, and the
 * Strip DQM/DQE Header command removes them. The plan is docs/future_plans/v4-dqm-dqe.md.
 */

#ifndef DQE_H
#define DQE_H

#include <array>
#include <cstdint>
#include <span>
#include <vector>

namespace dqe {

/// The header's sync word, the standard's: the same in every edition.
inline constexpr std::uint16_t kSyncWord = 0xFAC4;
/// The sync word's length.
inline constexpr std::uint32_t kSyncBits = 16;
/// The header's length: sync word, reserved bits, version and DQM.
inline constexpr std::uint32_t kHeaderBits = 48;
/// The header's bits after the sync word: reserved and version (16), then the DQM (16), which ends this many bits
/// after the sync word does.
inline constexpr std::uint32_t kAfterSyncBits = kHeaderBits - kSyncBits;
/// The header's length in bytes (48 bits is a whole number of them).
inline constexpr std::uint32_t kHeaderBytes = kHeaderBits / 8;
/// The payload's limits and step, the standard's.
inline constexpr std::uint32_t kMinPayloadBits = 1024;
inline constexpr std::uint32_t kMaxPayloadBits = 16384;
inline constexpr std::uint32_t kPayloadStepBits = 32;
/// The payload size a dialog starts from: the standard's default.
inline constexpr std::uint32_t kDefaultPayloadBits = 4096;
/// The best DQM: a BEP of 1e-12 or better.
inline constexpr std::uint16_t kMaxDqm = 65535;
/// The header's version field: 0 for IRIG 106-17, 1 for 106-22 and later.
inline constexpr std::uint8_t kVersion106_17 = 0;
inline constexpr std::uint8_t kVersion106_22 = 1;

/// Chapter 10's data type for PCM Data, Format 2 ("DQE PCM", IRIG 106-19 and later). The vendored irig106 has no
/// constant for it.
inline constexpr std::uint8_t kDataTypePcmFormat2 = 0x0A;
/// A Format 2 packet's channel-specific word, before its frames.
inline constexpr std::uint32_t kFormat2SpecBytes = 4;
/// The padding the 32-bit alignment mode puts after each frame's sync word (zeros, not part of the stream).
inline constexpr std::uint32_t kFormat2PadBytes = 2;
/// TMATS's PCM data type format (R-x\PDTF-n, Chapter 9, 106-22 and later) for a channel of DQE packets.
inline constexpr int kTmatsDataTypeFormatDqe = 2;

/// The BEP a DQM stands for: LR = 10^(-12 x DQM / 65536), BEP = LR / (1 + LR). 0 gives 0.5.
[[nodiscard]] double bepFromDqm(std::uint16_t dqm);

/// The DQM a BEP is written as: floor(-log10(LR) x 65536 / 12), held to 0 to 65535. A BEP of 0.5 or more (or not a
/// number) is 0; one of 0 or less is 65535.
[[nodiscard]] std::uint16_t dqmFromBep(double bep);

/// The decades of likelihood ratio the lock % axis spans: 0% is BEP 0.5 (LR 1), 100% is LR 1e-12.
inline constexpr double kAxisDecades = 12.0;

/// A BEP's position on the lock % axis, 0 to 100: -log10(BEP / (1 - BEP)) / 12 of the axis, which is the DQM it
/// stands for over 655.36 without the DQM's rounding. 0.5 or worse is 0; 0 or anything better than 1e-12 is 100. Not a
/// number stays one: a CSV's empty cell (`nan`) is a gap, not the worst BEP.
[[nodiscard]] double axisFromBep(double bep);

/// The BEP at a position on the lock % axis: the inverse of axisFromBep. A position at or below 0 is 0.5, at or above
/// 100 is the BEP of LR 1e-12; not a number stays one.
[[nodiscard]] double bepFromAxis(double percent);

/// Whether @p bits is a payload size the standard allows: 1024 to 16,384, a multiple of 32.
[[nodiscard]] bool isValidPayloadBits(std::uint32_t bits);

/// A DQE frame's header, field by field.
struct Header
{
    std::uint16_t sync     = kSyncWord;
    std::uint16_t reserved = 0;               ///< 12 bits; zero in a well-formed header.
    std::uint8_t  version  = kVersion106_22;  ///< 4 bits.
    std::uint16_t dqm      = 0;

    friend bool operator==(const Header&, const Header&) = default;
};

/// The header's 48 bits as six bytes, most significant bit first, as they sit in the stream. Bits of @p header's
/// reserved and version fields beyond their widths (12 and 4) are dropped.
[[nodiscard]] std::array<std::uint8_t, kHeaderBytes> encodeHeader(const Header& header);

/// The header in six bytes of the stream, most significant bit first: the inverse of encodeHeader.
[[nodiscard]] Header decodeHeader(std::span<const std::uint8_t, kHeaderBytes> bytes);

/// A PCM Data Format 2 packet's channel-specific word (IRIG 106 Chapter 11, section 11.2.2.3), field by field.
struct Format2Spec
{
    std::uint32_t payloadBits = 0;      ///< Bits 15-0: each frame's payload size.
    std::uint8_t  ldpcRate    = 0;      ///< Bits 19-16.
    std::uint8_t  ldpcBlock   = 0;      ///< Bits 23-20.
    bool          stc         = false;  ///< Bit 24: space-time coding.
    bool          align32     = false;  ///< Bit 25: 32-bit alignment, 16 zero bits after each sync word.

    friend bool operator==(const Format2Spec&, const Format2Spec&) = default;
};

/// The fields of a Format 2 channel-specific word (as read little-endian from the packet).
[[nodiscard]] Format2Spec decodeFormat2Spec(std::uint32_t word);

/// What unpackFormat2 made of a packet's frames.
struct Format2Frames
{
    bool ok          = false;  ///< false: the word's payload size is not one the standard allows; nothing was added.
    bool wholeFrames = false;  ///< The data was a whole number of frames (a last part frame is kept as it is).
};

/// Appends to @p out a Format 2 packet's frames laid end to end, as a receiver sent them: the data after the
/// channel-specific word, with the 32-bit alignment mode's padding taken out of each frame (out of a part frame too,
/// when it reaches that far). The bytes keep the packet's order, swapped or not: a frame is a whole number of 16-bit
/// words in either mode, and the padding is the second of them. The frames are not checked: a frame whose sync word is
/// damaged is the analysis's to find.
[[nodiscard]] Format2Frames unpackFormat2(const Format2Spec& spec, std::span<const std::uint8_t> data,
                                          std::vector<std::uint8_t>& out);

} // namespace dqe

#endif // DQE_H
