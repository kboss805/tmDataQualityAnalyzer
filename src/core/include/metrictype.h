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
 * @brief Distinguishes SNR series (right axis) from the left-axis metrics.
 *
 * The left axis has three views, shown one at a time (the app's LockAxisView): FrameSyncLock and Bep share the first
 * (a BEP series holds its position on the lock % axis, DQM / 655.36, not the BEP itself: dqe::axisFromBep),
 * AccumulatedMissedFrames is the second and AccumulatedBitErrors the third. The numbers are the ABI's
 * (tmdq_metric_type): new values are appended.
 */
enum class MetricType
{
    SNR,
    FrameSyncLock,
    AccumulatedMissedFrames,
    Bep,                    ///< A DQM/DQE stream's BEP, as its place on the lock % axis (0 is BEP 0.5, 100 is 1e-12).
    AccumulatedBitErrors,   ///< A DQM/DQE stream's running total of estimated bit errors.
};

#endif // METRICTYPE_H
