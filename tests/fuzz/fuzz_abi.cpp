// The fuzz targets that go through the C ABI (tmdq_abi.h) as the application does: a run whose streams' settings the
// input gives, the plot's geometry and the clock's stamps. An exception caught at the boundary is a finding here: the
// ABI turns it into TMDQ_ERR_INTERNAL, which the application would show as an error with no cause.

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include "clocktime.h"
#include "fuzz_support.h"
#include "tmdq_abi.h"

namespace fuzz {

namespace {

/// A struct the host fills in, zeroed, with its struct_size set as the ABI asks.
template <typename T>
T sized()
{
    T value{};
    value.struct_size = sizeof(T);
    return value;
}

/// @p status as it is; one that says an exception reached the boundary is a finding.
int32_t checked(int32_t status)
{
    require(status != TMDQ_ERR_INTERNAL);
    return status;
}

/// What a calibration or a strip told its host.
struct Job
{
    std::atomic<int> finished{0};
    std::atomic<int> succeeded{0};
    std::atomic<int> percent{0};
    int              cancel_after = -1;
    std::atomic<bool> cancel{false};
};

tmdq_callbacks jobCallbacks(Job& job)
{
    auto callbacks = sized<tmdq_callbacks>();
    callbacks.user     = &job;
    callbacks.log      = [](void*, const char* text) { require(text != nullptr); };
    callbacks.error    = [](void*, const char* text) { require(text != nullptr); };
    callbacks.progress = [](void* user, int32_t percent) {
        require(percent >= 0 && percent <= 100);
        static_cast<Job*>(user)->percent = percent;
    };
    callbacks.finished = [](void* user, int32_t success) {
        static_cast<Job*>(user)->succeeded = success;
        ++static_cast<Job*>(user)->finished;
    };
    return callbacks;
}

/// What a run told its host.
struct Heard
{
    tmdq_run*        run = nullptr;   ///< Set once tmdq_run_start has returned.
    std::atomic<int> finished{0};
    std::atomic<int> streams{0};
};

/// Every value of @p values read (AddressSanitizer checks each), each in [low, high] and, for a running total, none
/// below the one before it.
void checkValues(const double* values, int32_t count, double low, double high, bool total)
{
    double before = low;
    for (int32_t i = 0; values != nullptr && i < count; ++i)
    {
        require(values[i] >= low && values[i] <= high);
        require(!total || values[i] >= before);
        before = values[i];
    }
}

/// One finished stream read whole, as the plot reads it: its arrays, its receiver channels, its key and its series.
void readResult(const tmdq_stream_result* result)
{
    constexpr double kAnyCount = std::numeric_limits<double>::max();
    auto info = sized<tmdq_stream_info>();
    require(tmdq_stream_result_info(result, &info) == TMDQ_OK);
    require(info.sample_count >= 0);
    double sum = 0.0;
    for (int32_t i = 0; i < info.sample_count; ++i)
    {
        require(std::isfinite(info.times_sec[i]));
        sum += info.times_sec[i];
    }
    checkValues(info.lock_percent, info.sample_count, 0.0, 100.0, false);
    checkValues(info.missed_frames, info.sample_count, 0.0, kAnyCount, true);
    checkValues(info.bep, info.sample_count, 0.0, 0.5, false);
    checkValues(info.bit_errors, info.sample_count, 0.0, kAnyCount, true);
    checkValues(info.bit_error_rate, info.sample_count, 0.0, 1.0, false);
    checkValues(info.counted_bit_errors, info.sample_count, 0.0, kAnyCount, true);
    for (int32_t c = 0; c < info.channel_count; ++c)
    {
        auto channel = sized<tmdq_channel_series>();
        require(tmdq_stream_result_channel(result, c, &channel) == TMDQ_OK);
        for (int32_t i = 0; i < info.sample_count; ++i)
        {
            sum += channel.values[i];
        }
    }
    auto past = sized<tmdq_channel_series>();
    require(tmdq_stream_result_channel(result, info.channel_count, &past) == TMDQ_ERR_BADARG);

    auto key = sized<tmdq_stream_key>();
    require(tmdq_stream_result_key(result, &key) == TMDQ_OK && tmdq_stream_key_equal(&key, &key) == 1);
    tmdq_series_set* set = nullptr;
    require(tmdq_stream_result_series(result, info.sample_count > 0 ? info.times_sec[0] : 0.0, &set) == TMDQ_OK);
    auto described = sized<tmdq_series_set_info>();
    require(tmdq_series_set_info_get(set, &described) == TMDQ_OK);
    for (int32_t s = 0; s < described.series_count; ++s)
    {
        auto spec = sized<tmdq_series_spec>();
        require(tmdq_series_set_spec(set, s, &spec) == TMDQ_OK);
        require(spec.y_count == described.elapsed_count);
        for (int32_t i = 0; i < spec.y_count; ++i)
        {
            sum += spec.y_values[i] + described.elapsed[i];
        }
    }
    tmdq_series_set_free(set);
    volatile double kept = sum;   // the reads above are the point: they must not be optimized away
    (void)kept;
}

} // namespace

/// A recording opened and run through the C ABI as the application runs one: the channels listed, then up to four
/// streams processed at once on the library's own threads, and every array of every result read. The streams' settings
/// come from the input's last bytes (takeSettings): the mode (Receiver SNR too), the sync pattern, the frame length,
/// Invert Data, Derandomize, the byte order (Legacy Chapter 10), the rates, the sample period, a calibration, or any
/// value a processing template's file could hold instead of one the dialog offers; and a cancel as soon as it
/// starts. A setting may be refused; a run that starts must say it finished once, a lock percentage stay in 0 to 100,
/// a BEP in 0 to 0.5 and a running total never fall.
void fuzzRun(const std::filesystem::path& file)
{
    ByteReader read = takeSettings(file);
    const std::string path = utf8Of(file);
    tmdq_file* recording = nullptr;
    if (checked(tmdq_file_open(path.c_str(), &recording)) != TMDQ_OK)
    {
        return;
    }
    std::vector<int32_t> channels;
    for (int32_t i = 0; i < tmdq_file_pcm_channel_count(recording); ++i)
    {
        auto info = sized<tmdq_channel_info>();
        require(tmdq_file_pcm_channel(recording, i, &info) == TMDQ_OK);
        require(info.name_utf8 != nullptr && std::isfinite(info.tmats_data_rate_bps));
        channels.push_back(info.channel_id);
    }
    const int32_t time_channel = tmdq_file_default_time_channel(recording);
    tmdq_file_close(recording);
    if (channels.empty() || time_channel < 0)
    {
        return;
    }

    static constexpr const char* kPatterns[] = {"FE6B2840", "EB90", "FAF320", "0", "FFFFFFFFFFFFFFFF", "not hex", ""};
    static constexpr const char* kMasks[]    = {nullptr, "", "FFFFFF00", "0", "F"};
    static constexpr int32_t     kFrames[]   = {800, 64, 2048, 512, 65536, 1023, 4144, 63};
    static constexpr double      kRates[]    = {1.0, 0.0, 0.8, 20.0, 1e-6, 1e6};
    // Bit 0: Legacy Chapter 10; bits 1 and 2: the streams, less one; bits 3 to 5 set: canceled as soon as it starts.
    const std::uint8_t run_flags    = read.u8();
    const bool         cancel       = (run_flags & 0x38) == 0x38;
    const auto         stream_count = static_cast<std::size_t>((run_flags >> 1) % 4 + 1);

    const tmdq_cal_point points[] = {{0.0, 0.0}, {1000.0 + read.u16(), 6.0}, {70000.0, 60.0}};
    std::vector<tmdq_cal_profile> profiles(4);
    for (std::size_t p = 0; p < profiles.size(); ++p)
    {
        profiles[p].points      = points;
        profiles[p].word_index  = static_cast<int32_t>(p);
        profiles[p].point_count = 3;
        profiles[p].valid       = 1;
    }
    std::vector<tmdq_stream_config> configs(stream_count, sized<tmdq_stream_config>());
    std::vector<const tmdq_stream_config*> streams;
    for (std::size_t s = 0; s < configs.size(); ++s)
    {
        tmdq_stream_config& c = configs[s];
        const std::uint8_t  flags = read.u8();
        const std::uint8_t  codes = read.u8();
        c.pcm_channel_id      = channels[(s + (flags >> 6)) % channels.size()];
        c.mode                = flags & 3;
        c.randomized          = (flags >> 2) & 1;
        c.inverted            = (flags >> 3) & 1;
        c.sample_period_index = (flags >> 4) & 3;
        c.sync_pattern_utf8   = kPatterns[codes % std::size(kPatterns)];
        c.sync_mask_utf8      = kMasks[(codes >> 3) % std::size(kMasks)];
        c.bits_in_minor_frame = kFrames[(codes >> 5) % std::size(kFrames)];
        const std::uint8_t more = read.u8();
        c.data_rate_mbps      = kRates[more % std::size(kRates)];
        c.scale_d_db_per_v    = 1.0 + (more >> 5);
        c.polarity_index      = (more >> 3) & 1;
        c.slope_index         = (more >> 6) & 3;
        c.num_receivers       = 4;
        c.receiver_channels   = 3;
        c.prn_pattern         = (more & 0x10) != 0 ? TMDQ_PRN_11 : TMDQ_PRN_15;
        const std::uint8_t last = read.u8();
        c.dqe_payload_bits    = 32 * (last % 64) * 8;   // 0, then 256 to 16,128: those under 1024 are refused
        c.calibration         = (last & 0x40) != 0 ? profiles.data() : nullptr;
        c.calibration_count   = (last & 0x40) != 0 ? static_cast<int32_t>(profiles.size()) : 0;
        if ((last & 0x80) != 0)
        {
            // What a template's file may hold: any number at all in one of the fields.
            const std::uint8_t which = read.u8();
            const auto         any   = static_cast<int32_t>(read.u32());
            const double       real  = read.f64();
            int32_t* const     whole[] = {&c.bits_in_minor_frame, &c.dqe_payload_bits, &c.num_receivers,
                                          &c.receiver_channels, &c.sample_period_index, &c.polarity_index,
                                          &c.slope_index, &c.prn_pattern, &c.mode, &c.pcm_channel_id};
            const std::size_t at = which % (std::size(whole) + 2);
            if (at < std::size(whole))
            {
                *whole[at] = any;
            }
            else
            {
                (at == std::size(whole) ? c.data_rate_mbps : c.scale_d_db_per_v) = real;
            }
        }
        streams.push_back(&c);
    }

    Heard heard;
    auto callbacks = sized<tmdq_callbacks>();
    callbacks.user = &heard;
    callbacks.log         = [](void*, const char* text) { require(text != nullptr); };
    callbacks.error       = [](void*, const char* text) { require(text != nullptr); };
    callbacks.progress    = [](void*, int32_t percent) { require(percent >= 0 && percent <= 100); };
    callbacks.stream_done = [](void* user, tmdq_stream_result* result) {
        require(static_cast<Heard*>(user)->finished == 0);
        readResult(result);
        ++static_cast<Heard*>(user)->streams;
        tmdq_stream_result_free(result);
    };
    callbacks.finished = [](void* user, int32_t success) {
        auto* h = static_cast<Heard*>(user);
        require(success == 0 || h->streams > 0);
        ++h->finished;
    };

    auto request = sized<tmdq_run_request>();
    request.time_channel_id = time_channel;
    request.filename_utf8   = path.c_str();
    request.streams         = streams.data();
    request.stream_count    = static_cast<int32_t>(streams.size());
    request.swap_bytes      = (run_flags & 1) != 0 ? 0 : 1;
    if (checked(tmdq_run_start(&request, &callbacks, &heard.run)) != TMDQ_OK)
    {
        require(heard.run == nullptr && heard.finished == 0);
        return;
    }
    if (cancel)
    {
        tmdq_run_cancel(heard.run);
    }
    tmdq_run_wait(heard.run);
    require(heard.finished == 1 && tmdq_run_running(heard.run) == 0);
    tmdq_run_free(heard.run);
}

/// The three readers of a TOML the user can pick, as the dialogs call them.
void abiSettingsFiles(const std::filesystem::path& file)
{
    const std::string path = utf8Of(file);
    tmdq_frame_sync_file* sync = nullptr;
    require(checked(tmdq_frame_sync_file_read(path.c_str(), &sync)) == TMDQ_OK);
    auto info = sized<tmdq_frame_sync_file_info>();
    require(tmdq_frame_sync_file_info_get(sync, &info) == TMDQ_OK);
    require(info.pattern_utf8 != nullptr && info.mask_utf8 != nullptr);
    require(std::string(info.pattern_utf8).size() + std::string(info.mask_utf8).size() <= bytesOf(file).size());
    tmdq_frame_sync_file_free(sync);

    auto params = sized<tmdq_receiver_params>();
    require(checked(tmdq_receiver_params_read(path.c_str(), nullptr, &params)) == TMDQ_OK);

    tmdq_steps* steps = nullptr;
    if (checked(tmdq_steps_parse(path.c_str(), &steps)) == TMDQ_OK)
    {
        const int32_t count = tmdq_steps_count(steps);
        const double* db    = tmdq_steps_db(steps);
        require(count > 0 && db != nullptr);
        volatile double last = db[count - 1];
        (void)last;
        tmdq_steps_free(steps);
    }
    else
    {
        require(steps == nullptr);
    }
}

/// A recording opened as File > Open opens it: every channel's id and name.
void abiOpen(const std::filesystem::path& file)
{
    tmdq_file* opened = nullptr;
    if (checked(tmdq_file_open(utf8Of(file).c_str(), &opened)) != TMDQ_OK)
    {
        require(opened == nullptr);
        return;
    }
    const int32_t times = tmdq_file_time_channel_count(opened);
    const int32_t pcms  = tmdq_file_pcm_channel_count(opened);
    require(times >= 0 && pcms >= 0);
    for (int32_t i = 0; i < times + pcms; ++i)
    {
        auto channel = sized<tmdq_channel_info>();
        const int32_t status = i < times ? tmdq_file_time_channel(opened, i, &channel)
                                         : tmdq_file_pcm_channel(opened, i - times, &channel);
        require(status == TMDQ_OK && channel.name_utf8 != nullptr);
        volatile std::size_t length = std::string(channel.name_utf8).size();
        (void)length;
    }
    (void)tmdq_file_default_time_channel(opened);
    tmdq_file_close(opened);
}

void abiCsvWrite(const std::vector<tmdq_csv_column>& columns, std::int32_t base_day, double base_time_offset,
                 const std::filesystem::path& written)
{
    std::vector<const tmdq_csv_column*> pointers;
    for (const tmdq_csv_column& column : columns)
    {
        pointers.push_back(&column);
    }
    std::filesystem::path out = written;
    out += ".abi";
    require(checked(tmdq_csv_write(utf8Of(out).c_str(), pointers.data(), static_cast<int32_t>(pointers.size()),
                                   base_day, base_time_offset)) == TMDQ_OK);
    require(bytesOf(out) == bytesOf(written));
    std::error_code ec;
    std::filesystem::remove(out, ec);
}

void abiCalibration(const tmdq_calibration_request& request)
{
    Job job;
    const tmdq_callbacks callbacks = jobCallbacks(job);
    tmdq_calibration* calibration = nullptr;
    if (checked(tmdq_calibration_start(&request, &callbacks, &calibration)) != TMDQ_OK)
    {
        require(calibration == nullptr && job.finished == 0);
        return;
    }
    tmdq_calibration_wait(calibration);
    require(job.finished == 1 && tmdq_calibration_running(calibration) == 0);
    auto info = sized<tmdq_calibration_info>();
    require(tmdq_calibration_result(calibration, &info) == TMDQ_OK);
    for (int32_t i = 0;; ++i)
    {
        auto channel = sized<tmdq_calibration_channel>();
        if (checked(tmdq_calibration_channel_result(calibration, i, &channel)) != TMDQ_OK)
        {
            break;
        }
        require(channel.name_utf8 != nullptr && channel.point_count >= 0);
        double sum = 0.0;
        for (int32_t p = 0; p < channel.point_count; ++p)
        {
            sum += channel.points[p].raw_avg + channel.points[p].true_db;
        }
        for (int32_t p = 0; p < channel.plateau_level_count; ++p)
        {
            sum += channel.plateau_levels[p];
        }
        for (int32_t p = 0; p < channel.unresolved_count; ++p)
        {
            sum += channel.unresolved_db[p];
        }
        volatile double kept = sum;
        (void)kept;
    }
    tmdq_calibration_free(calibration);
}

void abiStrip(const tmdq_strip_request& request, int cancel_after)
{
    Job job;
    const tmdq_callbacks callbacks = jobCallbacks(job);
    tmdq_strip* strip = nullptr;
    if (checked(tmdq_strip_start(&request, &callbacks, &strip)) != TMDQ_OK)
    {
        require(strip == nullptr && job.finished == 0);
        return;
    }
    if (cancel_after >= 0)
    {
        tmdq_strip_cancel(strip);
    }
    tmdq_strip_wait(strip);
    require(job.finished == 1 && tmdq_strip_running(strip) == 0);
    auto info = sized<tmdq_strip_info>();
    require(tmdq_strip_result(strip, &info) == TMDQ_OK && info.error_utf8 != nullptr);
    require(info.succeeded == job.succeeded.load());
    for (int32_t i = 0; i < info.channel_count; ++i)
    {
        auto report = sized<tmdq_strip_channel_report>();
        require(tmdq_strip_channel_result(strip, i, &report) == TMDQ_OK && report.line_utf8 != nullptr);
        volatile std::size_t length = std::string(report.line_utf8).size();
        (void)length;
    }
    const std::string_view text = request.output_utf8;
    const std::filesystem::path output(std::u8string(text.begin(), text.end()));
    require((info.succeeded != 0) == std::filesystem::exists(output));
    tmdq_strip_free(strip);
}

/// The plot's geometry (chartgeometry.h, through the C ABI) for a series the input describes: the view, then the
/// samples. Whatever the series and the view, every ordered series' envelope looked up in its index is the one walked
/// sample by sample: the same columns, the same band to the bit, the line equal to rounding. Ticks are finite, in
/// ascending order, inside the range and about as many as were asked for.
void fuzzChart(std::span<const std::uint8_t> bytes)
{
    ByteReader read({bytes.begin(), bytes.end()});
    const std::uint8_t flags = read.u8();
    const bool any_view   = (flags & 1) != 0;   // any doubles at all, as an imported file's values can make them
    const bool any_values = (flags & 2) != 0;
    const bool gaps       = (flags & 4) != 0;
    const bool backwards  = (flags & 8) != 0;

    auto view = sized<tmdq_chart_view>();
    if (any_view)
    {
        view.x_lower = read.f64();
        view.x_upper = read.f64();
        view.y_lower = read.f64();
        view.y_upper = read.f64();
    }
    else
    {
        view.x_lower = read.u16() / 100.0;
        view.x_upper = view.x_lower + (read.u16() + 1) / 100.0;
        view.y_lower = static_cast<std::int16_t>(read.u16()) / 100.0;
        view.y_upper = view.y_lower + (read.u16() + 1) / 100.0;
    }
    view.left   = read.u8();
    view.top    = read.u8();
    view.width  = read.u8();
    view.height = read.u8();
    const int    asked  = read.u8();
    const double origin = (flags & 16) != 0 ? read.f64() : read.u32() / 1000.0;

    for (int kind = 0; kind < 3; ++kind)
    {
        std::vector<double> ticks(2048);
        const auto capacity = static_cast<int32_t>(ticks.size());
        const int32_t n =
            kind == 0   ? tmdq_chart_ticks(view.x_lower, view.x_upper, asked, ticks.data(), capacity)
            : kind == 1 ? tmdq_chart_round_ticks(view.x_lower, view.x_upper, asked, ticks.data(), capacity)
                        : tmdq_chart_time_ticks(view.x_lower, view.x_upper, asked, origin, ticks.data(), capacity);
        require(n >= 0 && n <= 4 * std::max(2, asked) + 9);
        // To the rounding of the clock the ticks are counted on, and of a range a few of the smallest doubles wide.
        const double slack = 1e-300 + 1e-6 * (view.x_upper - view.x_lower) +
                             1e-12 * (std::abs(view.x_lower) + std::abs(view.x_upper) +
                                      (kind == 2 && std::isfinite(origin) ? std::abs(origin) : 0.0));
        for (int32_t i = 0; i < n; ++i)
        {
            const double t = ticks[static_cast<std::size_t>(i)];
            require(std::isfinite(t) && t >= view.x_lower - slack && t <= view.x_upper + slack);
            require(i == 0 || t >= ticks[static_cast<std::size_t>(i - 1)]);
        }
    }

    std::vector<double> xs;
    std::vector<double> ys;
    double x = view.x_lower - read.u8() / 10.0;
    while (!read.atEnd() && xs.size() < 20000)
    {
        // A run of samples a step: enough of them to pass the two a pixel column at which a series is summarized.
        const std::uint8_t step   = read.u8();
        const int          repeat = read.u8() % 100 + 1;
        const double       from   = any_values ? read.f64() : static_cast<std::int16_t>(read.u16()) / 100.0;
        for (int i = 0; i < repeat; ++i)
        {
            x += (backwards && step > 250 ? -1.0 : step / 1000.0);
            xs.push_back(x);
            ys.push_back(gaps && step % 16 == 7 && i == 0 ? std::numeric_limits<double>::quiet_NaN()
                                                          : from + i % 7);
        }
    }
    const auto    count  = static_cast<int32_t>(xs.size());
    const int32_t sorted = tmdq_chart_sorted_x(xs.data(), count);

    tmdq_series_index* index = nullptr;
    require(tmdq_series_index_build(ys.data(), count, &index) == TMDQ_OK);
    require(tmdq_series_index_count(index) == count);
    tmdq_geometry* walked   = nullptr;
    tmdq_geometry* lookedUp = nullptr;
    require(tmdq_chart_geometry(xs.data(), ys.data(), count, sorted, &view, &walked) == TMDQ_OK);
    require(tmdq_chart_geometry_indexed(xs.data(), ys.data(), count, sorted, index, &view, &lookedUp) == TMDQ_OK);
    auto a = sized<tmdq_geometry_info>();
    auto b = sized<tmdq_geometry_info>();
    require(tmdq_geometry_info_get(walked, &a) == TMDQ_OK && tmdq_geometry_info_get(lookedUp, &b) == TMDQ_OK);
    // Values near a double's limits overflow a sum in one order and not in the other: only the reads are checked then.
    const bool compare = !any_view && !any_values;
    require(!compare || (a.segment_count == b.segment_count && a.band_count == b.band_count &&
                         a.decimated == b.decimated));
    double sum = 0.0;
    for (int32_t i = 0; i < 4 * std::min(a.segment_count, b.segment_count); ++i)
    {
        require(!compare || std::abs(a.segments[i] - b.segments[i]) <= 1e-6 * (1.0 + std::abs(a.segments[i])));
        sum += a.segments[i] + b.segments[i];
    }
    for (int32_t k = 0; k < std::min(a.band_count, b.band_count); ++k)
    {
        const double* p = nullptr;
        const double* q = nullptr;
        int32_t       np = 0;
        int32_t       nq = 0;
        require(tmdq_geometry_band(walked, k, &p, &np) == TMDQ_OK &&
                tmdq_geometry_band(lookedUp, k, &q, &nq) == TMDQ_OK);
        require(!compare || (np == nq && std::equal(p, p + 2 * np, q)));
        for (int32_t i = 0; i < 2 * std::min(np, nq); ++i)
        {
            sum += p[i] + q[i];
        }
    }
    volatile double kept = sum;
    (void)kept;
    tmdq_geometry_free(walked);
    tmdq_geometry_free(lookedUp);
    tmdq_series_index_free(index);
}

namespace {

/// The milliseconds a stamp "DDD:HH:MM:SS[.mmm]" stands for, counted from day 0; a stamp of another shape, or with a
/// field out of its range, is a finding.
double stampMs(const std::string& text, bool milliseconds)
{
    const std::size_t tail = milliseconds ? 13 : 9;   // ":HH:MM:SS.mmm"
    require(text.size() >= tail + 3);
    const std::size_t at = text.size() - tail;
    const auto field = [&](std::size_t from, std::size_t digits) {
        int value = 0;
        for (std::size_t i = from; i < from + digits; ++i)
        {
            require(text[i] >= '0' && text[i] <= '9');
            value = 10 * value + (text[i] - '0');
        }
        return value;
    };
    require(text[at] == ':' && text[at + 3] == ':' && text[at + 6] == ':' && (!milliseconds || text[at + 9] == '.'));
    const int hours   = field(at + 1, 2);
    const int minutes = field(at + 4, 2);
    const int seconds = field(at + 7, 2);
    require(hours < 24 && minutes < 60 && seconds < 60);
    char* end = nullptr;
    const std::string day = text.substr(0, at);
    const double days = static_cast<double>(std::strtoll(day.c_str(), &end, 10));
    require(end == day.c_str() + day.size());
    return ((days * 24.0 + hours) * 60.0 + minutes) * 60000.0 + seconds * 1000.0 +
           (milliseconds ? field(at + 10, 3) : 0);
}

} // namespace

/// The clock's stamps (clocktime.h) for a day, a time of day and an elapsed time of any bit pattern: a stamp always has
/// its shape, its fields in their ranges, and, for a time a recording could hold, says the time it was given.
void fuzzClock(std::span<const std::uint8_t> bytes)
{
    ByteReader read({bytes.begin(), bytes.end()});
    const std::uint8_t flags = read.u8();
    const bool any     = (flags & 1) != 0;
    const auto day     = any ? static_cast<int32_t>(read.u32()) : static_cast<int32_t>(read.u16() % 1000);
    const double offset  = any ? read.f64() : (read.u32() % 86400000u) / 1000.0;
    const double elapsed = any ? read.f64() : static_cast<std::int32_t>(read.u32()) / 1000.0;
    for (const bool milliseconds : {false, true})
    {
        const int32_t needed = tmdq_clock_time_format(day, offset, elapsed, milliseconds ? 1 : 0, nullptr, 0);
        require(needed >= 12);
        std::string text(static_cast<std::size_t>(needed) + 1, '\0');
        require(tmdq_clock_time_format(day, offset, elapsed, milliseconds ? 1 : 0, text.data(), needed + 1) == needed);
        text.pop_back();
        const double said = stampMs(text, milliseconds);
        if (!any)
        {
            const double asked = day * 86400000.0 + (offset + elapsed) * 1000.0;
            require(milliseconds ? std::abs(said - asked) <= 0.51 : asked - said > -0.01 && asked - said < 1000.01);
        }
        // Too small a buffer gets a truncated, terminated copy.
        char small[8];
        require(tmdq_clock_time_format(day, offset, elapsed, milliseconds ? 1 : 0, small, 8) == needed);
        require(small[7] == '\0' && text.compare(0, 7, small) == 0);
    }

    // Whole milliseconds, as the CSV export writes them: exact.
    const std::int64_t ms = static_cast<std::int64_t>((static_cast<std::uint64_t>(read.u32()) << 32) | read.u32());
    const std::int64_t near_ms = ms % 1'000'000'000'000;
    require(stampMs(clocktime::formatMilliseconds(day % 1000, near_ms), true) ==
            static_cast<double>(day % 1000) * 86400000.0 + static_cast<double>(near_ms));
    (void)stampMs(clocktime::formatMilliseconds(day, ms), true);
}

} // namespace fuzz
