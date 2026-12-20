// ch10setup: the steps both Chapter 10 readers start a recording with, tested directly (follow-up audit B9 and S3).
//
// The two readers used to write these steps out each, and had come to differ about what irig106 only warns about, about
// how big a packet may be, and about a TMATS that would not read. Here each step is given a file that fails it, and the
// reader tests hold the two readers to the same answer.

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <set>
#include <span>
#include <string>
#include <vector>

#include "chapter10reader.h"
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
        const Failure failure = ch10setup::openRecording(lock, path, handle, status);
        open = (failure != Failure::Open);
        return failure;
    }

    Failure readTmats()
    {
        const auto lock = lockIrig106Setup();
        return ch10setup::readTmats(lock, handle, header, buffer, tmats, status);
    }
};

} // namespace

TEST_CASE("Ch10Setup: every failure has words of its own, and no failure has none")
{
    std::set<std::string> seen;
    for (const Failure f : {Failure::Open, Failure::TimeSync, Failure::FirstHeader, Failure::NotTmats, Failure::Memory,
                            Failure::ReadTmats, Failure::TmatsLength, Failure::DecodeTmats})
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
    CHECK(ch10setup::readPacketData(-1, header, 0, buffer, status) == PacketRead::Memory);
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
        CHECK(ch10setup::timeF1Decodable(data) == row.decodable);
        if (row.decodable)
        {
            // What is accepted decodes inside the tables (AddressSanitizer stops the run here if it does not).
            std::vector<std::uint8_t> buffer(data.begin(), data.end());
            buffer.resize(12);   // the day-month-year message's fourth word
            Irig106::SuI106Ch10Header header{};
            Irig106::SuIrig106Time time{};
            CHECK(Irig106::enI106_Decode_TimeF1(&header, buffer.data(), &time) == Irig106::I106_OK);
        }
    }

    const auto data = timeF1Data(false, false, 0, 0, 1);
    CHECK_FALSE(ch10setup::timeF1Decodable(std::span(data).first(ch10setup::kTimeF1DayBytes - 1)));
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
