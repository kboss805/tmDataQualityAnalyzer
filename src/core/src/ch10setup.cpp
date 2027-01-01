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

#include <fcntl.h>
#ifdef _WIN32
#include <io.h>
#include <share.h>
#include <sys/stat.h>
#else
#include <unistd.h>
#endif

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

namespace {

/// The checks both reads make before anything is read, and the buffer grown to the packet's length.
PacketRead readyFor(const SuI106Ch10Header& header, std::uint32_t min_data_length, std::vector<std::uint8_t>& buffer)
{
    const auto required = static_cast<std::size_t>(header.ulPacketLen);
    if (required > static_cast<std::size_t>(PCMConstants::kMaxPacketBufferSize))
    {
        return PacketRead::TooLarge;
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
    return PacketRead::Ok;
}

} // namespace

PacketRead readPacketData(int handle, const SuI106Ch10Header& header, std::uint32_t min_data_length,
                          std::vector<std::uint8_t>& buffer, EnI106Status& status)
{
    const PacketRead ready = readyFor(header, min_data_length, buffer);
    if (ready != PacketRead::Ok)
    {
        return ready;
    }
    status = enI106Ch10ReadData(handle, static_cast<unsigned long>(buffer.size()), buffer.data());
    return status == I106_OK ? PacketRead::Ok : PacketRead::ReadError;
}

PacketRead readPacketData(HeaderWalk& walk, const SuI106Ch10Header& header, std::uint32_t min_data_length,
                          std::vector<std::uint8_t>& buffer)
{
    const PacketRead ready = readyFor(header, min_data_length, buffer);
    if (ready != PacketRead::Ok)
    {
        return ready;
    }
    return walk.readData(header, std::span<std::uint8_t>(buffer).first(bodyLength(header))) ? PacketRead::Ok
                                                                                           : PacketRead::ReadError;
}

std::span<const std::uint8_t> packetData(const SuI106Ch10Header& header, std::span<const std::uint8_t> buffer)
{
    return buffer.first(std::min<std::size_t>(header.ulDataLen, buffer.size()));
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
        return data.size() >= kTimeF1DateBytes;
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
HeaderVerdict judge(std::span<const std::uint8_t> bytes, SuI106Ch10Header& header)
{
    assert(bytes.size() >= HEADER_SIZE);
    header = SuI106Ch10Header{};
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

/// What a read where a header is due takes when it is not a block: the header, its secondary header, and little more. A
/// page of it cost a tenth of a run's time on the throughput benchmark, most headers being those of packets skipped.
constexpr std::size_t kPeekBytes = 64;
/// How many packets the average of what is skipped looks back over, about.
constexpr std::uint64_t kSkipAveragePackets = 16;
/// What a search reads at a time.
constexpr std::size_t kSearchBytes = 1024 * 1024;
/// The sync pattern's two bytes as they are in the file.
constexpr std::uint8_t kSyncFirst = IRIG106_SYNC & 0xFF;
constexpr std::uint8_t kSyncSecond = IRIG106_SYNC >> 8;

} // namespace

bool HeaderWalk::open(const std::filesystem::path& path)
{
    close();
#ifdef _WIN32
    // Shared as irig106's own handle on the file is: nothing is denied to anyone.
    if (_wsopen_s(&m_fd, path.c_str(), _O_RDONLY | _O_BINARY, _SH_DENYNO, _S_IREAD) != 0)
    {
        m_fd = -1;
    }
#else
    m_fd = ::open(path.c_str(), O_RDONLY);
#endif
    return m_fd >= 0;
}

void HeaderWalk::close()
{
    if (m_fd >= 0)
    {
#ifdef _WIN32
        _close(m_fd);
#else
        ::close(m_fd);
#endif
        m_fd = -1;
    }
    m_window.clear();
    m_window_at = 0;
    m_window_ends_file = false;
    m_in_at = kNowhere;
    m_last = 0;
    m_next = 0;
    m_searching = false;
    m_skipped = 0;
    m_unread = 0;
    m_skip_average = 0;
}

std::size_t HeaderWalk::readSize() const
{
    return m_skip_average < kSkipWorthAReadBytes ? kBlockBytes : kPeekBytes;
}

bool HeaderWalk::peek(std::uint64_t offset, std::size_t want, std::size_t refill,
                      std::span<const std::uint8_t>& bytes)
{
    const std::uint64_t window_end = m_window_at + m_window.size();
    const bool inside = offset >= m_window_at && offset <= window_end;
    if (!inside || (window_end - offset < want && !m_window_ends_file))
    {
        std::size_t size = std::max(want, refill);
        m_window.resize(size);
        std::size_t got = readAt(offset, m_window);
        if (got == kReadFailed && size > want)
        {
            size = want;
            m_window.resize(size);
            got = readAt(offset, m_window);
        }
        if (got == kReadFailed)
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

std::size_t HeaderWalk::readAt(std::uint64_t offset, std::span<std::uint8_t> out)
{
    if (m_fd < 0)
    {
        return kReadFailed;
    }
    // No seek when the file stands there already, which is every read of a packet that follows the one before it.
    if (m_in_at != offset)
    {
        m_in_at = kNowhere;
#ifdef _WIN32
        const bool sought = _lseeki64(m_fd, static_cast<std::int64_t>(offset), SEEK_SET) >= 0;
#else
        const bool sought = ::lseek(m_fd, static_cast<off_t>(offset), SEEK_SET) >= 0;
#endif
        if (!sought)
        {
            return kReadFailed;
        }
    }
    // Until the span is full or the file ends: one read may give less than was asked, and takes an int at most.
    std::size_t got = 0;
    while (got < out.size())
    {
        const std::size_t ask = std::min<std::size_t>(out.size() - got, std::size_t{1} << 30);
#ifdef _WIN32
        const auto n = static_cast<std::int64_t>(_read(m_fd, out.data() + got, static_cast<unsigned>(ask)));
#else
        const auto n = static_cast<std::int64_t>(::read(m_fd, out.data() + got, ask));
#endif
        if (n < 0)
        {
            m_in_at = kNowhere;
            return kReadFailed;
        }
        if (n == 0)
        {
            break;
        }
        got += static_cast<std::size_t>(n);
    }
    m_in_at = offset + got;
    return got;
}

bool HeaderWalk::readData(const SuI106Ch10Header& header, std::span<std::uint8_t> out)
{
    m_unread = 0;
    const std::uint64_t from = m_last + headerLength(header);
    // What the window holds of it (a small packet whole), then the rest from the file.
    std::size_t have = 0;
    const std::uint64_t window_end = m_window_at + m_window.size();
    if (from >= m_window_at && from < window_end)
    {
        have = std::min(out.size(), static_cast<std::size_t>(window_end - from));
        std::memcpy(out.data(), m_window.data() + static_cast<std::size_t>(from - m_window_at), have);
    }
    if (have == out.size())
    {
        return true;
    }
    return readAt(from + have, out.subspan(have)) == out.size() - have;
}

NextHeader HeaderWalk::next(int handle, SuI106Ch10Header& header, EnI106Status& status,
                            const std::atomic<bool>* cancel, std::uint64_t max_skip)
{
    const NextHeader found = next(header, cancel, max_skip);
    if (found != NextHeader::Ok)
    {
        return found;
    }
    // The library reads the header it was found for, so that its own read of the data follows.
    status = enI106Ch10SetPos(handle, static_cast<std::int64_t>(m_last));
    if (status == I106_OK)
    {
        status = enI106Ch10ReadNextHeaderFile(handle, &header);
    }
    if (status != I106_OK)
    {
        return status == I106_EOF ? NextHeader::End : NextHeader::ReadError;
    }
    return NextHeader::Ok;
}

NextHeader HeaderWalk::next(SuI106Ch10Header& header, const std::atomic<bool>* cancel, std::uint64_t max_skip)
{
    // One packet weighs no more than a block: a length of gigabytes would hold the average up for hundreds.
    m_skip_average = (m_skip_average * (kSkipAveragePackets - 1) + std::min<std::uint64_t>(m_unread, kBlockBytes))
                   / kSkipAveragePackets;
    std::uint64_t at = m_next;
    std::uint64_t skipped = 0;
    bool searching = m_searching;   // a search that was canceled or gave up goes on where it stopped
    m_searching = false;
    while (true)
    {
        std::span<const std::uint8_t> bytes;
        if (!peek(at, HEADER_SIZE + SEC_HEADER_SIZE, searching ? kSearchBytes : readSize(), bytes))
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
        switch (judge(bytes, header))
        {
        case HeaderVerdict::Header:
            m_last = at;
            m_next = at + header.ulPacketLen;
            m_unread = bodyLength(header);
            return NextHeader::Ok;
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
        if (read == PacketRead::BadLength || (read == PacketRead::Ok && !timeF1Decodable(packetData(header, buffer))))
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
    case PacketRead::TooLarge:   // corrupt, as a data length that does not fit is: not the machine out of memory
        return Failure::TmatsLength;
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
