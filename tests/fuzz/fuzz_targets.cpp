// The core's readers under libFuzzer (tests\fuzz\tmdq_fuzz.vcxproj, run by eng\fuzz.ps1). Each target is a reader of
// a file the user hands the application: libFuzzer feeds it bytes, mutated toward branches no input has reached yet,
// and AddressSanitizer stops the run at the first out-of-bounds access, use after free or double free. A crash, a hang
// or an exception that escapes is a finding; a reader that refuses the bytes is the right answer.
//
// The calibration target reads a recording too, through the Extract Calibration run rather than the main one, and
// stepdetect feeds that run's last stage, step detection, a series of its own; dqeheader holds the DQE header's
// encoding and the DQM's conversions to their promises, csvexport holds the CSV export to its round trip, and prncheck
// holds the bit error count to a reference; tomlwrite, chart and clock hold the settings writers, the plot's geometry
// and the clock's stamps to theirs, and tmatsrate the TMATS half of Strip DQM/DQE Header. Those are the targets whose
// input is not a file. The ones that go through the C ABI as the application does are in fuzz_abi.cpp.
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
#include <optional>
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
#include "fuzz_support.h"
#include "frameprocessor.h"
#include "streamjobbuilder.h"
#include "packetqueue.h"
#include "prnbitcheck.h"
#include "processingevents.h"
#include "processingparams.h"
#include "seriescolumnschema.h"
#include "receiverparamsfile.h"
#include "stepconfigfile.h"
#include "stepdetector.h"
#include "textparse.h"
#include "tmdq_abi.h"
#include "tomldocument.h"

using fuzz::ByteReader;
using fuzz::bytesOf;
using fuzz::require;
using fuzz::takeSettings;
using fuzz::utf8Of;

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
    fuzz::abiSettingsFiles(file);
}

/// What File > Import read, through the C ABI as the application reads it: every series' text and samples. An exception
/// at the boundary is a finding, and so is a time that is not a number or a y range its samples do not have. A series
/// with a NaN in it is not asked for its range: the minimum starts again after one (seriesrange.h), as v2.14.2's did.
void readImport(tmdq_csv* csv, std::int32_t status)
{
    require(status == TMDQ_OK || status == TMDQ_ERR_PREPARE || status == TMDQ_ERR_NO_ROWS);
    if (status != TMDQ_OK)
    {
        require(csv == nullptr);
        return;
    }
    tmdq_csv_info info{};
    info.struct_size = sizeof info;
    require(tmdq_csv_info_get(csv, &info) == TMDQ_OK && info.series_count > 0 && info.skipped_rows >= 0);
    for (std::int32_t i = 0; i < info.series_count; ++i)
    {
        tmdq_csv_series_info series{};
        series.struct_size = sizeof series;
        require(tmdq_csv_series_get(csv, i, &series) == TMDQ_OK);
        require(series.name_utf8 != nullptr && series.stream_label_utf8 != nullptr && series.point_count >= 0);
        const bool any_nan = std::any_of(series.y_values, series.y_values + series.point_count,
                                         [](double y) { return std::isnan(y); });
        for (std::int32_t k = 0; k < series.point_count; ++k)
        {
            require(std::isfinite(series.x_values[k]));
            require(any_nan ||
                    (series.y_values[k] >= series.y_min && series.y_values[k] <= series.y_max));
        }
    }
    tmdq_csv_free(csv);
}

/// An exported CSV, read back by File > Import.
void fuzzCsv(const std::filesystem::path& file)
{
    tmdq_csv* csv = nullptr;
    const std::int32_t status = tmdq_csv_parse(utf8Of(file).c_str(), &csv);
    readImport(csv, status);
}

/// File > Export CSV (CsvSeriesWriter), held to the property the format's tests state: an export read back
/// (CsvSeriesParser, File > Import) and exported again is the same bytes, and its rows are in time order. The input
/// describes the columns: their count (1 to 4), then for each its metric, source (0 to 2), a name of up to 19 bytes of
/// any value, its sample count (up to 47), whether its values are any double (NaN and infinities too) or thousandths of
/// a 32-bit count, then each sample's gap after the last (whole milliseconds, 0 to 65.535 s) and value; last, the
/// clock base (a day and an offset in milliseconds), and which columns' times run backward or hold a stray
/// or non-finite time. An export that reads back but writes other bytes aborts, so libFuzzer keeps the input.
/// What the format does not round-trip is left out (below): a line break in a name, a value that rounds to a
/// negative zero, and an SNR name that ends in a left-axis metric's suffix. The metrics are all seven (an error
/// rate's column, a BEP's or a measured one's, holds the rate in scientific notation, its series the rate's place on
/// the error-rate axis).
void fuzzCsvExport(const std::filesystem::path& file)
{
    ByteReader read(bytesOf(file));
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
    // Out of order, as an imported file's rows can be: columns turned back to front, and a time that is not a number.
    // The export writes such a time as midnight, which reads back as a sample: no round trip is asked of it.
    bool no_time = false;
    const std::uint8_t disorder = read.u8();
    for (std::size_t i = 0; i < columns.size(); ++i)
    {
        Column& c = columns[i];
        if (((disorder >> i) & 1) != 0)
        {
            std::reverse(c.x.begin(), c.x.end());
        }
        if (((disorder >> (4 + i)) & 1) != 0 && !c.x.empty())
        {
            // Not a number, or within three years either way: a day no int holds is written and cannot be read.
            const double odd = read.f64();
            no_time = no_time || !std::isfinite(odd);
            c.x[read.u8() % c.x.size()] = std::isfinite(odd) ? std::fmod(odd, 1e8) : odd;
        }
    }

    std::vector<CsvColumn> first;
    for (const Column& c : columns)
    {
        first.push_back({c.metric, c.name, c.source, std::span<const double>(c.x), std::span<const double>(c.y)});
    }
    const std::filesystem::path a = file.parent_path() / (file.stem().string() + "_a.csv");
    const std::filesystem::path b = file.parent_path() / (file.stem().string() + "_b.csv");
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
    std::vector<tmdq_csv_column> abi;
    for (const Column& c : columns)
    {
        tmdq_csv_column column{};
        column.struct_size = sizeof column;
        column.metric_type = static_cast<std::int32_t>(c.metric);
        column.name_utf8   = c.name.c_str();
        column.x_values    = c.x.data();
        column.y_values    = c.y.data();
        column.source_id   = c.source;
        column.x_count     = static_cast<std::int32_t>(c.x.size());
        column.y_count     = static_cast<std::int32_t>(c.y.size());
        abi.push_back(column);
    }
    // A name with a NUL ends there for the ABI's caller, so only a whole one writes the same bytes.
    if (std::none_of(columns.begin(), columns.end(),
                     [](const Column& c) { return c.name.find('\0') != std::string::npos; }))
    {
        fuzz::abiCsvWrite(abi, base.baseDay, base.baseTimeOffset, a);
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
        require(std::is_sorted(s.xValues.begin(), s.xValues.end()));   // the rows are in time order, however given
        again.push_back({s.metricType, s.name, s.sourceId, std::span<const double>(s.xValues),
                         std::span<const double>(s.yValues)});
    }
    const bool rewrote = CsvSeriesWriter::write(b, again, CsvTimeBase{back.baseDay, back.baseTimeOffset});
    const bool same = rewrote && bytesOf(a) == bytesOf(b);
    finish();
    require(same || no_time);
}

/// A phased-array SNR log, read by File > Import.
void fuzzPhasedArray(const std::filesystem::path& file)
{
    tmdq_csv* csv = nullptr;
    const std::int32_t status = tmdq_phased_array_parse(utf8Of(file).c_str(), &csv);
    readImport(csv, status);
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
    fuzz::abiOpen(file);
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
/// spacing and the dropped-header lookahead; or, when the input ends in settings (takeSettings), the channels,
/// payloads, sync words and queue limit they give, and a cancel after some packets. Then the stripped file, read back
/// through the ch10 target's steps. A strip that fails or is canceled leaves no file. The output is deleted after each
/// input.
void fuzzDqeStrip(const std::filesystem::path& file)
{
    ByteReader read = takeSettings(file);
    const std::filesystem::path output = file.parent_path() / (file.stem().string() + "_stripped.ch10");
    dqestrip::Request request;
    request.input  = file;
    request.output = output;
    int cancel_after = -1;
    if (read.atEnd())
    {
        for (const auto& [id, bits] : {std::pair{2, 4096u}, {3, 1024u}, {4, 16384u}, {5, 4096u}})
        {
            request.channels.push_back(dqestrip::ChannelRequest{id, {dqe::kSyncWord, bits}});
        }
    }
    else
    {
        const std::uint8_t flags = read.u8();
        for (int n = flags % 4 + 1; n > 0; --n)
        {
            const int           id   = read.u8() % 32;
            const std::uint32_t bits = 1024u + 32u * (read.u16() % 481);
            const std::uint16_t sync = (flags & 4) != 0 ? read.u16() : dqe::kSyncWord;
            request.channels.push_back(dqestrip::ChannelRequest{id, {sync, bits}});
        }
        if ((flags & 8) != 0)
        {
            request.maxQueuedBytes = read.u16();
        }
        if ((flags & 16) != 0)
        {
            cancel_after = read.u8() % 100;
        }
    }
    std::vector<dqestrip::ChannelReport> reports;
    std::string error;
    std::atomic<bool> cancel{false};
    const auto progress = [&](int percent) { cancel = cancel || (cancel_after >= 0 && percent >= cancel_after); };
    if (dqestrip::strip(request, reports, error, cancel, progress))
    {
        analyzeCh10(output, StreamMode::FrameSyncLockStats);
    }
    else
    {
        require(!std::filesystem::exists(output));
    }
    std::error_code ec;
    std::filesystem::remove(output, ec);

    // The same request through the C ABI, which checks it again and owns the thread.
    const std::string input_text  = fuzz::utf8Of(file);
    const std::string output_text = fuzz::utf8Of(output);
    std::vector<std::string>        words;
    std::vector<tmdq_strip_channel> channels(request.channels.size());
    std::vector<const tmdq_strip_channel*> pointers;
    words.reserve(channels.size());
    for (std::size_t i = 0; i < channels.size(); ++i)
    {
        words.push_back(std::format("{:04X}", request.channels[i].settings.syncWord));
        channels[i].struct_size    = sizeof channels[i];
        channels[i].channel_id     = request.channels[i].channelId;
        channels[i].sync_word_utf8 = words.back().c_str();
        channels[i].payload_bits   = static_cast<std::int32_t>(request.channels[i].settings.payloadBits);
        pointers.push_back(&channels[i]);
    }
    tmdq_strip_request abi{};
    abi.struct_size   = sizeof abi;
    abi.channel_count = static_cast<std::int32_t>(pointers.size());
    abi.input_utf8    = input_text.c_str();
    abi.output_utf8   = output_text.c_str();
    abi.channels      = pointers.data();
    fuzz::abiStrip(abi, cancel_after);
    std::filesystem::remove(output, ec);
}

/// The TMATS half of Strip DQM/DQE Header (scaleTmatsBitRate): byte 0 is the channel, bytes 1 and 2 the payload size,
/// the rest the TMATS text. When no bit rate is found the text is as it was; when one is, only its digits change, and
/// the text it leaves is read again the same way.
void fuzzTmatsRate(std::span<const std::uint8_t> bytes)
{
    if (bytes.size() < 3)
    {
        return;
    }
    const int           channel = bytes[0];
    const std::uint32_t payload = 1024u + 32u * ((bytes[1] | (bytes[2] << 8)) % 481);
    const std::string before(bytes.begin() + 3, bytes.end());
    std::string   after    = before;
    std::uint32_t old_rate = 0;
    std::uint32_t new_rate = 0;
    if (!dqestrip::scaleTmatsBitRate(after, channel, payload, payload + dqe::kHeaderBits, old_rate, new_rate))
    {
        require(after == before);
        return;
    }
    require(new_rate <= old_rate);
    const auto same_start = std::mismatch(before.begin(), before.end(), after.begin(), after.end());
    const auto same_end   = std::mismatch(before.rbegin(), before.rend(), after.rbegin(), after.rend());
    const std::string changed(same_start.second, std::max(same_start.second, same_end.second.base()));
    require(std::all_of(changed.begin(), changed.end(), [](char c) { return c >= '0' && c <= '9'; }));
    if (new_rate != 0)
    {
        std::string   again = after;
        std::uint32_t was   = 0;
        std::uint32_t is    = 0;
        require(dqestrip::scaleTmatsBitRate(again, channel, 1, 1, was, is));
        require(was == new_rate && is == new_rate && again == after);
    }
}

/// The settings files as the application writes them, read back: a frame-sync pattern file and a receiver-parameters
/// file with its word map, whose values and names the input gives. What is read is what was written, and a TOML
/// document written, read and written again is the same bytes. A line break is left out of the text: a value has one
/// line.
void fuzzTomlWrite(const std::filesystem::path& file)
{
    ByteReader read(bytesOf(file));
    const auto text = [&read]() {
        std::string s;
        for (int n = read.u8() % 24; n > 0; --n)
        {
            const char c = static_cast<char>(read.u8());
            s.push_back(c == '\r' || c == '\n' ? '_' : c);
        }
        // A whole number is written bare, so spaces around one are the file's and not the value's.
        long long number = 0;
        return textparse::parseInteger(s, number) ? textparse::trimmed(s) : s;
    };
    const auto whole = [&read]() { return static_cast<int>(read.u32()); };

    const std::string pattern    = text();
    const std::string mask       = text();
    const int         bits       = whole();
    const bool        inverted   = (read.u8() & 1) != 0;
    const bool        randomized = (read.u8() & 1) != 0;
    require(writeFrameSyncFile(file, pattern, mask, bits, inverted, randomized));
    const FrameSyncFile sync = readFrameSyncFile(file);
    require(sync.pattern == pattern && sync.mask == mask && !sync.bitsFromLegacyKey);
    require(sync.bitsPerFrame == (bits >= PCMConstants::kMinFrameLengthBits ? std::optional<int>(bits) : std::nullopt));
    require(sync.inverted == inverted && sync.randomized == randomized);

    ReceiverParams params;
    params.polarityIndex    = whole();
    params.slopeIndex       = whole();
    params.scaleDbPerV      = (read.u16() + 1) / 64.0;
    params.numReceivers     = read.u8() % 64 + 1;
    params.receiverChannels = read.u8() % 8 + 1;
    constexpr int kWords = 1024;
    std::string error;
    require(saveReceiverParamsFile(file, params, {}, kWords, error));
    const ReceiverParams back = readReceiverParams(file);
    require(back.polarityIndex == params.polarityIndex && back.slopeIndex == params.slopeIndex);
    require(back.numReceivers == params.numReceivers && back.receiverChannels == params.receiverChannels);
    require(std::abs(back.scaleDbPerV - params.scaleDbPerV) <= 1e-5 * params.scaleDbPerV);
    FrameSetup map;
    require(map.tryLoadingFile(file, kWords) && map.length() == params.numReceivers * params.receiverChannels);
    for (int i = 0; i < map.length(); ++i)
    {
        require(map.getParameter(i)->word == i);
    }

    // Any document of the reader's own making: what it understood of the rest of the input, written and read twice.
    TomlDocument first;
    for (int n = read.u8() % 16; n > 0; --n)
    {
        first.setValue("S" + std::to_string(read.u8() % 4) + "/K" + std::to_string(read.u8() % 4), text());
    }
    require(first.save(file));
    const std::vector<std::uint8_t> written = bytesOf(file);
    const TomlDocument second = TomlDocument::load(file);
    require(second.ok() && second.sectionsInFileOrder() == first.sectionsInFileOrder());
    for (const std::string& section : first.sectionsInFileOrder())
    {
        for (int k = 0; k < 4; ++k)
        {
            const std::string key = section + "/K" + std::to_string(k);
            require(first.contains(key) == second.contains(key) && first.string(key) == second.string(key));
        }
    }
    require(second.save(file) && bytesOf(file) == written);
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
/// the shipped default's eleven steps (0 to 60 dB by 6) and the sequential 16 x 3 grid, with step_cal's acquisition,
/// unless the input ends in settings (takeSettings): the steps, the grid, the clips and the acquisition they give.
void fuzzCalibration(const std::filesystem::path& file)
{
    ByteReader read = takeSettings(file);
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
    if (read.atEnd())
    {
        for (int db = 0; db <= 60; db += 6)
        {
            request.steps.push_back(StepDefinition{static_cast<double>(db)});
        }
    }
    else
    {
        const std::uint8_t flags = read.u8();
        request.acquisition.swapBytes  = (flags & 1) != 0;
        request.acquisition.inverted   = (flags & 2) != 0;
        request.acquisition.randomized = (flags & 4) != 0;
        request.numReceivers           = flags >> 3;            // 0, which is refused, to 31
        request.receiverChannels       = read.u8() % 8;
        request.clipStartSec           = static_cast<std::int16_t>(read.u16()) / 1000.0;
        request.clipEndSec             = (flags & 1) != 0 ? read.f64() : read.u16() / 1000.0;
        double db = 0.0;
        for (int n = read.u8() % 24; n > 0; --n)
        {
            db += read.u8() / 10.0;
            request.steps.push_back(StepDefinition{db});
        }
    }

    CalibrationExtractor extractor;
    extractor.start(request, std::make_shared<SilentEvents>());
    extractor.wait();

    std::vector<double> step_db;
    for (const StepDefinition& step : request.steps)
    {
        step_db.push_back(step.db);
    }
    const std::string path = fuzz::utf8Of(file);
    tmdq_calibration_request abi{};
    abi.struct_size         = sizeof abi;
    abi.time_channel_id     = request.timeChannelId;
    abi.cal_filename_utf8   = path.c_str();
    abi.sync_pattern_utf8   = "FE6B2840";
    abi.step_db             = step_db.data();
    abi.data_rate_mbps      = request.acquisition.dataRateMbps;
    abi.clip_start_sec      = request.clipStartSec;
    abi.clip_end_sec        = request.clipEndSec;
    abi.pcm_channel_id      = request.pcmChannelId;
    abi.bits_in_minor_frame = request.acquisition.bitsInMinorFrame;
    abi.randomized          = request.acquisition.randomized ? 1 : 0;
    abi.inverted            = request.acquisition.inverted ? 1 : 0;
    abi.swap_bytes          = request.acquisition.swapBytes ? 1 : 0;
    abi.num_receivers       = request.numReceivers;
    abi.receiver_channels   = request.receiverChannels;
    abi.step_count          = static_cast<std::int32_t>(step_db.size());
    fuzz::abiCalibration(abi);
}

/// Step detection (StepDetector::detect, US5.3) over a series the input describes: what the calibration extraction
/// hands it for each channel, without the recording that seldom keeps frame sync once mutated. Byte 0 is the sample
/// period (100 to 200 ms, the extraction window's range), byte 1 the number of steps (1 to 16, 6 dB apart), byte 2's
/// low bit their direction (set: falling); the rest are raw counts, 16-bit little-endian. Byte 2's next two bits, when
/// set, make the counts averages, as a window's are (a third byte, 256ths of a count), and the steps up to 64, each a
/// byte's tenths of a dB from the last, those bytes ahead of the counts. A valid profile is then held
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
    const bool averages = (byte(2) & 2) != 0;
    const bool uneven   = (byte(2) & 4) != 0;
    const int step_count = byte(1) % (uneven ? 64 : 16) + 1;
    std::size_t at = 3;
    const bool falling = (byte(2) & 1) != 0;
    std::vector<StepDefinition> steps;
    double uneven_db = 0.0;
    for (int i = 0; i < step_count; ++i)
    {
        if (uneven)
        {
            uneven_db += (at < bytes.size() ? byte(at++) : 0) / (falling ? -10.0 : 10.0);
            steps.push_back(StepDefinition{uneven_db});
        }
        else
        {
            steps.push_back(StepDefinition{6.0 * (falling ? step_count - 1 - i : i)});
        }
    }
    std::vector<double> raw;
    for (const std::size_t width = averages ? 3 : 2; at + width <= bytes.size(); at += width)
    {
        raw.push_back((byte(at) | (byte(at + 1) << 8)) + (averages ? byte(at + 2) / 256.0 : 0.0));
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
    for (const double value : {-1.0e9, points.front().rawAvg - 1.0, points.front().rawAvg, 0.0, 32768.0,
                               points.back().rawAvg, points.back().rawAvg + 1.0, 1.0e9})
    {
        const double db = interpolateCalibration(value, result.profile);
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
    {"run", ".ch10", fuzz::fuzzRun},
    {"tmatsrate", nullptr, nullptr, fuzzTmatsRate},
    {"tomlwrite", ".toml", fuzzTomlWrite},
    {"chart", nullptr, nullptr, fuzz::fuzzChart},
    {"clock", nullptr, nullptr, fuzz::fuzzClock},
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
