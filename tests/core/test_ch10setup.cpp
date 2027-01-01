// ch10setup: the steps both Chapter 10 readers start a recording with, tested directly (follow-up audit B9 and S3).
//
// The two readers used to write these steps out each, and had come to differ about what irig106 only warns about, about
// how big a packet may be, and about a TMATS that would not read. Here each step is given a file that fails it, and the
// reader tests hold the two readers to the same answer.

#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <set>
#include <span>
#include <string>
#include <vector>

#ifndef NOMINMAX
#  define NOMINMAX
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "chapter10reader.h"
#include "ch10packetwriter.h"
#include "ch10setup.h"
#include "constants.h"
#include "doctest.h"
#include "i106_decode_time.h"
#include "i106_time.h"
#include "irig106lock.h"
#include "test_support.h"

using namespace tmdq_test;
using ch10setup::Failure;
using ch10setup::PacketRead;

namespace {

/// A recording opened for a test, and the state a setup fills; closes the handle and frees the TMATS when it goes.
struct Setup
{
    int                       handle = -1;
    bool                      open = false;
    Irig106::EnI106Status     status = Irig106::I106_OK;
    Irig106::SuI106Ch10Header header{};
    std::vector<std::uint8_t> buffer;
    Irig106::SuTmatsInfo      tmats{};
    ch10setup::HeaderWalk     walk;

    Setup() = default;
    Setup(const Setup&) = delete;
    Setup& operator=(const Setup&) = delete;

    ~Setup()
    {
        const auto lock = lockIrig106Setup();
        if (open)
        {
            Irig106::enI106Ch10Close(handle);
        }
        Irig106::enI106_Free_TmatsInfo(&tmats);
    }

    /// Opens @p path; remembers that a handle is open for every answer but a failed open.
    Failure openRecording(const fs::path& path)
    {
        const auto lock = lockIrig106Setup();
        const Failure failure = ch10setup::openRecording(lock, path, handle, walk, status);
        open = (failure != Failure::Open);
        return failure;
    }

    Failure readTmats()
    {
        const auto lock = lockIrig106Setup();
        return ch10setup::readTmats(lock, handle, walk, header, buffer, tmats, status);
    }
};

} // namespace

TEST_CASE("Ch10Setup: every failure has words of its own, and no failure has none")
{
    std::set<std::string> seen;
    for (const Failure f : {Failure::Open, Failure::TimeSync, Failure::FirstHeader, Failure::NotTmats, Failure::Memory,
                            Failure::ReadTmats, Failure::TmatsLength, Failure::TmatsText, Failure::DecodeTmats})
    {
        const std::string words = ch10setup::describe(f);
        CHECK(!words.empty());
        CHECK(seen.insert(words).second);
    }
    CHECK(std::string(ch10setup::describe(Failure::None)).empty());
}

TEST_CASE("Ch10Setup: a recording opens, syncs time, and its first packet is read and decoded")
{
    Setup s;
    REQUIRE(s.openRecording(recordingFile("step_cal, example.ch10")) == Failure::None);
    REQUIRE(s.readTmats() == Failure::None);
    CHECK(s.header.ubyDataType == I106CH10_DTYPE_TMATS);
    CHECK(s.buffer.size() >= s.header.ulPacketLen);
    CHECK(s.tmats.psuFirstRRecord != nullptr);
    CHECK(s.tmats.psuFirstGRecord != nullptr);
}

TEST_CASE("Ch10Setup: a file that will not open is Open, and a file cut inside its first header is TimeSync")
{
    const std::string all = readBytes(recordingFile("step_cal, example.ch10"));
    TempDir dir;

    SUBCASE("missing")
    {
        Setup s;
        CHECK(s.openRecording(dir.file("absent.ch10")) == Failure::Open);
        CHECK(!s.open);
    }
    SUBCASE("text")
    {
        const fs::path path = dir.file("text.ch10");
        writeBytes(path, "this is not a recording\n");
        Setup s;
        CHECK(s.openRecording(path) == Failure::Open);
    }
    SUBCASE("empty")
    {
        const fs::path path = dir.file("empty.ch10");
        writeBytes(path, "");
        Setup s;
        CHECK(s.openRecording(path) == Failure::Open);
    }
    SUBCASE("cut inside the first header: irig106 only warns, so the file opens and time cannot be established")
    {
        const fs::path path = dir.file("short.ch10");
        writeBytes(path, all.substr(0, 10));
        Setup s;
        CHECK(s.openRecording(path) == Failure::TimeSync);
        CHECK(s.open);   // a handle was opened and is the caller's to close
    }
}

TEST_CASE("Ch10Setup: a file whose first packet is not TMATS opens, and the next step says what is wrong")
{
    // irig106 answers "open warning" for it, and opens the file; refusing the warning would report every such file as
    // unopenable instead of saying that it has no TMATS first.
    const std::string all = readBytes(recordingFile("step_cal, example.ch10"));
    const std::uint32_t first = firstPacketLength(all);
    REQUIRE((first > 200 && first < all.size()));
    TempDir dir;
    const fs::path path = dir.file("no-tmats-first.ch10");
    writeBytes(path, all.substr(first));

    Setup s;
    CHECK(s.openRecording(path) == Failure::None);
    CHECK(s.readTmats() == Failure::NotTmats);
    CHECK(s.tmats.psuFirstRRecord == nullptr);   // nothing was decoded
}

TEST_CASE("Ch10Setup: a file with a header and nothing after it has no first packet to read")
{
    const std::string all = readBytes(recordingFile("step_cal, example.ch10"));
    const std::uint32_t first = firstPacketLength(all);
    TempDir dir;
    const fs::path path = dir.file("only-tmats.ch10");
    writeBytes(path, all.substr(0, first));

    // The time-sync step reads on past the TMATS packet to find a time packet, and there is none.
    Setup s;
    CHECK(s.openRecording(path) == Failure::TimeSync);
}

TEST_CASE("Ch10Setup: a packet longer than a buffer may grow to is refused, not allocated")
{
    Irig106::SuI106Ch10Header header{};
    header.ulPacketLen = static_cast<std::uint32_t>(PCMConstants::kMaxPacketBufferSize) + 1;
    std::vector<std::uint8_t> buffer(10);
    Irig106::EnI106Status status = Irig106::I106_OK;

    // No handle is given (-1): the refusal comes before the read, so there is nothing for it to touch.
    CHECK(ch10setup::readPacketData(-1, header, 0, buffer, status) == PacketRead::TooLarge);
    CHECK(buffer.size() == 10);
    CHECK(status == Irig106::I106_OK);
}

TEST_CASE("Ch10Setup: a packet that cannot be read is a read error, and one that can is read whole")
{
    Setup s;
    REQUIRE(s.openRecording(recordingFile("step_cal, example.ch10")) == Failure::None);
    {
        const auto lock = lockIrig106Setup();
        REQUIRE(Irig106::enI106Ch10ReadNextHeader(s.handle, &s.header) == Irig106::I106_OK);
    }
    s.buffer.assign(4, 0);   // too small: it has to grow to the packet
    CHECK(ch10setup::readPacketData(s.handle, s.header, 0, s.buffer, s.status) == PacketRead::Ok);
    CHECK(s.buffer.size() >= s.header.ulPacketLen);

    // The data of that packet is read; asking again, with no header read in between, is not a packet.
    CHECK(ch10setup::readPacketData(s.handle, s.header, 0, s.buffer, s.status) == PacketRead::ReadError);
}

TEST_CASE("Ch10Setup: a packet's body is what follows its header, the secondary header included")
{
    Irig106::SuI106Ch10Header header{};
    header.ulPacketLen = 100;
    CHECK(ch10setup::bodyLength(header) == 76);
    header.ubyPacketFlags = I106CH10_PFLAGS_SEC_HEADER;
    CHECK(ch10setup::bodyLength(header) == 64);
    header.ulPacketLen = 30;   // shorter than its own two headers: nothing follows them
    CHECK(ch10setup::bodyLength(header) == 0);
}

TEST_CASE("Ch10Setup: a data length that does not fit its packet is refused before anything is read")
{
    // irig106 reads the packet length's worth and checks the data length against nothing; the decoders and the reader's
    // copy of a PCM packet then trust the data length. No handle is given (-1): a refusal comes before the read, and a
    // header that passes goes on to the read, which a handle of -1 fails.
    struct Row
    {
        const char* name;
        std::uint32_t packet;
        std::uint8_t flags;
        std::uint32_t data;
        std::uint32_t floor;
        PacketRead result;
    };
    const Row rows[] = {
        {"all of the body",                    100, 0,                          76, 0, PacketRead::ReadError},
        {"one byte past the body",             100, 0,                          77, 0, PacketRead::BadLength},
        {"the whole packet",                   100, 0,                         100, 0, PacketRead::BadLength},
        {"four billion",                       100, 0,                  0xFFFFFFF0u, 0, PacketRead::BadLength},
        {"past a secondary header's body",     100, I106CH10_PFLAGS_SEC_HEADER, 65, 0, PacketRead::BadLength},
        {"all of a secondary header's body",   100, I106CH10_PFLAGS_SEC_HEADER, 64, 0, PacketRead::ReadError},
        {"a packet shorter than its header",    20, 0,                           0, 0, PacketRead::BadLength},
        {"below the type's floor",             100, 0,                           3, 4, PacketRead::BadLength},
        {"at the type's floor",                100, 0,                           4, 4, PacketRead::ReadError},
        {"none, and no floor",                 100, 0,                           0, 0, PacketRead::ReadError},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        Irig106::SuI106Ch10Header header{};
        header.ulPacketLen = row.packet;
        header.ubyPacketFlags = row.flags;
        header.ulDataLen = row.data;
        std::vector<std::uint8_t> buffer(10);
        Irig106::EnI106Status status = Irig106::I106_OK;
        CHECK(ch10setup::readPacketData(-1, header, row.floor, buffer, status) == row.result);
        if (row.result == PacketRead::BadLength)
        {
            CHECK(buffer.size() == 10);   // nothing allocated for it
            CHECK(status == Irig106::I106_OK);
        }
    }
}

TEST_CASE("Ch10Setup: a TMATS packet whose data length does not fit it is refused, not decoded")
{
    // The TMATS decoder reads ulDataLen - 4 bytes of text from the buffer: past the packet, or, under four, four
    // billion.
    const std::string all = readBytes(recordingFile("step_cal, example.ch10"));
    const std::uint32_t first = firstPacketLength(all);
    REQUIRE(first > 200);
    const std::uint32_t body = first - 24;   // step_cal's TMATS packet has no secondary header

    struct Row { const char* name; std::uint32_t data; Failure failure; };
    const Row rows[] = {
        {"one byte past the packet", body + 1, Failure::TmatsLength},
        {"far past the packet",      body + 100000, Failure::TmatsLength},
        {"shorter than its channel-specific word", 2, Failure::TmatsLength},
        {"all of the packet",        body, Failure::None},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        std::string bytes = all;
        setPacketDataLength(bytes, 0, row.data);
        TempDir dir;
        const fs::path path = dir.file("corrupt-tmats.ch10");
        writeBytes(path, bytes);

        Setup s;
        REQUIRE(s.openRecording(path) == Failure::None);
        CHECK(s.readTmats() == row.failure);
        if (row.failure != Failure::None)
        {
            CHECK(s.tmats.psuFirstRRecord == nullptr);   // nothing was decoded
        }
    }
}

// ---------------------------------------------------------------------------
// Time Format 1: a day of year irig106's decoder looks up in a table without checking it (the ch10 fuzz target's find)
// ---------------------------------------------------------------------------

namespace {

/// A Time Format 1 packet's first ten data bytes: the channel-specific word (leap-year bit 8, date-format bit 9) and a
/// day-format message whose third word holds the day's BCD digits.
std::array<std::uint8_t, ch10setup::kTimeF1DayBytes> timeF1Data(bool leap, bool dmy, unsigned hundreds, unsigned tens,
                                                                 unsigned units)
{
    std::array<std::uint8_t, ch10setup::kTimeF1DayBytes> d{};
    d[1] = static_cast<std::uint8_t>((leap ? 0x01 : 0) | (dmy ? 0x02 : 0));
    d[8] = static_cast<std::uint8_t>((tens << 4) | units);
    d[9] = static_cast<std::uint8_t>(hundreds);
    return d;
}

/// The offsets of a recording's time packets (data type 0x11), walking its headers by their packet lengths.
std::vector<std::size_t> timePacketOffsets(const std::string& bytes)
{
    std::vector<std::size_t> offsets;
    std::size_t offset = 0;
    while (offset + 24 <= bytes.size())
    {
        std::uint32_t length = 0;
        std::memcpy(&length, bytes.data() + offset + 4, 4);
        REQUIRE(length >= 24);
        if (static_cast<std::uint8_t>(bytes[offset + 15]) == I106CH10_DTYPE_IRIG_TIME)
        {
            offsets.push_back(offset);
        }
        offset += length;
    }
    return offsets;
}

/// Makes the time packet at @p offset a day-format one whose day digits are @p hundreds, @p tens and @p units. The
/// header is untouched, so its checksum still holds (step_cal's data checksum is not one irig106 reads).
void setDayDigits(std::string& bytes, std::size_t offset, unsigned hundreds, unsigned tens, unsigned units)
{
    const std::size_t data = offset + 24;
    bytes[data + 1] = static_cast<char>(static_cast<std::uint8_t>(bytes[data + 1]) & ~0x02);   // day format
    bytes[data + 8] = static_cast<char>((tens << 4) | units);
    bytes[data + 9] = static_cast<char>(hundreds);
}

/// What irig106 decodes the time packet at @p offset of @p bytes to.
Irig106::SuIrig106Time decodeTimePacket(const std::string& bytes, std::size_t offset)
{
    std::vector<std::uint8_t> data(bytes.begin() + static_cast<std::ptrdiff_t>(offset + 24),
                                   bytes.begin() + static_cast<std::ptrdiff_t>(offset + 24 + 12));
    REQUIRE(ch10setup::timeF1Decodable(data));
    Irig106::SuI106Ch10Header header{};
    Irig106::SuIrig106Time time{};
    Irig106::enI106_Decode_TimeF1(&header, data.data(), &time);
    return time;
}

/// The time the open handle's reference gives the header at @p offset of @p bytes.
Irig106::SuIrig106Time referenceTime(int handle, const std::string& bytes, std::size_t offset)
{
    std::array<std::uint8_t, 6> relative{};
    std::memcpy(relative.data(), bytes.data() + offset + 16, relative.size());
    Irig106::SuIrig106Time time{};
    REQUIRE(Irig106::enI106_Rel2IrigTime(handle, relative.data(), &time) == Irig106::I106_OK);
    return time;
}

} // namespace

TEST_CASE("Ch10Setup: a Time Format 1 day irig106's tables do not hold is refused before the decoder sees it")
{
    // The decoder's table has 366 days (0 to 365), 367 in a leap year; the hundreds digit has two bits, the tens and
    // units four, so 999 and digits of 10 to 15 can be written.
    struct Row { const char* name; bool leap; bool dmy; unsigned h, t, u; bool decodable; };
    const Row rows[] = {
        {"day 000, which some vendors write",  false, false, 0, 0, 0,  true},
        {"day 001",                            false, false, 0, 0, 1,  true},
        {"day 365",                            false, false, 3, 6, 5,  true},
        {"day 366 in a year that is not leap", false, false, 3, 6, 6,  false},
        {"day 366 in a leap year",             true,  false, 3, 6, 6,  true},
        {"day 367 in a leap year",             true,  false, 3, 6, 7,  false},
        {"day 399",                            true,  false, 3, 9, 9,  false},
        {"a units digit of 10 (day 010)",      false, false, 0, 0, 10, false},
        {"a tens digit of 13 (day 139)",       true,  false, 0, 13, 9, false},
        {"the crash input's day: 3, 13, 9",    false, false, 3, 13, 9, false},
        {"a units digit of 15 (day 105)",      false, false, 0, 9, 15, false},
        {"day-month-year, any digits",         false, true,  3, 15, 15, true},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        const auto data = timeF1Data(row.leap, row.dmy, row.h, row.t, row.u);
        std::vector<std::uint8_t> buffer(data.begin(), data.end());
        if (row.dmy)
        {
            buffer.resize(ch10setup::kTimeF1DateBytes);   // its fourth word
        }
        CHECK(ch10setup::timeF1Decodable(buffer) == row.decodable);
        if (row.decodable)
        {
            // What is accepted decodes inside the tables (AddressSanitizer stops the run here if it does not).
            buffer.resize(ch10setup::kTimeF1DateBytes);
            Irig106::SuI106Ch10Header header{};
            Irig106::SuIrig106Time time{};
            CHECK(Irig106::enI106_Decode_TimeF1(&header, buffer.data(), &time) == Irig106::I106_OK);
        }
    }

    const auto data = timeF1Data(false, false, 0, 0, 1);
    CHECK_FALSE(ch10setup::timeF1Decodable(std::span(data).first(ch10setup::kTimeF1DayBytes - 1)));
    std::vector<std::uint8_t> date(ch10setup::kTimeF1DateBytes);
    date[1] = 0x02;   // day-month-year: a fourth word
    CHECK(ch10setup::timeF1Decodable(date));
    CHECK_FALSE(ch10setup::timeF1Decodable(std::span(date).first(ch10setup::kTimeF1DateBytes - 1)));

    // A packet's data ends where its header says, or where the buffer does.
    Irig106::SuI106Ch10Header header{};
    header.ulDataLen = 4;
    CHECK(ch10setup::packetData(header, date).size() == 4);
    header.ulDataLen = 400;
    CHECK(ch10setup::packetData(header, date).size() == date.size());
}

TEST_CASE("Ch10Setup: a PCM word length irig106 would loop on is refused; 1 to 64 bits, as atol reads them, are not")
{
    // Set_Attributes_PcmF1 reads P-x\F1 with atol into an unsigned count and turns once per bit: -4 is four billion
    // turns. What is accepted is what atol makes of the text, the library's own reading of it.
    struct Row
    {
        const char* text;
        bool decodable;
    };
    const Row rows[] = {
        {"32", true},      {"1", true},         {"64", true},       {" 16", true},  {"16 bits", true},
        {"0", false},      {"65", false},       {"-4", false},      {"", false},    {"FW", false},
        {"-4-1:FW", false},   // the tmats fuzz target's F1, 8 s of setup
        {"99999999", false},
    };
    for (const Row& row : rows)
    {
        INFO("F1: \"" << row.text << '"');
        CHECK(ch10setup::pcmWordLengthDecodable(row.text) == row.decodable);
    }
}

TEST_CASE("Ch10Setup: time is set by the first time packet whose day can be decoded, and none is TimeSync")
{
    const std::string original = readBytes(recordingFile("step_cal, example.ch10"));
    const std::vector<std::size_t> times = timePacketOffsets(original);
    REQUIRE(times.size() > 3);
    TempDir dir;

    SUBCASE("the first time packet in day format, a day that is one: it sets the time")
    {
        std::string bytes = original;
        setDayDigits(bytes, times[0], 0, 0, 1);
        const fs::path path = dir.file("day-001.ch10");
        writeBytes(path, bytes);
        Setup s;
        REQUIRE(s.openRecording(path) == Failure::None);
        const auto expected = decodeTimePacket(bytes, times[0]);
        const auto got = referenceTime(s.handle, bytes, times[0]);
        CHECK(got.ulSecs == expected.ulSecs);
        CHECK(got.ulFrac == expected.ulFrac);
        CHECK(s.readTmats() == Failure::None);   // and the file is put back at its start
    }
    SUBCASE("the first time packet's day past the year: skipped, and the second sets the time")
    {
        std::string bytes = original;
        setDayDigits(bytes, times[0], 3, 9, 9);
        const fs::path path = dir.file("day-399.ch10");
        writeBytes(path, bytes);
        Setup s;
        REQUIRE(s.openRecording(path) == Failure::None);
        const auto expected = decodeTimePacket(bytes, times[1]);
        const auto got = referenceTime(s.handle, bytes, times[1]);
        CHECK(got.ulSecs == expected.ulSecs);
        CHECK(got.ulFrac == expected.ulFrac);
        CHECK(s.readTmats() == Failure::None);
    }
    SUBCASE("the first time packet too short for its time: skipped, and the second sets the time")
    {
        std::string bytes = original;
        setPacketDataLength(bytes, times[0], 9);
        const fs::path path = dir.file("short-time.ch10");
        writeBytes(path, bytes);
        Setup s;
        REQUIRE(s.openRecording(path) == Failure::None);
        const auto expected = decodeTimePacket(bytes, times[1]);
        const auto got = referenceTime(s.handle, bytes, times[1]);
        CHECK(got.ulSecs == expected.ulSecs);
        CHECK(got.ulFrac == expected.ulFrac);
    }
    SUBCASE("every time packet's day out of range: no time, as for a recording with no time packet")
    {
        std::string bytes = original;
        for (const std::size_t at : times)
        {
            setDayDigits(bytes, at, 0, 0, 15);
        }
        const fs::path path = dir.file("no-good-day.ch10");
        writeBytes(path, bytes);
        Setup s;
        CHECK(s.openRecording(path) == Failure::TimeSync);
        CHECK(s.status == Irig106::I106_TIME_NOT_FOUND);
    }
}

TEST_CASE("Ch10Setup: the ch10 fuzz target's time packet with day 439 is refused, not read past the table")
{
    // The input libFuzzer found (2026-12-19), kept as a seed: its one time packet's day is 3, 13, 9. irig106's own
    // time sync read the 440th entry of a 366-entry table; the core's skips the packet and finds no other.
    Chapter10Reader reader;
    CHECK_FALSE(reader.loadChannels(repoFile("tests/fuzz/seeds/ch10/timef1_day_439.ch10")));
    CHECK(reader.lastError() == ch10setup::describe(Failure::TimeSync));
}

// ---------------------------------------------------------------------------
// TMATS text: code names irig106's decoder copies into buffers it never measures them against (found by reading,
// 2026-12-29: version 4.0.0 crashed on opening a recording made of the first two texts below)
// ---------------------------------------------------------------------------

namespace {

std::span<const std::uint8_t> bytesOf(const std::string& text)
{
    return {reinterpret_cast<const std::uint8_t*>(text.data()), text.size()};
}

/// A recording whose TMATS packet carries @p text, and one Time Format 1 packet (2026-09-09, day-month-year) for the
/// time sync: the least a setup reads.
std::string tmatsRecording(const std::string& text)
{
    std::vector<std::uint8_t> data{0x08, 0x00, 0x00, 0x00};   // the channel-specific word: Chapter 10 version 8
    data.insert(data.end(), text.begin(), text.end());
    ch10write::PacketHeader tmats;
    tmats.dataTypeVersion = 0x04;
    tmats.dataType        = ch10write::kDataTypeTmats;
    ch10write::PacketHeader time;
    time.channelId       = 1;
    time.dataTypeVersion = 0x02;
    time.dataType        = 0x11;
    time.relativeTime    = 0x000205CFC3E2;
    constexpr std::uint8_t kTimeData[] = {0x01, 0x02, 0x00, 0x00, 0x00, 0x47, 0x11, 0x23, 0x09, 0x09, 0x26, 0x20};
    std::vector<std::uint8_t> recording;
    ch10write::appendPacket(recording, tmats, data);
    ch10write::appendPacket(recording, time, kTimeData);
    return {recording.begin(), recording.end()};
}

} // namespace

TEST_CASE("Ch10Setup: a TMATS code name is held to a length the decoder's buffers hold, a value to none")
{
    const std::size_t most = ch10setup::kMaxTmatsCodeNameLength;
    struct Row
    {
        const char* name;
        std::string text;
        bool decodable;
    };
    const Row rows[] = {
        {"no text", "", true},
        {"an attribute", "G\\PN:x;", true},
        {"a name at the limit", "R-1\\" + std::string(most - 4, 'A') + ":x;", true},
        {"a name one past it", "R-1\\" + std::string(most - 3, 'A') + ":x;", false},
        {"the stack buffers' name (2004 to 2148 characters)", "G\\" + std::string(2100, 'A') + ":x;", false},
        {"the heap block's name (2149 and more)", std::string(6000, 'A') + ":x;", false},
        {"a long name after good attributes", "G\\PN:x;R-1\\ID:y;" + std::string(300, 'A') + ":x;", false},
        {"a long name with no semicolon after it", std::string(300, 'A') + ":x", false},
        {"line breaks are dropped before a name is measured",
         "R-1\\" + std::string(most - 4, 'A') + "\r\n\r\n:x;", true},
        {"line breaks do not shorten a name", std::string(200, 'A') + "\r\n" + std::string(200, 'A') + ":x;", false},
        {"colons before a name are skipped, as strtok skips them", ":::" + std::string(300, 'A') + ":x;", false},
        {"colons before a name are not part of it", ":::R-1\\" + std::string(most - 4, 'A') + ":x;", true},
        {"a value of any length", "G\\COM:" + std::string(100000, 'A') + ";", true},
        {"a value with colons in it", "G\\COM:" + std::string(3000, 'A') + ":" + std::string(3000, 'B') + ";", true},
        {"no colon: nothing the decoder keeps", std::string(100000, 'A') + ";", true},
        {"no colon before the semicolon, a long run after it", "abc;" + std::string(300, 'A') + ":x;", false},
        {"a zero byte does not end a name here", std::string(100, 'A') + std::string(1, '\0')
                                                      + std::string(200, 'A') + ":x;", false},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        CHECK(ch10setup::tmatsDecodable(bytesOf(row.text)) == row.decodable);
    }
}

TEST_CASE("Ch10Setup: a G attribute the decoder would read from an unfilled buffer is refused")
{
    // bDecodeGLine scans "G\%s" and goes on whatever matched: with no backslash, or nothing after it, it walks and
    // rewrites a stack buffer nothing filled.
    struct Row
    {
        const char* text;
        bool decodable;
    };
    const Row rows[] = {
        {"G\\PN:x;", true},     {"G\\106:17;", true},  {"G\\DSI\\N:1;", true}, {"G\\-:x;", true},
        {"GX:1;", false},       {"G:1;", false},       {"G\\:1;", false},      {"G\\ PN:x;", false},
        {"G\\\tPN:x;", false},  {"G-1\\PN:x;", false}, {"GG\\PN:x;", false},
        {" G:1;", true},        // begins with a blank: no record decoder is given it
        {"g:1;", true},         // the decoder's switch is on a capital
        {"R:1;", true},         {"P-x:1;", true},      // the other six ask what their scan matched
        {"COMMENT:G;", true},   {"G;", true},          // no colon: not kept
    };
    for (const Row& row : rows)
    {
        INFO("TMATS: \"" << row.text << '"');
        CHECK(ch10setup::tmatsDecodable(bytesOf(row.text)) == row.decodable);
    }
    const std::string zero = std::string("G\\") + std::string(1, '\0') + "PN:x;";
    CHECK_FALSE(ch10setup::tmatsDecodable(bytesOf(zero)));
}

TEST_CASE("Ch10Setup: more TMATS text or attributes than a recorder writes is refused")
{
    CHECK(ch10setup::tmatsDecodable(bytesOf(std::string(ch10setup::kMaxTmatsTextBytes, ' '))));
    CHECK_FALSE(ch10setup::tmatsDecodable(bytesOf(std::string(ch10setup::kMaxTmatsTextBytes + 1, ' '))));

    std::string text;
    for (std::size_t i = 0; i < ch10setup::kMaxTmatsAttributes; ++i)
    {
        text += "V:1;";
    }
    CHECK(ch10setup::tmatsDecodable(bytesOf(text)));
    CHECK_FALSE(ch10setup::tmatsDecodable(bytesOf(text + "V:1;")));
    CHECK_FALSE(ch10setup::tmatsDecodable(bytesOf(text + "V:1")));   // the last needs no semicolon to be kept
    CHECK(ch10setup::tmatsDecodable(bytesOf(text + "V;")));          // and one with no colon is not counted
}

TEST_CASE("Ch10Setup: a recording whose TMATS the decoder cannot be given is refused before it is decoded")
{
    // Each text crashed the decoder: the first wrote past a heap block, the second past a stack buffer (version 4.0.0
    // ended with 0xC0000374 and 0xC0000409 on opening them), the third walked an unfilled one. AddressSanitizer
    // stops this case at the decoder's line if the text reaches it.
    struct Row
    {
        const char* name;
        std::string text;
    };
    const Row rows[] = {
        {"heap", std::string(6000, 'A') + ":x;"},
        {"stack", "G\\" + std::string(2100, 'A') + ":x;"},
        {"unfilled", "GX:1;"},
    };
    TempDir dir;
    for (const Row& row : rows)
    {
        INFO(row.name);
        const fs::path path = dir.file(std::string(row.name) + ".ch10");
        writeBytes(path, tmatsRecording(row.text));
        {
            Setup s;
            REQUIRE(s.openRecording(path) == Failure::None);
            CHECK(s.readTmats() == Failure::TmatsText);
            CHECK(s.tmats.psuFirstGRecord == nullptr);   // nothing was decoded
        }
        Chapter10Reader reader;
        CHECK_FALSE(reader.loadChannels(path));
        CHECK(reader.lastError() == ch10setup::describe(Failure::TmatsText));
    }
}

TEST_CASE("Ch10Setup: a TMATS at the limits is decoded, and the decoder's buffers hold it")
{
    // The longest name the core lets through, in each record decoder and in none: under AddressSanitizer this is the
    // check that the limit is inside every buffer the decoder copies a name into.
    const std::string tail(ch10setup::kMaxTmatsCodeNameLength - 4, 'A');
    std::string text = "G\\PN:x;G\\106:17;";
    for (const char* lead : {"G\\AA", "R-1\\", "P-1\\", "B-1\\", "C-1\\", "D-1\\", "M-1\\", "V-1\\", "XXXX"})
    {
        text += lead + tail + ":x;";
        text += std::string(lead) + std::string(tail.size(), '-') + ":x;";   // a field of dashes: all blanks
    }
    TempDir dir;
    const fs::path path = dir.file("limits.ch10");
    writeBytes(path, tmatsRecording(text));
    Setup s;
    REQUIRE(s.openRecording(path) == Failure::None);
    CHECK(s.readTmats() == Failure::None);
    REQUIRE(s.tmats.psuFirstGRecord != nullptr);
    CHECK(std::string(s.tmats.psuFirstGRecord->szProgramName) == "x");
    CHECK(s.tmats.iCh10Ver == 8);
}

// ---------------------------------------------------------------------------
// HeaderWalk: the core finds each header, and irig106 reads only one that is there (its own search for the next
// header is a seek and a read a byte, inside one call: 1.8 s a megabyte on version 4.0.0)
// ---------------------------------------------------------------------------

namespace {

using ch10setup::HeaderWalk;
using ch10setup::NextHeader;

/// A packet on @p channel with @p data_bytes of data: PCM unless @p type says otherwise.
std::string packetOn(std::uint16_t channel, std::size_t data_bytes = 8, std::uint8_t type = 0x09)
{
    ch10write::PacketHeader header;
    header.channelId = channel;
    header.dataType  = type;
    const std::vector<std::uint8_t> data(data_bytes, 0x5A);
    const std::vector<std::uint8_t> bytes = ch10write::buildPacket(header, data);
    return {bytes.begin(), bytes.end()};
}

/// Puts the header checksum of the packet at @p offset right again, after a field of its header was changed.
void resum(std::string& bytes, std::size_t offset = 0)
{
    const std::uint16_t sum =
        ch10write::headerChecksum(bytesOf(bytes).subspan(offset, ch10write::kHeaderChecksumBytes));
    bytes[offset + 22] = static_cast<char>(sum & 0xFF);
    bytes[offset + 23] = static_cast<char>(sum >> 8);
}

/// A packet on @p channel with a secondary header, whose checksum is right.
std::string packetWithSecondaryHeader(std::uint16_t channel)
{
    std::string bytes = packetOn(channel, 12 + 8);
    bytes[8] = 8;   // the data length: what follows the secondary header
    bytes[14] = static_cast<char>(bytes[14] | I106CH10_PFLAGS_SEC_HEADER);
    resum(bytes);
    unsigned sum = 0;
    for (unsigned i = 0; i < 10; ++i)
    {
        bytes[24 + i] = static_cast<char>(i + 1);
        sum += i + 1;
    }
    bytes[34] = static_cast<char>(sum & 0xFF);
    bytes[35] = static_cast<char>(sum >> 8);
    return bytes;
}

/// Bytes that are not a packet: a zero, then the sync pattern every third byte for a search to stop at.
std::string junk(std::size_t size)
{
    std::string bytes(size, '\0');
    for (std::size_t i = 1; i + 2 < size; i += 3)
    {
        bytes[i] = 0x25;
        bytes[i + 1] = static_cast<char>(0xEB);
        bytes[i + 2] = 0x01;
    }
    return bytes;
}

/// A file of @p bytes, an irig106 handle on it and a walk at its start.
struct Walked
{
    TempDir    dir;
    Setup      setup;
    HeaderWalk walk;

    explicit Walked(const std::string& bytes)
    {
        const fs::path path = dir.file("walk.ch10");
        writeBytes(path, bytes);
        (void)setup.openRecording(path);   // whatever the time sync says: the handle is what the walk needs
        REQUIRE(setup.open);
        REQUIRE(walk.open(path));
    }

    /// The next header: its channel, or what the walk said in place of one.
    std::string next(const std::atomic<bool>* cancel = nullptr, std::uint64_t max_skip = HeaderWalk::kNoLimit)
    {
        switch (walk.next(setup.handle, setup.header, setup.status, cancel, max_skip))
        {
        case NextHeader::Ok:          return "channel " + std::to_string(setup.header.uChID);
        case NextHeader::End:         return "end";
        case NextHeader::BadChecksum: return "bad checksum";
        case NextHeader::ReadError:   return "read error";
        case NextHeader::Canceled:    return "canceled";
        case NextHeader::TooFar:      return "too far";
        }
        return "?";
    }
};

} // namespace

TEST_CASE("Ch10Setup: the walk reads each header in turn, and says where the next is due")
{
    const std::string a = packetOn(1), b = packetOn(2, 100), c = packetOn(3);
    Walked w(a + b + c);
    CHECK(w.walk.position() == 0);
    CHECK(w.next() == "channel 1");
    CHECK(w.walk.position() == a.size());
    CHECK(w.next() == "channel 2");
    CHECK(w.walk.position() == a.size() + b.size());
    CHECK(w.setup.header.ulDataLen == 100);
    // irig106's handle is where the walk put it: the packet's data is read through it.
    CHECK(ch10setup::readPacketData(w.setup.handle, w.setup.header, 0, w.setup.buffer, w.setup.status) ==
          PacketRead::Ok);
    CHECK(w.setup.buffer[99] == 0x5A);
    CHECK(w.next() == "channel 3");
    CHECK(w.next() == "end");
    CHECK(w.next() == "end");
    CHECK(w.walk.skippedBytes() == 0);

    w.walk.seek(a.size());
    CHECK(w.next() == "channel 2");
}

TEST_CASE("Ch10Setup: the walk searches past what is not a packet, and counts it")
{
    const std::string a = packetOn(1), b = packetOn(2);
    constexpr std::size_t kSearchWindow = 1024 * 1024;
    struct Row
    {
        const char* name;
        std::size_t junk_bytes;
    };
    const Row rows[] = {
        {"one byte", 1},
        {"a hundred bytes", 100},
        {"the header straddles the end of the search's first read", kSearchWindow - 10},
        {"the header begins the search's second read", kSearchWindow + 1},
        {"three megabytes", 3 * kSearchWindow + 7},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        Walked w(a + junk(row.junk_bytes) + b);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 2");
        CHECK(w.walk.skippedBytes() == row.junk_bytes);
        CHECK(w.walk.position() == a.size() + row.junk_bytes + b.size());
        CHECK(w.next() == "end");
    }

    SUBCASE("a file that ends in it has no further header")
    {
        Walked w(a + junk(50));
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "end");
        CHECK(w.walk.skippedBytes() > 0);
    }
}

TEST_CASE("Ch10Setup: a bad checksum where a header is due ends the walk, and one met in a search is searched past")
{
    const std::string a = packetOn(1), c = packetOn(3);
    std::string b = packetOn(2);
    b[22] = static_cast<char>(b[22] ^ 0x5A);

    SUBCASE("where a header is due")
    {
        Walked w(a + b + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "bad checksum");
        CHECK(w.next() == "bad checksum");   // and asked again it says so again: it never searches from there
        CHECK(w.walk.skippedBytes() == 0);
    }
    SUBCASE("in a search")
    {
        Walked w(a + junk(10) + b + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 3");
        CHECK(w.walk.skippedBytes() == 10 + b.size());
    }
}

TEST_CASE("Ch10Setup: a packet length shorter than its header is not a packet (irig106 read that header for ever)")
{
    for (const std::uint8_t length : {std::uint8_t{0}, std::uint8_t{23}})
    {
        INFO(int{length});
        std::string a = packetOn(1);
        a[4] = static_cast<char>(length);
        a[5] = a[6] = a[7] = 0;
        resum(a);
        const std::string first = packetOn(7);
        Walked w(first + a + packetOn(2));
        CHECK(w.next() == "channel 7");
        CHECK(w.next() == "channel 2");
        CHECK(w.walk.skippedBytes() == a.size());
    }
    SUBCASE("a length of the header exactly is a packet with no data")
    {
        std::string a = packetOn(1, 0);
        REQUIRE(a.size() == 24);
        Walked w(a + packetOn(2));
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 2");
        CHECK(w.walk.skippedBytes() == 0);
    }
}

TEST_CASE("Ch10Setup: a secondary header is vetted as irig106 vets it")
{
    const std::string a = packetOn(1), c = packetOn(3);
    const std::string b = packetWithSecondaryHeader(2);

    SUBCASE("its checksum right")
    {
        Walked w(a + b + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 2");
        CHECK(w.walk.position() == a.size() + b.size());
        CHECK(w.next() == "channel 3");
    }
    SUBCASE("its checksum wrong, where a header is due")
    {
        std::string bad = b;
        bad[34] = static_cast<char>(bad[34] ^ 0x01);
        Walked w(a + bad + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "bad checksum");
    }
    SUBCASE("its checksum wrong, in a search")
    {
        std::string bad = b;
        bad[34] = static_cast<char>(bad[34] ^ 0x01);
        Walked w(a + junk(5) + bad + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 3");
    }
    SUBCASE("the file ends inside it")
    {
        Walked w(a + b.substr(0, 30));
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "end");
    }
    SUBCASE("a packet too short for both headers")
    {
        std::string bad = b;
        bad[4] = 35;
        resum(bad);
        Walked w(a + bad + c);
        CHECK(w.next() == "channel 1");
        CHECK(w.next() == "channel 3");
    }
}

TEST_CASE("Ch10Setup: a search reads the cancel flag and the caller's limit, a header where it is due neither")
{
    const std::string a = packetOn(1), b = packetOn(2);
    const std::string bytes = a + junk(100) + b;

    SUBCASE("canceled")
    {
        Walked w(bytes);
        std::atomic<bool> cancel{true};
        CHECK(w.next(&cancel) == "channel 1");
        CHECK(w.next(&cancel) == "canceled");
        cancel = false;
        CHECK(w.next(&cancel) == "channel 2");   // and it goes on from where it stopped
        CHECK(w.walk.skippedBytes() == 100);
    }
    SUBCASE("one byte more than the limit")
    {
        Walked w(bytes);
        CHECK(w.next(nullptr, 0) == "channel 1");
        CHECK(w.next(nullptr, 99) == "too far");
    }
    SUBCASE("the limit exactly")
    {
        Walked w(bytes);
        CHECK(w.next(nullptr, 0) == "channel 1");
        CHECK(w.next(nullptr, 100) == "channel 2");
    }
}

namespace {

/// A packet on @p channel whose every data byte says which packet and which byte it is.
std::string numberedPacket(std::uint16_t channel, std::size_t data_bytes)
{
    ch10write::PacketHeader header;
    header.channelId = channel;
    header.dataType  = 0x09;
    std::vector<std::uint8_t> data(data_bytes);
    for (std::size_t i = 0; i < data.size(); ++i)
    {
        data[i] = static_cast<std::uint8_t>(channel * 31 + i * 7 + (i >> 8));
    }
    const std::vector<std::uint8_t> bytes = ch10write::buildPacket(header, data);
    return {bytes.begin(), bytes.end()};
}

} // namespace

TEST_CASE("Ch10Setup: the walk gives the file's own bytes wherever a block ends")
{
    // Sizes from none to more than a block, so that headers and data lie inside a block, across its end and past it.
    const std::size_t sizes[] = {0, 8, 100, 9000, 70000, HeaderWalk::kBlockBytes - 24, HeaderWalk::kBlockBytes + 5000};
    std::vector<std::string> packets;
    std::string bytes;
    for (std::uint16_t n = 0; n < 70; ++n)
    {
        packets.push_back(numberedPacket(n, sizes[(n * 3u + n / 7u) % std::size(sizes)]));
        bytes += packets.back();
    }
    TempDir dir;
    const fs::path path = dir.file("blocks.ch10");
    writeBytes(path, bytes);

    for (const unsigned every : {1u, 2u, 5u, 1000u})   // the data of every packet asked for, of some, of the first
    {
        INFO(every);
        HeaderWalk walk;
        REQUIRE(walk.open(path));
        std::size_t wrong = 0;
        for (std::size_t n = 0; n < packets.size(); ++n)
        {
            Irig106::SuI106Ch10Header header{};
            REQUIRE(walk.next(header) == NextHeader::Ok);
            wrong += header.uChID == n ? 0u : 1u;
            if (n % every == 0)
            {
                std::vector<std::uint8_t> data(ch10setup::bodyLength(header));
                REQUIRE(walk.readData(header, data));
                wrong += std::memcmp(data.data(), packets[n].data() + 24, data.size()) == 0 ? 0u : 1u;
            }
        }
        CHECK(wrong == 0);
        Irig106::SuI106Ch10Header header{};
        CHECK(walk.next(header) == NextHeader::End);
        CHECK(walk.skippedBytes() == 0);
    }
}

TEST_CASE("Ch10Setup: the walk reads blocks while little is skipped, and a header at a time while much is")
{
    constexpr std::size_t kSmall = 9000, kLarge = 26000;   // on either side of kSkipWorthAReadBytes
    std::string bytes;
    for (std::uint16_t n = 0; n < 300; ++n)
    {
        bytes += packetOn(n, n < 100 ? kSmall : kLarge);
    }
    TempDir dir;
    const fs::path path = dir.file("skips.ch10");
    writeBytes(path, bytes);
    HeaderWalk walk;
    REQUIRE(walk.open(path));
    const auto step = [&](int packets, bool read) {
        for (int i = 0; i < packets; ++i)
        {
            Irig106::SuI106Ch10Header header{};
            REQUIRE(walk.next(header) == NextHeader::Ok);
            std::vector<std::uint8_t> data(read ? ch10setup::bodyLength(header) : 0);
            REQUIRE((!read || walk.readData(header, data)));
        }
        return walk.readSize();
    };
    CHECK(walk.readSize() == HeaderWalk::kBlockBytes);
    CHECK(step(100, false) == HeaderWalk::kBlockBytes);   // small packets skipped: a read each costs more than they do
    CHECK(step(50, true) == HeaderWalk::kBlockBytes);     // large ones wanted
    CHECK(step(5, false) == HeaderWalk::kBlockBytes);     // a few skipped are not a run of them
    CHECK(step(45, false) == 64);                         // large ones skipped
    CHECK(step(50, true) == HeaderWalk::kBlockBytes);     // and wanted again
    CHECK(step(45, false) == 64);
    walk.close();   // a walk opened again starts over
    REQUIRE(walk.open(path));
    CHECK(walk.readSize() == HeaderWalk::kBlockBytes);
}

TEST_CASE("Ch10Setup: a place in the file that cannot be read ends the walk there, not a block sooner")
{
    const std::string a = numberedPacket(1, 100), b = numberedPacket(2, 100), c = numberedPacket(3, 100);
    TempDir dir;
    const fs::path path = dir.file("bad place.ch10");
    writeBytes(path, a + b + c);
    // A range another handle has locked cannot be read through the walk's: what a bad sector does.
    const HANDLE other = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                     nullptr, OPEN_EXISTING, 0, nullptr);
    REQUIRE(other != INVALID_HANDLE_VALUE);
    REQUIRE(LockFile(other, static_cast<DWORD>(a.size() + b.size()), 0, static_cast<DWORD>(c.size()), 0));
    {
        HeaderWalk walk;
        REQUIRE(walk.open(path));
        for (const std::string* packet : {&a, &b})
        {
            Irig106::SuI106Ch10Header header{};
            REQUIRE(walk.next(header) == NextHeader::Ok);
            std::vector<std::uint8_t> data(ch10setup::bodyLength(header));
            REQUIRE(walk.readData(header, data));
            CHECK(std::memcmp(data.data(), packet->data() + 24, data.size()) == 0);
        }
        Irig106::SuI106Ch10Header header{};
        CHECK(walk.next(header) == NextHeader::ReadError);
    }
    CloseHandle(other);
}

TEST_CASE("Ch10Setup: an open does not read a whole file for its first time packet")
{
    const std::string recording = tmatsRecording("G\\PN:x;");
    const std::size_t tmats_bytes = firstPacketLength(recording);
    const std::string tmats = recording.substr(0, tmats_bytes), time = recording.substr(tmats_bytes);
    TempDir dir;
    const fs::path path = dir.file("far.ch10");

    SUBCASE("bytes that are not a packet, to the limit")
    {
        writeBytes(path, tmats + std::string(ch10setup::kMaxOpenSkipBytes, '\0') + time);
        Setup s;
        CHECK(s.openRecording(path) == Failure::None);
        CHECK(s.readTmats() == Failure::None);
    }
    SUBCASE("and one more")
    {
        writeBytes(path, tmats + std::string(ch10setup::kMaxOpenSkipBytes + 1, '\0') + time);
        Setup s;
        CHECK(s.openRecording(path) == Failure::TimeSync);
    }
    SUBCASE("and one more in two stretches: the limit is the open's, not a search's")
    {
        const std::string half(ch10setup::kMaxOpenSkipBytes / 2, '\0');
        writeBytes(path, tmats + half + packetOn(5, 0) + half + '\0' + time);
        Setup s;
        CHECK(s.openRecording(path) == Failure::TimeSync);
    }

    // The TMATS packet, then packets with no data: the time packet is the last the open reads, or the one after it.
    const std::string empty = packetOn(5, 0);
    const auto fill = [&](std::uint64_t packets) {
        std::string bytes = tmats;
        bytes.reserve(tmats.size() + packets * empty.size() + time.size());
        for (std::uint64_t i = 0; i < packets; ++i)
        {
            bytes += empty;
        }
        return bytes + time;
    };
    SUBCASE("packets, to the limit")
    {
        writeBytes(path, fill(ch10setup::kMaxTimeSearchPackets - 2));
        Setup s;
        CHECK(s.openRecording(path) == Failure::None);
    }
    SUBCASE("and one more")
    {
        writeBytes(path, fill(ch10setup::kMaxTimeSearchPackets - 1));
        Setup s;
        CHECK(s.openRecording(path) == Failure::TimeSync);
    }
}