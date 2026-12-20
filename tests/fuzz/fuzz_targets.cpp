// The core's readers under libFuzzer (tests\fuzz\tmdq_fuzz.vcxproj, run by eng\fuzz.ps1). Each target is a reader of
// a file the user hands the application: libFuzzer feeds it bytes, mutated toward branches no input has reached yet,
// and AddressSanitizer stops the run at the first out-of-bounds access, use after free or double free. A crash, a hang
// or an exception that escapes is a finding; a reader that refuses the bytes is the right answer.
//
// The calibration target reads a recording too, through the Extract Calibration run rather than the main one.
//
// The readers take a path, so each input is written to a file of this process's own first. The target is named by
// TMDQ_FUZZ_TARGET, so one executable holds them all.

#include <process.h>

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <memory>
#include <fstream>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

#include "calibrationextractor.h"
#include "calibrationprofile.h"
#include "ch10packetreader.h"
#include "chapter10reader.h"
#include "csvseriesparser.h"
#include "framesetup.h"
#include "framesync.h"
#include "framesyncfile.h"
#include "packetqueue.h"
#include "phasedarraylogparser.h"
#include "processingevents.h"
#include "processingparams.h"
#include "receiverparamsfile.h"
#include "stepconfigfile.h"
#include "tomldocument.h"

namespace {

/// The settings files: every reader of a TOML the user can pick (frame sync, receiver parameters and their word map,
/// step configuration), each over the same bytes.
void fuzzToml(const std::filesystem::path& file)
{
    const TomlDocument doc = TomlDocument::load(file);
    (void)doc.tables("steps");
    (void)readFrameSyncFile(file);
    (void)readReceiverParams(file);
    FrameSetup setup;
    (void)setup.tryLoadingFile(file, 64);
    std::vector<StepDefinition> steps;
    std::string error;
    (void)parseStepConfig(file, steps, error);
}

/// An exported CSV, read back by File > Import.
void fuzzCsv(const std::filesystem::path& file)
{
    (void)CsvSeriesParser::parse(file);
}

/// A phased-array SNR log, read by File > Import.
void fuzzPhasedArray(const std::filesystem::path& file)
{
    (void)PhasedArrayLogParser::parse(file);
}

/// A Chapter 10 recording opened, then read through: irig106 reads its packets and decodes the TMATS, the metadata
/// reader lists its channels, and the run (Ch10PacketReader) reads every packet after the TMATS - the time packets it
/// decodes and each PCM packet it hands a stream - as the app does once the streams are configured.
void fuzzCh10(const std::filesystem::path& file)
{
    Chapter10Reader meta;
    if (!meta.loadChannels(file))
    {
        return;
    }

    // One stream on the first PCM channel, if there is one: step_cal's frame shape, and a Data Rate so a TMATS with no
    // bit rate still reaches the run. With no PCM channel the run still walks the packets and their time.
    // The queue holds everything the run hands it: an input is at most 64 KiB, so the run never waits on a full queue
    // and needs no worker thread to drain it.
    PacketQueue queue(1 << 20);
    ProcessingParams stream;
    std::vector<ProcessingParams*> streams;
    if (meta.getFirstPCMChannelID() >= 0)
    {
        stream.filename          = file;
        stream.timeChannelId     = meta.getFirstTimeChannelID();
        stream.pcmChannelId      = meta.getFirstPCMChannelID();
        stream.frameSync         = 0xFE6B2840;
        stream.syncPatternLength = 32;
        stream.wordsInMinorFrame = 50;
        stream.bitsInMinorFrame  = 800;
        stream.dataRateBps       = 1.0e6;
        stream.mode              = StreamMode::FrameSyncLockStats;
        stream.packetQueue       = &queue;
        streams.push_back(&stream);
    }
    Ch10PacketReader reader;
    std::string error;
    if (reader.prepare(file, meta.getFirstTimeChannelID(), streams, error))
    {
        reader.run();
    }
}

/// Hears nothing: the calibration target looks only for a crash, a hang or an escaped exception.
class SilentEvents final : public ProcessingEvents
{
public:
    void logMessage(const std::string& /*message*/) override {}
    void errorOccurred(const std::string& /*message*/) override {}
    void processingFinished(bool /*success*/) override {}
};

/// A calibration recording, extracted as the Extract Calibration dialog extracts one (US5.3): the metadata reader for
/// its channels, then the extractor's own run of the reader and one Frame Sync worker on its threads, then step
/// detection over each channel's raw series. The step file and the word map have the toml target; here they are fixed:
/// the shipped default's eleven steps (0 to 60 dB by 6) and the sequential 16 x 3 grid, with step_cal's acquisition.
void fuzzCalibration(const std::filesystem::path& file)
{
    Chapter10Reader meta;
    if (!meta.loadChannels(file))
    {
        return;
    }
    CalibrationExtractor::Request request;
    request.calFilename   = file;
    request.timeChannelId = meta.getFirstTimeChannelID();
    request.pcmChannelId  = meta.getFirstPCMChannelID();
    if (resolveFrameSync("FE6B2840", std::string(), request.acquisition.sync) != FrameSyncError::None)
    {
        std::abort();   // the pattern is a constant: it decodes, or the harness is wrong
    }
    request.acquisition.bitsInMinorFrame = 800;
    request.acquisition.dataRateMbps     = 0.8;
    request.acquisition.swapBytes        = true;
    request.numReceivers                 = 16;
    request.receiverChannels             = 3;
    for (int db = 0; db <= 60; db += 6)
    {
        request.steps.push_back(StepDefinition{static_cast<double>(db)});
    }

    CalibrationExtractor extractor;
    extractor.start(request, std::make_shared<SilentEvents>());
    extractor.wait();
}

struct Target
{
    std::string_view name;
    const char*      extension;
    void (*run)(const std::filesystem::path&);
};

constexpr Target kTargets[] = {
    {"toml", ".toml", fuzzToml},
    {"csv", ".csv", fuzzCsv},
    {"phasedarray", ".csv", fuzzPhasedArray},
    {"ch10", ".ch10", fuzzCh10},
    {"calibration", ".ch10", fuzzCalibration},
};

const Target*         g_target = nullptr;
std::filesystem::path g_file;

void removeInputFile()
{
    std::error_code ec;
    std::filesystem::remove(g_file, ec);
}

} // namespace

extern "C" int LLVMFuzzerInitialize(int* /*argc*/, char*** /*argv*/)
{
    const char* name = std::getenv("TMDQ_FUZZ_TARGET");
    for (const Target& t : kTargets)
    {
        if (name != nullptr && t.name == name)
        {
            g_target = &t;
        }
    }
    if (g_target == nullptr)
    {
        std::fputs("TMDQ_FUZZ_TARGET must name a target: toml, csv, phasedarray, ch10 or calibration\n", stderr);
        std::exit(2);
    }
    g_file = std::filesystem::temp_directory_path()
             / ("tmdq_fuzz_" + std::to_string(_getpid()) + g_target->extension);
    std::atexit(removeInputFile);
    return 0;
}

extern "C" int LLVMFuzzerTestOneInput(const std::uint8_t* data, std::size_t size)
{
    {
        std::ofstream out(g_file, std::ios::binary | std::ios::trunc);
        out.write(reinterpret_cast<const char*>(data), static_cast<std::streamsize>(size));
    }
    g_target->run(g_file);
    return 0;
}
