using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

// The axes: their titles and which scale a series is on, their ticks, their ranges and the limits the user
// sets.
public sealed partial class PlotViewModel
{
    /// <summary>The left axis's title, by what is drawn on it.</summary>
    public string LeftAxisLabel => _lockAxisView switch
    {
        LockAxisView.MissedFrames => MissedFramesAxisLabel,
        LockAxisView.BitErrors => BitErrorsViewAxisLabel,
        _ when !LeftAxisShowsErrorRate => LockAxisLabel,
        _ => ErrorRateLabel(Draws(MetricType.Bep), Draws(MetricType.BitErrorRate)),
    };

    /// <summary>What the bit errors view's left axis is titled: counted once a stream's are (Bit Error Rate),
    /// estimated while every total is a DQM's.</summary>
    public string BitErrorsViewAxisLabel =>
        HasCountedBitErrorsSeries ? BitErrorsAxisLabel : EstimatedBitErrorsAxisLabel;

    /// <summary>What the first view's left axis is titled with every stream shown: an error rate's title, or lock
    /// %'s.</summary>
    public string LockViewAxisLabel =>
        HasErrorRateSeries ? ErrorRateLabel(HasBepSeries, HasBitErrorRateSeries) : LockAxisLabel;

    // With neither drawn (every stream hidden), by which kinds the plot holds.
    private string ErrorRateLabel(bool bep, bool measured)
    {
        if (!bep && !measured) (bep, measured) = (HasBepSeries, HasBitErrorRateSeries);
        return bep && measured ? BothErrorRatesAxisLabel : measured ? BitErrorRateAxisLabel : BepAxisLabel;
    }

    /// <summary>The left legend's title, by the kinds of series it lists.</summary>
    public string LeftLegendTitle
    {
        get
        {
            bool dqe = Draws(MetricType.Bep) || Draws(MetricType.AccumulatedBitErrors);
            bool measured = Draws(MetricType.BitErrorRate) || Draws(MetricType.CountedBitErrors);
            return dqe && measured ? BitErrorsLegendTitle
                : dqe ? DqeLegendTitle
                : measured ? BitErrorRateLegendTitle
                : FrameSyncLegendTitle;
        }
    }

    /// <summary>The right legend's title: SNR's, Frame Sync's while lock % is on the right, or both.</summary>
    public string RightLegendTitle =>
        !LockAxisOnRight ? SnrLegendTitle : RightAxisVisible ? FrameSyncAndSnrLegendTitle : FrameSyncLegendTitle;

    private bool Draws(MetricType metric) => _series.Any(s => s.Metric == metric && EffectiveVisible(s));

    /// <summary>
    /// Whether the left axis is the error rates' (0.5 at the bottom, 1e-12 at the top): in the first view, while a BEP
    /// or a measured bit error rate is drawn. Lock % is then on the right, on a scale of its own
    /// (<see cref="LockAxisOnRight"/>); with no error rate drawn it is on the left, as it has always been. Nothing to
    /// choose (the user's decision of 2026-12-22): it follows what is plotted and what Customize View leaves shown.
    /// With neither drawn, it is the kind the plot holds.
    /// </summary>
    public bool LeftAxisShowsErrorRate =>
        _lockAxisView == LockAxisView.LockPercent && HasErrorRateSeries &&
        (_series.Any(s => s.IsErrorRate && EffectiveVisible(s)) || !Draws(MetricType.FrameSyncLock));

    /// <summary>Whether lock % is drawn on the right, on the scale beside the plot.</summary>
    public bool LockAxisOnRight => LeftAxisShowsErrorRate && Draws(MetricType.FrameSyncLock);

    /// <summary>The scale <paramref name="s"/> is drawn on now.</summary>
    public PlotAxis AxisOf(PlotSeries s) => AxisWith(s, LeftAxisShowsErrorRate);

    /// <summary><see cref="AxisOf(PlotSeries)"/> for one who asks of every series and read
    /// <see cref="LeftAxisShowsErrorRate"/> once: it looks through them all.</summary>
    public static PlotAxis AxisOf(PlotSeries s, bool errorRateOnLeft) => AxisWith(s, errorRateOnLeft);

    private static PlotAxis AxisWith(PlotSeries s, bool errorRateOnLeft) => s.Metric switch
    {
        MetricType.Snr => PlotAxis.RightSnr,
        MetricType.FrameSyncLock when errorRateOnLeft => PlotAxis.RightLock,
        _ => PlotAxis.Left,
    };

    /// <summary>The values the left axis is ticked at: the steps of an error rate (<see cref="ErrorRateTickStep"/>), or
    /// <paramref name="round"/>'s round values.</summary>
    public double[] LeftTicks(Func<double, double, double[]> round) =>
        LeftAxisShowsErrorRate ? StepTicks(LeftMin, LeftMax, round) : round(LeftMin, LeftMax);

    /// <summary>The values lock % on the right is ticked at: the error rates' steps, the grid's lines while neither
    /// axis has a limit set.</summary>
    public double[] LockTicks(Func<double, double, double[]> round) => StepTicks(LockMin, LockMax, round);

    // The steps within a range, unless fewer than two fit (a range the user narrowed): then the round values.
    private static double[] StepTicks(double min, double max, Func<double, double, double[]> round)
    {
        var steps = new List<double>();
        for (double t = Math.Ceiling(min / ErrorRateTickStep - 1e-9) * ErrorRateTickStep; t <= max + 1e-9;
             t += ErrorRateTickStep)
            steps.Add(t + 0.0);   // the first may be -0 (the ceiling of a hair below 0), which reads "-0"
        return steps.Count >= 2 ? steps.ToArray() : round(min, max);
    }

    /// <summary>A left tick's label: "1e-6" while the axis is the error rates', else the value, "50.0".</summary>
    public string LeftTickLabel(double value) =>
        LeftAxisShowsErrorRate ? BepAxis.Label(value) : value.ToString("F1", CultureInfo.InvariantCulture);

    // ---- the axes -----------------------------------------------------------------------------------------------

    /// <summary>The left axis is drawn when something is on it, or when nothing is plotted at all (so an empty chart
    /// still reads as a chart); SNR's, on the right, only when something is on it, and lock %'s on the right when it is
    /// there (<see cref="LockAxisOnRight"/>).</summary>
    public bool LeftAxisVisible => _series.Any(s => s.IsStreamMetric && EffectiveVisible(s)) || !RightAxisVisible;

    /// <summary>Whether SNR's axis is drawn.</summary>
    public bool RightAxisVisible => Draws(MetricType.Snr);

    /// <summary>The left axis's lower end: the override, else 0.</summary>
    public double LeftMin => LeftMinSet ?? LockAxisMin;

    /// <summary>The limits set for what the left axis shows now.</summary>
    private double? LeftMinSet => _lockAxisView switch
    {
        LockAxisView.MissedFrames => _missedMinOverride,
        LockAxisView.BitErrors => _bitErrorsMinOverride,
        _ => LeftAxisShowsErrorRate ? _errorRateMinOverride : _lockMinOverride,
    };

    private double? LeftMaxSet => _lockAxisView switch
    {
        LockAxisView.MissedFrames => _missedMaxOverride,
        LockAxisView.BitErrors => _bitErrorsMaxOverride,
        _ => LeftAxisShowsErrorRate ? _errorRateMaxOverride : _lockMaxOverride,
    };

    /// <summary>The left axis's upper end: the override; else 100 for lock percentage and the error rates, or the
    /// largest visible running total (missed frames, or bit errors) with a 5 % margin; never closer to the lower end
    /// than <see cref="MinAxisSpan"/>.</summary>
    public double LeftMax
    {
        get
        {
            double max = LeftMaxSet ?? (_lockAxisView switch
            {
                LockAxisView.MissedFrames => TotalMax(s => s.Metric == MetricType.AccumulatedMissedFrames)
                                             * (1.0 + AxisMarginFactor),
                LockAxisView.BitErrors => TotalMax(s => s.IsBitErrors) * (1.0 + AxisMarginFactor),
                _ => LockAxisMax,
            });
            return Math.Max(max, LeftMin + MinAxisSpan);
        }
    }

    /// <summary>The lower end of lock %'s scale on the right: the limit set for lock %, wherever it was drawn then,
    /// else 0.</summary>
    public double LockMin => _lockMinOverride ?? LockAxisMin;

    /// <summary>The upper end of lock %'s scale on the right: the limit set for lock %, else 100.</summary>
    public double LockMax => Math.Max(_lockMaxOverride ?? LockAxisMax, LockMin + MinAxisSpan);

    /// <summary>The right (SNR) axis's lower end: the override, else the visible SNR data's minimum rounded down to
    /// 5 dB, not below 0.</summary>
    public double RightMin => _rightMinOverride ?? _snrMin;

    /// <summary>The right axis's upper end: the override, else the visible data's maximum rounded up to 5 dB; never
    /// closer to the lower end than <see cref="MinAxisSpan"/>.</summary>
    public double RightMax => Math.Max(_rightMaxOverride ?? _snrMax, RightMin + MinAxisSpan);

    public bool HasRangeOverride => _lockMinOverride.HasValue || _lockMaxOverride.HasValue ||
                                    _rightMinOverride.HasValue || _rightMaxOverride.HasValue ||
                                    _errorRateMinOverride.HasValue || _errorRateMaxOverride.HasValue ||
                                    _missedMinOverride.HasValue || _missedMaxOverride.HasValue ||
                                    _bitErrorsMinOverride.HasValue || _bitErrorsMaxOverride.HasValue;

    public void SetLeftMinOverride(double? value)
    {
        switch (_lockAxisView)
        {
            case LockAxisView.MissedFrames: _missedMinOverride = value; break;
            case LockAxisView.BitErrors: _bitErrorsMinOverride = value; break;
            default:
                if (LeftAxisShowsErrorRate) _errorRateMinOverride = value;
                else _lockMinOverride = value;
                break;
        }
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetLeftMaxOverride(double? value)
    {
        switch (_lockAxisView)
        {
            case LockAxisView.MissedFrames: _missedMaxOverride = value; break;
            case LockAxisView.BitErrors: _bitErrorsMaxOverride = value; break;
            default:
                if (LeftAxisShowsErrorRate) _errorRateMaxOverride = value;
                else _lockMaxOverride = value;
                break;
        }
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the lower end of lock %'s scale on the right.</summary>
    public void SetLockMinOverride(double? value)
    {
        _lockMinOverride = value;
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the upper end of lock %'s scale on the right.</summary>
    public void SetLockMaxOverride(double? value)
    {
        _lockMaxOverride = value;
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetRightMinOverride(double? value)
    {
        _rightMinOverride = value;
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetRightMaxOverride(double? value)
    {
        _rightMaxOverride = value;
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every limit the user set on an axis, the error rates' own among them.</summary>
    private void ForgetOverrides()
    {
        _lockMinOverride = _lockMaxOverride = _rightMinOverride = _rightMaxOverride = null;
        _errorRateMinOverride = _errorRateMaxOverride = null;
        _missedMinOverride = _missedMaxOverride = _bitErrorsMinOverride = _bitErrorsMaxOverride = null;
    }

    /// <summary>Clears every override: the axes scale to the data again.</summary>
    public void ResetYRange()
    {
        ForgetOverrides();
        ComputeSnrRange();
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The largest visible value of the running totals <paramref name="of"/> names, or 10.</summary>
    private double TotalMax(Func<PlotSeries, bool> of)
    {
        double max = 0.0;
        foreach (PlotSeries s in _series)
            if (of(s) && EffectiveVisible(s)) max = Math.Max(max, s.YMax);
        // A stream with no missed frames (or no bit errors) still needs a scale.
        return max <= 0.0 ? 10.0 : max;
    }

    private void ComputeSnrRange()
    {
        double min = double.MaxValue, max = double.MinValue;
        bool any = false;
        foreach (PlotSeries s in _series)
        {
            if (!EffectiveVisible(s) || s.Y.Length == 0 || s.IsStreamMetric) continue;
            any = true;
            min = Math.Min(min, s.YMin);
            max = Math.Max(max, s.YMax);
        }
        if (!any)
        {
            _snrMin = 0.0;
            _snrMax = 1.0;
            return;
        }
        const double step = 5.0;
        _snrMin = Math.Max(0.0, Math.Floor(min / step) * step);
        _snrMax = Math.Ceiling(max / step) * step;
        if (_snrMax <= _snrMin) _snrMax = _snrMin + step;
    }
}
