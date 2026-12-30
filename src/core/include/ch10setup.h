/**
 * @file ch10setup.h
 * @brief What both Chapter 10 readers do to start a recording, and to read one packet, written once.
 *
 * `Chapter10Reader` (the channel list) and `Ch10PacketReader` (the run) begin the same way: open the file, establish
 * time, read the first packet, require it to be TMATS and decode it. They had each written that out, and the two had
 * come to differ: one refused a file irig106 only warns about, one capped its read buffer, one let a TMATS that would
 * not decode through. The steps are here now, and a reader differs from the other only in what it does with the result.
 *
 * Open and read-the-TMATS are two functions, not one, because the metadata reader clears its channels between them (a
 * file that does not open leaves the old ones alone).
 *
 * Every function that opens, syncs or decodes touches irig106's process-wide state, so each takes the setup lock
 * (irig106lock.h) by reference: the caller holds it for the whole setup. Reading a packet from an open handle needs no
 * lock.
 */

#ifndef CH10SETUP_H
#define CH10SETUP_H

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <span>
#include <vector>

#include "irig106ch10.h"
#include "i106_decode_tmats.h"

#include "irig106lock.h"

namespace ch10setup {

/// The step of a setup that failed, if one did.
enum class Failure
{
    None,
    Open,         ///< The file would not open (irig106's "open warning" is not this: the file opened).
    TimeSync,     ///< Time could not be established.
    FirstHeader,  ///< The first packet's header could not be read.
    NotTmats,     ///< The first packet is not TMATS.
    Memory,       ///< The TMATS packet is larger than the buffer may grow to, or the buffer could not grow.
    ReadTmats,    ///< The TMATS packet's data could not be read.
    TmatsLength,  ///< The TMATS packet's header claims more data than the packet carries, or too little to be TMATS.
    TmatsText,    ///< The TMATS text is not one irig106's decoder can be given (`tmatsDecodable()`).
    DecodeTmats,  ///< The TMATS text did not decode.
};

/// A failure in words, as the operator reads it. `Failure::None` is the empty string.
[[nodiscard]] const char* describe(Failure failure);

/// How reading one packet's data ended.
enum class PacketRead
{
    Ok,
    Memory,     ///< The packet is larger than the buffer may grow to (100 MB), or the buffer could not grow.
    ReadError,  ///< irig106 could not read it.
    BadLength,  ///< The header's lengths contradict each other: a corrupt (or crafted) packet, not read.
};

/// The bytes of a packet that follow its header (data, filler and any data checksum): what irig106 reads into the
/// buffer. Zero for a packet length shorter than its own header.
[[nodiscard]] std::uint32_t bodyLength(const Irig106::SuI106Ch10Header& header);

/**
 * @brief Reads the data of the packet whose header @p header was just read, growing @p buffer to hold it.
 *
 * The buffer grows to the packet's whole length (its data is a little less) and never past
 * `PCMConstants::kMaxPacketBufferSize`: a header that claims more is refused rather than allocated.
 *
 * The header's data length (`ulDataLen`) is what the decoders, and the reader's own copy of a PCM packet, trust to say
 * how many bytes to read from the buffer; irig106 reads the packet length's worth and checks neither against the
 * other. So a data length longer than the bytes that follow the header (`bodyLength()`), or shorter than
 * @p min_data_length (a type's channel-specific word, which every decoder reads first), is refused as `BadLength`
 * before anything is read: it would have sent a decoder or a copy past the data, or the TMATS decoder's
 * `ulDataLen - 4` round to four billion.
 *
 * @param[in]     handle           An open irig106 handle, positioned just past @p header.
 * @param[in]     header           The packet's header.
 * @param[in]     min_data_length  The fewest data bytes a packet of this type can have (0: no floor).
 * @param[in,out] buffer           Grown if it is too small; the data is at its start.
 * @param[out]    status           What irig106 returned from the read (left alone when nothing was read).
 */
[[nodiscard]] PacketRead readPacketData(int handle, const Irig106::SuI106Ch10Header& header,
                                        std::uint32_t min_data_length, std::vector<std::uint8_t>& buffer,
                                        Irig106::EnI106Status& status);

/// The bytes of a Time Format 1 packet's data that irig106's decoder reads: the channel-specific word, then the three
/// words of the day-format time message (whose third holds the day of year).
inline constexpr std::size_t kTimeF1DayBytes = 10;

/**
 * @brief Whether irig106's Time Format 1 decoder (`enI106_Decode_TimeF1`) can be given this packet's data.
 *
 * In the day format the decoder builds a day of year from the message's three BCD digits (hundreds of two bits, tens
 * and units of four) and looks it up in a table of 366 days, 367 in a leap year, with no check: a day past the year's
 * last, or a digit of 10 to 15, read past that table (the `ch10` fuzz target found it, 2026-12-19). The library is not
 * ours to change, so every time packet the core hands it is asked this first.
 *
 * Refused: a day-format message with a tens or units digit over 9, or a day of year past 365 (366 when the
 * channel-specific word's leap-year bit is set), and data shorter than `kTimeF1DayBytes`. Day 000 is accepted, as
 * irig106 accepts it (its tables carry an entry for the vendors that write it). The day-month-year format is
 * accepted whatever its digits say: its fields go to irig106's `mkgmtime()`, which carries any value over into the
 * next field and indexes nothing with them.
 *
 * @param data  The packet's data, from its channel-specific word on (what `readPacketData()` reads into the buffer).
 */
[[nodiscard]] bool timeF1Decodable(std::span<const std::uint8_t> data);

/**
 * @brief Whether irig106's `Set_Attributes_PcmF1()` can be handed @p text as a P record's common word length (P-x\F1).
 *
 * The library reads the field with `atol()` into an unsigned count and builds the word mask one bit per bit of it:
 * an F1 of -4 became four billion turns of that loop, 8 s of one setup (the `tmats` fuzz target found it, 2026-12-19),
 * and a large positive one as many. Accepted: what `atol()` reads as 1 to 64, the word lengths IRIG 106 Chapter 9
 * allows and the mask can hold. The library is not ours to change, so a field this refuses is hidden from that call.
 *
 * @param text  The field as the TMATS decoder left it: not null.
 */
[[nodiscard]] bool pcmWordLengthDecodable(const char* text);

/// The longest TMATS text the decoder is given. A real one is kilobytes, a few hundred for a recorder with many
/// channels; the decoder's lookups grow with the square of its records, and its allocations are unchecked.
inline constexpr std::size_t kMaxTmatsTextBytes = 4u * 1024u * 1024u;

/// The most attributes (`name:value;` lines) a TMATS text may hold: the same reason, counted where it costs.
inline constexpr std::size_t kMaxTmatsAttributes = 16384;

/// The longest code name (the part of an attribute before its colon). IRIG 106 Chapter 9's longest are under 40
/// characters; the decoder's buffers for one hold 2000.
inline constexpr std::size_t kMaxTmatsCodeNameLength = 256;

/**
 * @brief Whether irig106's TMATS decoder (`enI106_Decode_Tmats`) can be given this text.
 *
 * The decoder copies each attribute's code name into buffers it does not measure it against: a heap block of 2049
 * bytes that it grows by 100, once, before a `strcpy` (a name of 2149 characters or more wrote past it), and, in each
 * of its seven record decoders, a `sscanf("%s")` into 2000 bytes of stack (a name of 2004 to 2148 characters). Both
 * were found by reading, 2026-12-29, and both crashed version 4.0.0 on opening a recording made for it. Its G record
 * decoder also goes on without looking at what its `sscanf` matched: an attribute such as `GX:1;` made it walk, and
 * write blanks into, a buffer nothing had filled. The library is not ours to change, so the text is asked this before
 * the decoder sees it.
 *
 * The text is split as the decoder splits it: carriage returns and line feeds are dropped, an attribute ends at its
 * semicolon, and its code name is what stands before its first colon, after any colons it begins with (`strtok`
 * skips them). An attribute with no colon is not kept by the decoder and is not looked at here.
 *
 * Refused: text longer than `kMaxTmatsTextBytes`, more than `kMaxTmatsAttributes` attributes, a code name longer than
 * `kMaxTmatsCodeNameLength`, and a code name that begins with `G` and does not go on with a backslash and a
 * character that is neither white space nor a zero byte (every G attribute Chapter 9 defines does). A zero byte is
 * counted as any other character, where the decoder stops at one: a name is never read as shorter than the decoder
 * reads it.
 *
 * @param text  The TMATS packet's data after its channel-specific word.
 */
[[nodiscard]] bool tmatsDecodable(std::span<const std::uint8_t> text);

/**
 * @brief Opens @p path for reading and establishes time.
 *
 * An "open warning" is accepted: irig106 gives it for a file whose first packet it cannot read or that does not begin
 * with a computer-generated packet, and opens the file all the same. The steps after this one say what is wrong.
 *
 * Time is established as irig106's `enI106_SyncTime(handle, bFALSE, 0)` does it - from the first time packet after the
 * file position, which is then put back - but by the core, because that function hands each time packet it reads to
 * the decoder unchecked. A packet that `timeF1Decodable()` refuses, or whose lengths contradict each other, is skipped
 * and the next one is used: a recording carries a time packet every second or so, and the run re-syncs on each of
 * them anyway. A recording with none that can be used is `TimeSync`, as one with no time packet at all always was.
 *
 * @param[out] handle  The irig106 handle. Open whenever the result is not `Failure::Open`, `TimeSync` included: close
 *                     it.
 * @param[out] status  What irig106 last returned.
 * @return `None`, `Open` or `TimeSync`.
 */
[[nodiscard]] Failure openRecording(const Irig106SetupLock& setup_lock, const std::filesystem::path& path, int& handle,
                                    Irig106::EnI106Status& status);

/**
 * @brief Reads the first packet, requires it to be TMATS, and decodes it into @p tmats.
 *
 * @p tmats is not zeroed first: the decoder frees whatever tree an earlier decode left in it (a new one starts zeroed),
 * and zeroing it would orphan that tree. A text that `tmatsDecodable()` refuses is `TmatsText`, and the decoder never
 * sees it.
 *
 * @param[in]     handle  The handle `openRecording()` gave, still at the start of the file.
 * @param[out]    header  The first packet's header.
 * @param[in,out] buffer  Holds the TMATS packet's data afterwards.
 * @param[in,out] tmats   Receives the decoded TMATS.
 * @param[out]    status  What irig106 last returned.
 * @return `None`, `FirstHeader`, `NotTmats`, `Memory`, `ReadTmats`, `TmatsLength`, `TmatsText` or `DecodeTmats`.
 */
[[nodiscard]] Failure readTmats(const Irig106SetupLock& setup_lock, int handle, Irig106::SuI106Ch10Header& header,
                                std::vector<std::uint8_t>& buffer, Irig106::SuTmatsInfo& tmats,
                                Irig106::EnI106Status& status);

} // namespace ch10setup

#endif // CH10SETUP_H
