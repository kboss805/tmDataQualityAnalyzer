// The core's readers under libFuzzer (tests\fuzz\tmdq_fuzz.vcxproj, run by eng\fuzz.ps1). Each target is a reader of
// a file the user hands the application: libFuzzer feeds it bytes, mutated toward branches no input has reached yet,
// and AddressSanitizer stops the run at the first out-of-bounds access, use after free or double free. A crash, a hang
// or an exception that escapes is a finding; a reader that refuses the bytes is the right answer.
//
// The calibration target reads a recording too, through the Extract Calibration run rather than the main one, and
// stepdetect feeds that run's last stage, step detection, a series of its own; dqeheader holds the DQE header's
// encoding and the DQM's conversions to their promises, csvexport holds the CSV export to its round trip, and prncheck
// holds the bit error count to a reference. Those are the targets whose input is not a file.
//
// The readers take a path, so their input is written to a file of this process's own first. The target is named by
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

#include "../core/prn_reference.h"
#include "calibrationextractor.h"
#include "calibrationprofile.h"
#include "ch10packetreader.h"
#include "ch10packetwriter.h"
#include "chapter10reader.h"
#include "csvseriesparser.h"
#include "csvserieswriter.h"
#include "dqe.h"
#include "dqestrip.h"
#include "framesetup.h"
#include "metrictype.h"
#include "framesync.h"
#include "framesyncfile.h"
#include "frameprocessor.h"
#include "streamjobbuilder.h"
#include "packetqueue.h"
#include "phasedarraylogparser.h"
#include "prnbitcheck.h"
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
/// negative zero, and an SNR name that ends in a left-axis metric's suffix. The metrics are all seven (an error
/// rate's column, a BEP's or a measured one's, holds the rate in scientific notation, its series the rate's place on
/// the error-rate axis).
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
        c.metric = static_cast<MetricType>(kind % 7);
        c.source = (kind / 7) % 3;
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

/// A Chapter 10 recording opened, then read through and analyzed: irig106 reads its packets and decodes the TMATS,
/// the metadata reader lists its channels, the run (Ch10PacketReader) reads every packet after the TMATS - the time
/// packets it decodes and each PCM packet it hands a stream - and the worker analyzes what it was handed, as the app
/// does once the streams are configured. One stream, on the first PCM channel, in @p mode.
void analyzeCh10(const std::filesystem::path& file, StreamMode mode)
{
    Chapter10Reader meta;
    if (!meta.loadChannels(file))
    {
        return;
    }

    // step_cal's frame shape for Frame Sync, and a Data Rate so a TMATS with no bit rate still reaches the run. With
    // no PCM channel the run still walks the packets and their time.
    // The queue holds everything the run hands it: an input is at most 64 KiB, so the run never waits on a full queue
    // and the worker can drain it afterwards, on this thread.
    PacketQueue queue(1 << 20);
    StreamJob job;
    std::vector<ProcessingParams*> streams;
    if (meta.getFirstPCMChannelID() >= 0)
    {
        StreamJobConfig cfg;
        cfg.pcmChannelId     = meta.getFirstPCMChannelID();
        cfg.mode             = mode;
        cfg.syncPattern      = "FE6B2840";
        cfg.bitsInMinorFrame = 800;
        cfg.dataRateMbps     = 1.0;
        cfg.prnPattern       = 15;
        ProcessingParams base;
        base.filename      = file;
        base.timeChannelId = meta.getFirstTimeChannelID();
        StreamJobReport report;
        if (!buildStreamJob(cfg, base, {}, job, report))
        {
            std::abort();   // the settings above are the target's own: refusing them is a bug
        }
        job.params.packetQueue = &queue;
        streams.push_back(&job.params);
    }
    Ch10PacketReader reader;
    std::string error;
    if (reader.prepare(file, meta.getFirstTimeChannelID(), streams, error))
    {
        reader.run();
        if (!streams.empty())
        {
            FrameProcessor worker;
            (void)worker.process(job.params, job.frameSetup.get());
        }
    }
}

void fuzzCh10(const std::filesystem::path& file)
{
    analyzeCh10(file, StreamMode::FrameSyncLockStats);
}

/// The same, as a DQM/DQE stream: the DQE header search, the block grid and the window BEP over a recording's bytes.
void fuzzDqe(const std::filesystem::path& file)
{
    analyzeCh10(file, StreamMode::DqmDqe);
}

/// The same, as a Bit Error Rate stream: every bit compared with PRN15.
void fuzzBer(const std::filesystem::path& file)
{
    analyzeCh10(file, StreamMode::BitErrorRate);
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

/// Strip DQM/DQE Header (US11.1) on a recording: channels 2 to 5 asked for as the synthetic DQE recording holds them
/// (payloads 4096, 1024 and 16,384 and an inverted 4096), so a seed's packets reach the lock search, the cut by
/// spacing and the dropped-header lookahead; then the stripped file, read back through the ch10 target's steps. The
/// output is deleted after each input.
void fuzzDqeStrip(const std::filesystem::path& file)
{
    const std::filesystem::path output = file.parent_path() / (file.stem().string() + "_stripped.ch10");
    dqestrip::Request request;
    request.input  = file;
    request.output = output;
    for (const auto& [id, bits] : {std::pair{2, 4096u}, {3, 1024u}, {4, 16384u}, {5, 4096u}})
    {
        request.channels.push_back(dqestrip::ChannelRequest{id, {dqe::kSyncWord, bits}});
    }
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    const std::atomic<bool> cancel{false};
    if (dqestrip::strip(request, reports, error, cancel, [](int) {}))
    {
        fuzzCh10(output);
    }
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
void fuzzStepDetect(std::span<const std::uint8_t> bytes)
{
    if (bytes.size() < 3)
    {
        return;
    }
    auto byte = [&](std::size_t i) { return bytes[i]; };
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
void fuzzDqeHeader(std::span<const std::uint8_t> bytes)
{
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

/// Bit Error Rate's counting (PrnBitCheck, version 4.0) on a stream the input describes, against the same rules written
/// one bit at a time (prn_reference.h): random bytes almost never follow a PRN sequence, so a mutated recording would
/// never line up. Byte 0's low bit is the pattern (0: PRN15). The rest are steps of three bytes, an operation (the
/// first byte modulo 9) and its two arguments a and b, n being a + 256 b:
///   0  the sequence for n modulo 8192 bits
///   1  the sequence for 32 (b + 1) bits, those of a's set bits wrong, a repeated each 8 bits
///   2  a slip: the sequence goes on n bits further along (a few back, near its length)
///   3  the sequence inverted from here on, or no longer
///   4  the next a modulo 64 bytes of the input, as they are
///   5  n modulo 2048 bits all alike: zeros, or ones with b's top bit
///   6  the window ends
///   7  the bits so far are handed over, in pieces of a modulo 200 bits (0: at once); the next begin b modulo 8 bits
///      into a byte
///   8  one wrong bit
/// Each window's counts, the total and the number of line-ups must be the reference's. The bits are handed over in a
/// buffer that ends with their last byte, so a read past it stops the run too. A difference aborts, so libFuzzer keeps
/// the input.
void fuzzPrnCheck(std::span<const std::uint8_t> chars)
{
    if (chars.empty())
    {
        return;
    }
    auto byte = [&](std::size_t i) { return chars[i]; };
    static const prn_reference::Sequence kPrn15 = prn_reference::sequenceOf(PrnPattern::Prn15);
    static const prn_reference::Sequence kPrn11 = prn_reference::sequenceOf(PrnPattern::Prn11);
    const bool prn11 = (byte(0) & 1) != 0;
    const prn_reference::Sequence& sequence = prn11 ? kPrn11 : kPrn15;
    PrnBitCheck check(prn11 ? PrnPattern::Prn11 : PrnPattern::Prn15);
    prn_reference::Reference reference(sequence);

    // Four times round PRN15: enough for any place in it, and little enough to keep an input to milliseconds.
    constexpr std::size_t kMostBits = 1u << 17;
    std::size_t   fed      = 0;
    std::uint32_t place    = 0;
    std::uint8_t  inverted = 0;
    unsigned      lead     = 0;
    prn_reference::Bits waiting;   // the bits since the last hand-over
    auto add = [&](std::uint8_t bit)
    {
        if (fed + waiting.size() < kMostBits)
        {
            waiting.push_back(bit);
        }
    };
    auto next = [&](std::uint8_t wrong)
    {
        add(static_cast<std::uint8_t>(sequence.bits[place] ^ inverted ^ wrong));
        place = (place + 1) % sequence.period;
    };
    auto handOver = [&](std::size_t piece)
    {
        if (waiting.empty())
        {
            return;
        }
        std::vector<std::uint8_t> bytes((lead + waiting.size() + 7) / 8, 0);
        for (std::size_t k = 0; k < waiting.size(); ++k)
        {
            const std::size_t at = lead + k;
            bytes[at / 8] = static_cast<std::uint8_t>(bytes[at / 8] | (waiting[k] << (7 - at % 8)));
            reference.bit(waiting[k]);
        }
        const std::size_t end = lead + waiting.size();
        const std::size_t step = piece == 0 ? waiting.size() : piece;
        for (std::size_t at = lead; at < end; at += step)
        {
            check.feed(bytes.data(), at, std::min(at + step, end));
        }
        fed += waiting.size();
        waiting.clear();
    };
    PrnBitCheck::Counts sum;
    auto endWindow = [&]()
    {
        handOver(0);
        const PrnBitCheck::Counts got  = check.takeWindow();
        const PrnBitCheck::Counts want = reference.take();
        sum.errors += want.errors;
        sum.compared += want.compared;
        sum.notCompared += want.notCompared;
        sum.beforeLineUp += want.beforeLineUp;
        const PrnBitCheck::Counts all = check.totals();
        auto same = [](const PrnBitCheck::Counts& a, const PrnBitCheck::Counts& b)
        {
            return a.errors == b.errors && a.compared == b.compared && a.notCompared == b.notCompared
                   && a.beforeLineUp == b.beforeLineUp;
        };
        if (!same(got, want) || !same(all, sum) || check.lineUps() != reference.lineUps()
            || all.counted() + all.beforeLineUp != fed)
        {
            std::abort();
        }
    };

    for (std::size_t i = 1; i + 2 < chars.size(); i += 3)
    {
        const unsigned a = byte(i + 1);
        const unsigned b = byte(i + 2);
        const unsigned n = a + 256 * b;
        switch (byte(i) % 9)
        {
        case 0:
            for (unsigned k = 0; k < n % 8192; ++k)
            {
                next(0);
            }
            break;
        case 1:
            for (unsigned k = 0; k < 32 * (b + 1); ++k)
            {
                next(static_cast<std::uint8_t>((a >> (7 - k % 8)) & 1u));
            }
            break;
        case 2:
            place = (place + n) % sequence.period;
            break;
        case 3:
            inverted ^= 1u;
            break;
        case 4:
            for (std::size_t left = a % 64; left > 0 && i + 3 < chars.size(); --left, ++i)
            {
                for (int k = 7; k >= 0; --k)
                {
                    add(static_cast<std::uint8_t>((byte(i + 3) >> k) & 1u));
                }
            }
            break;
        case 5:
            for (unsigned k = 0; k < n % 2048; ++k)
            {
                add(static_cast<std::uint8_t>(b >> 7));
            }
            break;
        case 6:
            endWindow();
            break;
        case 7:
            handOver(a % 200);
            lead = b % 8;
            break;
        default:
            next(1);
            break;
        }
    }
    endWindow();
}

struct Target
{
    std::string_view name;
    const char*      extension;                                   ///< Of the file the input is written to.
    void (*run)(const std::filesystem::path&);                   ///< A reader of a file, or null.
    void (*runBytes)(std::span<const std::uint8_t>) = nullptr;   ///< One that takes the input as it is.
};

constexpr Target kTargets[] = {
    {"toml", ".toml", fuzzToml},
    {"csv", ".csv", fuzzCsv},
    {"phasedarray", ".csv", fuzzPhasedArray},
    {"ch10", ".ch10", fuzzCh10},
    {"calibration", ".ch10", fuzzCalibration},
    {"stepdetect", nullptr, nullptr, fuzzStepDetect},
    {"dqeheader", nullptr, nullptr, fuzzDqeHeader},
    {"tmats", ".ch10", fuzzTmats},
    {"csvexport", ".bin", fuzzCsvExport},
    {"dqestrip", ".ch10", fuzzDqeStrip},
    {"prncheck", nullptr, nullptr, fuzzPrnCheck},
    {"dqe", ".ch10", fuzzDqe},
    {"ber", ".ch10", fuzzBer},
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
        std::string names;
        for (const Target& t : kTargets)
        {
            names += " " + std::string(t.name);
        }
        std::fprintf(stderr, "TMDQ_FUZZ_TARGET must name a target:%s\n", names.c_str());
        std::exit(2);
    }
    if (g_target->run != nullptr)
    {
        g_file = std::filesystem::temp_directory_path()
                 / ("tmdq_fuzz_" + std::to_string(_getpid()) + g_target->extension);
        std::atexit(removeInputFile);
    }
    return 0;
}

extern "C" int LLVMFuzzerTestOneInput(const std::uint8_t* data, std::size_t size)
{
    if (g_target->runBytes != nullptr)
    {
        g_target->runBytes({data, size});
        return 0;
    }
    {
        std::ofstream out(g_file, std::ios::binary | std::ios::trunc);
        out.write(reinterpret_cast<const char*>(data), static_cast<std::streamsize>(size));
    }
    g_target->run(g_file);
    return 0;
}
