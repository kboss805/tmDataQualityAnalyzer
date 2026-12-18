// The core's readers under libFuzzer (tests\fuzz\tmdq_fuzz.vcxproj, run by eng\fuzz.ps1). Each target is a reader of
// a file the user hands the application: libFuzzer feeds it bytes, mutated toward branches no input has reached yet,
// and AddressSanitizer stops the run at the first out-of-bounds access, use after free or double free. A crash, a hang
// or an exception that escapes is a finding; a reader that refuses the bytes is the right answer.
//
// The readers take a path, so each input is written to a file of this process's own first. The target is named by
// TMDQ_FUZZ_TARGET, so one executable holds them all.

#include <process.h>

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

#include "chapter10reader.h"
#include "csvseriesparser.h"
#include "framesetup.h"
#include "framesyncfile.h"
#include "phasedarraylogparser.h"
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

/// A Chapter 10 recording opened: irig106 reads its packets and decodes the TMATS, and the reader lists its channels.
void fuzzCh10(const std::filesystem::path& file)
{
    Chapter10Reader reader;
    (void)reader.loadChannels(file);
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
        std::fputs("TMDQ_FUZZ_TARGET must name a target: toml, csv, phasedarray or ch10\n", stderr);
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
