/**
 * @file streamjobbuilder.cpp
 * @brief Implementation of buildStreamJob — validation and frame-parameter table for one stream.
 */

#include "streamjobbuilder.h"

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

/// A DQM/DQE stream's job: the frame is the DQE block, its sync the DQE sync word (16 bits, every bit), its length the
/// payload and the 48-bit header. Never derandomized: the header is outside any randomizing (Appendix 2-G), and the
/// payload is not read. Inverted as asked, for a receiver that inverts the header with the data.
bool buildDqeJob(const StreamJobConfig& cfg, const ProcessingParams& base, const StreamJobContext& context,
                 const std::string& stream_desc, StreamJob& out_job, StreamJobReport& report)
{
    std::string& error = report.error;
    const std::string sync_hex = cfg.dqeSyncWord.empty() ? std::format("{:04X}", dqe::kSyncWord) : cfg.dqeSyncWord;
    Acquisition acquisition;
    if (sync_hex.size() != dqe::kSyncBits / 4 ||
        resolveFrameSync(sync_hex, std::string(), acquisition.sync) != FrameSyncError::None)
    {
        error = stream_desc + ": the DQE sync word must be four hex digits (16 bits), not '" + sync_hex + "'.";
        return false;
    }

    const int payload_bits = cfg.dqePayloadBits == 0 ? static_cast<int>(dqe::kDefaultPayloadBits)
                                                     : cfg.dqePayloadBits;
    if (payload_bits < 0 || !dqe::isValidPayloadBits(static_cast<std::uint32_t>(payload_bits)))
    {
        error = stream_desc + std::format(": the DQE payload size must be {} to {} bits in steps of {}, not {}.",
                                          dqe::kMinPayloadBits, dqe::kMaxPayloadBits, dqe::kPayloadStepBits,
                                          payload_bits);
        return false;
    }

    acquisition.bitsInMinorFrame = payload_bits + static_cast<int>(dqe::kHeaderBits);
    acquisition.randomized       = false;
    acquisition.inverted         = cfg.inverted;
    acquisition.dataRateMbps     = cfg.dataRateMbps;
    acquisition.swapBytes        = context.swapBytes;

    out_job.params = base;
    out_job.params.pcmChannelId = cfg.pcmChannelId;
    applyAcquisition(out_job.params, acquisition);
    out_job.params.mode           = StreamMode::DqmDqe;
    out_job.params.dqePayloadBits = static_cast<std::uint32_t>(payload_bits);
    out_job.params.streamLabel    = stream_desc;
    if (!samplePeriodOf(cfg.samplePeriodIndex, out_job.params.samplePeriodSec))
    {
        error = stream_desc + ": Sample period index is invalid.";
        return false;
    }
    out_job.frameSetup = std::make_shared<FrameSetup>();
    report.log.push_back("  " + stream_desc + std::format(": DQM/DQE, sync word {}, {}-bit payload.",
                                                          sync_hex, payload_bits));
    return true;
}

} // namespace

bool buildStreamJob(const StreamJobConfig& cfg, const ProcessingParams& base, const StreamJobContext& context,
                    StreamJob& out_job, StreamJobReport& report)
{
    std::string& error = report.error;
    const std::string stream_desc = cfg.label.empty() ? ("Ch " + std::to_string(cfg.pcmChannelId)) : cfg.label;

    // ---- Validate and decode inline frame sync fields ----
    // The decode and the assignment below are shared with the calibration extraction, which
    // must read the same bitstream (framesync.h).
    Acquisition acquisition;
    if (cfg.mode == StreamMode::DqmDqe)
    {
        return buildDqeJob(cfg, base, context, stream_desc, out_job, report);
    }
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
    // Derive word count for the frame-setup word-map loader.
    const int words_in_minor_frame = FrameSetup::wordsInMinorFrame(bits_in_minor_frame);

    acquisition.bitsInMinorFrame = bits_in_minor_frame;
    acquisition.randomized       = cfg.randomized;
    acquisition.inverted         = cfg.inverted;
    acquisition.dataRateMbps     = cfg.dataRateMbps;
    acquisition.swapBytes        = context.swapBytes;

    // ---- Assemble the per-stream ProcessingParams ----
    out_job.params = base;
    out_job.params.pcmChannelId = cfg.pcmChannelId;
    applyAcquisition(out_job.params, acquisition);
    out_job.params.mode         = cfg.mode;
    out_job.params.streamLabel  = stream_desc;

    // Set per-stream sample period (samplePeriodOf).
    if (!samplePeriodOf(cfg.samplePeriodIndex, out_job.params.samplePeriodSec))
    {
        error = stream_desc + ": Sample period index is invalid.";
        return false;
    }

    // ---- Frame parameter table (word map + calibration) ----
    out_job.frameSetup = std::make_shared<FrameSetup>();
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

    if (cfg.scaleDdBPerV <= 0)
    {
        error = stream_desc + ": Scale (dB/V) must be a positive number.";
        return false;
    }
    if (cfg.slopeIndex < 0 || cfg.slopeIndex > ReceiverConstants::kMaxSlopeIndex)
    {
        error = stream_desc + ": Slope index is invalid.";
        return false;
    }

    // The linear voltage->dB math lives in FrameSetup so it is single-sourced and unit-testable.
    out_job.frameSetup->applyLinearCalibration(cfg.polarityIndex, cfg.slopeIndex, cfg.scaleDdBPerV);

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
