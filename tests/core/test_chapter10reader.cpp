// Chapter10Reader: the metadata reader that lists a recording's channels for the Configure Streams dialog, and
// ChannelData, the value it stores per channel (ported in plan step 2.4; the data-driven cases are loops).

#include <cstdint>
#include <cstring>
#include <memory>
#include <string>
#include <utility>
#include <vector>

#include "channeldata.h"
#include "chapter10reader.h"
#include "doctest.h"
#include "irig106ch10.h"
#include "irig106lock.h"
#include "test_support.h"

using namespace tmdq_test;

namespace {

/// A channel list spelled "<id> - <name>" a channel, as v2.x listed them: the lists the tests below pin.
Strings spelled(const std::vector<std::pair<int, std::string>>& channels)
{
    Strings out;
    for (const auto& [id, name] : channels)
    {
        out.push_back(std::to_string(id) + " - " + name);
    }
    return out;
}

/// Loads a fixture and requires it to open.
void loadFixture(Chapter10Reader& reader, const std::string& name)
{
    REQUIRE_MESSAGE(reader.loadChannels(recordingFile(name)), name << ": " << reader.lastError());
    REQUIRE(reader.lastError().empty());
}

/// "<id>|<name>|<rate>" for a PCM channel, for comparing whole channel lists at once.
std::string idNameRate(int id, const std::string& name, double bits_per_second)
{
    return std::to_string(id) + "|" + name + "|" + std::to_string(static_cast<long long>(bits_per_second + 0.5));
}

Strings pcmChannelsWithRates(const Chapter10Reader& reader)
{
    Strings out;
    for (const auto& [id, name] : reader.getPCMChannelList())
    {
        out.push_back(idNameRate(id, name, reader.getTmatsDataRateBps(id)));
    }
    return out;
}

} // namespace

// ---------------------------------------------------------------------------
// ChannelData
// ---------------------------------------------------------------------------

TEST_CASE("ChannelData: the constructor sets the channel id, and everything else starts empty")
{
    const ChannelData cd(42);
    CHECK(cd.channelID() == 42);
    CHECK(cd.channelType().empty());
    CHECK(cd.channelName().empty());
}

TEST_CASE("ChannelData: setting the type and the name stores them")
{
    ChannelData cd(1);
    cd.setChannelType("PCMIN");
    cd.setChannelName("TestChannel");
    CHECK(cd.channelType() == "PCMIN");
    CHECK(cd.channelName() == "TestChannel");
}

TEST_CASE("ChannelData: non-ASCII text round-trips")
{
    // TMATS names are free text; one with an accented letter and a Greek omega must come back exactly as set, and
    // setting again replaces rather than appends.
    const std::string name = utf8(u8"Récepteur Ω");
    const std::string type = utf8(u8"PCMIN-é");

    ChannelData cd(7);
    cd.setChannelName(name);
    cd.setChannelType(type);
    CHECK(cd.channelName() == name);
    CHECK(cd.channelType() == type);

    cd.setChannelName("plain");
    CHECK(cd.channelName() == "plain");
    cd.setChannelName("");
    CHECK(cd.channelName().empty());
}

TEST_CASE("ChannelData: copies keep every field")
{
    // The reader stores these by value and the class is declared copyable and movable.
    ChannelData original(9);
    original.setChannelName("Name");
    original.setChannelType("TIMEIN");

    ChannelData copy(original);
    CHECK(copy.channelID() == 9);
    CHECK(copy.channelName() == "Name");
    CHECK(copy.channelType() == "TIMEIN");

    // A copy is independent of the original.
    copy.setChannelName("Changed");
    CHECK(original.channelName() == "Name");

    ChannelData moved(std::move(copy));
    CHECK(moved.channelID() == 9);
    CHECK(moved.channelName() == "Changed");

    ChannelData assigned(1);
    assigned = original;
    CHECK(assigned.channelID() == 9);
    CHECK(assigned.channelName() == "Name");
}

// ---------------------------------------------------------------------------
// Chapter10Reader
// ---------------------------------------------------------------------------

TEST_CASE("Chapter10Reader: loading a valid file succeeds and lists time and PCM channels")
{
    Chapter10Reader reader;
    loadFixture(reader, "agc_nzl_rasa_testfile.ch10");
    CHECK(!spelled(reader.getTimeChannelList()).empty());
    CHECK(!spelled(reader.getPCMChannelList()).empty());
}

TEST_CASE("Chapter10Reader: each fixture lists its channels exactly")
{
    // Spelled "<id> - <name>" here, as v2.x listed them; the channel list carries the bare name, which labels the
    // stream in the dialog and on the plot.
    struct Row
    {
        const char* file;
        Strings time_list;
        Strings pcm_list;
        Strings pcm_channels;
        int first_pcm;
    };
    const Row rows[] = {
        {"agc_nzl_rasa_testfile.ch10",
         {"1 - TimeChannel-1"},
         {"19 - 2240.5A", "20 - 2257.5A", "21 - 2257.5B", "22 - 2257.5C", "23 - 2240.5B", "24 - 2240.5C",
          "25 - 2240.5D", "26 - CH-01"},
         {idNameRate(19, "2240.5A", 2.5e6), idNameRate(20, "2257.5A", 2.1e6), idNameRate(21, "2257.5B", 2.1e6),
          idNameRate(22, "2257.5C", 2.1e6), idNameRate(23, "2240.5B", 2.5e6), idNameRate(24, "2240.5C", 2.5e6),
          idNameRate(25, "2240.5D", 2.5e6), idNameRate(26, "CH-01", 8.0e5)},
         19},
        {"agc_rnrz-l_trc_testfile.ch10",
         {"1 - IRIG-B"},
         {"13 - CH-01 2250.5MHZ AGC 800Kbps RNRZ-L"},
         {idNameRate(13, "CH-01 2250.5MHZ AGC 800Kbps RNRZ-L", 8.0e5)},
         13},
        {"prn_testfile, sample.ch10",
         {"1 - IRIG-B"},
         {"13 - CH-01 PRN 15 5M", "14 - CH-02 PRN 15 20M", "15 - CH-03 PRN 11 1M", "16 - CH-04 PRN 11 5M"},
         {idNameRate(13, "CH-01 PRN 15 5M", 5.0e6), idNameRate(14, "CH-02 PRN 15 20M", 2.0e7),
          idNameRate(15, "CH-03 PRN 11 1M", 1.0e6), idNameRate(16, "CH-04 PRN 11 5M", 5.0e6)},
         13},
        {"safran_testfile, sample.ch10",
         {"1 - Time_Pck"},
         {"11 - PCM01", "12 - PCM02", "13 - PCM03", "14 - PCM04"},
         {idNameRate(11, "PCM01", 7.0e5), idNameRate(12, "PCM02", 1.0e6), idNameRate(13, "PCM03", 1.0e6),
          idNameRate(14, "PCM04", 7.0e5)},
         11},
        {"step_cal, example.ch10",
         {"1 - IRIG-B"},
         {"26 - CH-16 AGC STEP CALS 800K"},
         {idNameRate(26, "CH-16 AGC STEP CALS 800K", 8.0e5)},
         26},
    };
    for (const Row& row : rows)
    {
        INFO(row.file);
        Chapter10Reader reader;
        loadFixture(reader, row.file);
        CHECK(spelled(reader.getTimeChannelList()) == row.time_list);
        CHECK(spelled(reader.getPCMChannelList()) == row.pcm_list);
        CHECK(pcmChannelsWithRates(reader) == row.pcm_channels);

        // Defaults after a load: the first time channel, and the first PCM channel.
        CHECK(reader.getFirstTimeChannelID() == 1);
        CHECK(reader.getFirstPCMChannelID() == row.first_pcm);
    }
}

TEST_CASE("Chapter10Reader: a channel TMATS does not describe has no data rate")
{
    Chapter10Reader reader;
    loadFixture(reader, "prn_testfile, sample.ch10");
    CHECK(reader.getTmatsDataRateBps(13) == 5.0e6);   // described
    CHECK(reader.getTmatsDataRateBps(999) == 0.0);    // not in the file at all
    CHECK(reader.getTmatsDataRateBps(1) == 0.0);      // the time channel: no PCM record
    CHECK(reader.getTmatsDataRateBps(-1) == 0.0);
}

TEST_CASE("Chapter10Reader: the current time channel and the first PCM channel are set after a load")
{
    Chapter10Reader reader;
    loadFixture(reader, "agc_nzl_rasa_testfile.ch10");
    CHECK(reader.getFirstTimeChannelID() != -1);
    CHECK(reader.getFirstPCMChannelID() != -1);
}

TEST_CASE("Chapter10Reader: clearSettings resets the channels")
{
    Chapter10Reader reader;
    loadFixture(reader, "agc_nzl_rasa_testfile.ch10");
    REQUIRE(!spelled(reader.getTimeChannelList()).empty());
    REQUIRE(!spelled(reader.getPCMChannelList()).empty());

    reader.clearSettings();
    CHECK(spelled(reader.getTimeChannelList()).empty());
    CHECK(spelled(reader.getPCMChannelList()).empty());
    CHECK(reader.getPCMChannelList().empty());
    CHECK(reader.getTimeChannelList().empty());
    CHECK(reader.getFirstTimeChannelID() == -1);
    CHECK(reader.getFirstPCMChannelID() == -1);
}

TEST_CASE("Chapter10Reader: loading a file that does not exist fails")
{
    Chapter10Reader reader;
    CHECK(!reader.loadChannels("nonexistent_file.ch10"));
    CHECK(!reader.lastError().empty());
}

TEST_CASE("Chapter10Reader: a failed load reports its reason and leaves no channels")
{
    // A real recording to cut up: its first packet is the TMATS record.
    const std::string all = readBytes(recordingFile("step_cal, example.ch10"));
    const std::uint32_t first = firstPacketLength(all);
    REQUIRE((first > 200 && first < all.size()));

    // The library refuses to open the first three, and the reader says which file. The rest it only WARNS about (a
    // first packet it cannot read, or one that is not a computer-generated packet) and opens, and the reader's own
    // steps say what is wrong - the same words Ch10PacketReader::prepare() gives, because both take the same steps: a
    // file cut inside its first header, or after its TMATS, or in the middle of it, cannot establish time, and a
    // recording without its TMATS packet has no TMATS first.
    struct Row { const char* scenario; const char* exact_message; };
    const Row rows[] = {
        {"missing", ""},      {"empty", ""}, {"text", ""},
        {"short-header", "Error establishing time sync."},
        {"no-tmats-first", "Failed to find TMATS message."},
        {"only-tmats", "Error establishing time sync."},
        {"cut-in-tmats", "Error establishing time sync."},
    };
    for (const Row& row : rows)
    {
        const std::string scenario = row.scenario;
        INFO(scenario);
        TempDir dir;
        const fs::path path = dir.file(scenario + ".ch10");
        if (scenario == "empty")               writeBytes(path, "");
        else if (scenario == "text")           writeBytes(path, "this is not a chapter 10 file\n");
        else if (scenario == "no-tmats-first") writeBytes(path, all.substr(first));
        else if (scenario == "short-header")   writeBytes(path, all.substr(0, 10));
        else if (scenario == "only-tmats")     writeBytes(path, all.substr(0, first));
        else if (scenario == "cut-in-tmats")   writeBytes(path, all.substr(0, first - 100));

        Chapter10Reader reader;
        CHECK(!reader.loadChannels(path));
        const std::string expected = std::string(row.exact_message).empty() ? "Error opening file: " + path.string()
                                                                             : std::string(row.exact_message);
        CHECK(reader.lastError() == expected);
        CHECK(spelled(reader.getTimeChannelList()).empty());
        CHECK(spelled(reader.getPCMChannelList()).empty());
        CHECK(reader.getFirstPCMChannelID() == -1);
        CHECK(reader.getFirstTimeChannelID() == -1);
    }
}

TEST_CASE("Chapter10Reader: TMATS text decides which channels are listed and what they are called")
{
    const Strings shown = {"26 - CH-16 AGC STEP CALS 800K"};
    const Strings none  = {};
    const Strings irig  = {"1 - IRIG-B"};
    const std::string che = R"(R-1\CHE-27:)";
    const std::string cdt = R"(R-1\CDT-27:)";
    // Whitespace around the flag needs a spare byte: the unused TK4-27 value gives one up ("27" -> "2").
    const std::string tk4       = std::string(R"(R-1\TK4-27:27;)") + "\r\n";
    const std::string tk4_short = std::string(R"(R-1\TK4-27:2;)") + "\r\n";
    // The channel's name: the data-source id (DSI-n) first, then the channel data link name (CDLN-n), then the PCM link
    // name (PDLN-n). The recording has the first two; PDLN is made by renaming a same-length key (PDTF-27 -> PDLN-27).
    const std::string dsi_off = R"(R-1\DSI-27:)";
    const std::string dsi_broken = R"(R-1\DSX-27:)";
    const std::string cdln_on = R"(R-1\CDLN-27:)";
    const std::string cdln_broken = R"(R-1\CDLX-27:)";
    const std::pair<std::string, std::string> pdln = {R"(R-1\PDTF-27:1;)", R"(R-1\PDLN-27:Q;)"};

    using Edits = std::vector<std::pair<std::string, std::string>>;
    struct Row { const char* name; Edits edits; Strings pcm_list; Strings time_list; };
    const Row rows[] = {
        // "Channel enabled" (CHE-n): T, Y and 1 enable, in either case; F, N, 0 and anything else disable, so the
        // channel never appears; no CHE-n at all is treated as enabled.
        {"che-F", {{che + "T;", che + "F;"}}, none, irig},
        {"che-N", {{che + "T;", che + "N;"}}, none, irig},
        {"che-0", {{che + "T;", che + "0;"}}, none, irig},
        {"che-Q", {{che + "T;", che + "Q;"}}, none, irig},
        {"che-Y", {{che + "T;", che + "Y;"}}, shown, irig},
        {"che-1", {{che + "T;", che + "1;"}}, shown, irig},
        {"che-t", {{che + "T;", che + "t;"}}, shown, irig},
        {"che-y", {{che + "T;", che + "y;"}}, shown, irig},
        {"che-missing", {{R"(R-1\CHE-27:T;)", R"(R-1\CHX-27:T;)"}}, shown, irig},
        {"che-space-before", {{tk4 + che + "T;", tk4_short + che + " T;"}}, shown, irig},
        {"che-space-after", {{tk4 + che + "T;", tk4_short + che + "T ;"}}, shown, irig},
        {"che-space-before-F", {{tk4 + che + "T;", tk4_short + che + " F;"}}, none, irig},
        // Track number (TK1-n), the channel the data source is recorded on: one that is negative, or that is not there
        // at all, names no channel, so the data source is not listed (the PCM channel's track is 26).
        {"track-negative", {{R"(R-1\TK1-27:26;)", R"(R-1\TK1-27:-6;)"}}, none, irig},
        {"track-missing", {{R"(R-1\TK1-27:26;)", R"(R-1\TX1-27:26;)"}}, none, irig},
        {"track-text", {{R"(R-1\TK1-27:26;)", R"(R-1\TK1-27:ab;)"}}, none, irig},
        {"track-with-trailing-text", {{R"(R-1\TK1-27:26;)", R"(R-1\TK1-27:2x;)"}}, none, irig},
        // Channel type (CDT-n): PCMIN in any case, 01 and 09 are PCM (tmatswalk::isPcmType, as the run reads it);
        // TIMEIN in any case and 11 are time (tmatswalk::isTimeType); anything else is some other kind of channel,
        // which is not listed.
        {"type-01", {{cdt + "PCMIN;", cdt + "01   ;"}}, shown, irig},
        {"type-09", {{cdt + "PCMIN;", cdt + "09   ;"}}, shown, irig},
        {"type-pcmin-lower", {{cdt + "PCMIN;", cdt + "pcmin;"}}, shown, irig},
        {"type-other", {{cdt + "PCMIN;", cdt + "XYZ  ;"}}, none, irig},
        {"time-11", {{R"(R-1\CDT-1:TIMEIN;)", R"(R-1\CDT-1:11    ;)"}}, shown, irig},
        {"time-lower", {{R"(R-1\CDT-1:TIMEIN;)", R"(R-1\CDT-1:timein;)"}}, shown, irig},
        // A second time channel (the PCM channel retyped as 11): both are listed in id order, and the default
        // selection is the FIRST, not the last one seen (the row check below requires channel 1).
        {"two-time-channels",
         {{cdt + "PCMIN;", cdt + "11   ;"}},
         none,
         {"1 - IRIG-B", "26 - CH-16 AGC STEP CALS 800K"}},
        {"name-cdln-when-no-dsi", {{dsi_off, dsi_broken}}, {"26 - MrgStream-16"}, irig},
        {"name-empty-when-neither", {{dsi_off, dsi_broken}, {cdln_on, cdln_broken}}, {"26 - "}, irig},
        {"name-pdln-when-neither", {{dsi_off, dsi_broken}, {cdln_on, cdln_broken}, pdln}, {"26 - Q"}, irig},
        {"name-dsi-beats-pdln", {pdln}, shown, irig},
        // A control character in a name is a space: the name is one line in the log and in a CSV's header. A tab stays.
        {"name-tab",
         {{dsi_off + "CH-16 AGC", dsi_off + "CH-16\tAGC"}},
         {"26 - CH-16\tAGC STEP CALS 800K"},
         irig},
        {"name-escape", {{dsi_off + "CH-16 AGC", dsi_off + "CH-16\x1B" "AGC"}}, shown, irig},
        {"name-delete", {{dsi_off + "CH-16 AGC", dsi_off + "CH-16\x7F" "AGC"}}, shown, irig},
        {"name-cdln-escape",
         {{dsi_off, dsi_broken}, {cdln_on + "MrgStream", cdln_on + "Mrg\x1Btream"}},
         {"26 - Mrg tream-16"},
         irig},
        {"name-pdln-escape",
         {{dsi_off, dsi_broken}, {cdln_on, cdln_broken}, {R"(R-1\PDTF-27:1;)", "R-1\\PDLN-27:\x1B;"}},
         {"26 -  "},
         irig},
        {"name-cdln-beats-pdln", {{dsi_off, dsi_broken}, pdln}, {"26 - MrgStream-16"}, irig},
        // A name outside ASCII is UTF-8 in the file (an accented letter is two bytes, so the edit trades "H-" for it
        // and keeps the length) and has to come out as the same text.
        {"name-non-ascii",
         {{R"(R-1\DSI-27:CH-16 AGC)", std::string(R"(R-1\DSI-27:C)") + utf8(u8"é") + "-1 AGC"}},
         {std::string("26 - C") + utf8(u8"é") + "-1 AGC STEP CALS 800K"},
         irig},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        TempDir dir;
        const fs::path path = writePatchedStepCal(dir, row.edits);
        Chapter10Reader reader;
        REQUIRE_MESSAGE(reader.loadChannels(path), reader.lastError());
        CHECK(spelled(reader.getPCMChannelList()) == row.pcm_list);
        CHECK(spelled(reader.getTimeChannelList()) == row.time_list);
        CHECK(reader.getFirstPCMChannelID() == (row.pcm_list.empty() ? -1 : 26));
        CHECK(reader.getFirstTimeChannelID() == (row.time_list.empty() ? -1 : 1));
    }
}

TEST_CASE("Chapter10Reader: a file that fails to open leaves the previous channels alone")
{
    Chapter10Reader reader;
    loadFixture(reader, "prn_testfile, sample.ch10");
    const Strings before = spelled(reader.getPCMChannelList());

    TempDir dir;
    CHECK(!reader.loadChannels(dir.file("missing.ch10")));
    CHECK(!reader.lastError().empty());
    CHECK(spelled(reader.getPCMChannelList()) == before);
}

TEST_CASE("Chapter10Reader: a second load replaces what the first left behind")
{
    Chapter10Reader reader;
    loadFixture(reader, "prn_testfile, sample.ch10");
    const Strings prn_pcm = spelled(reader.getPCMChannelList());
    REQUIRE(prn_pcm.size() == 4);

    // Load the same file again: the lists are what one load gives (not doubled).
    loadFixture(reader, "prn_testfile, sample.ch10");
    CHECK(spelled(reader.getPCMChannelList()) == prn_pcm);
    CHECK(spelled(reader.getTimeChannelList()) == Strings{"1 - IRIG-B"});
    CHECK(reader.getFirstPCMChannelID() == 13);

    // A different file replaces the channels outright.
    loadFixture(reader, "step_cal, example.ch10");
    CHECK(spelled(reader.getPCMChannelList()) == Strings{"26 - CH-16 AGC STEP CALS 800K"});
    CHECK(reader.getFirstPCMChannelID() == 26);
    CHECK(reader.getPCMChannelList().size() == 1);

    // After a failure, a load that works reports nothing.
    TempDir dir;
    CHECK(!reader.loadChannels(dir.file("missing.ch10")));
    CHECK(!reader.lastError().empty());
    CHECK(reader.loadChannels(recordingFile("prn_testfile, sample.ch10")));
    CHECK(reader.lastError().empty());
}

TEST_CASE("Chapter10Reader: the time channel list names the time channels")
{
    // The list a C ABI hands a host, as (id, bare name) pairs.
    Chapter10Reader reader;
    CHECK(reader.getTimeChannelList().empty());   // nothing loaded, nothing listed

    loadFixture(reader, "prn_testfile, sample.ch10");
    const auto times = reader.getTimeChannelList();
    REQUIRE(times.size() == 1);
    CHECK(times[0].first == 1);
    CHECK(times[0].second == "IRIG-B");
    CHECK(times[0].first == reader.getFirstTimeChannelID());

    // And a different file replaces it, as it replaces the PCM list.
    loadFixture(reader, "step_cal, example.ch10");
    CHECK(spelled(reader.getTimeChannelList()) == Strings{"1 - IRIG-B"});
}

TEST_CASE("Chapter10Reader: a TMATS data rate is read as a whole positive decimal number, or not at all")
{
    // Six characters, replacing "800000" in P-16\D2. A rate that is not a positive number is "not described", not a
    // rate.
    struct Row { const char* name; const char* value; double expected; };
    const Row rows[] = {
        {"unchanged", "800000", 800000.0},     {"exponent", "8e5   ", 800000.0},
        {"leading-spaces", "  4000", 4000.0},  {"trailing-spaces", "4000  ", 4000.0},
        {"leading-plus", "+80000", 80000.0},   {"fraction", "1234.5", 1234.5},
        {"negative", "-80000", 0.0},           {"zero", "0     ", 0.0},
        {"junk", "80000x", 0.0},               {"word", "abcdef", 0.0},
        {"group-separator", "1,0000", 0.0},    {"nan", "nan   ", 0.0},
    };
    for (const Row& row : rows)
    {
        INFO(row.name);
        TempDir dir;
        const fs::path path =
            writePatchedStepCal(dir, {{R"(P-16\D2:800000;)", std::string(R"(P-16\D2:)") + row.value + ";"}});
        Chapter10Reader reader;
        REQUIRE_MESSAGE(reader.loadChannels(path), reader.lastError());
        CHECK(reader.getTmatsDataRateBps(26) == row.expected);
    }
}

TEST_CASE("Chapter10Reader: getFirstPCMChannelID returns a valid id")
{
    Chapter10Reader reader;
    loadFixture(reader, "agc_nzl_rasa_testfile.ch10");
    const int first_pcm = reader.getFirstPCMChannelID();
    CHECK(first_pcm != -1);
    CHECK(first_pcm == reader.getPCMChannelList().front().first);
}

namespace {

/// The irig106 handles open in the process: slots of the library's hundred-entry table in use.
int openIrig106Handles()
{
    const auto lock = lockIrig106Setup();
    int open = 0;
    for (const auto& slot : Irig106::g_suI106Handle)
    {
        open += slot.bInUse ? 1 : 0;
    }
    return open;
}

} // namespace

TEST_CASE("Chapter10Reader: a load gives its irig106 handle back however it ends, and a destroyed reader holds none")
{
    // The library has a hundred handles for the whole process, so one a reader keeps is gone for good. Every way a load
    // can end closes the file it opened; the reader's destructor closes one a load left open (only a throw part-way, a
    // std::bad_alloc while listing the channels, can) under the setup lock, as Ch10PacketReader's does.
    const std::string original = readBytes(recordingFile("step_cal, example.ch10"));
    std::string corrupt_tmats = original;
    setPacketDataLength(corrupt_tmats, 0, firstPacketLength(original));
    TempDir dir;
    struct Row { const char* name; std::string bytes; bool loads; };
    const Row rows[] = {
        {"a recording that loads", original, true},
        {"cut before time can be established", original.substr(0, 100), false},
        {"a TMATS packet whose data length is corrupt", corrupt_tmats, false},
        {"not a recording", "this is not a recording\n", false},
    };
    const int before = openIrig106Handles();
    for (const Row& row : rows)
    {
        INFO(row.name);
        const fs::path path = dir.file("generated.ch10");
        writeBytes(path, row.bytes);
        {
            Chapter10Reader reader;
            CHECK(reader.loadChannels(path) == row.loads);
            CHECK(openIrig106Handles() == before);
            CHECK(reader.loadChannels(path) == row.loads);   // loaded again, by the same reader
            CHECK(openIrig106Handles() == before);
        }
        CHECK(openIrig106Handles() == before);
    }

    // A reader whose load closed its file does not close it again when it goes: by then the library may have given that
    // slot to someone else (it hands out the lowest free one), whose file it would close.
    const fs::path path = recordingFile("step_cal, example.ch10");
    auto meta = std::make_unique<Chapter10Reader>();
    REQUIRE(meta->loadChannels(path));
    int other = -1;
    {
        const auto lock = lockIrig106Setup();
        const Irig106::EnI106Status opened = Irig106::enI106Ch10Open(&other, path.string().c_str(), Irig106::I106_READ);
        REQUIRE((opened == Irig106::I106_OK || opened == Irig106::I106_OPEN_WARNING));
    }
    CHECK(openIrig106Handles() == before + 1);
    meta.reset();
    CHECK(openIrig106Handles() == before + 1);
    const auto lock = lockIrig106Setup();
    Irig106::enI106Ch10Close(other);
}
