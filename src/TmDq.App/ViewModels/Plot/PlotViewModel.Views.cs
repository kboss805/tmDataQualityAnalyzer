using System;
using System.Collections.Generic;
using System.Linq;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

// The left axis's views (lock % and the error rates, missed frames, bit errors): which series belong to one,
// which there are, and switching between them.
public sealed partial class PlotViewModel
{
    /// <summary>Whether a series of <paramref name="metric"/> belongs to <paramref name="view"/>: the streams' own
    /// metrics are shown by the view (when a series arrives, in the legend, in Customize View and when the view is
    /// switched), and a Receiver SNR series belongs to every view.</summary>
    internal static bool ShownInView(MetricType metric, LockAxisView view) => metric switch
    {
        MetricType.FrameSyncLock or MetricType.Bep or MetricType.BitErrorRate => view == LockAxisView.LockPercent,
        MetricType.AccumulatedMissedFrames => view == LockAxisView.MissedFrames,
        MetricType.AccumulatedBitErrors or MetricType.CountedBitErrors => view == LockAxisView.BitErrors,
        _ => true,
    };

    /// <summary>Switches the view (lock % and the error rates, missed frames, bit errors). The streams shown carry
    /// over: a stream whose metric was hidden stays hidden in the other. Each view keeps the left limits the user set
    /// for it.</summary>
    public void SetLockAxisView(LockAxisView view)
    {
        if (_lockAxisView == view) return;
        LockAxisView old = _lockAxisView;
        _lockAxisView = view;
        // By stream: two recordings' CH 1 are two streams, each shown or hidden on its own.
        var selected = new Dictionary<PlotStream, bool>();
        foreach (PlotSeries s in _series)
            if (s.IsStreamMetric && ShownInView(s.Metric, old)) selected[s.Stream] = s.Visible;
        foreach (PlotSeries s in _series)
            if (s.IsStreamMetric)
                s.Visible = ShownInView(s.Metric, view) && selected.GetValueOrDefault(s.Stream, true);
        SeriesChanged?.Invoke(this, EventArgs.Empty);
        RangesChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(LockAxisView));
        OnPropertyChanged(nameof(LeftAxisLabel));
        OnPropertyChanged(nameof(LeftAxisShowsErrorRate));
    }

    // ---- around the chart (plan step 4.4) -----------------------------------------------------------------------

    public bool HasLockSeries => _series.Any(s => s.Metric == MetricType.FrameSyncLock);

    public bool HasMissedFramesSeries => _series.Any(s => s.Metric == MetricType.AccumulatedMissedFrames);

    public bool HasBepSeries => _series.Any(s => s.Metric == MetricType.Bep);

    public bool HasBitErrorRateSeries => _series.Any(s => s.Metric == MetricType.BitErrorRate);

    public bool HasErrorRateSeries => _series.Any(s => s.IsErrorRate);

    /// <summary>Whether a running total of bit errors is plotted, estimated (DQM/DQE) or counted (Bit Error
    /// Rate).</summary>
    public bool HasBitErrorsSeries => _series.Any(s => s.IsBitErrors);

    public bool HasCountedBitErrorsSeries => _series.Any(s => s.Metric == MetricType.CountedBitErrors);

    /// <summary>The views that have a series, in the order V steps through them: lock % and the error rates, missed
    /// frames, bit errors (estimated and counted on one scale, to be compared). Two when one kind of stream is plotted,
    /// three when Frame Sync and another are (the user's decision of 2026-12-20: missed frames and bit errors are each
    /// on their own scale).</summary>
    public IReadOnlyList<LockAxisView> AvailableViews
    {
        get
        {
            var views = new List<LockAxisView>(3);
            if (HasLockSeries || HasErrorRateSeries) views.Add(LockAxisView.LockPercent);
            if (HasMissedFramesSeries) views.Add(LockAxisView.MissedFrames);
            if (HasBitErrorsSeries) views.Add(LockAxisView.BitErrors);
            return views;
        }
    }

    /// <summary>Whether there is another left-axis view to switch to: the View Mode menu, its chip and V need at
    /// least two.</summary>
    public bool CanSwitchViewMode => HasData && AvailableViews.Count >= 2;

    /// <summary>The view V switches to: the next of <see cref="AvailableViews"/> after this one, round to the first
    /// (the chip is named for it); this one when there is no other.</summary>
    public LockAxisView NextView
    {
        get
        {
            IReadOnlyList<LockAxisView> views = AvailableViews;
            if (views.Count == 0) return _lockAxisView;
            int at = -1;
            for (int i = 0; i < views.Count; i++)
                if (views[i] == _lockAxisView) at = i;
            return views[(at + 1) % views.Count];
        }
    }

    /// <summary>What a batch's image of the left axis's <paramref name="view"/> is named with, after its file's name:
    /// Frame Sync's two keep the names they always had ("_framesync_lock", "_missed_frames"); the first view with an
    /// error rate is named for the kinds plotted ("_bep", "_ber", "_lock_bep", "_lock_bep_ber"), and the bit errors'
    /// view "_bit_errors".</summary>
    public string ImageSuffix(LockAxisView view) => view switch
    {
        LockAxisView.MissedFrames => "_missed_frames",
        LockAxisView.BitErrors => "_bit_errors",
        _ when !HasErrorRateSeries => "_framesync_lock",
        _ => (HasLockSeries ? "_lock" : "") + (HasBepSeries ? "_bep" : "") + (HasBitErrorRateSeries ? "_ber" : ""),
    };

    /// <summary>Switches the left axis to the next view (<see cref="NextView"/>); nothing unless there are
    /// two.</summary>
    public void ToggleViewMode()
    {
        if (!CanSwitchViewMode) return;
        SetLockAxisView(NextView);
    }
}
