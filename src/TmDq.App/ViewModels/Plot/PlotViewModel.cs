using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

/// <summary>Which of the streams' own metrics the plot shows: lock percentage and the error rates (BEP, US11.0, and the
/// measured bit error rate), accumulated missed frames (US3.1) or accumulated bit errors (US11.0).</summary>
public enum LockAxisView
{
    LockPercent,
    MissedFrames,
    BitErrors,
}

/// <summary>The scale a series is drawn on: the left axis, or one of the two on the right.</summary>
public enum PlotAxis
{
    Left,
    /// <summary>Frame Sync Lock on the right, beside the plot: while an error rate has the left axis.</summary>
    RightLock,
    /// <summary>Receiver SNR.</summary>
    RightSnr,
}

/// <summary>
/// The plot's state, held in C# (plan decision D3): the series, built by the core from each processed stream on one
/// shared time axis; the Y axes' ranges and overrides; which metric the left axis shows; the recordings and the Plot
/// File selector; the readout's pin; and what the legend, the chips, the menu, the keys and Customize View act on
/// (plan step 4.4). The chart (<c>PlotChart</c>) draws it and reports the user's gestures back; <c>PlotView</c> holds
/// the controls around it. Used on the UI thread.
/// <para>Four jobs are done by their own types, and reached through this one: the time window and its zoom history
/// (<see cref="PlotTimeWindow"/>), the readout's text (<see cref="PlotReadout"/>), CSV export and import
/// (<see cref="PlotCsv"/>), and the colors (<see cref="PlotColors.Assign"/>).</para>
/// <para>The class is in one file a subject: this one (the series, the recordings, the window, the readout and the
/// legend's rows) and, beside it, <c>PlotViewModel.Appearance</c>, <c>.Axes</c>, <c>.Clock</c>, <c>.Csv</c>,
/// <c>.Names</c> and <c>.Views</c>.</para>
/// </summary>
public sealed partial class PlotViewModel : ObservableObject, IDisposable
{
    public const string DefaultTitle = "Frame Sync/SNR Plot";
    public const string XAxisLabel = "Time (DDD:HH:MM:SS)";
    public const string LockAxisLabel = "Frame Sync Lock (%)";
    public const string MissedFramesAxisLabel = "Accumulated Missed Frames";
    public const string BepAxisLabel = "BEP", BitErrorRateAxisLabel = "Bit Error Rate",
                        BothErrorRatesAxisLabel = "BEP / Bit Error Rate";
    public const string EstimatedBitErrorsAxisLabel = "Accumulated Estimated Bit Errors",
                        BitErrorsAxisLabel = "Accumulated Bit Errors";
    public const string FrameSyncLegendTitle = "Frame Sync Series", DqeLegendTitle = "DQM/DQE Series",
                        BitErrorRateLegendTitle = "Bit Error Rate Series", BitErrorsLegendTitle = "Bit Error Series",
                        SnrLegendTitle = "SNR Series", FrameSyncAndSnrLegendTitle = "Frame Sync / SNR Series";
    /// <summary>The step the error-rate axis is ticked at: every 25 % of it is a whole power of ten of the likelihood
    /// ratio (0.5, 1e-3, 1e-6, 1e-9, 1e-12). Lock % on the right is ticked at it too, so that both read on one
    /// grid.</summary>
    public const double ErrorRateTickStep = 25.0;
    public const string SnrAxisLabel = "Receiver SNR (dB)";
    public const double LockAxisMin = 0.0, LockAxisMax = 100.0;
    public const double AxisMarginFactor = 0.05, MinAxisSpan = 1.0;
    public const int MaxZoomDepth = 32;
    public const double MinZoomSpanSeconds = 1e-6;
    public const double KeyPanFraction = 0.10, KeyZoomFactor = 0.80, WheelZoomFactor = 0.85;
    public const double MissedFramesOverrideMax = 10000000.0, SnrOverrideLimit = 999.0;
    /// <summary>The largest left maximum the bit errors view takes: a pass of gigabytes counts
    /// millions.</summary>
    public const double BitErrorsOverrideMax = 1e15;

    /// <summary>What the log says, after the file that does not overlap the plot, of what happens to it (a recording's
    /// warning and an import's both end with it).</summary>
    public const string GapNotice = "They will share one time axis with a large gap between them.";
    // A channel's letters: a receiver's L, R and C, an antenna's H, V and C (the third is
    // PlotColors.CombinedChannelIndex in both).
    private static readonly string[] ChannelPrefixes = { "L", "R", "C" };
    private static readonly string[] PolarizationPrefixes = { "H", "V", "C" };

    private readonly List<PlotSeries> _series = new();
    // The color each stream order's streams of a kind were given (PlotColors.Assign): kept until the plot starts again,
    // so a stream added later takes the next color and never recolors the series already shown.
    private readonly Dictionary<(int Order, StreamMode Kind), int> _lockColors = new();
    private readonly PlotTimeWindow _window;
    // Made with the first stream: the core is loaded only once a recording has been opened.
    private TimeBase? _timeBase;

    /// <summary>The plot's clock was set by an imported CSV, which states a day and a time of day but no absolute
    /// time: the time base's absolute seconds are not those of the clock. The next recording added resolves it
    /// (<see cref="AddStream"/>).</summary>
    private bool _clockOnly;
    private int _nextId;
    private double _snrMin, _snrMax = 1.0;
    // The limits the user set. Each quantity the left axis can show keeps its own, so a minimum of 98 % is never read
    // as 98 missed frames: lock %'s (which go with it to the right when an error rate takes the left axis), an error
    // rate's, missed frames' and bit errors'.
    private double? _lockMinOverride, _lockMaxOverride, _rightMinOverride, _rightMaxOverride;
    private double? _errorRateMinOverride, _errorRateMaxOverride;
    private double? _missedMinOverride, _missedMaxOverride;
    private double? _bitErrorsMinOverride, _bitErrorsMaxOverride;
    private LockAxisView _lockAxisView = LockAxisView.LockPercent;
    private int? _readoutSeriesId;

    /// <summary>Raised when the series, their samples or their visibility change (the chart redraws them).</summary>
    public event EventHandler? SeriesChanged;

    /// <summary>Raised when the visible window or an axis range changes.</summary>
    public event EventHandler? RangesChanged;

    /// <summary>Raised when a source's recording does not overlap what is already loaded (informational: they share one
    /// time axis with a gap between them).</summary>
    public event EventHandler<int>? NonOverlappingSource;

    /// <summary>Raised with the id of a recording whose series <see cref="RemoveSource"/> has taken out of the plot,
    /// once it is out, so that what keeps a record of the recordings (the main window's, for Save Template) does not
    /// keep this one.</summary>
    public event EventHandler<int>? SourceRemoved;

    /// <summary>Raised with a warning for the log: a time window entered outside the recording, and clamped.</summary>
    public event EventHandler<string>? Warning;

    public PlotViewModel()
    {
        Sources = new PlotSources(_series);
        _window = new PlotTimeWindow(() => HasData, FormatTime);
        _window.Changed += (_, _) =>
        {
            RangesChanged?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(CanZoomBack));
        };
        _window.Warning += (_, warning) => Warning?.Invoke(this, warning);
    }

    public IReadOnlyList<PlotSeries> Series => _series;

    public bool HasData => _series.Count > 0;

    /// <summary>Whether Export Data has anything to write: a plot of an antenna's log alone has not (US10.0).</summary>
    public bool HasExportableData => _series.Any(PlotCsv.IsExported);

    public string Title
    {
        get;
        set => SetProperty(ref field, value);
    } = DefaultTitle;

    public LockAxisView LockAxisView => _lockAxisView;

    // ---- the series ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Adds a finished stream's series (the core's <c>buildStreamSeries</c>), as v2.x added them: a
    /// stream processed again replaces its earlier series; the shared time base moves earlier for a source that starts
    /// earlier (every existing series shifting right with it); the series keep job order; the whole span is shown,
    /// unless the user had zoomed in, when the window stays on the times it showed
    /// (<see cref="PlotTimeWindow.ShowAdded"/>).
    /// </summary>
    public void AddStream(StreamResult result)
    {
        ReadOnlySpan<double> times = result.TimesSec;
        if (times.Length == 0) return;
        _timeBase ??= new TimeBase();

        // The stream's series are made with its PCM channel id as their stream order (the core's buildStreamSeries).
        StreamKey key = result.Key;
        var replaced = new PlotStream(new StreamId(key.SourceId, key.Channel), key.Label);
        _series.RemoveAll(s => s.Stream == replaced);

        bool hadSeries = _series.Count > 0;
        // An import set the clock and left the absolute base unset: placed by it, a recording would land at its epoch
        // seconds, a lifetime after the import. Give the base the clock's moment, in the year this recording says (an
        // import has no year).
        if (!hadSeries) _clockOnly = false;
        else if (_clockOnly) AbsoluteFromClock(times[0]);
        int sourceId = result.SourceId;
        if (hadSeries && !_series.Any(s => s.SourceId == sourceId) &&
            !_timeBase.Overlaps(times[0], times[^1], _window.XMax))
        {
            NonOverlappingSource?.Invoke(this, sourceId);
        }

        double shift = _timeBase.Adopt(times[0], hadSeries);
        if (shift > 0.0) MoveZeroEarlier(shift);

        List<PlotSeries> added;
        using (SeriesSet set = result.BuildSeries(_timeBase.Info.BaseAbsSeconds))
        {
            double[] elapsed = set.ElapsedSeconds.ToArray();
            bool sorted = ChartGeometry.IsSortedX(elapsed);
            added = new List<PlotSeries>(set.Count);
            for (int i = 0; i < set.Count; i++)
            {
                SeriesSpec spec = set.Specs[i];
                PlotSeries series = PlotSeries.Create(_nextId++, spec.Name, spec.StreamLabel, spec.Metric,
                                                      spec.ReceiverIndex, spec.ChannelIndex, spec.StreamOrder,
                                                      spec.StreamSequence, spec.SourceId, phasedArray: false, elapsed,
                                                      set.Values(i).ToArray(), spec.YMin, spec.YMax, sorted,
                                                      ShownInView(spec.Metric, _lockAxisView));
                added.Add(series);
                _series.Add(series);
            }
            ShowOnlyTheCombinedChannels(added);
        }

        // A stable sort by job, so streams keep the order they were configured in whichever finished first.
        List<PlotSeries> ordered = _series.OrderBy(s => s.StreamSequence).ToList();
        _series.Clear();
        _series.AddRange(ordered);

        _window.ShowAdded(SpanOf(_series), Math.Max(0.0, shift));

        // Only the stream just added is colored: the others keep the colors they have, which the user, Customize View
        // or a template may have given them (a batch's earlier files, a recording added beside another).
        PlotColors.Assign(added, _lockColors);
        CommitAppearance();
        OnPropertyChanged(nameof(HasData));
    }

    /// <summary>Shows <paramref name="series"/> in place of whatever was shown: series made other than by a run (the
    /// tests build their plots this way; an imported CSV goes through <see cref="LoadCsv"/>). They are colored as a
    /// run's would be, and the whole span is shown.</summary>
    public void SetSeries(IEnumerable<PlotSeries> series)
    {
        _series.Clear();
        _series.AddRange(series.OrderBy(s => s.StreamSequence));
        _nextId = _series.Count == 0 ? 0 : _series.Max(s => s.Id) + 1;
        _window.ShowSpan(SpanOf(_series));
        _window.ClearHistory();
        RecolorAll();
        OnPropertyChanged(nameof(HasData));
    }

    /// <summary>Removes everything, as a new recording does: the series, the time base, the zoom history, the title,
    /// the view mode and the overrides.</summary>
    public void Clear()
    {
        _series.Clear();
        _lockColors.Clear();
        _window.Clear();
        _timeBase?.Reset();
        _clockOnly = false;
        _snrMin = 0.0;
        _snrMax = 1.0;
        _lockAxisView = LockAxisView.LockPercent;
        ForgetOverrides();
        _readoutSeriesId = null;
        Title = DefaultTitle;
        Sources.Reset();
        SeriesChanged?.Invoke(this, EventArgs.Empty);
        RangesChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(LeftAxisLabel));
    }

    /// <summary>Whether a series is drawn: shown, and of the recording the Plot File selector shows (US1.1), or of any
    /// when it shows them all.</summary>
    public bool EffectiveVisible(PlotSeries s) => s.Visible && Sources.IsShown(s);

    // ---- the recordings, and the Plot File selector (plan step 4.7) ------------------------------------------------

    /// <summary>The recordings the plot holds: their names, the one shown alone, their list and the id a new one
    /// takes. The members below that name a recording are this, kept on the plot for the menus and the main
    /// window.</summary>
    public PlotSources Sources { get; }

    /// <summary>The recording the plot shows, or -1 for every one overlaid.</summary>
    public int VisibleSource => Sources.Shown;

    /// <summary>Each recording the series come from, once, in the order first met, with its label: its file's name as
    /// given (<see cref="SetSourceLabel"/>), else "Source N".</summary>
    public IReadOnlyList<(int Id, string Label)> SourceList() => Sources.List();

    /// <summary>The id a recording added now would take: one past the greatest the plot holds, or 0 for an empty plot.
    /// A run is numbered with it, so that it never shares an id with data already shown (an imported
    /// CSV).</summary>
    public int NextSourceId => Sources.NextId;

    /// <summary>Names a recording in the Plot File selector.</summary>
    public void SetSourceLabel(int sourceId, string label) => Sources.Name(sourceId, label);

    /// <summary>
    /// Shows <paramref name="sourceId"/>'s series only, or every recording's for -1 (Plot File):
    /// the window is the span of what is shown, so browsing one file fills the plot, and the axes are ranged to it.
    /// It narrows what is drawn, never what a CSV holds.
    /// </summary>
    public void SetVisibleSource(int sourceId)
    {
        Sources.Show(sourceId);
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (PlotSeries s in _series)
        {
            if (!EffectiveVisible(s) || s.X.Length == 0) continue;
            (double first, double last) = Extent(s);
            lo = Math.Min(lo, first);
            hi = Math.Max(hi, last);
        }
        if (lo <= hi) _window.Show(lo, hi);
        ComputeSnrRange();
        OnPropertyChanged(nameof(VisibleSource));
        SeriesChanged?.Invoke(this, EventArgs.Empty);
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Removes every series of <paramref name="sourceId"/> (a recording, a batch file or an imported CSV) from the
    /// plot, and with them its name in Plot File, so what is kept is the other recordings' and nothing of this one:
    /// the plot, Customize View, the readout and the next CSV export no longer have it, and its memory is free.
    /// Process the recording again to bring it back. Removing the only recording leaves the plot as a new one starts
    /// (<see cref="Clear"/>). What is drawn is fitted again only when it changed: with the recording shown gone, or
    /// with every recording overlaid (the window then spans the ones that are left); with another one shown, the view
    /// is left where it is.
    /// </summary>
    /// <returns>False, with nothing changed, when no series comes from <paramref name="sourceId"/>.</returns>
    public bool RemoveSource(int sourceId) => RemoveSources(new[] { sourceId });

    /// <summary>
    /// <see cref="RemoveSource"/> for several recordings at once (Clear Plot): the window, the axes
    /// and the chart are worked out and redrawn once for all of them, not once for each.
    /// <see cref="SourceRemoved"/> is raised for each one removed, in the order given.
    /// </summary>
    /// <returns>False, with nothing changed, when no series comes from any of <paramref name="sourceIds"/>.</returns>
    public bool RemoveSources(IEnumerable<int> sourceIds)
    {
        List<int> removing = sourceIds.Distinct().Where(id => _series.Any(s => s.SourceId == id)).ToList();
        if (removing.Count == 0) return false;
        var gone = new HashSet<int>(removing);
        HashSet<string> removedNames = Sources.NamesOf(removing);
        if (_series.All(s => gone.Contains(s.SourceId)))
        {
            Clear();
        }
        else
        {
            _series.RemoveAll(s => gone.Contains(s.SourceId));
            AdvanceTimeBase();
            bool drawnChanged = Sources.Forget(gone);
            if (_readoutSeriesId is int pin && _series.All(s => s.Id != pin)) _readoutSeriesId = null;
            Title = Sources.TitleAfterRemoving(Title, removedNames);
            if (drawnChanged)
            {
                SetVisibleSource(Sources.Shown);   // the window and the axes follow what is left; it tells the view
            }
            else
            {
                SeriesChanged?.Invoke(this, EventArgs.Empty);
                // the same window, but at other elapsed times if zero moved
                RangesChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        foreach (int id in removing) SourceRemoved?.Invoke(this, id);
        return true;
    }

    /// <summary>
    /// What shows when Receiver SNR series arrive: of each stream's channels (a receiver's L, R and C, an antenna's H,
    /// V and C) only the combined one, which keeps a plot of many receivers readable; Customize View shows the others.
    /// A group with no combined channel (a receiver set up with fewer than three) keeps all of its series, so nothing
    /// arrives hidden entirely.
    /// </summary>
    public static void ShowOnlyTheCombinedChannels(IEnumerable<PlotSeries> series)
    {
        foreach (IGrouping<(int Source, int Stream, int Receiver), PlotSeries> group in
                 series.Where(s => s.Metric == MetricType.Snr).GroupBy(s => s.ReceiverId))
        {
            if (!group.Any(s => s.ChannelIndex == PlotColors.CombinedChannelIndex)) continue;
            foreach (PlotSeries s in group) s.Visible = s.ChannelIndex == PlotColors.CombinedChannelIndex;
        }
    }

    /// <summary>Where the data ends: the latest last sample of any series, or 0.</summary>
    private static double SpanOf(IEnumerable<PlotSeries> series)
    {
        double xMax = 0.0;
        foreach (PlotSeries s in series)
            if (s.X.Length > 0) xMax = Math.Max(xMax, Extent(s).Last);
        return xMax;
    }

    /// <summary>A series' earliest and latest time: its ends when its times are in order, else found by a pass (an
    /// imported CSV's rows need not be).</summary>
    private static (double First, double Last) Extent(PlotSeries s)
    {
        if (s.SortedX) return (s.X[0], s.X[^1]);
        double first = double.MaxValue, last = double.MinValue;
        foreach (double x in s.X)
        {
            if (x < first) first = x;
            if (x > last) last = x;
        }
        return (first, last);
    }

    public double XMax => _window.XMax;
    public double XViewMin => _window.ViewMin;
    public double XViewMax => _window.ViewMax;

    // ---- the time window ----------------------------------------------------------------------------------------

    public bool CanZoomBack => _window.CanZoomBack;

    /// <summary>A continuous gesture (wheel zoom, drag pan) moved the window: kept inside the data, its width kept, and
    /// not remembered in the zoom history.</summary>
    public void SetXViewByUser(double lower, double upper) => _window.SetByUser(lower, upper);

    /// <summary>The window a zoom by <paramref name="factor"/> (below 1 zooms in) about
    /// <paramref name="anchorSeconds"/> gives, the time at the anchor staying put; null when it would be narrower than
    /// <see cref="MinZoomSpanSeconds"/>. The wheel's rule (<see cref="WheelZoomFactor"/> a notch, the pointer's time
    /// the anchor): what the view then does with it is its own, a continuous gesture
    /// (<see cref="SetXViewByUser"/>).</summary>
    public (double Lower, double Upper)? WindowZoomedAbout(double anchorSeconds, double factor) =>
        _window.ZoomedAbout(anchorSeconds, factor);

    public void ZoomBack() => _window.Back();

    /// <summary>The whole recording again; the zoom history goes with it.</summary>
    public void ResetXRange() => _window.Reset();

    /// <summary>A band dragged out between two times: ignored when narrower than <see cref="MinZoomSpanSeconds"/> (a
    /// click, not a drag), otherwise kept inside the data and remembered as a discrete zoom.</summary>
    public void ApplyBandZoom(double from, double to) => _window.Band(from, to);

    // ---- the readout --------------------------------------------------------------------------------------------

    /// <summary>The series the readout is pinned to, or null for whichever is nearest the cursor.</summary>
    public int? ReadoutSeriesId
    {
        get => _readoutSeriesId;
        set => SetProperty(ref _readoutSeriesId, value);
    }

    /// <summary>
    /// What the readout says with the cursor at time <paramref name="x"/> (pixel column
    /// <paramref name="cursorPixel"/>): the nearest sample of any series shown, if it lies within 10 px of the
    /// cursor; or, when the readout is pinned, that series' nearest sample wherever it is. Null when there is nothing
    /// to say.
    /// </summary>
    public string? Readout(double x, double cursorPixel, Func<double, double> xToPixel) =>
        HasData
            ? PlotReadout.Describe(_series, EffectiveVisible, _readoutSeriesId, x, cursorPixel, xToPixel, FormatTime)
            : null;

    /// <summary>Drops a pin whose series is gone (processed again, which gives new ids) or hidden, so the Readout menu
    /// never opens with nothing chosen. The readout itself already falls back to the nearest series then.</summary>
    public void DropStaleReadoutPin()
    {
        if (_readoutSeriesId is not int id) return;
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is null || !EffectiveVisible(s)) ReadoutSeriesId = null;
    }

    /// <summary>Whether the legend is wanted. It is still drawn only when it has a row; a hidden legend stays out of
    /// exported images too. Remembered between sessions by the main window's view model, in the preferences.</summary>
    public bool LegendVisible
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    /// <summary>Whether the window is narrower than the whole recording.</summary>
    public bool IsZoomed => _window.IsZoomed;

    /// <summary>Whether the view differs from the default (zoomed, or an axis limit set): the Reset View chip's
    /// rule.</summary>
    public bool CanResetView => HasData && (IsZoomed || HasRangeOverride);

    /// <summary>The whole span and automatic scaling again: the Reset View chip, the menu's Reset View and R.</summary>
    public void ResetView()
    {
        ResetXRange();
        ResetYRange();
    }

    /// <summary>Slides the window by <paramref name="fraction"/> of its width (negative is earlier): the arrow keys.
    /// Nothing when the whole recording is shown, since there is nowhere to go.</summary>
    public void PanWindow(double fraction) => _window.Pan(fraction);

    /// <summary>Scales the window about its center (below 1 zooms in): + and -. Never narrower than a band zoom may
    /// be.</summary>
    public void ZoomWindow(double factor) => _window.Zoom(factor);

    /// <summary>
    /// A time window entered or stepped to: each end clamped into the recording, with a warning naming the value as
    /// entered; the stop pulled up to the start if it is before it; then remembered as a discrete zoom.
    /// </summary>
    public void ApplyTimeWindow(double rawStart, double rawStop, string enteredStart, string enteredStop) =>
        _window.Apply(rawStart, rawStop, enteredStart, enteredStop);

    /// <summary>The rows the legends list: each series shown, of the view's metrics, in plot order. One drawn on the
    /// right is marked <see cref="LegendEntry.OnRight"/>: each legend lists the series of its side's axes.</summary>
    public IReadOnlyList<LegendEntry> LegendEntries()
    {
        var entries = new List<LegendEntry>();
        bool errorRateOnLeft = LeftAxisShowsErrorRate;
        foreach (PlotSeries s in _series)
        {
            if (!EffectiveVisible(s)) continue;
            if (!ShownInView(s.Metric, _lockAxisView)) continue;
            entries.Add(new LegendEntry(s.Id, LegendLabel(s), s.Name, s.Color, s.Dotted, s.Strong,
                                        AxisWith(s, errorRateOnLeft) != PlotAxis.Left));
        }
        return entries;
    }

    public PlotSeries? SeriesById(int id) => _series.Find(x => x.Id == id);

    public void Dispose() => _timeBase?.Dispose();
}

/// <summary>What became of a request to read a CSV for the plot.</summary>
public enum CsvLoad
{
    /// <summary>Read and shown.</summary>
    Loaded,
    /// <summary>Not an exported CSV (or unreadable): nothing changed.</summary>
    Failed,
    /// <summary>The header is one of the two layouts' and no data row can be read: nothing changed.</summary>
    NoReadableRow,
    /// <summary>Ignored, because another was being read.</summary>
    Dropped,
}

/// <summary>One legend row: the series it stands for, its label, its full name (the row's tooltip), its color, and
/// whether it is read on the right.</summary>
public sealed record LegendEntry(int Id, string Label, string FullName, Color Color, bool Dotted = false,
                                 bool Strong = false, bool OnRight = false);
