/**
 * @file ch10setup.cpp
 * @brief Implementation of the steps both Chapter 10 readers start a recording with.
 */

#include "ch10setup.h"

#include <algorithm>
#include <cassert>
#include <cstddef>
#include <cstdlib>
#include <cstring>
#include <new>
#include <string>

#include "i106_decode_time.h"
#include "i106_time.h"

#include "constants.h"

using namespace Irig106;

namespace ch10setup {

const char* describe(Failure failure)
{
    switch (failure)
    {
    case Failure::None:        return "";
    case Failure::Open:        return "Error opening data file.";
    case Failure::TimeSync:    return "Error establishing time sync.";
    case Failure::FirstHeader: return "Failed to read first header.";
    case Failure::NotTmats:    return "Failed to find TMATS message.";
    case Failure::Memory:      return "Memory allocation failed.";
    case Failure::ReadTmats:   return "Failed to read TMATS data.";
    case Failure::TmatsLength:
        return "The TMATS packet's data length does not fit the packet: the recording is corrupt.";
    case Failure::TmatsText:
        return "The TMATS text is not one a recorder writes (a code name too long, or too much text): the recording "
               "is corrupt.";
    case Failure::DecodeTmats: return "Failed to decode TMATS.";
    }
    return "";
}

namespace {

/// The header's own length: the primary header, and the secondary one when the flags say there is one (irig106's
/// iGetHeaderLen(), which takes a non-const header).
std::uint32_t headerLength(const SuI106Ch10Header& header)
{
    return (header.ubyPacketFlags & I106CH10_PFLAGS_SEC_HEADER) != 0 ? HEADER_SIZE + SEC_HEADER_SIZE : HEADER_SIZE;
}

} // namespace

std::uint32_t bodyLength(const SuI106Ch10Header& header)
{
    const std::uint32_t own = headerLength(header);
    return header.ulPacketLen >= own ? header.ulPacketLen - own : 0;
}

PacketRead readPacketData(int handle, const SuI106Ch10Header& header, std::uint32_t min_data_length,
                          std::vector<std::uint8_t>& buffer, EnI106Status& status)
{
    const auto required = static_cast<std::size_t>(header.ulPacketLen);
    if (required > static_cast<std::size_t>(PCMConstants::kMaxPacketBufferSize))
    {
        return PacketRead::Memory;
    }
    // irig106 reads bodyLength() bytes into the buffer (which is at least the packet length) and never compares the
    // data length with it; whatever reads the data afterwards trusts the data length. So it must lie inside what is
    // read.
    if (header.ulPacketLen < headerLength(header) || header.ulDataLen > bodyLength(header) ||
        header.ulDataLen < min_data_length)
    {
        return PacketRead::BadLength;
    }
    if (buffer.size() < required)
    {
        try
        {
            buffer.resize(required);
        }
        catch (const std::bad_alloc&)
        {
            return PacketRead::Memory;
        }
    }
    status = enI106Ch10ReadData(handle, static_cast<unsigned long>(buffer.size()), buffer.data());
    return status == I106_OK ? PacketRead::Ok : PacketRead::ReadError;
}

bool timeF1Decodable(std::span<const std::uint8_t> data)
{
    if (data.size() < kTimeF1DayBytes)
    {
        return false;
    }
    // The channel-specific word, little-endian: time source (bits 0-3), time format (4-7), leap year (8), date format
    // (9). The day format's third message word: units of day (bits 0-3), tens (4-7), hundreds (8-9).
    const bool leap_year = (data[1] & 0x01) != 0;
    const bool day_format = (data[1] & 0x02) == 0;
    if (!day_format)
    {
        return true;
    }
    const unsigned units = data[8] & 0x0Fu;
    const unsigned tens = data[8] >> 4;
    const unsigned hundreds = data[9] & 0x03u;
    if (units > 9 || tens > 9)
    {
        return false;
    }
    const unsigned day = hundreds * 100 + tens * 10 + units;
    return day <= (leap_year ? 366u : 365u);
}

bool pcmWordLengthDecodable(const char* text)
{
    assert(text != nullptr);
    const long length = std::atol(text);   // as the library reads it, so the two can never disagree
    return length >= 1 && length <= 64;
}

bool tmatsDecodable(std::span<const std::uint8_t> text)
{
    if (text.size() > kMaxTmatsTextBytes)
    {
        return false;
    }
    std::size_t attributes = 0;
    std::size_t at = 0;
    while (at < text.size())
    {
        // One attribute, to its semicolon or the end of the text: its code name's length and first three characters.
        std::uint8_t head[3] = {0, 0, 0};
        std::size_t  name_length = 0;
        bool         named = false;   // the colon that ends the name was met
        for (bool ended = false; !ended && at < text.size(); ++at)
        {
            const std::uint8_t c = text[at];
            if (c == '\r' || c == '\n')
            {
                continue;
            }
            if (c == ';')
            {
                ended = true;
            }
            else if (!named && c == ':')
            {
                named = name_length > 0;   // colons before the name are skipped
            }
            else if (!named)
            {
                if (name_length < std::size(head))
                {
                    head[name_length] = c;
                }
                ++name_length;
            }
            // Past the colon is the value: any length, the decoder measures that one.
        }
        if (!named)
        {
            continue;   // no colon: the decoder keeps nothing of it
        }
        if (++attributes > kMaxTmatsAttributes || name_length > kMaxTmatsCodeNameLength)
        {
            return false;
        }
        // The G record decoder reads what follows "G\" with %s and never asks whether there was any. A name of fewer
        // than three characters leaves zeros in head, which are neither a backslash nor a character.
        const auto blank = [](std::uint8_t c) { return c == 0 || c == ' ' || (c >= '\t' && c <= '\r'); };
        if (head[0] == 'G' && (head[1] != '\\' || blank(head[2])))
        {
            return false;
        }
    }
    return true;
}

namespace {

/// What the bytes where a header is looked for are.
enum class HeaderVerdict
{
    Header,
    NoSync,        ///< Not the sync pattern.
    BadChecksum,   ///< The sync pattern, and a header or secondary-header checksum that does not match.
    TooShort,      ///< A header whose packet length is less than the header's own.
    CutSecondary,  ///< A header that says a secondary header follows, where the file ends first.
};

/// @p bytes hold at least HEADER_SIZE bytes. The checksums are irig106's own functions over its own struct, so the
/// walk and the library can never disagree on what a header is.
HeaderVerdict judge(std::span<const std::uint8_t> bytes)
{
    assert(bytes.size() >= HEADER_SIZE);
    SuI106Ch10Header header{};
    std::memcpy(&header, bytes.data(), HEADER_SIZE);
    if (header.uSync != IRIG106_SYNC)
    {
        return HeaderVerdict::NoSync;
    }
    if (header.uChecksum != uCalcHeaderChecksum(&header))
    {
        return HeaderVerdict::BadChecksum;
    }
    if ((header.ubyPacketFlags & I106CH10_PFLAGS_SEC_HEADER) != 0)
    {
        if (bytes.size() < HEADER_SIZE + SEC_HEADER_SIZE)
        {
            return HeaderVerdict::CutSecondary;
        }
        std::memcpy(&header, bytes.data(), HEADER_SIZE + SEC_HEADER_SIZE);
        if (header.uSecChecksum != uCalcSecHeaderChecksum(&header))
        {
            return HeaderVerdict::BadChecksum;
        }
    }
    return header.ulPacketLen < headerLength(header) ? HeaderVerdict::TooShort : HeaderVerdict::Header;
}

/// What a read where a header is due takes: a few small packets' headers in one read.
constexpr std::size_t kPeekBytes = 4096;
/// What a search reads at a time.
constexpr std::size_t kSearchBytes = 1024 * 1024;
/// The sync pattern's two bytes as they are in the file.
constexpr std::uint8_t kSyncFirst = IRIG106_SYNC & 0xFF;
constexpr std::uint8_t kSyncSecond = IRIG106_SYNC >> 8;

} // namespace

bool HeaderWalk::open(const std::filesystem::path& path)
{
    close();
    m_in.open(path, std::ios::binary);
    return m_in.is_open();
}

void HeaderWalk::close()
{
    if (m_in.is_open())
    {
        m_in.close();
    }
    m_in.clear();
    m_window.clear();
    m_window_at = 0;
    m_window_ends_file = false;
    m_next = 0;
    m_searching = false;
    m_skipped = 0;
}

bool HeaderWalk::peek(std::uint64_t offset, std::size_t want, std::size_t refill,
                      std::span<const std::uint8_t>& bytes)
{
    const std::uint64_t window_end = m_window_at + m_window.size();
    const bool inside = offset >= m_window_at && offset <= window_end;
    if (!inside || (window_end - offset < want && !m_window_ends_file))
    {
        const std::size_t size = std::max(want, refill);
        m_window.resize(size);
        m_in.clear();
        m_in.seekg(static_cast<std::streamoff>(offset));
        if (!m_in)
        {
            m_window.clear();
            return false;
        }
        m_in.read(reinterpret_cast<char*>(m_window.data()), static_cast<std::streamsize>(size));
        const auto got = static_cast<std::size_t>(m_in.gcount());
        if (m_in.bad())
        {
            m_window.clear();
            return false;
        }
        m_window.resize(got);
        m_window_at = offset;
        m_window_ends_file = got < size;
    }
    bytes = std::span<const std::uint8_t>(m_window).subspan(static_cast<std::size_t>(offset - m_window_at));
    return true;
}

NextHeader HeaderWalk::next(int handle, SuI106Ch10Header& header, EnI106Status& status,
                            const std::atomic<bool>* cancel, std::uint64_t max_skip)
{
    std::uint64_t at = m_next;
    std::uint64_t skipped = 0;
    bool searching = m_searching;   // a search that was canceled or gave up goes on where it stopped
    m_searching = false;
    while (true)
    {
        std::span<const std::uint8_t> bytes;
        if (!peek(at, HEADER_SIZE + SEC_HEADER_SIZE, searching ? kSearchBytes : kPeekBytes, bytes))
        {
            return NextHeader::ReadError;
        }
        if (searching)
        {
            // To the next place the sync pattern stands with a whole header's bytes after it, or as far as the
            // window goes.
            const std::size_t places = bytes.size() < HEADER_SIZE ? 0 : bytes.size() - HEADER_SIZE + 1;
            std::size_t i = 0;
            while (i < places)
            {
                const void* hit = std::memchr(bytes.data() + i, kSyncFirst, places - i);
                if (hit == nullptr)
                {
                    i = places;
                    break;
                }
                i = static_cast<std::size_t>(static_cast<const std::uint8_t*>(hit) - bytes.data());
                if (bytes[i + 1] == kSyncSecond)
                {
                    break;
                }
                ++i;
            }
            at += i;
            skipped += i;
            m_skipped += i;
            if (skipped > max_skip)
            {
                m_next = at;
                m_searching = true;
                return NextHeader::TooFar;
            }
            if (cancel != nullptr && cancel->load(std::memory_order_relaxed))
            {
                m_next = at;
                m_searching = true;
                return NextHeader::Canceled;
            }
            if (i == places && places > 0)
            {
                continue;   // nothing in this window: the next one starts where it stopped
            }
            if (!peek(at, HEADER_SIZE + SEC_HEADER_SIZE, kSearchBytes, bytes))
            {
                return NextHeader::ReadError;
            }
        }
        if (bytes.size() < HEADER_SIZE)
        {
            m_next = at;
            return NextHeader::End;
        }
        switch (judge(bytes))
        {
        case HeaderVerdict::Header:
        {
            status = enI106Ch10SetPos(handle, static_cast<std::int64_t>(at));
            if (status == I106_OK)
            {
                status = enI106Ch10ReadNextHeaderFile(handle, &header);
            }
            if (status != I106_OK)
            {
                return status == I106_EOF ? NextHeader::End : NextHeader::ReadError;
            }
            m_next = at + header.ulPacketLen;
            return NextHeader::Ok;
        }
        case HeaderVerdict::CutSecondary:
            m_next = at;
            return NextHeader::End;
        case HeaderVerdict::BadChecksum:
            if (!searching)
            {
                return NextHeader::BadChecksum;
            }
            break;
        case HeaderVerdict::NoSync:
        case HeaderVerdict::TooShort:
            break;
        }
        // Not a header: the search goes on a byte further, as the library's did.
        searching = true;
        ++at;
        ++skipped;
        ++m_skipped;
    }
}

namespace {

/// irig106's enI106_SyncTime(handle, bFALSE, 0) - the first time packet after the file position sets the handle's time
/// reference, and the position is put back - with each time packet vetted before the decoder sees it (see
/// openRecording()).
EnI106Status syncTime(int handle, HeaderWalk& walk)
{
    const std::uint64_t start = walk.position();
    EnI106Status status = I106_OK;
    SuI106Ch10Header header{};
    std::vector<std::uint8_t> buffer;
    EnI106Status result = I106_TIME_NOT_FOUND;
    // Bounded both ways: the caller holds the setup lock, and nothing can cancel this.
    for (std::uint64_t packets = 0; packets < kMaxTimeSearchPackets; ++packets)
    {
        const std::uint64_t budget = kMaxOpenSkipBytes - std::min(kMaxOpenSkipBytes, walk.skippedBytes());
        const NextHeader next = walk.next(handle, header, status, nullptr, budget);
        if (next != NextHeader::Ok)
        {
            // The end of the file, or too far to a header: no time. A bad checksum or a failed read: irig106's word.
            result = next == NextHeader::BadChecksum ? I106_HEADER_CHKSUM_BAD
                   : next == NextHeader::ReadError   ? I106_READ_ERROR
                                                     : I106_TIME_NOT_FOUND;
            break;
        }
        if (header.ubyDataType != I106CH10_DTYPE_IRIG_TIME)
        {
            continue;
        }
        const PacketRead read = readPacketData(handle, header, 0, buffer, status);
        if (read == PacketRead::BadLength || (read == PacketRead::Ok && !timeF1Decodable(buffer)))
        {
            continue;   // a corrupt time packet: the next one sets the time
        }
        if (read != PacketRead::Ok)
        {
            break;      // too large to hold, or the read failed: as irig106's own sync, no time
        }
        SuIrig106Time time{};
        enI106_Decode_TimeF1(&header, buffer.data(), &time);
        enI106_SetRelTime(handle, &time, header.aubyRefTime);
        result = I106_OK;
        break;
    }
    walk.seek(start);
    status = enI106Ch10SetPos(handle, static_cast<std::int64_t>(start));
    return status == I106_OK ? result : status;
}

} // namespace

Failure openRecording(const Irig106SetupLock& setup_lock, const std::filesystem::path& path, int& handle,
                      HeaderWalk& walk, EnI106Status& status)
{
    assert(setup_lock.owns_lock());
    (void)setup_lock;

    // The path in the process code page: irig106 opens with the CRT's narrow open(), which reads that code page - UTF-8
    // under the UTF-8 code-page manifest (src/TmDq.App/app.manifest, assets/utf8codepage.manifest) merged into the app
    // and every test host. (UTF-8 bytes whatever the code page would fail for a path the other reader opened.)
    const std::string narrow_path = path.string();
    status = enI106Ch10Open(&handle, narrow_path.c_str(), I106_READ);
    if (status != I106_OK && status != I106_OPEN_WARNING)
    {
        return Failure::Open;
    }
    if (!walk.open(path))
    {
        enI106Ch10Close(handle);   // under the setup lock, as a close has to be
        return Failure::Open;
    }

    // Establishes the time reference that enI106_Rel2IrigTime() converts relative header timestamps with.
    status = syncTime(handle, walk);
    return status == I106_OK ? Failure::None : Failure::TimeSync;
}

Failure readTmats(const Irig106SetupLock& setup_lock, int handle, HeaderWalk& walk, SuI106Ch10Header& header,
                  std::vector<std::uint8_t>& buffer, SuTmatsInfo& tmats, EnI106Status& status)
{
    assert(setup_lock.owns_lock());
    (void)setup_lock;

    // A valid Chapter 10 file's first packet is TMATS, which enumerates every channel; a file that does not begin with
    // one is not a processable stream.
    if (walk.next(handle, header, status, nullptr, kMaxOpenSkipBytes) != NextHeader::Ok)
    {
        return Failure::FirstHeader;
    }
    if (header.ubyDataType != I106CH10_DTYPE_TMATS)
    {
        return Failure::NotTmats;
    }
    // The decoder reads the channel-specific word, then ulDataLen - 4 bytes of text: both must be inside the packet.
    switch (readPacketData(handle, header, static_cast<std::uint32_t>(sizeof(SuTmats_ChanSpec)), buffer, status))
    {
    case PacketRead::Ok:
        break;
    case PacketRead::Memory:
        return Failure::Memory;
    case PacketRead::ReadError:
        return Failure::ReadTmats;
    case PacketRead::BadLength:
        return Failure::TmatsLength;
    }
    // The text is vetted before the decoder sees it: it copies a code name into buffers it never measures it against.
    const std::span<const std::uint8_t> text(buffer.data() + sizeof(SuTmats_ChanSpec),
                                             header.ulDataLen - sizeof(SuTmats_ChanSpec));
    if (!tmatsDecodable(text))
    {
        return Failure::TmatsText;
    }
    status = enI106_Decode_Tmats(&header, buffer.data(), &tmats);
    return status == I106_OK ? Failure::None : Failure::DecodeTmats;
}

} // namespace ch10setup
