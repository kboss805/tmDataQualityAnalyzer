// The core's readers under libFuzzer (tests\fuzz\tmdq_fuzz.vcxproj, run by eng\fuzz.ps1). Each target is a reader of
// a file the user hands the application: libFuzzer feeds it bytes, mutated toward branches no input has reached yet,
// and AddressSanitizer stops the run at the first out-of-bounds access, use after free or double free. A crash, a hang
// or an exception that escapes is a finding; a reader that refuses the bytes is the right answer.
//
// The calibration target reads a recording too, through the Extract Calibration run rather than the main one, and
// stepdetect feeds that run's last stage, step detection, a series of its own; dqeheader holds the DQE header's
// encoding and the DQM's conversions to their promises. Those two are the targets whose input is not a file.
//
// The readers take a path, so each input is written to a file of this process's own first. The target is named by
// TMDQ_FUZZ_TARGET, so one executable holds them all.

#include <process.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <limits>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

#include "calibrationextractor.h"
#include "calibrationprofile.h"
#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "csvseriesparser.h"
#include "csvserieswriter.h"
#include "dqe.h"
#include "dqestrip.h"
#include "frameprocessor.h"
#include "framesetup.h"
#include "metrictype.h"
#include "framesync.h"
#include "framesyncfile.h"
#include "packetqueue.h"
#include "phasedarraylogparser.h"
#include "processingevents.h"
#include "processingparams.h"
#include "seriescolumnschema.h"
#include "receiverparamsfile.h"
#include "stepconfigfile.h"
#include "stepdetector.h"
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

/// Reads the input as a stream of bytes; past its end, every byte is 0.
class ByteReader
{
public:
    explicit ByteReader(std::vector<std::uint8_t> bytes) : m_bytes(std::move(bytes)) {}
    std::uint8_t u8() { return m_at < m_bytes.size() ? m_bytes[m_at++] : 0; }
    std::uint16_t u16() { const std::uint16_t lo = u8(); return static_cast<std::uint16_t>(lo | (u8() << 8)); }
    std::uint32_t u32() { const std::uint32_t lo = u16(); return lo | (static_cast<std::uint32_t>(u16()) << 16); }
    double f64()
    {
        std::uint64_t bits = u32();
        bits |= static_cast<std::uint64_t>(u32()) << 32;
        double d = 0.0;
        std::memcpy(&d, &bits, sizeof d);
        return d;
    }

private:
    std::vector<std::uint8_t> m_bytes;
    std::size_t m_at = 0;
};

/// File > Export CSV (CsvSeriesWriter), held to the property the format's tests state: an export read back
/// (CsvSeriesParser, File > Import) and exported again is the same bytes. The input describes the columns: their
/// count (1 to 4), then for each its metric, source (0 to 2), a name of up to 19 bytes of any value, its sample count
/// (up to 47), whether its values are any double (NaN and infinities too) or thousandths of a 32-bit count, then each
/// sample's gap after the last (whole milliseconds, 0 to 65.535 s) and value; last, the clock base (a day and an
/// offset in milliseconds). An export that reads back but writes other bytes aborts, so libFuzzer keeps the input.
/// What the format does not round-trip is left out (below): a line break in a name, a value that rounds to a
/// negative zero, and an SNR name that ends in a left-axis metric's suffix. The metrics are all five (a DQM/DQE
/// stream's BEP column holds the BEP in scientific notation, its series the BEP's place on the lock % axis).
void fuzzCsvExport(const std::filesystem::path& file)
{
    std::vector<std::uint8_t> input;
    {
        std::ifstream in(file, std::ios::binary);
        input.assign(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    }
    ByteReader read(std::move(input));
    struct Column
    {
        MetricType metric = MetricType::SNR;
        int source = 0;
        std::string name;
        std::vector<double> x;
        std::vector<double> y;
    };
    std::vector<Column> columns(read.u8() % 4 + 1);
    for (Column& c : columns)
    {
        const std::uint8_t kind = read.u8();
        c.metric = static_cast<MetricType>(kind % 5);
        c.source = (kind / 5) % 3;
        const bool any_double = (kind & 0x80) != 0;
        for (int n = read.u8() % 20; n > 0; --n)
        {
            // A line break is left out: the writer quotes a name with a comma, a quote or spaces at its ends, but the
            // importer reads the file a line at a time and drops every carriage return.
            const char ch = static_cast<char>(read.u8());
            c.name.push_back(ch == '\r' || ch == '\n' ? '_' : ch);
        }
        // A header names its metric by its shape: an SNR name as it is ("NN - ..."), a left-axis metric's name and
        // suffix (" BEP", " Lock (%)"...). An SNR name that ends in a suffix without that lead, or a left-axis name
        // that starts with one, imports as the other metric: the format's own ambiguity, which a user meets only by
        // naming a series so. Left out as line breaks are, by the schema's own reading.
        if (SeriesColumnSchema::parseColumnHeader(SeriesColumnSchema::columnHeader(c.metric, c.name, c.source))
                .metricType != c.metric)
        {
            c.name = '_' + c.name + '_';
        }
        double x = 0.0;
        for (int n = read.u8() % 48; n > 0; --n)
        {
            x += read.u16() / 1000.0;
            c.x.push_back(x);
            double y = any_double ? read.f64() : static_cast<std::int32_t>(read.u32()) / 1000.0;
            // A value just below zero is written "-0.000000", as v2.14 wrote it, and reads back as a zero that is
            // written "0.000000": the format's sign of zero, left out as the separators are.
            if (y < 0.0 && y > -5e-7)
            {
                y = 0.0;
            }
            c.y.push_back(y);
        }
    }
    CsvTimeBase base;
    base.baseDay = read.u16() % 400;
    base.baseTimeOffset = (read.u32() % 86400000u) / 1000.0;

    std::vector<CsvColumn> first;
    for (const Column& c : columns)
    {
        first.push_back({c.metric, c.name, c.source, std::span<const double>(c.x), std::span<const double>(c.y)});
    }
    const std::filesystem::path a = file.parent_path() / (file.stem().string() + "_a.csv");
    const std::filesystem::path b = file.parent_path() / (file.stem().string() + "_b.csv");
    const auto bytesOf = [](const std::filesystem::path& path) {
        std::ifstream in(path, std::ios::binary);
        return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    };
    const auto finish = [&]() {
        std::error_code ec;
        std::filesystem::remove(a, ec);
        std::filesystem::remove(b, ec);
    };
    if (!CsvSeriesWriter::write(a, first, base))
    {
        finish();
        return;
    }
    const CsvParseResult back = CsvSeriesParser::parse(a);
    if (!back.success)
    {
        finish();
        return;
    }
    std::vector<CsvColumn> again;
    for (const CsvSeries& s : back.series)
    {
        again.push_back({s.metricType, s.name, s.sourceId, std::span<const double>(s.xValues),
                         std::span<const double>(s.yValues)});
    }
    const bool rewrote = CsvSeriesWriter::write(b, again, CsvTimeBase{back.baseDay, back.baseTimeOffset});
    const bool same = rewrote && bytesOf(a) == bytesOf(b);
    finish();
    if (!same)
    {
        std::abort();
    }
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

/// A DQE packet (PCM Format 2): the first four bytes its channel-specific word, the rest its frames. Taken apart as the
/// reader takes one (dqe::unpackFormat2), then handed twice to a DQM/DQE stream as the worker reads one: the scan set
/// to a frame's start at each packet, the headers read where the packets put them.
void fuzzDqePacket(const std::filesystem::path& file)
{
    std::ifstream in(file, std::ios::binary);
    const std::vector<std::uint8_t> bytes((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
    if (bytes.size() < dqe::kFormat2SpecBytes)
    {
        return;
    }
    const std::uint32_t word = static_cast<std::uint32_t>(bytes[0]) | (static_cast<std::uint32_t>(bytes[1]) << 8)
                               | (static_cast<std::uint32_t>(bytes[2]) << 16)
                               | (static_cast<std::uint32_t>(bytes[3]) << 24);
    const dqe::Format2Spec spec = dqe::decodeFormat2Spec(word);
    auto frames = std::make_shared<std::vector<std::uint8_t>>();
    const dqe::Format2Frames got =
        dqe::unpackFormat2(spec, std::span(bytes).subspan(dqe::kFormat2SpecBytes), *frames);

    ProcessingParams params;
    params.mode            = StreamMode::DqmDqe;
    params.dqePayloadBits  = dqe::kDefaultPayloadBits;
    params.samplePeriodSec = 0.001;
    ResolvedPcmAttrs& a = params.resolvedAttrs;
    a.syncPat      = dqe::kSyncWord;
    a.syncMask     = 0xFFFF;
    a.syncPatLen   = dqe::kSyncBits;
    a.bitsInFrame  = dqe::kDefaultPayloadBits + dqe::kHeaderBits;
    a.wordsInFrame = a.bitsInFrame / 16;
    a.wordLen      = 16;
    a.wordMask     = 0xFFFF;
    a.minSyncs     = 1;
    a.delta100ns   = 10.0;
    a.needsSwap    = (bytes[0] & 1u) != 0;   // either byte order, by a bit the payload size uses as well
    a.resolved     = true;

    PacketQueue queue;   // the two packets and the end marker fit: the worker runs on this thread
    params.packetQueue = &queue;
    const std::uint64_t packetBits = static_cast<std::uint64_t>(frames->size()) * 8;
    for (int k = 0; k < 2; ++k)
    {
        PacketItem item;
        item.payload        = frames;
        item.packetBits     = packetBits;
        item.baseAbsSeconds = 1000.0 + static_cast<double>(k * packetBits) * 1e-6;
        item.dqeFrames      = true;
        item.dqePayloadBits = spec.payloadBits;
        item.dqeWholeFrames = got.wholeFrames;
        queue.enqueue(std::move(item));
    }
    PacketItem end;
    end.endOfStream = true;
    queue.enqueue(std::move(end));
    FrameProcessor processor;
    (void)processor.process(params, nullptr);
}

/// A TMATS text, as a recording's first packet carries it: the text is the input, and the framing is made here - a
/// TMATS packet (step_cal's channel-specific word, then the text) and one Time Format 1 packet (step_cal's first, its
/// data checksum left out) - so that no input is spent on a header, a checksum or a length, which the ch10 target
/// mutates too. The recording then goes through the ch10 target's steps: the decoder and the metadata reader's channel
/// walk (tmatswalk.h), then the run's setup, which walks the tree again and builds each PCM source's attributes.
void fuzzTmats(const std::filesystem::path& file)
{
    std::vector<std::uint8_t> data{0x08, 0x00, 0x00, 0x00};
    {
        std::ifstream in(file, std::ios::binary);
        data.insert(data.end(), std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    }
    ch10write::PacketHeader tmats;
    tmats.channelId       = 0;
    tmats.dataTypeVersion = 0x04;
    tmats.dataType        = 0x01;   // TMATS (computer-generated, format 1)
    ch10write::PacketHeader time;
    time.channelId       = 1;
    time.dataTypeVersion = 0x02;
    time.sequence        = 0x11;
    time.dataType        = 0x11;    // Time Format 1
    time.relativeTime    = 0x000205CFC3E2;
    // Day-month-year format: 2026-09-09, 23:11:47.00.
    constexpr std::uint8_t kTimeData[] = {0x01, 0x02, 0x00, 0x00, 0x00, 0x47, 0x11, 0x23, 0x09, 0x09, 0x26, 0x20};
    std::vector<std::uint8_t> recording;
    ch10write::appendPacket(recording, tmats, data);
    ch10write::appendPacket(recording, time, kTimeData);
    {
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        out.write(reinterpret_cast<const char*>(recording.data()), static_cast<std::streamsize>(recording.size()));
    }
    fuzzCh10(file);
}

/// Strip DQM/DQE Header (US11.1) on a recording: channels 2 to 6 asked for as the synthetic DQE recording holds them
/// (Format 1 at payloads 4096, 1024 and 16,384 and an inverted 4096; Format 2 on 6), so a seed's packets reach the
/// lock search, the cut by spacing, the dropped-header lookahead and the Format 2 rewrite; then the stripped file,
/// read back through the ch10 target's steps, and Format 2's payload read. The output is deleted after each input.
void fuzzDqeStrip(const std::filesystem::path& file)
{
    const std::filesystem::path output = file.parent_path() / (file.stem().string() + "_stripped.ch10");
    dqestrip::Request request;
    request.input  = file;
    request.output = output;
    for (const auto& [id, bits] : {std::pair{2, 4096u}, {3, 1024u}, {4, 16384u}, {5, 4096u}, {6, 4096u}})
    {
        request.channels.push_back(dqestrip::ChannelRequest{id, dqe::kSyncWord, bits});
    }
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    if (dqestrip::strip(request, reports, error, cancel, [](int) {}))
    {
        fuzzCh10(output);
    }
    (void)dqestrip::format2PayloadBits(file, 6);
    std::error_code ec;
    std::filesystem::remove(output, ec);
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

/// Step detection (StepDetector::detect, US5.3) over a series the input describes: what the calibration extraction
/// hands it for each channel, without the recording that seldom keeps frame sync once mutated. Byte 0 is the sample
/// period (100 to 200 ms, the extraction window's range), byte 1 the number of steps (1 to 16, 6 dB apart), byte 2's
/// low bit their direction (set: falling); the rest are raw counts, 16-bit little-endian. A valid profile is then held
/// to what interpolateCalibration() relies on and promises: points sorted by raw average, and a value that clamps to
/// the profile's range, never extrapolates. A breach aborts, so libFuzzer keeps the input.
void fuzzStepDetect(const std::filesystem::path& file)
{
    std::ifstream in(file, std::ios::binary);
    const std::vector<char> bytes{std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>()};
    if (bytes.size() < 3)
    {
        return;
    }
    auto byte = [&](std::size_t i) { return static_cast<std::uint8_t>(bytes[i]); };
    const double period = 0.1 + (byte(0) % 101) / 1000.0;
    const int step_count = byte(1) % 16 + 1;
    const bool falling = (byte(2) & 1) != 0;
    std::vector<StepDefinition> steps;
    for (int i = 0; i < step_count; ++i)
    {
        steps.push_back(StepDefinition{6.0 * (falling ? step_count - 1 - i : i)});
    }
    std::vector<double> raw;
    for (std::size_t i = 3; i + 1 < bytes.size(); i += 2)
    {
        raw.push_back(static_cast<double>(byte(i) | (byte(i + 1) << 8)));
    }

    const StepDetector::Result result = StepDetector::detect(raw, period, steps);
    if (!result.profile.valid)
    {
        return;
    }
    const std::vector<CalibrationPoint>& points = result.profile.points;
    const auto by_raw = [](const CalibrationPoint& a, const CalibrationPoint& b) { return a.rawAvg < b.rawAvg; };
    if (points.empty() || !std::is_sorted(points.begin(), points.end(), by_raw))
    {
        std::abort();
    }
    const auto [low, high] = std::minmax_element(points.begin(), points.end(),
        [](const CalibrationPoint& a, const CalibrationPoint& b) { return a.trueDb < b.trueDb; });
    for (const double at : {-1.0e9, points.front().rawAvg - 1.0, points.front().rawAvg, 0.0, 32768.0,
                            points.back().rawAvg, points.back().rawAvg + 1.0, 1.0e9})
    {
        const double db = interpolateCalibration(at, result.profile);
        if (!std::isfinite(db) || db < low->trueDb || db > high->trueDb)
        {
            std::abort();
        }
    }
}

/// The DQE header (dqe.h, IRIG 106 Appendix 2-G) and the DQM it carries. The first six bytes are a header as it sits
/// in the stream: every 48 bits are fields, so decoding and encoding again gives the same six bytes. The rest are BEPs,
/// eight bytes each (a double, any bit pattern: NaN, infinities and negatives included), for dqmFromBep: a lower BEP
/// never gets a lower DQM, and each DQM brackets its BEP as floor() promises - bepFromDqm(d) at or above it and
/// bepFromDqm(d + 1) below it, to a part in a billion (exact boundaries round either way), unless the DQM is held at
/// 0 or 65535. Every DQM's round trip is a unit test (test_dqe): these are the values that cannot be listed. A breach
/// aborts, so libFuzzer keeps the input.
void fuzzDqeHeader(const std::filesystem::path& file)
{
    std::ifstream in(file, std::ios::binary);
    const std::vector<char> chars{std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>()};
    std::vector<std::uint8_t> bytes(chars.size());
    std::memcpy(bytes.data(), chars.data(), chars.size());
    if (bytes.size() < dqe::kHeaderBytes)
    {
        return;
    }
    const std::span<const std::uint8_t, dqe::kHeaderBytes> header_bytes(bytes.data(), dqe::kHeaderBytes);
    const dqe::Header header = dqe::decodeHeader(header_bytes);
    const auto again = dqe::encodeHeader(header);
    if (!std::equal(again.begin(), again.end(), header_bytes.begin()) || dqe::decodeHeader(again) != header)
    {
        std::abort();
    }

    constexpr double kTolerance = 1e-9;
    double previous_bep = std::numeric_limits<double>::quiet_NaN();
    std::uint16_t previous_dqm = 0;
    for (std::size_t at = dqe::kHeaderBytes; at + sizeof(double) <= bytes.size(); at += sizeof(double))
    {
        double bep = 0.0;
        std::memcpy(&bep, bytes.data() + at, sizeof(double));
        const std::uint16_t dqm = dqe::dqmFromBep(bep);
        if (std::isnan(bep))
        {
            continue;
        }
        if (!std::isnan(previous_bep) && ((bep < previous_bep && dqm < previous_dqm) ||
                                          (bep > previous_bep && dqm > previous_dqm)))
        {
            std::abort();
        }
        previous_bep = bep;
        previous_dqm = dqm;
        if (bep <= 0.0 || bep >= 0.5)
        {
            continue;   // held at 65535 or 0, which the unit tests list
        }
        if (dqe::bepFromDqm(dqm) < bep * (1.0 - kTolerance))
        {
            std::abort();
        }
        if (dqm < dqe::kMaxDqm && dqe::bepFromDqm(static_cast<std::uint16_t>(dqm + 1)) > bep * (1.0 + kTolerance))
        {
            std::abort();
        }
    }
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
    {"stepdetect", ".bin", fuzzStepDetect},
    {"dqeheader", ".bin", fuzzDqeHeader},
    {"tmats", ".ch10", fuzzTmats},
    {"dqe", ".bin", fuzzDqePacket},
    {"csvexport", ".bin", fuzzCsvExport},
    {"dqestrip", ".ch10", fuzzDqeStrip},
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
        std::fputs("TMDQ_FUZZ_TARGET must name a target: toml, csv, phasedarray, ch10, calibration, stepdetect, "
                   "dqeheader, tmats, dqe, csvexport or dqestrip\n",
                   stderr);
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
