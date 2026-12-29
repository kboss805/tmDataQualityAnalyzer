using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

// The plot's clock: the time base's day and time of day, the X axis's labels, a typed time, and moving
// elapsed zero.
public sealed partial class PlotViewModel
{
    /// <summary>Makes the time base's absolute seconds those of its clock (day and time of day), in the year of
    /// <paramref name="firstAbsSeconds"/>: what an imported CSV could not say. Leaves a base with no clock as it
    /// was.</summary>
    private void AbsoluteFromClock(double firstAbsSeconds)
    {
        _clockOnly = false;
        TimeBaseInfo clock = _timeBase!.Info;
        if (clock.BaseDay <= 0 || !double.IsFinite(firstAbsSeconds) || Math.Abs(firstAbsSeconds) > 1.0e11) return;
        int year = DateTimeOffset.FromUnixTimeSeconds((long)firstAbsSeconds).Year;
        double newYear = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        _timeBase.Adopt(newYear + (clock.BaseDay - 1) * 86400.0 + clock.BaseTimeOffset, hasSeries: false);
    }

    /// <summary>
    /// The earliest recording gone, elapsed zero moves up to the earliest sample left, as adding one that starts
    /// earlier moves it back (<see cref="AddStream"/>): every series left, the window and the zoom history move
    /// earlier by as much, so each sample keeps its clock time and the axis starts at 0 again. The clock is moved by
    /// the same seconds here rather than recomputed from the absolute base, which a plot whose clock an imported CSV
    /// set does not keep. Nothing on a plot made with no clock (<see cref="SetSeries"/>).
    /// </summary>
    private void AdvanceTimeBase()
    {
        if (_timeBase is null) return;
        double? earliest = null;
        foreach (PlotSeries s in _series)
        {
            if (s.X.Length == 0) continue;
            // Extent, not Min(): an imported time can be NaN, and one NaN made the earliest NaN, so zero stayed put.
            double first = Extent(s).First;
            if (first == double.MaxValue) continue;   // no time that is a number
            earliest = earliest is double e ? Math.Min(e, first) : first;
        }
        TimeBaseInfo clock = _timeBase.Info;
        double shift = _timeBase.Advance(earliest);
        if (shift <= 0.0) return;
        double offset = clock.BaseTimeOffset + shift;
        int days = (int)Math.Floor(offset / 86400.0);
        _timeBase.SetClock(clock.BaseDay + days, offset - days * 86400.0);
        // New arrays, one for each the series share, rather than the old ones moved: an export being written (Remove
        // File is on the plot's menu meanwhile) holds the old ones.
        var moved = new Dictionary<double[], double[]>(ReferenceEqualityComparer.Instance);
        foreach (PlotSeries s in _series)
        {
            if (!moved.TryGetValue(s.X, out double[]? xs))
            {
                xs = new double[s.X.Length];
                for (int i = 0; i < xs.Length; i++) xs[i] = s.X[i] - shift;
                moved[s.X] = xs;
            }
            s.MoveTimes(xs);
        }
        _window.Shift(shift);
    }

    // ---- the clock ----------------------------------------------------------------------------------------------

    /// <summary>The clock time of x = 0, in seconds after midnight: where the time ticks are snapped.</summary>
    public double TimeOrigin => _timeBase?.Info.BaseTimeOffset ?? 0.0;

    /// <summary>The plot's clock: day and time of day of x = 0, all zero while there is no time base.</summary>
    private TimeBaseInfo Clock => _timeBase?.Info ?? new TimeBaseInfo(0, 0.0, 0.0);

    /// <summary>An elapsed time as the X axis labels it, DDD:HH:MM:SS.</summary>
    public string FormatTime(double elapsed) => ClockTime.Format(Clock.BaseDay, Clock.BaseTimeOffset, elapsed);

    /// <summary>The X axis's tick labels: DDD:HH:MM:SS, and DDD:HH:MM:SS.mmm when any two ticks are under a second
    /// apart (the core then ticks round fractions of a second, which the seconds alone would label alike).</summary>
    public string[] XTickLabels(IReadOnlyList<double> ticks)
    {
        ArgumentNullException.ThrowIfNull(ticks);
        bool milliseconds = false;
        for (int i = 1; i < ticks.Count; i++)
            milliseconds |= ticks[i] - ticks[i - 1] < 1.0 - 1e-9;
        var labels = new string[ticks.Count];
        for (int i = 0; i < ticks.Count; i++)
            labels[i] = ClockTime.Format(Clock.BaseDay, Clock.BaseTimeOffset, ticks[i], milliseconds);
        return labels;
    }

    /// <summary>A clock time typed as DDD:HH:MM:SS, as elapsed seconds on the plot's axis; 0 for text not in that form,
    /// and 0 for a field that is not a whole number (a sign and spaces around it are allowed), as v2.x
    /// read it.</summary>
    public double ParseTime(string text)
    {
        string[] parts = text.Split(':');
        if (parts.Length != 4) return 0.0;
        static int Field(string s) =>
            int.TryParse(s,
                         NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite |
                         NumberStyles.AllowTrailingWhite,
                         CultureInfo.InvariantCulture, out int v) ? v : 0;
        double entered = Field(parts[0]) * 86400.0 + Field(parts[1]) * 3600.0 + Field(parts[2]) * 60.0 +
                         Field(parts[3]);
        return entered - (Clock.BaseDay * 86400.0 + Clock.BaseTimeOffset);
    }

    // Elapsed zero is `by` seconds earlier on the clock: every series moves that far later, and the zoom history,
    // whose views are in the old elapsed seconds and so `by` too early, is forgotten (Zoom Back would land off by that
    // much).
    private void MoveZeroEarlier(double by)
    {
        ShiftTimes(by);
        _window.ClearHistory();
    }

    // Every series moved by `by` seconds, each sample array once (series can share one), and the chart told.
    private void ShiftTimes(double by)
    {
        foreach (double[] xs in _series.Select(s => s.X).Distinct())
            for (int i = 0; i < xs.Length; i++) xs[i] += by;
        foreach (PlotSeries s in _series) s.Version++;   // the samples moved: the chart redraws its geometry
    }
}
