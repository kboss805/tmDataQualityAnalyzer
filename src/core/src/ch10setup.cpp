/**
 * @file ch10setup.cpp
 * @brief Implementation of the steps both Chapter 10 readers start a recording with.
 */

#include "ch10setup.h"

#include <cassert>
#include <cstddef>
#include <cstdlib>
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

/// irig106's enI106_SyncTime(handle, bFALSE, 0) - the first time packet after the file position sets the handle's time
/// reference, and the position is put back - with each time packet vetted before the decoder sees it (see
/// openRecording()).
EnI106Status syncTime(int handle)
{
    std::int64_t start = 0;
    EnI106Status status = enI106Ch10GetPos(handle, &start);
    if (status != I106_OK)
    {
        return status;
    }
    SuI106Ch10Header header{};
    std::vector<std::uint8_t> buffer;
    EnI106Status result = I106_TIME_NOT_FOUND;
    while (true)
    {
        status = enI106Ch10ReadNextHeaderFile(handle, &header);
        if (status != I106_OK)
        {
            result = status == I106_EOF ? I106_TIME_NOT_FOUND : status;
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
    status = enI106Ch10SetPos(handle, start);
    return status == I106_OK ? result : status;
}

} // namespace

Failure openRecording(const Irig106SetupLock& setup_lock, const std::filesystem::path& path, int& handle,
                      EnI106Status& status)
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

    // Establishes the time reference that enI106_Rel2IrigTime() converts relative header timestamps with.
    status = syncTime(handle);
    return status == I106_OK ? Failure::None : Failure::TimeSync;
}

Failure readTmats(const Irig106SetupLock& setup_lock, int handle, SuI106Ch10Header& header,
                  std::vector<std::uint8_t>& buffer, SuTmatsInfo& tmats, EnI106Status& status)
{
    assert(setup_lock.owns_lock());
    (void)setup_lock;

    // A valid Chapter 10 file's first packet is TMATS, which enumerates every channel; a file that does not begin with
    // one is not a processable stream.
    status = enI106Ch10ReadNextHeader(handle, &header);
    if (status != I106_OK)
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
