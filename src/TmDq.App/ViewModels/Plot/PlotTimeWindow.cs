using System;
using System.Collections.Generic;

namespace TmDq.App.ViewModels.Plot;

/// <summary>
/// The plot's time axis: the span of the data, the window shown on it, and the zoom history behind
/// <see cref="Back"/> (US4.0, US4.1). The continuous gestures (wheel, drag) move the window without remembering it;
/// the discrete ones (a band, a time window entered or stepped to) remember the window first. Kept for
/// <see cref="PlotViewModel"/>, which owns the series and says when there is data.
/// </summary>
/// <param name="hasData">Whether the plot has series: every gesture is ignored without.</param>
/// <param name="formatTime">An elapsed time as the axis labels it, for a window stepped to by a key.</param>
internal sealed class PlotTimeWindow(Func<bool> hasData, Func<double, string> formatTime)
{
    private readonly List<(double Min, double Max)> _history = new();
    private readonly Func<bool> _hasData = hasData;
    private readonly Func<double, string> _formatTime = formatTime;

    /// <summary>Raised when a gesture moves the window (not by <see cref="ShowSpan"/>, <see cref="Show"/> or
    /// <see cref="Clear"/>, whose caller tells the chart itself).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised with a warning for the log: an end of an entered window outside the data, or the stop before
    /// the start.</summary>
    public event EventHandler<string>? Warning;

    public double XMax { get; private set; }
    public double ViewMin { get; private set; }
    public double ViewMax { get; private set; }

    public bool CanZoomBack => _history.Count > 0;

    /// <summary>Whether the window is narrower than the whole span (by <see cref="FuzzyEqual"/>).</summary>
    public bool IsZoomed => _hasData() && (!FuzzyEqual(ViewMin, 0.0) || !FuzzyEqual(ViewMax, XMax));

    /// <summary>The data now ends at <paramref name="xMax"/>, and the whole of it is shown. The history is
    /// kept.</summary>
    public void ShowSpan(double xMax)
    {
        XMax = xMax;
        ViewMin = 0.0;
        ViewMax = xMax;
    }

    /// <summary>
    /// Data was added and now ends at <paramref name="xMax"/> (US4.1): a window the user zoomed to stays on the times
    /// it showed, so what was being looked at is not taken away; one that showed the whole span grows to the whole of
    /// the new one (<see cref="ShowSpan"/>). <paramref name="moved"/> is how much later every series' elapsed time now
    /// is (a recording or log that starts earlier than everything shown moves elapsed zero earlier): the kept window
    /// moves with it, held inside the data. Called before the span changes, so whether the window was zoomed is read
    /// as it was. No notice: the caller tells the chart.
    /// </summary>
    public void ShowAdded(double xMax, double moved)
    {
        if (!IsZoomed)
        {
            ShowSpan(xMax);
            return;
        }
        XMax = xMax;
        double min = Math.Clamp(ViewMin + moved, 0.0, xMax);
        ViewMin = min;
        ViewMax = Math.Clamp(ViewMax + moved, min, xMax);
    }

    /// <summary>Shows <paramref name="min"/> to <paramref name="max"/> as given, with no history and no
    /// notice.</summary>
    public void Show(double min, double max)
    {
        ViewMin = min;
        ViewMax = max;
    }

    public void ClearHistory() => _history.Clear();

    /// <summary>Elapsed zero moved <paramref name="seconds"/> later (the earliest recording removed): the span, the
    /// window and every window in the history move earlier by as much, so they show the same times as before, none
    /// before 0. No notice: the caller tells the chart.</summary>
    public void Shift(double seconds)
    {
        XMax = Math.Max(0.0, XMax - seconds);
        ViewMin = Math.Max(0.0, ViewMin - seconds);
        ViewMax = Math.Max(ViewMin, ViewMax - seconds);
        for (int i = 0; i < _history.Count; i++)
        {
            double min = Math.Max(0.0, _history[i].Min - seconds);
            _history[i] = (min, Math.Max(min, _history[i].Max - seconds));
        }
    }

    /// <summary>No data: nothing to show and no history.</summary>
    public void Clear()
    {
        _history.Clear();
        XMax = ViewMin = ViewMax = 0.0;
    }

    /// <summary>A continuous gesture (wheel zoom, drag pan) moved the window: kept inside the data, its width kept, and
    /// not remembered in the zoom history.</summary>
    public void SetByUser(double lower, double upper)
    {
        if (!_hasData()) return;
        double width = upper - lower;
        if (lower < 0.0)
        {
            lower = 0.0;
            upper = width;
        }
        if (upper > XMax)
        {
            upper = XMax;
            lower = Math.Max(0.0, XMax - width);
        }
        // A drag against an end, or of the whole span, moves nothing: no notice, so nothing is painted again.
        if (lower == ViewMin && upper == ViewMax) return;
        Set(lower, upper);
    }

    /// <summary>A discrete zoom (a band dragged out, a time window entered): the window is remembered first, so
    /// <see cref="Back"/> returns to it; the oldest of more than <see cref="PlotViewModel.MaxZoomDepth"/> is
    /// forgotten.</summary>
    public void Push(double min, double max)
    {
        _history.Add((ViewMin, ViewMax));
        if (_history.Count > PlotViewModel.MaxZoomDepth) _history.RemoveAt(0);
        Set(min, max);
    }

    public void Back()
    {
        if (_history.Count == 0) return;
        (double min, double max) = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        Set(min, max);
    }

    /// <summary>The whole span again; the zoom history goes with it.</summary>
    public void Reset()
    {
        _history.Clear();
        Set(0.0, XMax);
    }

    /// <summary>A band dragged out between two times: ignored when narrower than
    /// <see cref="PlotViewModel.MinZoomSpanSeconds"/> (a click, not a drag), otherwise kept inside the data and
    /// remembered as a discrete zoom.</summary>
    public void Band(double from, double to)
    {
        if (!_hasData()) return;
        double lower = Math.Min(from, to), upper = Math.Max(from, to);
        if (upper - lower < PlotViewModel.MinZoomSpanSeconds) return;
        double start = Math.Clamp(lower, 0.0, XMax), stop = Math.Clamp(upper, 0.0, XMax);
        Push(start, Math.Max(start, stop));
    }

    /// <summary>Slides the window by <paramref name="fraction"/> of its width (negative is earlier): the arrow keys.
    /// Nothing when the whole span is shown, since there is nowhere to go.</summary>
    public void Pan(double fraction)
    {
        double lower = ViewMin, upper = ViewMax, span = upper - lower;
        if (span <= 0.0) return;
        if (lower <= 0.0 && upper >= XMax) return;
        double shift = span * fraction;
        Apply(lower + shift, upper + shift, _formatTime(lower + shift), _formatTime(upper + shift));
    }

    /// <summary>
    /// The window a zoom by <paramref name="factor"/> (below 1 zooms in) about <paramref name="anchor"/> gives: the
    /// time at the anchor stays where it is, in the window as a fraction of its width. Null when it would be narrower
    /// than a band zoom may be. The one rule of both zooms: the wheel's (the anchor is the time under the pointer) and
    /// the keys' (the window's center).
    /// </summary>
    public (double Lower, double Upper)? ZoomedAbout(double anchor, double factor)
    {
        double lower = anchor - (anchor - ViewMin) * factor;
        double upper = anchor + (ViewMax - anchor) * factor;
        return upper - lower < PlotViewModel.MinZoomSpanSeconds ? null : (lower, upper);
    }

    /// <summary>Scales the window about its center (below 1 zooms in): + and -. Never narrower than a band zoom may
    /// be.</summary>
    public void Zoom(double factor)
    {
        double span = ViewMax - ViewMin;
        if (span <= 0.0) return;
        // Zooming out of the whole span has nowhere to go, as panning it has not.
        if (factor > 1.0 && ViewMin <= 0.0 && ViewMax >= XMax) return;
        if (ZoomedAbout(ViewMin + span / 2.0, factor) is not (double lower, double upper)) return;
        Apply(lower, upper, _formatTime(lower), _formatTime(upper));
    }

    /// <summary>
    /// A time window entered or stepped to: each end clamped into the data, with a warning naming the value as
    /// entered; the stop pulled up to the start if it is before it; then remembered as a discrete zoom.
    /// </summary>
    public void Apply(double rawStart, double rawStop, string enteredStart, string enteredStop)
    {
        if (!_hasData()) return;
        double start = Math.Clamp(rawStart, 0.0, XMax), stop = Math.Clamp(rawStop, 0.0, XMax);
        if (!FuzzyEqual(start, rawStart))
            Warning?.Invoke(this, $"Start \"{enteredStart}\" is outside the file time range - clamped to file bounds.");
        if (!FuzzyEqual(stop, rawStop))
            Warning?.Invoke(this, $"Stop \"{enteredStop}\" is outside the file time range - clamped to file bounds.");
        if (start > stop)
        {
            Warning?.Invoke(this, "Stop time is before Start - clamped to start time.");
            stop = start;
        }
        Push(start, stop);
    }

    private void Set(double min, double max)
    {
        ViewMin = min;
        ViewMax = max;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Equal to about twelve significant digits of the smaller magnitude (so 0 equals only 0).</summary>
    private static bool FuzzyEqual(double a, double b) =>
        Math.Abs(a - b) * 1000000000000.0 <= Math.Min(Math.Abs(a), Math.Abs(b));
}
