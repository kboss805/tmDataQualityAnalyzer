/**
 * @file metrictype.h
 * @brief Which kind of measurement a plot series carries.
 *
 * Its own header so the CSV column schema (SeriesColumnSchema), which is part of the
 * native core, can name a metric without pulling in anything that describes the plot.
 */

#ifndef METRICTYPE_H
#define METRICTYPE_H

/**
 * @brief Distinguishes SNR series from the streams' own metrics.
 *
 * The plot has three views, shown one at a time (the app's LockAxisView): FrameSyncLock, Bep and BitErrorRate share
 * the first, AccumulatedMissedFrames is the second and the two running totals of bit errors the third. A Bep or
 * BitErrorRate series holds its position on the error-rate axis, 0 to 100 (DQM / 655.36), not the rate itself:
 * dqe::axisFromBep. The numbers are the ABI's (tmdq_metric_type): new values are appended.
 */
enum class MetricType
{
    SNR,
    FrameSyncLock,
    AccumulatedMissedFrames,
    Bep,                    ///< A DQM/DQE stream's BEP, as its place on the error-rate axis (0 is 0.5, 100 is 1e-12).
    AccumulatedBitErrors,   ///< A DQM/DQE stream's running total of estimated bit errors.
    BitErrorRate,           ///< A Bit Error Rate stream's measured rate, on the same axis as Bep.
    CountedBitErrors,       ///< A Bit Error Rate stream's running total of the bit errors counted.
};

/// Whether a series of @p metric holds its places on the error-rate axis: a CSV column of one holds the rate itself.
constexpr bool isErrorRate(MetricType metric)
{
    return metric == MetricType::Bep || metric == MetricType::BitErrorRate;
}

#endif // METRICTYPE_H
