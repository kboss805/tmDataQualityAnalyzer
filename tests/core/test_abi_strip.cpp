// Strip DQM/DQE Header through the C ABI (revision 8): the request checked, the strip run on the library's thread and
// reported through the host's callbacks, its reports handed back, canceled and freed.

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "doctest.h"
#include "dqe.h"
#include "dqestrip.h"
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

/// Callbacks that hold the strip at its first progress report until released, and, when told to, call the functions a
/// callback must not (wait, free) from `finished`.
struct Gate
{
    std::mutex              mutex;
    std::condition_variable cv;
    bool                    parked = false;
    bool                    released = false;
    std::chrono::milliseconds pace{0};   ///< What every report after the parked one takes.
    std::atomic<tmdq_strip*> strip{nullptr};
    bool                    waitAndFreeFromFinished = false;
    std::string             waitError;
    std::string             freeError;
    int                     finishedSuccess = -1;

    static void onProgress(void* u, int32_t)
    {
        Gate& g = *static_cast<Gate*>(u);
        std::unique_lock<std::mutex> l(g.mutex);
        if (g.parked)
        {
            l.unlock();
            std::this_thread::sleep_for(g.pace);
            return;
        }
        g.parked = true;
        g.cv.notify_all();
        g.cv.wait_for(l, std::chrono::seconds(30), [&] { return g.released; });
    }
    static void onFinished(void* u, int32_t ok)
    {
        Gate& g = *static_cast<Gate*>(u);
        g.finishedSuccess = ok;
        if (g.waitAndFreeFromFinished)
        {
            for (int i = 0; i < 1000 && g.strip.load() == nullptr; ++i)
            {
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
            }
            tmdq_strip_wait(g.strip.load());
            g.waitError = tmdq_last_error();
            tmdq_strip_free(g.strip.load());
            g.freeError = tmdq_last_error();
        }
    }

    tmdq_callbacks callbacks()
    {
        auto c = sized<tmdq_callbacks>();
        c.user     = this;
        c.progress = &onProgress;
        c.finished = &onFinished;
        return c;
    }

    bool waitUntilParked()
    {
        std::unique_lock<std::mutex> l(mutex);
        return cv.wait_for(l, std::chrono::seconds(30), [&] { return parked; });
    }
    void release()
    {
        std::lock_guard<std::mutex> l(mutex);
        released = true;
        cv.notify_all();
    }
};

} // namespace

TEST_CASE("Abi: a strip runs on the library's thread, logs a line a channel, and hands its reports back")
{
    Scratch scratch;
    const std::string output = scratch.filePath("stripped.ch10");
    StripRequest r(recording("dqe_synthetic.ch10"), output, {{3, 1024}, {5, 0}}, "fac4");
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
    CHECK(three.locked == 1);
    CHECK(three.swapped == 1);   // the recorder's order
    CHECK(three.headers_cut == 933);
    CHECK(three.by_spacing == 24);
    auto five = sized<tmdq_strip_channel_report>();   // payload 0: the standard's 4096
    REQUIRE(tmdq_strip_channel_result(strip, 1, &five) == TMDQ_OK);
    CHECK(five.inverted == 1);
    CHECK(five.headers_cut == 242);
    CHECK(five.by_spacing == 5);
    CHECK(five.new_rate == static_cast<uint32_t>(std::llround(five.old_rate * 4096.0 / 4144.0)));
    auto none = sized<tmdq_strip_channel_report>();
    CHECK(tmdq_strip_channel_result(strip, 2, &none) == TMDQ_ERR_BADARG);

    const auto events = seen.snapshot();
    const auto has = [&](const std::string& text) {
        return std::any_of(events.begin(), events.end(), [&](const std::string& e) { return e == text; });
    };
    CHECK(has("log:" + std::string(three.line_utf8)));
    CHECK(has("log:" + std::string(five.line_utf8)));
    CHECK(contains(three.line_utf8, "Channel 3: 933 headers cut (24 by spacing alone)"));
    CHECK(contains(five.line_utf8, "Channel 5: 242 headers cut (5 by spacing alone)"));
    CHECK(has("log:Wrote " + output + "."));
    CHECK(has("progress:100"));
    CHECK(events.back() == "finished:1");
    CHECK(fs::exists(textfile::pathFromUtf8(output)));
    tmdq_strip_free(strip);
}

TEST_CASE("Abi: a strip request that cannot run is refused, and a failure leaves no file")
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

    StripRequest twice(recording("dqe_synthetic.ch10"), scratch.filePath("a.ch10"), {{2, 4096}, {3, 4096}, {2, 4096}});
    CHECK(tmdq_strip_start(&twice.req, &callbacks, &strip) == TMDQ_ERR_BADARG);
    CHECK(strip == nullptr);
    CHECK(std::string(tmdq_last_error()) == "Channel 2: asked for more than once.");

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

TEST_CASE("Abi: a strip canceled while it runs ends unsuccessfully and leaves no file")
{
    Scratch scratch;
    const std::string output = scratch.filePath("canceled.ch10");
    StripRequest r(recording("dqe_synthetic.ch10"), output, {{2, 4096}});
    Gate gate;
    const tmdq_callbacks callbacks = gate.callbacks();
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, &callbacks, &strip) == TMDQ_OK);
    REQUIRE(gate.waitUntilParked());

    // While it runs there are no results to hand out.
    CHECK(tmdq_strip_running(strip) == 1);
    auto info = sized<tmdq_strip_info>();
    CHECK(tmdq_strip_result(strip, &info) == TMDQ_ERR_STATE);
    auto one = sized<tmdq_strip_channel_report>();
    CHECK(tmdq_strip_channel_result(strip, 0, &one) == TMDQ_ERR_STATE);

    tmdq_strip_cancel(strip);
    gate.release();
    tmdq_strip_wait(strip);
    REQUIRE(tmdq_strip_result(strip, &info) == TMDQ_OK);
    CHECK(info.succeeded == 0);
    CHECK(info.canceled == 1);
    CHECK(std::string(info.error_utf8).empty());
    CHECK(gate.finishedSuccess == 0);
    CHECK_FALSE(fs::exists(textfile::pathFromUtf8(output)));
    tmdq_strip_free(strip);
}

TEST_CASE("Abi: a strip freed while it runs is canceled and waited for")
{
    Scratch scratch;
    const std::string output = scratch.filePath("freed.ch10");
    StripRequest r(recording("dqe_synthetic.ch10"), output, {{2, 4096}});
    Gate gate;
    // Up to a hundred reports are left: a free that is slow to cancel still finds the strip running.
    gate.pace = std::chrono::milliseconds(20);
    const tmdq_callbacks callbacks = gate.callbacks();
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, &callbacks, &strip) == TMDQ_OK);
    REQUIRE(gate.waitUntilParked());

    std::thread freeing([&] { tmdq_strip_free(strip); });
    std::this_thread::sleep_for(std::chrono::milliseconds(50));   // free cancels, then waits for the parked thread
    gate.release();
    freeing.join();
    CHECK(gate.finishedSuccess == 0);
    CHECK_FALSE(fs::exists(textfile::pathFromUtf8(output)));
}

TEST_CASE("Abi: a strip cannot be waited for or freed from its own callback")
{
    Scratch scratch;
    StripRequest r(recording("dqe_synthetic.ch10"), scratch.filePath("own.ch10"), {{2, 4096}});
    Gate gate;
    gate.released = true;
    gate.waitAndFreeFromFinished = true;
    const tmdq_callbacks callbacks = gate.callbacks();
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, &callbacks, &strip) == TMDQ_OK);
    gate.strip = strip;
    tmdq_strip_wait(strip);
    CHECK(gate.finishedSuccess == 1);
    CHECK(contains(gate.waitError.c_str(), "did not wait"));
    CHECK(contains(gate.freeError.c_str(), "was not released"));
    auto info = sized<tmdq_strip_info>();
    CHECK(tmdq_strip_result(strip, &info) == TMDQ_OK);   // still there
    tmdq_strip_free(strip);
}

TEST_CASE("Abi: a strip's report carries the core's counts field by field")
{
    Scratch scratch;
    StripRequest r(recording("dqe_synthetic.ch10"), scratch.filePath("abi.ch10"), {{2, 4096}});
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, nullptr, &strip) == TMDQ_OK);
    tmdq_strip_wait(strip);
    auto abi = sized<tmdq_strip_channel_report>();
    REQUIRE(tmdq_strip_channel_result(strip, 0, &abi) == TMDQ_OK);
    tmdq_strip_free(strip);

    dqe::Settings settings;
    std::string error;
    REQUIRE(dqe::resolveSettings("", 4096, settings, error));
    dqestrip::Request request;
    request.input  = textfile::pathFromUtf8(recording("dqe_synthetic.ch10"));
    request.output = textfile::pathFromUtf8(scratch.filePath("core.ch10"));
    request.channels.push_back({2, settings});
    std::vector<dqestrip::ChannelReport> reports;
    const std::atomic<bool> cancel{false};
    REQUIRE_MESSAGE(dqestrip::strip(request, reports, error, cancel, [](int) {}), error);
    REQUIRE(reports.size() == 1);
    const dqestrip::ChannelReport& core = reports[0];
    CHECK(core.moves >= 2);   // the case means nothing with every count zero
    CHECK(abi.moves == static_cast<std::int64_t>(core.moves));
    CHECK(abi.unlocked_bits == static_cast<std::int64_t>(core.unlockedBits));
    CHECK(abi.pad_bits == static_cast<std::int64_t>(core.padBits));
    CHECK(abi.headers_cut == static_cast<std::int64_t>(core.headersCut));
    CHECK(abi.by_spacing == static_cast<std::int64_t>(core.bySpacing));
    CHECK(abi.old_rate == core.oldRate);
    CHECK(abi.new_rate == core.newRate);
}

TEST_CASE("Abi: a strip's report says how many bits it could not lock on")
{
    // step_cal's PCM channel (26) has no DQE, so every one of its bits is unlocked.
    Scratch scratch;
    StripRequest r(recording("step_cal, example.ch10"), scratch.filePath("plain.ch10"), {{26, 4096}});
    tmdq_strip* strip = nullptr;
    REQUIRE(tmdq_strip_start(&r.req, nullptr, &strip) == TMDQ_OK);
    tmdq_strip_wait(strip);
    auto abi = sized<tmdq_strip_channel_report>();
    REQUIRE(tmdq_strip_channel_result(strip, 0, &abi) == TMDQ_OK);
    CHECK(abi.locked == 0);
    CHECK(abi.unlocked_bits > 0);
    tmdq_strip_free(strip);
}
