/**
 * @file seriesbuilder.cpp
 * @brief Implementation of the series construction, shared time base and import ordering.
 */

#include "seriesbuilder.h"

#include <algorithm>
#include <cmath>
#include <ctime>
#include <map>

#include "constants.h"
#include "dqe.h"
#include "receivernames.h"
#include "saturate.h"
#include "seriescolumnschema.h"
#include "seriesrange.h"

namespace {

void fillRange(SeriesSpec& spec)
{
    for (const double v : spec.yValues)
    {
        spec.yMin = runningMin(spec.yMin, v);
        spec.yMax = runningMax(spec.yMax, v);
    }
}

} // namespace

StreamKey streamKeyOf(const ProcessedStreamData& data)
{
    return StreamKey{data.sourceId, data.streamLabel, data.pcmChannelId};
}

StreamSeries buildStreamSeries(const ProcessedStreamData& data, double baseAbsSeconds)
{
    StreamSeries built;

    // Elapsed seconds, shared by every series of this stream.
    built.elapsed.reserve(data.timesSec.size());
    for (const double t : data.timesSec)
    {
        built.elapsed.push_back(t - baseAbsSeconds);
    }

    auto common = [&](SeriesSpec& spec, MetricType type, std::span<const double> y) {
        spec.metricType     = type;
        spec.streamLabel    = data.streamLabel;
        spec.streamOrder    = data.pcmChannelId;
        spec.streamSequence = data.jobIndex;
        spec.sourceId       = data.sourceId;
        spec.yValues        = y;
        fillRange(spec);
    };

    // Frame-sync lock series - present for both lock-only and receiver modes.
    if (!data.lockPercent.empty())
    {
        SeriesSpec lock;
        lock.name = data.streamLabel;
        common(lock, MetricType::FrameSyncLock, data.lockPercent);
        built.series.push_back(std::move(lock));
    }

    // Missed frames accumulation series - the left-axis sibling of the lock series.
    if (!data.accumulatedMissedFrames.empty())
    {
        SeriesSpec errors;
        errors.name = data.streamLabel;
        common(errors, MetricType::AccumulatedMissedFrames, data.accumulatedMissedFrames);
        built.series.push_back(std::move(errors));
    }

    // A DQM/DQE stream's BEP, or a Bit Error Rate stream's measured rate, drawn on the error-rate axis: the series
    // holds each window's position there (kept in @p axis, which it views), not the rate.
    const auto errorRate = [&](MetricType type, const std::vector<double>& rates, double least,
                               std::vector<double>& axis) {
        axis.reserve(rates.size());
        for (const double rate : rates)
        {
            axis.push_back(dqe::axisFromBep(rate == 0.0 ? least : rate));
        }
        SeriesSpec spec;
        spec.name = data.streamLabel;
        common(spec, type, axis);
        built.series.push_back(std::move(spec));
    };
    // Its running total of bit errors - the rate series' sibling in the third view.
    const auto bitErrors = [&](MetricType type, const std::vector<double>& total) {
        SeriesSpec spec;
        spec.name = data.streamLabel;
        common(spec, type, total);
        built.series.push_back(std::move(spec));
    };
    if (!data.bep.empty())
    {
        errorRate(MetricType::Bep, data.bep, 0.0, built.bepAxis);
    }
    if (!data.estimatedBitErrors.empty())
    {
        bitErrors(MetricType::AccumulatedBitErrors, data.estimatedBitErrors);
    }
    if (!data.bitErrorRate.empty())
    {
        errorRate(MetricType::BitErrorRate, data.bitErrorRate,
                  data.mostBitsCounted > 0.0 ? 1.0 / data.mostBitsCounted : 0.0, built.bitErrorRateAxis);
    }
    if (!data.countedBitErrors.empty())
    {
        bitErrors(MetricType::CountedBitErrors, data.countedBitErrors);
    }

    // Receiver-channel (SNR) series - one per processed parameter word.
    std::map<int, int> receiver_channel_count;
    for (const ProcessedChannelSeries& ch : data.channels)
    {
        SeriesSpec s;
        // Receiver SNR series keep the TMATS channel number as a prefix so multiple receiver SNR streams
        // (whose per-receiver channel names like L_RCVR1 would otherwise collide in the legend) stay
        // distinct; the Configure Streams dialog and Frame Sync Lock series intentionally drop it. The exact
        // name format - and its inverse for CSV import - is owned by SeriesColumnSchema.
        s.name = SeriesColumnSchema::snrSeriesName(data.pcmChannelId, data.streamLabel, ch.name);
        s.receiverIndex = receivernames::receiverNumberInName(ch.name);
        int& count = receiver_channel_count[s.receiverIndex];
        s.channelIndex = count;
        ++count;
        common(s, MetricType::SNR, ch.values);
        built.series.push_back(std::move(s));
    }
    return built;
}

void SeriesTimeBase::reset()
{
    m_abs_seconds = 0.0;
    m_day = 0;
    m_offset = 0.0;
}

void SeriesTimeBase::setClock(int day, double offset)
{
    m_day = day;
    m_offset = offset;
}

bool SeriesTimeBase::overlaps(double newMinAbs, double newMaxAbs, double existingMaxElapsed) const
{
    const double existing_min_abs = m_abs_seconds;
    const double existing_max_abs = m_abs_seconds + existingMaxElapsed;
    return newMinAbs <= existing_max_abs && existing_min_abs <= newMaxAbs;
}

double SeriesTimeBase::adopt(double firstAbsSeconds, bool hasSeries)
{
    if (!hasSeries)
    {
        m_abs_seconds = firstAbsSeconds;
        recomputeClock();
        return 0.0;
    }
    if (firstAbsSeconds < m_abs_seconds)
    {
        // This source's earliest sample precedes everything already loaded: re-base, so elapsed stays >= 0
        // while every sample's absolute-time correlation across sources is preserved.
        const double delta = m_abs_seconds - firstAbsSeconds;
        m_abs_seconds = firstAbsSeconds;
        recomputeClock();
        return delta;
    }
    return 0.0;
}

double SeriesTimeBase::advance(std::optional<double> earliestElapsed)
{
    if (!earliestElapsed)
    {
        return 0.0;
    }
    const double new_base_abs = m_abs_seconds + *earliestElapsed;
    const double delta = new_base_abs - m_abs_seconds; // >= 0
    if (delta > 0.0)
    {
        m_abs_seconds = new_base_abs;
        recomputeClock();
        return delta;
    }
    return 0.0;
}

void SeriesTimeBase::recomputeClock()
{
    // The base is a host's double. One that is not a time (a NaN, an infinity) leaves the clock as it was, and so does
    // one past what gmtime_s takes; the cast of either is undefined, so it is not made (saturate.h).
    if (!std::isfinite(m_abs_seconds))
    {
        return;
    }
    // gmtime_s, the reentrant one: plain gmtime() returns a pointer to a shared static tm and is not thread-safe.
    std::time_t epoch = static_cast<std::time_t>(saturate::toInt64(m_abs_seconds));
    std::tm tm_buf{};
    const bool ok = (gmtime_s(&tm_buf, &epoch) == 0);
    if (ok)
    {
        m_day = tm_buf.tm_yday + 1;
        m_offset = (tm_buf.tm_hour * TimeConstants::kSecondsPerHour)
                 + (tm_buf.tm_min * TimeConstants::kSecondsPerMinute)
                 + tm_buf.tm_sec
                 + (m_abs_seconds - static_cast<double>(epoch));
    }
}

void assignImportedStreamOrders(std::vector<ImportedSeries>& series)
{
    // Receiver-SNR series carry the real PCM channel id (recovered from the CSV column name by the parser);
    // reuse it for a stream's lock/missed siblings so both tabs of the Customize View dialog show
    // the same "CH <id>" group. Lock-only streams have no SNR counterpart, so allocate fresh ids above any
    // SNR id to avoid collisions.
    std::map<int, std::map<std::string, int>> label_to_stream_order;
    int next_stream_order = 0;
    for (const ImportedSeries& s : series)
    {
        if (s.metricType == MetricType::SNR && !s.streamLabel.empty())
        {
            label_to_stream_order[s.sourceId][s.streamLabel] = s.streamOrder;
        }
        next_stream_order = std::max(next_stream_order, s.streamOrder + 1);
    }

    for (ImportedSeries& s : series)
    {
        if (s.metricType == MetricType::SNR)
        {
            continue;
        }
        std::map<std::string, int>& source_stream_order = label_to_stream_order[s.sourceId];
        auto it = source_stream_order.find(s.streamLabel);
        if (it == source_stream_order.end())
        {
            it = source_stream_order.emplace(s.streamLabel, next_stream_order++).first;
        }
        s.streamOrder = it->second;
    }
}
