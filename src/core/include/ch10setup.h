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

#include <atomic>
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
    Memory,       ///< The buffer for the TMATS packet could not grow.
    ReadTmats,    ///< The TMATS packet's data could not be read.
    TmatsLength,  ///< The TMATS packet's header claims more data than the packet carries, too little to be TMATS, or
                  ///< a packet longer than one may be (100 MB).
    TmatsText,    ///< The TMATS text is not one irig106's decoder can be given (`tmatsDecodable()`).
    DecodeTmats,  ///< The TMATS text did not decode.
};

/// A failure in words, as the operator reads it. `Failure::None` is the empty string.
[[nodiscard]] const char* describe(Failure failure);

/// How reading one packet's data ended.
enum class PacketRead
{
    Ok,
    Memory,     ///< The buffer could not grow to the packet's length.
    TooLarge,   ///< The header claims more than a packet may be (100 MB): a corrupt (or crafted) packet, not read.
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

class HeaderWalk;

/// The same, read by @p walk, whose `next()` just gave @p header: the same lengths refused, the same bytes read.
[[nodiscard]] PacketRead readPacketData(HeaderWalk& walk, const Irig106::SuI106Ch10Header& header,
                                        std::uint32_t min_data_length, std::vector<std::uint8_t>& buffer);

/// The bytes of a Time Format 1 packet's data that irig106's decoder reads: the channel-specific word, then the three
/// words of the day-format time message (whose third holds the day of year).
inline constexpr std::size_t kTimeF1DayBytes = 10;

/// The same of a day-month-year message, which has a fourth word.
inline constexpr std::size_t kTimeF1DateBytes = 12;

/// The packet's own data in @p buffer. The buffer is as long as the longest packet so far, so what lies past
/// @p header's data length is filler, or an earlier packet's.
[[nodiscard]] std::span<const std::uint8_t> packetData(const Irig106::SuI106Ch10Header& header,
                                                       std::span<const std::uint8_t> buffer);

/**
 * @brief Whether irig106's Time Format 1 decoder (`enI106_Decode_TimeF1`) can be given this packet's data.
 *
 * In the day format the decoder builds a day of year from the message's three BCD digits (hundreds of two bits, tens
 * and units of four) and looks it up in a table of 366 days, 367 in a leap year, with no check: a day past the year's
 * last, or a digit of 10 to 15, read past that table (the `ch10` fuzz target found it, 2026-12-19). The library is not
 * ours to change, so every time packet the core hands it is asked this first.
 *
 * Refused: a day-format message with a tens or units digit over 9, or a day of year past 365 (366 when the
 * channel-specific word's leap-year bit is set), and data shorter than its message (`kTimeF1DayBytes`,
 * `kTimeF1DateBytes`). Day 000 is accepted, as irig106 accepts it (its tables carry an entry for the vendors that
 * write it). The day-month-year format is accepted whatever its digits say, if all of it is there: its fields go to
 * irig106's `mkgmtime()`, which carries any value over into the next field and indexes nothing with them.
 *
 * @param data  The packet's data, from its channel-specific word on: `packetData()`, not the buffer it was read into.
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

/// How `HeaderWalk::next()` ended.
enum class NextHeader
{
    Ok,
    End,          ///< The end of the file: no further header.
    BadChecksum,  ///< The header where the last packet ended has the sync pattern and a checksum that does not match.
    ReadError,    ///< The file could not be read, or irig106 did not find the header the walk had just vetted.
    Canceled,     ///< The cancel flag was set while it looked for the next header.
    TooFar,       ///< More bytes than the caller allows lay between two headers.
};

/// The most bytes that are not a packet an open may step over before the first time packet and the TMATS: past it
/// the file is not taken for a recording. A run has no such limit: it shows progress and can be canceled.
inline constexpr std::uint64_t kMaxOpenSkipBytes = 64ull * 1024ull * 1024ull;

/// The most packets an open reads on its way to the first time packet. A recorder writes one in the first second.
inline constexpr std::uint64_t kMaxTimeSearchPackets = 1'000'000;

/**
 * @brief Finds each packet header of a recording, so that irig106 is only ever asked to read one that is there.
 *
 * irig106's `enI106Ch10ReadNextHeader` reads 24 bytes where the last packet ended and, when they are not a header,
 * looks for the next one a byte at a time: a seek and a read for every byte, inside one call that returns only on a
 * header or the end of the file. Measured on version 4.0.0, 2026-12-29: 1.8 s for each megabyte that is not a packet,
 * at open (under the setup lock) and in a run, where Cancel is not read until the call returns. A header whose packet
 * length is shorter than the header itself sent it back to the same header for ever. The library is not ours to
 * change, so the walk reads the file through a descriptor of its own, vets the header where one is due exactly as the
 * library does (sync pattern, header checksum, a secondary header's checksum) and, when it is not one, searches
 * forward in memory, a megabyte a read. At open, irig106 is then positioned on the header the walk found and reads
 * it at once, and reads its data. In a run the walk gives the header and reads the data itself, and the library
 * reads nothing of the file: its handle is there for the time conversions, which need no file position.
 *
 * What the library did is kept: a header where one is due with the sync pattern and a bad checksum ends the read
 * (`BadChecksum`), one with no sync pattern is searched past, and during a search a bad checksum is searched past
 * too. New: a packet length shorter than its header is searched past as if it had no sync pattern, the search reads
 * the cancel flag, and a caller can bound it.
 *
 * It reads the file `kBlockBytes` at a time and takes headers and data from memory, or, where that costs more than it
 * saves, a header and a packet's data each with a read of its own (`readSize()`). A read costs about what copying
 * `kSkipWorthAReadBytes` does, so blocks are read while the packets nobody wants leave fewer bytes than that to skip,
 * on average, between one header and the next. Measured 2026-12-30: a 4.85 GB recording of 9 KB packets, all five
 * streams, 2.95 s to 1.81 s; one stream of a recording of 26 KB packets, a sixth of it, 60 ms to 77 with blocks always.
 *
 * Not thread-safe: one walk, one thread at a time.
 */
class HeaderWalk
{
public:
    /// No bound on the bytes a search may step over.
    static constexpr std::uint64_t kNoLimit = ~std::uint64_t{0};
    /// What the walk reads at a time where it reads blocks: 64 KB and 1 MB both measured slower.
    static constexpr std::size_t kBlockBytes = 256 * 1024;
    /// The most bytes skipped a packet, on average, with which blocks are still read.
    static constexpr std::uint64_t kSkipWorthAReadBytes = 16 * 1024;

    HeaderWalk() = default;
    ~HeaderWalk() { close(); }
    HeaderWalk(const HeaderWalk&) = delete;
    HeaderWalk& operator=(const HeaderWalk&) = delete;

    /// Opens @p path for reading (a second handle on the file irig106 has open) and puts the walk at its start.
    [[nodiscard]] bool open(const std::filesystem::path& path);
    void close();

    /// Where the next header is due.
    [[nodiscard]] std::uint64_t position() const { return m_next; }
    /// Puts the walk at @p offset: the next header is due there.
    void seek(std::uint64_t offset)
    {
        m_next = offset;
        m_searching = false;
    }
    /// The bytes every search so far stepped over: what lay between packets and was not one.
    [[nodiscard]] std::uint64_t skippedBytes() const { return m_skipped; }
    /// What the next read where a header is due takes: a block, or little more than the header.
    [[nodiscard]] std::size_t readSize() const;

    /**
     * @brief The next packet's header, read through irig106 into @p header.
     *
     * @param[in]  handle    The irig106 handle on the same file.
     * @param[out] header    The header, when the result is `Ok`.
     * @param[out] status    What irig106 last returned (left alone when it was not called).
     * @param[in]  cancel    A flag a search reads at each candidate; null for none.
     * @param[in]  max_skip  The most bytes this call may step over before it gives up with `TooFar`.
     */
    [[nodiscard]] NextHeader next(int handle, Irig106::SuI106Ch10Header& header, Irig106::EnI106Status& status,
                                  const std::atomic<bool>* cancel = nullptr, std::uint64_t max_skip = kNoLimit);

    /**
     * @brief The next packet's header, read by the walk alone: irig106 reads nothing and is not moved.
     *
     * What a run reads its headers with. The header's bytes are the file's, as irig106 would have copied them into
     * the same struct, and `readData()` gives the packet's data: handing each vetted header to the library as well
     * cost reads of its own (measured, the throughput benchmark: 216 ms became 298).
     */
    [[nodiscard]] NextHeader next(Irig106::SuI106Ch10Header& header, const std::atomic<bool>* cancel = nullptr,
                                  std::uint64_t max_skip = kNoLimit);

    /// What follows the header `next()` last gave, @p out.size() bytes of it, into @p out. False when the file ends
    /// first or the read fails.
    [[nodiscard]] bool readData(const Irig106::SuI106Ch10Header& header, std::span<std::uint8_t> out);

private:
    /// The bytes of the file from @p offset on that the window holds: at least @p want of them unless the file ends
    /// first. Reads @p refill bytes (or @p want, if more) there when the window does not hold them, and @p want alone
    /// when that many cannot be read: a bad place in the file ends a run at the packet it is in, not a block sooner.
    /// False: a read error.
    bool peek(std::uint64_t offset, std::size_t want, std::size_t refill, std::span<const std::uint8_t>& bytes);

    /// The file read at @p offset into @p out, without a seek when it stands there already. The bytes read, or
    /// kReadFailed.
    std::size_t readAt(std::uint64_t offset, std::span<std::uint8_t> out);
    static constexpr std::size_t   kReadFailed = ~std::size_t{0};
    static constexpr std::uint64_t kNowhere = ~std::uint64_t{0};

    /// The C runtime's file descriptor, read with its plain read and seek as irig106 reads its own: a std::ifstream
    /// here cost more than the library's reads it replaced (its buffer is filled and thrown away around every seek).
    int                       m_fd = -1;
    std::uint64_t             m_in_at = kNowhere;    ///< Where the next read starts, when that is known.
    std::uint64_t             m_last = 0;            ///< Where the header last given starts.
    std::vector<std::uint8_t> m_window;
    std::uint64_t             m_window_at = 0;
    bool                      m_window_ends_file = false;
    std::uint64_t             m_next = 0;
    bool                      m_searching = false;   ///< m_next is inside a search that stopped early.
    std::uint64_t             m_skipped = 0;
    std::uint64_t             m_unread = 0;          ///< The data of the packet last given, until readData() is asked.
    std::uint64_t             m_skip_average = 0;    ///< Of the data nobody asked for, over the last packets.
};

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
 * them anyway. A recording with none that can be used is `TimeSync`, as one with no time packet at all always was;
 * so is one whose first time packet lies past `kMaxTimeSearchPackets` packets, or past `kMaxOpenSkipBytes` bytes that
 * are not a packet: the open holds the setup lock and cannot be canceled, so it does not read a whole file for one.
 *
 * @param[out] handle  The irig106 handle. Open whenever the result is not `Failure::Open`, `TimeSync` included: close
 *                     it.
 * @param[out] walk    Opened on the same file and left at its start: every header of the recording is read through
 *                     it. Close it with the handle.
 * @param[out] status  What irig106 last returned.
 * @return `None`, `Open` or `TimeSync`.
 */
[[nodiscard]] Failure openRecording(const Irig106SetupLock& setup_lock, const std::filesystem::path& path, int& handle,
                                    HeaderWalk& walk, Irig106::EnI106Status& status);

/**
 * @brief Reads the first packet, requires it to be TMATS, and decodes it into @p tmats.
 *
 * @p tmats is not zeroed first: the decoder frees whatever tree an earlier decode left in it (a new one starts zeroed),
 * and zeroing it would orphan that tree. A text that `tmatsDecodable()` refuses is `TmatsText`, and the decoder never
 * sees it.
 *
 * @param[in]     handle  The handle `openRecording()` gave, still at the start of the file.
 * @param[in,out] walk    The walk `openRecording()` gave; afterwards the second packet's header is due.
 * @param[out]    header  The first packet's header.
 * @param[in,out] buffer  Holds the TMATS packet's data afterwards.
 * @param[in,out] tmats   Receives the decoded TMATS.
 * @param[out]    status  What irig106 last returned.
 * @return `None`, `FirstHeader`, `NotTmats`, `Memory`, `ReadTmats`, `TmatsLength`, `TmatsText` or `DecodeTmats`.
 */
[[nodiscard]] Failure readTmats(const Irig106SetupLock& setup_lock, int handle, HeaderWalk& walk,
                                Irig106::SuI106Ch10Header& header, std::vector<std::uint8_t>& buffer,
                                Irig106::SuTmatsInfo& tmats, Irig106::EnI106Status& status);

} // namespace ch10setup

#endif // CH10SETUP_H
