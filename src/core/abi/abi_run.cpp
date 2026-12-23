/**
 * @file abi_run.cpp
 * @brief Runs of N streams over one recording, through the C ABI.
 *
 * This file only translates. The pipeline (one reader, a queue and a worker thread per stream, the order
 * they start and stop in) is `PipelineRunner`; turning a stream's settings into a job, and every message a
 * rejected setting produces, is `buildStreamJob`. What a setting means is decided there, not here.
 */

#include "tmdq_abi.h"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>
#include <utility>
#include <vector>

#include "abi_events.h"
#include "abi_internal.h"
#include "calibrationprofile.h"
#include "pipelinerunner.h"
#include "processedstreamdata.h"
#include "processingparams.h"
#include "streamjobbuilder.h"

namespace {

// A host built before revision 5 (or 10, which added to both again) ends these two structs earlier: what it leaves
// out reads as zero (readStruct) or is not written (writeStruct).
constexpr std::size_t kStreamConfigMinimum = offsetof(tmdq_stream_config, dqe_payload_bits);
constexpr std::size_t kRunRequestMinimum   = sizeof(tmdq_run_request);
constexpr std::size_t kStreamInfoMinimum   = offsetof(tmdq_stream_info, bep);
constexpr std::size_t kSeriesMinimum       = sizeof(tmdq_channel_series);

using tmdq::CallbackEvents;

static_assert(static_cast<int>(StreamMode::ReceiverChannelInfo) == TMDQ_MODE_RECEIVER_CHANNEL_INFO);
static_assert(static_cast<int>(StreamMode::FrameSyncLockStats) == TMDQ_MODE_FRAME_SYNC_LOCK);
static_assert(static_cast<int>(StreamMode::DqmDqe) == TMDQ_MODE_DQM_DQE);
static_assert(static_cast<int>(StreamMode::BitErrorRate) == TMDQ_MODE_BIT_ERROR_RATE);
static_assert(static_cast<int>(PrnPattern::Prn11) == TMDQ_PRN_11);
static_assert(static_cast<int>(PrnPattern::Prn15) == TMDQ_PRN_15);

/// A reason this setup is not usable, as the application words it.
constexpr const char* kNoStreams = "No streams selected for processing. Configure streams first.";

bool toStreamMode(int32_t value, StreamMode& mode)
{
    switch (value)
    {
        case TMDQ_MODE_RECEIVER_CHANNEL_INFO: mode = StreamMode::ReceiverChannelInfo; return true;
        case TMDQ_MODE_FRAME_SYNC_LOCK:       mode = StreamMode::FrameSyncLockStats; return true;
        case TMDQ_MODE_DQM_DQE:               mode = StreamMode::DqmDqe; return true;
        case TMDQ_MODE_BIT_ERROR_RATE:        mode = StreamMode::BitErrorRate; return true;
        default:                              return false;
    }
}

/// Reads one stream's settings off the wire. @return false with a reason in @p error.
bool readStreamConfig(const tmdq_stream_config* wire, StreamJobConfig& out, std::string& error)
{
    tmdq_stream_config c{};
    if (!tmdq::readStruct(wire, kStreamConfigMinimum, c))
    {
        error = "a stream config is null or its struct_size is too small";
        return false;
    }
    if (!toStreamMode(c.mode, out.mode))
    {
        error = "unknown stream mode " + std::to_string(c.mode);
        return false;
    }
    if (c.calibration_count < 0 || (c.calibration_count > 0 && !c.calibration))
    {
        error = "calibration_count does not match the calibration array";
        return false;
    }

    out.pcmChannelId      = c.pcm_channel_id;
    out.label             = tmdq::textOf(c.label_utf8);
    out.syncPattern       = tmdq::textOf(c.sync_pattern_utf8);
    out.syncMask          = tmdq::textOf(c.sync_mask_utf8);
    out.bitsInMinorFrame  = c.bits_in_minor_frame;
    out.randomized        = c.randomized != 0;
    out.inverted          = c.inverted != 0;
    out.dataRateMbps      = c.data_rate_mbps;
    out.samplePeriodIndex = c.sample_period_index;
    out.polarityIndex     = c.polarity_index;
    out.slopeIndex        = c.slope_index;
    out.scaleDdBPerV      = c.scale_d_db_per_v;
    out.numReceivers      = c.num_receivers;
    out.receiverChannels  = c.receiver_channels;
    out.dqePayloadBits    = c.dqe_payload_bits;
    out.dqeSyncWord       = tmdq::textOf(c.dqe_sync_word_utf8);
    out.prnPattern        = c.prn_pattern;
    if (c.receiver_params_toml_utf8 && *c.receiver_params_toml_utf8)
    {
        out.receiverParamsToml = tmdq::pathFromUtf8(c.receiver_params_toml_utf8);
    }

    for (int32_t i = 0; i < c.calibration_count; ++i)
    {
        const tmdq_cal_profile& wireProfile = c.calibration[i];
        if (wireProfile.point_count < 0 || (wireProfile.point_count > 0 && !wireProfile.points))
        {
            error = "a calibration profile's point_count does not match its points";
            return false;
        }
        CalibrationProfile profile;
        profile.valid = wireProfile.valid != 0;
        profile.points.reserve(static_cast<std::size_t>(wireProfile.point_count));
        for (int32_t p = 0; p < wireProfile.point_count; ++p)
        {
            profile.points.push_back({wireProfile.points[p].raw_avg, wireProfile.points[p].true_db});
        }
        out.calibrationByWord.emplace(wireProfile.word_index, std::move(profile));   // the first of a word wins
    }
    return true;
}

} // namespace

/// A run: the runner and what it reports to. The runner joins its threads in its destructor, so freeing
/// the handle cancels a run in flight and waits for it.
struct tmdq_run
{
    std::shared_ptr<CallbackEvents> events;
    PipelineRunner                  runner;
};

int32_t tmdq_run_start(const tmdq_run_request* request, const tmdq_callbacks* callbacks, tmdq_run** out)
{
    if (!tmdq::beginHandleOut(out))
    {
        return TMDQ_ERR_BADARG;
    }

    return tmdq::guarded("tmdq_run_start", [&]() -> int32_t {
        tmdq_run_request req{};
        if (!tmdq::readStruct(request, kRunRequestMinimum, req))
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "null request or a struct_size that is too small");
        }
        if (!req.filename_utf8 || !*req.filename_utf8)
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "no filename");
        }
        if (req.time_channel_id < 0)
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "Invalid time channel.");
        }
        if (req.stream_count <= 0 || !req.streams)
        {
            return tmdq::fail(TMDQ_ERR_BADARG, kNoStreams);
        }

        tmdq_callbacks cb{};
        if (callbacks && !tmdq::readStruct(callbacks, tmdq::kCallbacksMinimum, cb))
        {
            return tmdq::fail(TMDQ_ERR_BADARG, "a callbacks struct_size that is too small");
        }
        auto events = std::make_shared<CallbackEvents>(cb);

        // What is true of the whole file; each stream's own settings come with the stream.
        ProcessingParams base;
        base.filename      = tmdq::pathFromUtf8(req.filename_utf8);
        base.sourceId      = req.source_id;
        base.timeChannelId = req.time_channel_id;

        StreamJobContext context;
        context.appRoot   = tmdq::textOf(req.app_root_utf8);
        context.swapBytes = req.swap_bytes != 0;

        std::vector<StreamJob> jobs;
        for (int32_t i = 0; i < req.stream_count; ++i)
        {
            std::string why;
            StreamJobConfig config;
            if (!readStreamConfig(req.streams[i], config, why))
            {
                return tmdq::fail(TMDQ_ERR_BADARG, "stream " + std::to_string(i) + ": " + why);
            }

            StreamJob job;
            StreamJobReport report;
            if (!buildStreamJob(config, base, context, job, report))
            {
                return tmdq::fail(TMDQ_ERR_JOB, report.error);
            }
            for (const std::string& line : report.log)
            {
                events->logMessage(line);
            }
            jobs.push_back(std::move(job));
        }

        auto run = std::make_unique<tmdq_run>();
        run->events = events;
        std::string startError;
        if (!run->runner.start(std::move(jobs), events, startError))
        {
            return tmdq::fail(TMDQ_ERR_PREPARE,
                              startError.empty() ? std::string("PipelineRunner::start failed") : startError);
        }
        *out = run.release();
        return TMDQ_OK;
    });
}

void tmdq_run_cancel(tmdq_run* run)
{
    if (run)
    {
        run->runner.cancel();
    }
}

int32_t tmdq_run_running(const tmdq_run* run) { return run && run->runner.running() ? 1 : 0; }

void tmdq_run_wait(tmdq_run* run)
{
    if (run)
    {
        // From one of the run's own callbacks this would join the caller (the reader's thread, which also reports
        // `finished`) or wait for a thread that is waiting for this callback. The header forbids the call; it is
        // refused with a last error.
        if (run->events && run->events->delivering())
        {
            tmdq::setError("tmdq_run_wait was called from one of the run's own callbacks and did not wait");
            return;
        }
        (void)tmdq::guarded("tmdq_run_wait", [&]() -> int32_t {
            run->runner.wait();
            return TMDQ_OK;
        });
    }
}

void tmdq_run_free(tmdq_run* run)
{
    // The runner's destructor joins its threads. From one of the run's own callbacks that is a join of the caller
    // out of a destructor, which ends the process, or a wait for a thread that is waiting for this callback. The
    // header forbids the call; it is refused with a last error and the run is left for a free from outside.
    if (run && run->events && run->events->delivering())
    {
        tmdq::setError("tmdq_run_free was called from one of the run's own callbacks: the run was not released");
        return;
    }
    delete run;
}

int32_t tmdq_stream_result_info(const tmdq_stream_result* result, tmdq_stream_info* out)
{
    tmdq::clearError();
    if (!result)
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "null result");
    }
    const ProcessedStreamData& d = *result->data;
    tmdq_stream_info info{};
    info.pcm_channel_id = d.pcmChannelId;
    info.label_utf8     = d.streamLabel.c_str();
    info.times_sec      = d.timesSec.data();
    // NULL, not an empty vector's data(), when the stream has none (a receiver stream has no lock series).
    info.lock_percent   = d.lockPercent.empty() ? nullptr : d.lockPercent.data();
    info.missed_frames  = d.accumulatedMissedFrames.empty() ? nullptr : d.accumulatedMissedFrames.data();
    info.job_index      = d.jobIndex;
    info.source_id      = d.sourceId;
    switch (d.mode)
    {
        case StreamMode::FrameSyncLockStats:  info.mode = TMDQ_MODE_FRAME_SYNC_LOCK; break;
        case StreamMode::DqmDqe:              info.mode = TMDQ_MODE_DQM_DQE; break;
        case StreamMode::BitErrorRate:        info.mode = TMDQ_MODE_BIT_ERROR_RATE; break;
        case StreamMode::ReceiverChannelInfo: info.mode = TMDQ_MODE_RECEIVER_CHANNEL_INFO; break;
    }
    info.bep            = d.bep.empty() ? nullptr : d.bep.data();
    info.bit_errors     = d.estimatedBitErrors.empty() ? nullptr : d.estimatedBitErrors.data();
    info.bit_error_rate     = d.bitErrorRate.empty() ? nullptr : d.bitErrorRate.data();
    info.counted_bit_errors = d.countedBitErrors.empty() ? nullptr : d.countedBitErrors.data();
    info.sample_count   = static_cast<int32_t>(d.timesSec.size());
    info.channel_count  = static_cast<int32_t>(d.channels.size());
    return tmdq::writeOut(info, kStreamInfoMinimum, out);
}

int32_t tmdq_stream_result_channel(const tmdq_stream_result* result, int32_t index, tmdq_channel_series* out)
{
    tmdq::clearError();
    if (!result)
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "null result");
    }
    // A negative index wraps to a huge size_t, so the one comparison refuses both ends.
    if (static_cast<std::size_t>(index) >= result->data->channels.size())
    {
        return tmdq::fail(TMDQ_ERR_BADARG, "channel index out of range");
    }
    const ProcessedChannelSeries& s = result->data->channels[static_cast<std::size_t>(index)];
    tmdq_channel_series series{};
    series.word_index = s.word;
    series.name_utf8  = s.name.c_str();
    series.values     = s.values.data();
    return tmdq::writeOut(series, kSeriesMinimum, out);
}

void tmdq_stream_result_free(tmdq_stream_result* result) { delete result; }
