using System;
using System.Collections.Generic;
using System.Globalization;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

/// <summary>What the crosshair's readout says (US4.1): the series, the clock time and the value of the sample under
/// the cursor, or of the series it is pinned to.</summary>
internal static class PlotReadout
{
    /// <summary>How near the cursor, in pixels, an unpinned readout's sample must be.</summary>
    private const double ReachPixels = 10.0;

    /// <summary>
    /// The readout with the cursor at time <paramref name="x"/> (pixel column <paramref name="cursorPixel"/>): the
    /// nearest sample of any series <paramref name="shown"/>, if it lies within 10 px of the cursor; or, when
    /// <paramref name="pinnedId"/> names a series, that series' nearest sample wherever it is. Null when there is
    /// nothing to say.
    /// </summary>
    public static string? Describe(IReadOnlyList<PlotSeries> series, Func<PlotSeries, bool> shown, int? pinnedId,
                                   double x, double cursorPixel, Func<double, double> xToPixel,
                                   Func<double, string> formatTime)
    {
        int pinnedIndex = -1;
        if (pinnedId is int id)
            for (int i = 0; i < series.Count; i++)
                if (series[i].Id == id) { pinnedIndex = i; break; }
        bool pinned = pinnedIndex >= 0;
        double bestDist = double.MaxValue, bestX = 0.0, bestY = 0.0;
        int best = -1, bestIndex = 0;
        for (int i = 0; i < series.Count; i++)
        {
            if (pinned && i != pinnedIndex) continue;
            PlotSeries s = series[i];
            if (!shown(s) || s.X.Length == 0) continue;
            if (s.SortedX)
            {
                int at = LowerBound(s.X, x);
                for (int k = at; k < s.X.Length && k - at < 2; k++)
                    Consider(i, k);
                if (at > 0) Consider(i, at - 1);
            }
            else
            {
                // Times out of order (an imported CSV): a binary search would say whatever sample it lands beside, so
                // look at every one. A time that is not a number is never nearer than another (its distance compares
                // false).
                for (int k = 0; k < s.X.Length; k++)
                    Consider(i, k);
            }

            void Consider(int which, int index)
            {
                double d = Math.Abs(series[which].X[index] - x);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestX = series[which].X[index];
                    bestY = series[which].Y[index];
                    best = which;
                    bestIndex = index;
                }
            }
        }
        if (best < 0) return null;
        if (!pinned && Math.Abs(xToPixel(bestX) - cursorPixel) > ReachPixels) return null;
        PlotSeries found = series[best];
        if (found.Name.Length == 0) return null;
        string value = found.Metric switch
        {
            MetricType.FrameSyncLock => bestY.ToString("F2", CultureInfo.InvariantCulture) + "%",
            MetricType.AccumulatedMissedFrames => bestY.ToString("F2", CultureInfo.InvariantCulture) + " frames",
            // An error rate's series holds its place on the axis: the readout gives the rate itself.
            MetricType.Bep => "BEP " + Rate(bestY),
            MetricType.BitErrorRate when NoBitErrors(series, found, bestIndex) =>
                "BER < " + Rate(bestY) + " (no bit errors)",
            MetricType.BitErrorRate => "BER " + Rate(bestY),
            MetricType.AccumulatedBitErrors or MetricType.CountedBitErrors =>
                bestY.ToString("F2", CultureInfo.InvariantCulture) + " bit errors",
            _ => bestY.ToString("F2", CultureInfo.InvariantCulture) + " dB",
        };
        return $"{PlotViewModel.ReadoutName(found)}{(pinned ? "  (pinned)" : "")}\n{formatTime(bestX)}\n" + value;
    }

    private static string Rate(double place) =>
        BepAxis.BepFromAxis(place).ToString("0.00e0", CultureInfo.InvariantCulture);

    /// <summary>Whether sample <paramref name="index"/> of a measured bit error rate had no bit errors: it is drawn at
    /// the least rate a window can show, as one with a single error is, and the stream's running total, which did not
    /// move, tells them apart. A sample at the bottom of the axis compared nothing, which is not the same.</summary>
    private static bool NoBitErrors(IReadOnlyList<PlotSeries> series, PlotSeries rate, int index)
    {
        if (!(rate.Y[index] > 0.0)) return false;
        foreach (PlotSeries s in series)
        {
            if (s.Metric != MetricType.CountedBitErrors || s.Stream != rate.Stream || s.Y.Length != rate.Y.Length)
                continue;
            return s.Y[index] <= (index > 0 ? s.Y[index - 1] : 0.0);
        }
        return false;
    }

    /// <summary>The first index whose time is not before <paramref name="value"/>. Only for times that are sorted
    /// (<see cref="PlotSeries.SortedX"/>): on any other order it names an index that means nothing.</summary>
    private static int LowerBound(double[] xs, double value)
    {
        int lo = 0, hi = xs.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (xs[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
