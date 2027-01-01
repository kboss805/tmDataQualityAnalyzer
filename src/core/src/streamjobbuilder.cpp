/**
 * @file streamjobbuilder.cpp
 * @brief Implementation of buildStreamJob — validation and frame-parameter table for one stream.
 */

#include "streamjobbuilder.h"

#include <cmath>
#include <cstdint>
#include <format>
#include <memory>
#include <string>

#include "constants.h"
#include "dqe.h"
#include "framesetup.h"
#include "framesync.h"
#include "receiverparamsfile.h"

namespace {

/// The sample period an index names (0 = 1 s, 1 = 100 ms, 2 = 10 ms; tmdq_abi.h), or false for any other index: it
/// used to mean 100 ms in silence, which no host could have meant (the application clamps what it reads).
bool samplePeriodOf(int index, double& seconds)
{
    switch (index)
    {
        case 0: seconds = TimeConstants::kSamplePeriod1s;    return true;
        case 1: seconds = TimeConstants::kSamplePeriod100ms; return true;
        case 2: seconds = TimeConstants::kSamplePeriod10ms;  return true;
        default: return false;
    }
}

/// What a job of any mode starts as: the run's parameters with this stream's channel, acquisition (applyAcquisition,
/// which the calibration extraction shares), mode, label and averaging period, and a frame setup with nothing in it.
/// False, with the reason in @p error, for an averaging period that is not one of the three.
bool assembleJob(const StreamJobConfig& cfg, const ProcessingParams& base, Acquisition acquisition,
                 const StreamJobContext& context, StreamMode mode, const std::string& streamDesc, StreamJob& outJob,
                 std::string& error)
{
    acquisition.inverted     = cfg.inverted;
    acquisition.dataRateMbps = cfg.dataRateMbps;
    acquisition.swapBytes    = context.swapBytes;

    outJob.params = base;
    outJob.params.pcmChannelId = cfg.pcmChannelId;
    applyAcquisition(outJob.params, acquisition);
    outJob.params.mode        = mode;
    outJob.params.streamLabel = streamDesc;
    if (!samplePeriodOf(cfg.samplePeriodIndex, outJob.params.samplePeriodSec))
    {
        error = streamDesc + ": Sample period index is invalid.";
        return false;
    }
    outJob.frameSetup = std::make_shared<FrameSetup>();
    return true;
}

/// A DQM/DQE stream's job: the frame is the DQE block, its sync the DQE sync word (16 bits, every bit), its length the
/// payload and the 48-bit header. Never derandomized: the header is outside any randomizing (Appendix 2-G), and the
/// payload is not read. Inverted as asked, for a receiver that inverts the header with the data.
bool buildDqeJob(const StreamJobConfig& cfg, const ProcessingParams& base, const StreamJobContext& context,
                 const std::string& stream_desc, StreamJob& out_job, StreamJobReport& report)
{
    std::string& error = report.error;
    dqe::Settings settings;
    if (!dqe::resolveSettings(cfg.dqeSyncWord, cfg.dqePayloadBits, settings, error))
    {
        error = stream_desc + ": " + error;
        return false;
    }

    constexpr int kSyncBits = static_cast<int>(dqe::kSyncBits);
    Acquisition acquisition;
    acquisition.sync             = {settings.syncWord, fullSyncMask(kSyncBits), kSyncBits};
    acquisition.bitsInMinorFrame = static_cast<int>(settings.payloadBits + dqe::kHeaderBits);
    acquisition.randomized       = false;
    if (!assembleJob(cfg, base, acquisition, context, StreamMode::DqmDqe, stream_desc, out_job, error))
    {
        return false;
    }
    out_job.params.dqePayloadBits = settings.payloadBits;
    report.log.push_back("  " + stream_desc + std::format(": DQM/DQE, sync word {:04X}, {}-bit payload.",
                                                          settings.syncWord, settings.payloadBits));
    return true;
}

/// A Bit Error Rate stream's job: every bit compared with a PRN sequence (prnbitcheck.h), derandomized and inverted
/// first as asked. No frame is searched for, so no sync pattern or frame length is asked for either: the ones set here
/// are the Frame Sync defaults' shape, which only the recording's reader is handed and the worker never reads.
bool buildBerJob(const StreamJobConfig& cfg, const ProcessingParams& base, const StreamJobContext& context,
                 const std::string& stream_desc, StreamJob& out_job, StreamJobReport& report)
{
    if (cfg.prnPattern != static_cast<int>(PrnPattern::Prn11) && cfg.prnPattern != static_cast<int>(PrnPattern::Prn15))
    {
        report.error = stream_desc + ": A PRN pattern is required: PRN11 or PRN15.";
        return false;
    }

    Acquisition acquisition;
    constexpr int kSyncBits = 32;   // any: no sync is searched for
    acquisition.sync             = {0, fullSyncMask(kSyncBits), kSyncBits};
    acquisition.bitsInMinorFrame = PCMConstants::kDefaultFrameSyncLockBits;
    acquisition.randomized       = cfg.randomized;
    if (!assembleJob(cfg, base, acquisition, context, StreamMode::BitErrorRate, stream_desc, out_job, report.error))
    {
        return false;
    }
    out_job.params.prnPattern = static_cast<PrnPattern>(cfg.prnPattern);
    report.log.push_back("  " + stream_desc + std::format(": Bit Error Rate, PRN{}.", cfg.prnPattern));
    return true;
}

} // namespace

bool buildStreamJob(const StreamJobConfig& cfg, const ProcessingParams& base, const StreamJobContext& context,
                    StreamJob& out_job, StreamJobReport& report)
{
    std::string& error = report.error;
    const std::string stream_desc = cfg.label.empty() ? ("Ch " + std::to_string(cfg.pcmChannelId)) : cfg.label;

    if (cfg.mode == StreamMode::DqmDqe)
    {
        return buildDqeJob(cfg, base, context, stream_desc, out_job, report);
    }
    if (cfg.mode == StreamMode::BitErrorRate)
    {
        return buildBerJob(cfg, base, context, stream_desc, out_job, report);
    }
    // ---- Validate and decode inline frame sync fields ----
    // The decode and the assignment below are shared with the calibration extraction, which
    // must read the same bitstream (framesync.h).
    Acquisition acquisition;
    switch (resolveFrameSync(cfg.syncPattern, cfg.syncMask, acquisition.sync))
    {
        case FrameSyncError::None:
            break;
        case FrameSyncError::PatternEmpty:
            error = stream_desc + ": A frame sync pattern is required.";
            return false;
        case FrameSyncError::PatternInvalid:
            error = stream_desc + ": Invalid frame sync pattern '" + cfg.syncPattern + "'.";
            return false;
        case FrameSyncError::MaskInvalid:
            error = stream_desc + ": Invalid frame sync mask '" + cfg.syncMask + "'.";
            return false;
    }

    const int bits_in_minor_frame = cfg.bitsInMinorFrame;
    if (bits_in_minor_frame < PCMConstants::kMinFrameLengthBits)
    {
        error = stream_desc + ": Bits/Frame must be >= " + std::to_string(PCMConstants::kMinFrameLengthBits) + ".";
        return false;
    }
    if (bits_in_minor_frame > PCMConstants::kMaxFrameLengthBits)
    {
        error = stream_desc + ": Bits/Frame must be <= " + std::to_string(PCMConstants::kMaxFrameLengthBits) + ".";
        return false;
    }
    // Derive word count for the frame-setup word-map loader.
    const int words_in_minor_frame = FrameSetup::wordsInMinorFrame(bits_in_minor_frame);

    acquisition.bitsInMinorFrame = bits_in_minor_frame;
    acquisition.randomized       = cfg.randomized;

    // ---- Assemble the per-stream ProcessingParams ----
    if (!assembleJob(cfg, base, acquisition, context, cfg.mode, stream_desc, out_job, error))
    {
        return false;
    }

    // ---- Frame parameter table (word map + calibration) ----
    if (cfg.mode == StreamMode::FrameSyncLockStats)
    {
        // Lock-only: no receiver parameters needed.
        return true;
    }

    // The word map: the named file, else the shipped default, else the sequential map - resolved exactly as the
    // calibration extractor resolves it, since its profiles are matched to these channels by word.
    WordMapResolution map;
    if (!resolveReceiverWordMap(*out_job.frameSetup, cfg.receiverParamsToml, defaultReceiverParamsFile(context.appRoot),
                                cfg.numReceivers, cfg.receiverChannels, words_in_minor_frame, map))
    {
        error = stream_desc + ": " + map.error;
        return false;
    }

    // Not "<= 0": a NaN is not, and filled the table with NaN slopes, every SNR value of the run a NaN.
    if (!(cfg.scaleDbPerV > 0) || !std::isfinite(cfg.scaleDbPerV))
    {
        error = stream_desc + ": Scale (dB/V) must be a positive number.";
        return false;
    }
    if (cfg.slopeIndex < 0 || cfg.slopeIndex > ReceiverConstants::kMaxSlopeIndex)
    {
        error = stream_desc + ": Slope index is invalid.";
        return false;
    }

    if (cfg.polarityIndex < 0 || cfg.polarityIndex > ReceiverConstants::kMaxPolarityIndex)
    {
        error = stream_desc + ": Polarity index is invalid.";
        return false;
    }

    // The linear voltage->dB math lives in FrameSetup so it is single-sourced and unit-testable.
    out_job.frameSetup->applyLinearCalibration(cfg.polarityIndex, cfg.slopeIndex, cfg.scaleDbPerV);

    // The log is written only once the job is accepted: a passed-over default word map first.
    if (!map.warning.empty())
    {
        report.log.push_back("  " + stream_desc + ": " + map.warning);
    }

    // Attach non-linear step-calibration profiles (US5.3) by word index.
    if (!cfg.calibrationByWord.empty())
    {
        const int attached = out_job.frameSetup->attachCalibrationProfiles(cfg.calibrationByWord);
        // Surface whether profiles actually reached the word map: provided > 0 but
        // attached == 0 means a word-index mismatch and a silent fall back to linear.
        report.log.push_back("  " + stream_desc + ": non-linear calibration \xE2\x80\x94 provided " +
                             std::to_string(cfg.calibrationByWord.size()) + " profile(s), attached " +
                             std::to_string(attached) + " to word map.");
    }
    else
    {
        report.log.push_back("  " + stream_desc +
                             ": no non-linear calibration profiles configured \xE2\x80\x94 using linear calibration.");
    }

    return true;
}
