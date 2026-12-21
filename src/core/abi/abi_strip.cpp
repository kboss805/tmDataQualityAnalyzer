/**
 * @file abi_strip.cpp
 * @brief Strip DQM/DQE Header, through the C ABI (revision 8).
 *
 * Only translation: the strip is dqestrip::Stripper; this checks the request, hands the host's callbacks to it, and
 * gives the finished reports back.
 */

#include "tmdq_abi.h"

#include <cctype>
#include <charconv>
#include <cstddef>
#include <format>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "abi_events.h"
#include "abi_internal.h"
#include "dqe.h"
#include "dqestrip.h"

namespace {

constexpr std::size_t kRequestMinimum = sizeof(tmdq_strip_request);
constexpr std::size_t kChannelMinimum = sizeof(tmdq_strip_channel);
constexpr std::size_t kInfoMinimum    = sizeof(tmdq_strip_info);
constexpr std::size_t kResultMinimum  = sizeof(tmdq_strip_channel_report);

/// Four hex digits as a sync word (empty: the standard's), or false.
bool parseSyncWord(const std::string& text, std::uint16_t& out)
{
    if (text.empty())
    {
        out = dqe::kSyncWord;
        return true;
    }
    if (text.size() != dqe::kSyncBits / 4)
    {
        return false;
    }
    for (const char c : text)
    {
        if (!std::isxdigit(static_cast<unsigned char>(c)))
        {
            return false;
        }
    }
    unsigned value = 0;
    const auto [end, ec] = std::from_chars(text.data(), text.data() + text.size(), value, 16);
    out = static_cast<std::uint16_t>(value);
    return ec == std::errc() && end == text.data() + text.size();
}

} // namespace

/// A strip: the sink (shared so it outlives the strip's thread), the strip, and the lines its results hand out.
struct tmdq_strip
{
    std::shared_ptr<tmdq::CallbackEvents> events;
    dqestrip::Stripper                    stripper;

    std::once_flag           textBuilt;
    std::vector<std::string> lines;
};

int32_t tmdq_strip_start(const tmdq_strip_request* request, const tmdq_callbacks* callbacks, tmdq_strip** out)
{
    if (!tmdq::beginHandleOut(out))
    {
        return TMDQ_ERR_BADARG;
    }

    return tmdq::guarded("tmdq_strip_start", [&]() -> int32_t {
        tmdq_strip_request req{};
        if (!tmdq::readStruct(request, kRequestMinimum, req))
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "null request or a struct_size that is too small");
        }
        if (!req.input_utf8 || !*req.input_utf8 || !req.output_utf8 || !*req.output_utf8)
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "no input or no output");
        }
        if (req.channel_count < 1 || !req.channels)
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "no channels to strip");
        }
        tmdq_callbacks cb{};
        if (callbacks && !tmdq::readStruct(callbacks, tmdq::kCallbacksMinimum, cb))
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "a callbacks struct_size that is too small");
        }

        dqestrip::Request built;
        built.input  = tmdq::pathFromUtf8(req.input_utf8);
        built.output = tmdq::pathFromUtf8(req.output_utf8);
        for (int32_t i = 0; i < req.channel_count; ++i)
        {
            tmdq_strip_channel c{};
            if (!tmdq::readStruct(req.channels[i], kChannelMinimum, c))
            {
                return tmdq::fail(TMDQ_ERR_BADARG, "a null channel or a struct_size that is too small");
            }
            dqestrip::ChannelRequest channel;
            channel.channelId = c.channel_id;
            const std::string sync = tmdq::textOf(c.sync_word_utf8);
            if (!parseSyncWord(sync, channel.syncWord))
            {
                return tmdq::fail(TMDQ_ERR_BADARG, std::format("Channel {}: the DQE sync word must be four hex "
                                                               "digits (16 bits), not '{}'.",
                                                               c.channel_id, sync));
            }
            const int32_t bits = c.payload_bits == 0 ? static_cast<int32_t>(dqe::kDefaultPayloadBits) : c.payload_bits;
            if (bits < 0 || !dqe::isValidPayloadBits(static_cast<std::uint32_t>(bits)))
            {
                return tmdq::fail(TMDQ_ERR_BADARG, std::format("Channel {}: the DQE payload size must be {} to {} "
                                                               "bits in steps of {}, not {}.",
                                                               c.channel_id, dqe::kMinPayloadBits,
                                                               dqe::kMaxPayloadBits, dqe::kPayloadStepBits, bits));
            }
            channel.payloadBits = static_cast<std::uint32_t>(bits);
            built.channels.push_back(channel);
        }

        auto strip    = std::make_unique<tmdq_strip>();
        strip->events = std::make_shared<tmdq::CallbackEvents>(cb);
        strip->stripper.start(std::move(built), strip->events);
        *out = strip.release();
        return TMDQ_OK;
    });
}

void tmdq_strip_cancel(tmdq_strip* strip)
{
    if (strip)
    {
        strip->stripper.cancel();
    }
}

int32_t tmdq_strip_running(const tmdq_strip* strip) { return strip && strip->stripper.running() ? 1 : 0; }

void tmdq_strip_wait(tmdq_strip* strip)
{
    if (strip)
    {
        if (strip->events && strip->events->delivering())
        {
            tmdq::setError("tmdq_strip_wait was called from one of the strip's own callbacks and did not wait");
            return;
        }
        (void)tmdq::guarded("tmdq_strip_wait", [&]() -> int32_t {
            strip->stripper.wait();
            return TMDQ_OK;
        });
    }
}

void tmdq_strip_free(tmdq_strip* strip)
{
    if (strip && strip->events && strip->events->delivering())
    {
        tmdq::setError("tmdq_strip_free was called from one of the strip's own callbacks: the strip was not released");
        return;
    }
    delete strip;
}

int32_t tmdq_strip_result(const tmdq_strip* strip, tmdq_strip_info* out)
{
    tmdq::clearError();
    if (!strip)
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "null strip");
    }
    if (strip->stripper.running())
    {
        return tmdq::fail(TMDQ_ERR_STATE, "the strip is still running");
    }
    return tmdq::guarded("tmdq_strip_result", [&]() -> int32_t {
        tmdq_strip_info info{};
        info.channel_count = static_cast<int32_t>(strip->stripper.reports().size());
        info.succeeded     = strip->stripper.succeeded() ? 1 : 0;
        info.canceled      = strip->stripper.canceled() ? 1 : 0;
        info.error_utf8    = strip->stripper.error().c_str();
        return tmdq::writeOut(info, kInfoMinimum, out);
    });
}

int32_t tmdq_strip_channel_result(const tmdq_strip* strip, int32_t index, tmdq_strip_channel_report* out)
{
    tmdq::clearError();
    if (!strip)
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "null strip");
    }
    if (strip->stripper.running())
    {
        return tmdq::fail(TMDQ_ERR_STATE, "the strip is still running");
    }
    const std::vector<dqestrip::ChannelReport>& reports = strip->stripper.reports();
    if (index < 0 || static_cast<std::size_t>(index) >= reports.size())
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "channel index out of range");
    }
    return tmdq::guarded("tmdq_strip_channel_result", [&]() -> int32_t {
        auto& s = const_cast<tmdq_strip&>(*strip);   // the lines are built once, lazily, and then only read
        std::call_once(s.textBuilt, [&] {
            for (const dqestrip::ChannelReport& r : reports)
            {
                s.lines.push_back(dqestrip::reportLine(r));
            }
        });
        const dqestrip::ChannelReport& r = reports[static_cast<std::size_t>(index)];
        tmdq_strip_channel_report result{};
        result.channel_id    = r.channelId;
        result.format2       = r.format2 ? 1 : 0;
        result.locked        = r.locked ? 1 : 0;
        result.swapped       = r.swapped ? 1 : 0;
        result.inverted      = r.inverted ? 1 : 0;
        result.headers_cut   = static_cast<int64_t>(r.headersCut);
        result.by_spacing    = static_cast<int64_t>(r.bySpacing);
        result.moves         = static_cast<int64_t>(r.moves);
        result.unlocked_bits = static_cast<int64_t>(r.unlockedBits);
        result.pad_bits      = static_cast<int64_t>(r.padBits);
        result.old_rate      = r.oldRate;
        result.new_rate      = r.newRate;
        result.line_utf8     = s.lines[static_cast<std::size_t>(index)].c_str();
        return tmdq::writeOut(result, kResultMinimum, out);
    });
}

int32_t tmdq_strip_format2_payload_bits(const char* path_utf8, int32_t channel_id)
{
    tmdq::clearError();
    if (!path_utf8 || !*path_utf8)
    {
        tmdq::setError("null path");
        return -1;
    }
    int32_t bits = -1;
    const int32_t status = tmdq::guarded("tmdq_strip_format2_payload_bits", [&]() -> int32_t {
        bits = static_cast<int32_t>(dqestrip::format2PayloadBits(tmdq::pathFromUtf8(path_utf8), channel_id));
        return TMDQ_OK;
    });
    return status == TMDQ_OK ? bits : -1;
}
