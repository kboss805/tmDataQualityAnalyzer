// Strip DQM/DQE Header through the C ABI (revision 8): the request checked, the strip run on the library's thread and
// reported through the host's callbacks, its reports handed back.

#include <cstdint>
#include <string>
#include <vector>

#include "doctest.h"
#include "test_abi_support.h"

namespace {

struct StripRequest
{
    std::string                            input;
    std::string                            output;
    std::vector<tmdq_strip_channel>        channels;
    std::vector<const tmdq_strip_channel*> pointers;
    tmdq_strip_request                     req{};

    StripRequest(std::string in, std::string out, const std::vector<std::pair<int, int>>& wanted,
                 const char* sync = nullptr)
        : input(std::move(in)), output(std::move(out))
    {
        for (const auto& [channel, bits] : wanted)
        {
            auto c = sized<tmdq_strip_channel>();
            c.channel_id     = channel;
            c.payload_bits   = bits;
            c.sync_word_utf8 = sync;
            channels.push_back(c);
        }
        for (const tmdq_strip_channel& c : channels)
        {
            pointers.push_back(&c);
        }
        req               = sized<tmdq_strip_request>();
        req.input_utf8    = input.c_str();
        req.output_utf8   = output.c_str();
        req.channels      = pointers.data();
        req.channel_count = static_cast<int32_t>(pointers.size());
    }
};

} // namespace

TEST_CASE("Abi: a strip runs on the library's thread, logs a line a channel, and hands its reports back")
{
    Scratch scratch;
    const std::string output = scratch.filePath("stripped.ch10");
    StripRequest r(recording("dqe_synthetic.ch10"), output, {{3, 1024}, {6, 0}}, "fac4");
    Seen seen;
    const tmdq_callbacks callbacks = seen.callbacks();
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, &callbacks, &strip) == TMDQ_OK);
    REQUIRE(strip != nullptr);
    tmdq_strip_wait(strip);
    CHECK(tmdq_strip_running(strip) == 0);

    auto info = sized<tmdq_strip_info>();
    REQUIRE(tmdq_strip_result(strip, &info) == TMDQ_OK);
    CHECK(info.succeeded == 1);
    CHECK(info.canceled == 0);
    CHECK(std::string(info.error_utf8).empty());
    REQUIRE(info.channel_count == 2);

    auto three = sized<tmdq_strip_channel_report>();
    REQUIRE(tmdq_strip_channel_result(strip, 0, &three) == TMDQ_OK);
    CHECK(three.channel_id == 3);
    CHECK(three.format2 == 0);
    CHECK(three.locked == 1);
    CHECK(three.swapped == 1);   // the recorder's order
    CHECK(three.headers_cut == 933);
    CHECK(three.by_spacing == 24);
    auto six = sized<tmdq_strip_channel_report>();
    REQUIRE(tmdq_strip_channel_result(strip, 1, &six) == TMDQ_OK);
    CHECK(six.format2 == 1);
    CHECK(six.headers_cut == 242);
    CHECK(six.by_spacing == 5);
    CHECK(six.new_rate == static_cast<uint32_t>(std::llround(six.old_rate * 4096.0 / 4144.0)));
    auto none = sized<tmdq_strip_channel_report>();
    CHECK(tmdq_strip_channel_result(strip, 2, &none) == TMDQ_ERR_BADARG);

    const auto events = seen.snapshot();
    const auto has = [&](const std::string& text) {
        return std::any_of(events.begin(), events.end(), [&](const std::string& e) { return e == text; });
    };
    CHECK(has("log:" + std::string(three.line_utf8)));
    CHECK(has("log:" + std::string(six.line_utf8)));
    CHECK(contains(three.line_utf8, "Channel 3: 933 headers cut (24 by spacing alone)"));
    CHECK(contains(six.line_utf8, "Channel 6 (DQE packets, written as PCM Format 1): 242 headers cut"));
    CHECK(has("log:Wrote " + output + "."));
    CHECK(has("progress:100"));
    CHECK(events.back() == "finished:1");
    CHECK(fs::exists(textfile::pathFromUtf8(output)));
    tmdq_strip_free(strip);
}

TEST_CASE("Abi: a strip request that cannot run is refused, and a failure deletes the output")
{
    Scratch scratch;
    Seen seen;
    const tmdq_callbacks callbacks = seen.callbacks();
    tmdq_strip* strip = reinterpret_cast<tmdq_strip*>(std::uintptr_t{1});

    StripRequest badSync(recording("dqe_synthetic.ch10"), scratch.filePath("a.ch10"), {{2, 4096}}, "FAC");
    CHECK(tmdq_strip_start(&badSync.req, &callbacks, &strip) == TMDQ_ERR_BADARG);
    CHECK(strip == nullptr);
    CHECK(std::string(tmdq_last_error()) ==
          "Channel 2: the DQE sync word must be four hex digits (16 bits), not 'FAC'.");

    StripRequest badSize(recording("dqe_synthetic.ch10"), scratch.filePath("a.ch10"), {{2, 4000 + 16}});
    CHECK(tmdq_strip_start(&badSize.req, &callbacks, &strip) == TMDQ_ERR_BADARG);
    CHECK(contains(tmdq_last_error(), "1024 to 16384 bits in steps of 32, not 4016"));

    StripRequest noChannels(recording("dqe_synthetic.ch10"), scratch.filePath("a.ch10"), {});
    CHECK(tmdq_strip_start(&noChannels.req, &callbacks, &strip) == TMDQ_ERR_BADARG);
    StripRequest noOutput(recording("dqe_synthetic.ch10"), "", {{2, 4096}});
    CHECK(tmdq_strip_start(&noOutput.req, &callbacks, &strip) == TMDQ_ERR_BADARG);
    CHECK(tmdq_strip_start(nullptr, &callbacks, &strip) == TMDQ_ERR_BADARG);
    CHECK(seen.snapshot().empty());

    // Not a recording: the strip starts, fails on its thread, says why, and leaves no file.
    const std::string notCh10 = writeFile(scratch.filePath("not a recording.ch10"), std::string(100, 'x'));
    const std::string output  = scratch.filePath("b.ch10");
    StripRequest bad(notCh10, output, {{2, 4096}});
    REQUIRE(tmdq_strip_start(&bad.req, &callbacks, &strip) == TMDQ_OK);
    tmdq_strip_wait(strip);
    auto info = sized<tmdq_strip_info>();
    REQUIRE(tmdq_strip_result(strip, &info) == TMDQ_OK);
    CHECK(info.succeeded == 0);
    CHECK(info.canceled == 0);
    CHECK(contains(info.error_utf8, "Chapter 10"));
    CHECK(seen.snapshot().back() == "finished:0");
    CHECK_FALSE(fs::exists(textfile::pathFromUtf8(output)));
    tmdq_strip_free(strip);
    tmdq_strip_free(nullptr);
}

TEST_CASE("Abi: a channel of DQE packets gives the strip dialog its payload size")
{
    CHECK(tmdq_strip_format2_payload_bits(recording("dqe_synthetic.ch10").c_str(), 6) == 4096);
    CHECK(tmdq_strip_format2_payload_bits(recording("dqe_synthetic.ch10").c_str(), 2) == 0);
    CHECK(tmdq_strip_format2_payload_bits((rootUtf8() + "/tests/data/no such recording.ch10").c_str(), 6) == -1);
    CHECK(std::string(tmdq_last_error()).size() > 0);
    CHECK(tmdq_strip_format2_payload_bits(nullptr, 6) == -1);
}
