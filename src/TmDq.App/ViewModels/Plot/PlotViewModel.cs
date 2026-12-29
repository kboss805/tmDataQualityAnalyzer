using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TmDq.App.Models.Export;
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
/// </summary>
public sealed class PlotViewModel : ObservableObject, IDisposable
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

    // ---- the series ---------------------------------------------------------------------------------------------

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

    // ---- CSV, export and import (plan step 4.5) ---------------------------------------------------------------------

    /// <summary>
    /// Writes every series, shown or not, as the core's CSV (US6.1): the writer owns the format, and
    /// the plot hands it each series' identity and samples with the recording's clock. A <paramref name="sourceId"/> of
    /// 0 or more keeps that source's series only (per-file batch export, 4.7). False, with no file written, when there
    /// is nothing to write; false when the file cannot be written.
    /// </summary>
    public bool ExportCsv(string path, int sourceId = -1)
    {
        (List<CsvColumn> columns, TimeBaseInfo clock) = CsvSnapshot(sourceId);
        // No columns at all is the writer's to refuse, and it writes no file.
        return PlotCsv.Write(path, columns, clock).Ok;
    }

    /// <summary>
    /// <see cref="ExportCsv"/> with the file written off the UI thread (the export's matched partner of
    /// <see cref="LoadCsvAsync"/>): what is written is taken on the calling thread, before the first await, so a
    /// plot cleared or replaced meanwhile does not change the file. The snapshot shares the series' arrays: their
    /// values are never written once a series exists, and their times are moved in place only by a run or an import (a
    /// recording that starts earlier, <see cref="AddStream"/> and <see cref="ShowCsv"/>), which the main window, busy
    /// while it writes an export, does not start meanwhile; Remove Files, which the plot's menu offers during an
    /// export, gives the series it moves new arrays (<see cref="AdvanceTimeBase"/>) and leaves these as they were.
    /// A file that was not written comes with the reason.
    /// </summary>
    public Task<WriteResult> ExportCsvAsync(string path, int sourceId = -1)
    {
        (List<CsvColumn> columns, TimeBaseInfo clock) = CsvSnapshot(sourceId);
        return Task.Run(() => PlotCsv.Write(path, columns, clock));
    }

    private (List<CsvColumn> Columns, TimeBaseInfo Clock) CsvSnapshot(int sourceId) =>
        (PlotCsv.Columns(_series, sourceId), Clock);

    /// <summary>Whether a CSV is being read for the plot (the "Loading..." overlay).</summary>
    public bool IsLoading
    {
        get;
        private set => SetProperty(ref field, value);
    }

    /// <summary>Reads a CSV, an exported one or an antenna's log (told apart by the file,
    /// <see cref="PlotCsv.Parse"/>), and, with <paramref name="add"/> (and always for an antenna's log, US10.0), adds
    /// it to what is shown as a recording of its own; without, it is the plot's only recording (US6.3). The main
    /// window passes <c>add</c> whenever the plot holds something, so what a user imports always stacks, and the
    /// replacing form is what an empty plot does and what a caller gets by not asking.
    /// False, with nothing changed, for a file that is neither kind.</summary>
    public bool LoadCsv(string path, string? sourceLabel = null, bool add = false)
    {
        if (PlotCsv.Parse(path) is not { } parsed) return false;
        ShowCsv(parsed.Data, parsed.Kind, sourceLabel, add, System.IO.Path.GetFileName(path));
        return true;
    }

    /// <summary>
    /// <see cref="LoadCsv"/> with the file read off the UI thread and <see cref="IsLoading"/> set meanwhile. A
    /// request while one is being read is dropped, as v2.x dropped it.
    /// </summary>
    public async Task<CsvLoad> LoadCsvAsync(string path, string? sourceLabel = null, bool add = false)
    {
        if (IsLoading) return CsvLoad.Dropped;
        IsLoading = true;
        try
        {
            if (await Task.Run(() => PlotCsv.Parse(path)) is not { } parsed) return CsvLoad.Failed;
            ShowCsv(parsed.Data, parsed.Kind, sourceLabel, add, System.IO.Path.GetFileName(path));
            return CsvLoad.Loaded;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Shows a parsed CSV as a run's series would be shown (<see cref="PlotCsv.Series"/>), with the clock from the
    /// file; then a warning for any rows skipped, since a partly loaded file must not pass for a whole one.
    /// <paramref name="fileName"/> is what a warning about the file calls it.
    /// </summary>
    private void ShowCsv(CsvData data, CsvKind kind, string? sourceLabel, bool add, string fileName)
    {
        // An antenna's log is always added to what the plot shows, to be compared with it (US10.0); any other CSV is
        // when the caller asks (the main window does, whenever the plot holds something); without, the file is the
        // plot's only recording.
        bool added = (add || kind == CsvKind.PhasedArrayAntenna) && _series.Count > 0;
        _timeBase ??= new TimeBase();
        int? sourceId = null;
        Dictionary<int, int>? sourceMap = null;
        double startAt = 0.0;   // where the file's first sample sits on the elapsed axis, when it is added
        double moved = 0.0;     // how much later what was shown now sits, when the file starts before it
        if (added)
        {
            // By the clock, as the axis labels it (day of year and time of day): the log's first sample comes this many
            // seconds after elapsed zero, which is before it when the log starts earlier than everything shown.
            TimeBaseInfo clock = _timeBase.Info;
            double start = (data.BaseDay - clock.BaseDay) * 86400.0 + (data.BaseTimeOffset - clock.BaseTimeOffset);
            double end = SpanOf(_series);
            if (start > end || start + data.XMax < 0.0)
            {
                // The file named, as a recording that does not overlap is (MainWindowViewModel: NonOverlappingSource).
                Warning?.Invoke(this, "The log's recording time ('" + fileName +
                                      "') does not overlap the data already shown. " + GapNotice);
            }
            if (start < 0.0)
            {
                moved = -start;
                MoveZeroEarlier(-start);
                // The base moves earlier by the same seconds, so a recording added next is placed against the log's
                // clock.
                if (!_clockOnly) _timeBase.Adopt(_timeBase.Info.BaseAbsSeconds + start, hasSeries: true);
                _timeBase.SetClock(data.BaseDay, data.BaseTimeOffset);
                start = 0.0;
            }
            startAt = start;
            int first = Sources.NextId;
            if (kind == CsvKind.PhasedArrayAntenna)
            {
                sourceId = first;   // a log is one recording, whatever its columns say
                if (sourceLabel is not null) SetSourceLabel(sourceId.Value, sourceLabel);
            }
            else
            {
                // An export holds one recording or several (a batch's, each column qualified "S<n>| "): each of its
                // numbers is given the next free one, so that none is a recording already on the plot, and is named
                // for the file.
                List<int> inFile = data.Series.Select(s => s.SourceId).Distinct().Order().ToList();
                sourceMap = new Dictionary<int, int>();
                for (int i = 0; i < inFile.Count; i++)
                {
                    sourceMap[inFile[i]] = first + i;
                    if (sourceLabel is not null)
                        SetSourceLabel(first + i, FileSourceLabel(sourceLabel, inFile.Count, inFile[i]));
                }
            }
        }
        else
        {
            _series.Clear();
            _lockColors.Clear();
            Sources.ForgetNames();   // the new file is the only recording; the earlier names went with it
            _timeBase.SetClock(data.BaseDay, data.BaseTimeOffset);
            _clockOnly = true;   // the file has a clock and no absolute time
        }
        // Added beside what was shown, the zoom history and the readout's pin are kept, as a run's are (AddStream):
        // the series the pin names are still there, and the history is cleared only when elapsed zero moved
        // (MoveZeroEarlier). A file that replaces the plot leaves nothing for either to refer to.
        if (!added)
        {
            _window.ClearHistory();
            _readoutSeriesId = null;
        }
        List<PlotSeries> imported =
            PlotCsv.Series(data, _lockAxisView, ref _nextId, kind, sourceId, startAt, sourceMap);
        ShowOnlyTheCombinedChannels(imported);   // as a run's are: the rest are a click away in Customize View
        _series.AddRange(imported);
        // A file that replaces the plot is named for its file in Plot File and Remove Files as one that is added beside
        // it is (above): a file of one recording by its name, one that holds several (a batch's export) by its name and
        // each recording's own number.
        if (!added && sourceLabel is not null)
        {
            List<int> inFile = imported.Select(s => s.SourceId).Distinct().ToList();
            foreach (int id in inFile) SetSourceLabel(id, FileSourceLabel(sourceLabel, inFile.Count, id));
        }
        // Added beside what was shown, a window the user zoomed to stays on its times; a file that replaces the plot
        // shows its span.
        if (added) _window.ShowAdded(SpanOf(_series), moved);
        else _window.ShowSpan(data.XMax);
        PlotColors.Assign(imported, _lockColors);   // what was shown already keeps its colors
        CommitAppearance();
        OnPropertyChanged(nameof(HasData));
        if (data.SkippedRows > 0)
            Warning?.Invoke(this, string.Create(CultureInfo.InvariantCulture,
                $"Skipped {data.SkippedRows} malformed row(s) while loading the CSV."));
    }

    /// <summary>What Plot File and Remove Files call a recording of an imported file: the file's name when it holds one
    /// recording, and when it holds several (a batch's export) the name and the recording's own number in the file,
    /// "batch, Source 3".</summary>
    private static string FileSourceLabel(string fileLabel, int recordingsInFile, int numberInFile) =>
        recordingsInFile == 1
            ? fileLabel
            : string.Create(CultureInfo.InvariantCulture, $"{fileLabel}, Source {numberInFile}");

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

    // ---- the axes -----------------------------------------------------------------------------------------------

    /// <summary>The left axis is drawn when something is on it, or when nothing is plotted at all (so an empty chart
    /// still reads as a chart); SNR's, on the right, only when something is on it, and lock %'s on the right when it is
    /// there (<see cref="LockAxisOnRight"/>).</summary>
    public bool LeftAxisVisible => _series.Any(s => s.IsStreamMetric && EffectiveVisible(s)) || !RightAxisVisible;

    /// <summary>Whether SNR's axis is drawn.</summary>
    public bool RightAxisVisible => Draws(MetricType.Snr);

    public double XMax => _window.XMax;
    public double XViewMin => _window.ViewMin;
    public double XViewMax => _window.ViewMax;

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

    /// <summary>A series as the legend names it. An SNR series' name carries the whole TMATS stream title (the CSV
    /// columns need it), which crowds the legend, so its row is
    /// "CH&lt;channel&gt; &lt;L|R|C&gt;_RCVR&lt;n&gt;", made from the series' own numbers; once a template has given
    /// its stream another name (<see cref="IsSnrStreamRenamed"/>), that name in place of "CH&lt;channel&gt;". A
    /// receiver given a name (<see cref="RenameReceiver"/>) is read by the name and its channel alone, "Pod A L", as
    /// an antenna's stream given one reads "Pod A H" (its unit's name first in a log of several units).</summary>
    public static string LegendLabel(PlotSeries s)
    {
        if (s.IsPhasedArray && s.ReceiverName is { } given && SplitAntennaName(s) is { } parts)
            return parts.Lead + given + parts.Polarization;
        if (!s.IsReceiverSnr) return s.Name;   // an antenna's series are named for their stream and polarization
        if (s.ReceiverName is { } named) return named + " " + ChannelLabel(s.ChannelIndex);
        string lead = IsSnrStreamRenamed(s) ? SnrStreamName(s) : PcmChannelTag(s.StreamOrder);
        return string.Create(CultureInfo.InvariantCulture,
                             $"{lead} {ChannelLabel(s.ChannelIndex)}_{ReceiverTag(s.ReceiverIndex)}");
    }

    /// <summary>A receiver by its own name as Customize View shows it before the receiver is given one: "RCVR
    /// 1".</summary>
    public static string ReceiverLabel(int receiverIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"RCVR {receiverIndex}");

    /// <summary>The same as a legend row and the CSV columns spell it, with no space ("RCVR1", as in "CH26
    /// L_RCVR1").</summary>
    public static string ReceiverTag(int receiverIndex) =>
        ReceiverLabel(receiverIndex).Replace(" ", string.Empty, StringComparison.Ordinal);

    /// <summary>A series as the readout and the Readout menu name it: its own name, and a receiver given a name by its
    /// legend row ("Pod A L"), so the name given is the one read wherever the plot names the series.</summary>
    public static string ReadoutName(PlotSeries s) => s.ReceiverName is null ? s.Name : LegendLabel(s);

    /// <summary>
    /// The stream's name in an SNR series name, "&lt;channel id&gt; - &lt;stream name&gt; &lt;channel name&gt;": the
    /// TMATS title unless a template gave the stream another. Read as the core's CSV import reads a column
    /// (<c>SeriesColumnSchema::parseColumnHeader</c>): the channel name is what follows the last space. A file whose
    /// columns have no channel id (an older export's <c>Ch 13 L_RCVR1</c>) is read the same way, with no lead.
    /// <see cref="PlotSeries.StreamLabel"/> when the name holds no stream.
    /// </summary>
    public static string SnrStreamName(PlotSeries s) =>
        SnrStreamOf(s.Name) is { Length: > 0 } stream ? stream : s.StreamLabel;

    /// <summary>Whether <paramref name="s"/>'s stream carries another name than the one it was made with: a template
    /// that holds one put it there (it puts each series' name back). Nothing in the application renames a Receiver SNR
    /// stream; its receivers are named, one by one (<see cref="RenameReceiver"/>).</summary>
    public static bool IsSnrStreamRenamed(PlotSeries s) =>
        SnrStreamOf(s.Name) != SnrStreamOf(s.OriginalName);

    // The stream's name in "<digits> - <stream> <channel>", read as the core's import splits a column: what lies
    // between the lead "<digits> - " and the last space (all of the rest when it has no space). Without the lead (an
    // older export's "Ch 13 L_RCVR1"), what precedes the last space; a name with no space at all is only a channel,
    // and holds no stream.
    private static string SnrStreamOf(string name)
    {
        const string Separator = " - ";
        int digits = 0;
        while (digits < name.Length && char.IsAsciiDigit(name[digits])) digits++;
        if (digits == 0 || !name.AsSpan(digits).StartsWith(Separator, StringComparison.Ordinal))
        {
            int last = name.LastIndexOf(' ');
            return last > 0 ? name[..last] : string.Empty;
        }
        string rest = name[(digits + Separator.Length)..];
        int space = rest.LastIndexOf(' ');
        return space > 0 ? rest[..space] : rest;
    }

    /// <summary>A channel's letter as Customize View shows it: a receiver's L, R or C, or, for
    /// <paramref name="phasedArray"/>, a phased array antenna's polarization H, V or C (US10.0), the file's own
    /// language; else its number from 1.</summary>
    public static string ChannelLabel(int channelIndex, bool phasedArray = false)
    {
        string[] letters = phasedArray ? PolarizationPrefixes : ChannelPrefixes;
        return channelIndex >= 0 && channelIndex < letters.Length
            ? letters[channelIndex]
            : (channelIndex + 1).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A stream by its PCM channel as Customize View lists it: "CH 26".</summary>
    public static string PcmChannelLabel(int streamOrder) =>
        string.Create(CultureInfo.InvariantCulture, $"CH {streamOrder}");

    /// <summary>The same as a legend row spells it, with no space ("CH26", as in "CH26 L_RCVR1").</summary>
    public static string PcmChannelTag(int streamOrder) =>
        PcmChannelLabel(streamOrder).Replace(" ", string.Empty, StringComparison.Ordinal);

    // ---- appearance, from Customize View ------------------------------------------------------------------------

    /// <summary>Renames a series to <paramref name="name"/>, trimmed; a Frame Sync Lock stream's lock and
    /// missed-frames series are renamed together, so the name survives a switch of the view. Nothing for an id that is
    /// gone, or for an empty name: a series with no name has no CSV header (Customize View's emptied box, and a
    /// template look that holds none, keep the name it had).</summary>
    public void RenameSeries(int id, string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is null) return;
        s.Name = trimmed;
        if (s.IsStreamMetric)
            foreach (PlotSeries sibling in _series)
                if (IsSibling(s, sibling)) sibling.Name = trimmed;
    }

    /// <summary>
    /// Names one group of a Receiver SNR stream as Customize View shows it, from the name box every such group has: a
    /// receiver (of a recording or of any SNR CSV) or a phased array antenna's stream (US10.0). Each SNR series of
    /// <paramref name="sourceId"/>'s stream <paramref name="streamOrder"/>, group <paramref name="receiverIndex"/>,
    /// takes <paramref name="name"/> (trimmed) as <see cref="PlotSeries.ReceiverName"/>, both kinds alike: the series
    /// keep their own names (a receiver's are what the CSV columns read back by), and the name given is what the
    /// legend, the readout and the Readout menu read (<see cref="LegendLabel"/>: "Pod A L", an antenna's "Pod A H"),
    /// so it is the plot's and the dialog's only. The group's own name (<see cref="GroupOwnName"/>) takes it away: a
    /// receiver's "RCVR n" (or "RCVR1"), an antenna stream's name in its log (as does any name for an antenna series
    /// whose name has not the log's shape, which has no stream to name). Nothing for an empty name.
    /// </summary>
    public void RenameReceiver(int sourceId, int streamOrder, int receiverIndex, string name)
    {
        string given = name.Trim();
        if (given.Length == 0) return;
        foreach (PlotSeries s in _series)
        {
            if (s.Metric != MetricType.Snr || s.ReceiverId != (sourceId, streamOrder, receiverIndex)) continue;
            bool own = given == GroupOwnName(s) ||
                       (s.IsPhasedArray ? SplitAntennaName(s) is null : given == ReceiverTag(receiverIndex));
            s.ReceiverName = own ? null : given;
        }
    }

    /// <summary>The name in a Receiver SNR group's box in Customize View: the name it was given
    /// (<see cref="RenameReceiver"/>), else its own (<see cref="GroupOwnName"/>).</summary>
    public static string GroupName(PlotSeries s) => s.ReceiverName ?? GroupOwnName(s);

    /// <summary>
    /// A Receiver SNR group's own name, the one place it is worked out: what Customize View shows beside the group's
    /// box, what its name box holds until the group is given another, and what a name typed there clears it back to
    /// (<see cref="RenameReceiver"/>). A receiver's is "RCVR n" (<see cref="ReceiverLabel"/>). A phased array antenna
    /// stream's (US10.0) is the name its log's header gives it, "Pod 3" of "Pod 3 H" (of "SCU1 Pod 3 H" in a log of
    /// several units), which is "Stream n" only where the header leaves the column unnamed; the series' whole name
    /// when it has not that shape.
    /// </summary>
    public static string GroupOwnName(PlotSeries s) =>
        !s.IsPhasedArray ? ReceiverLabel(s.ReceiverIndex)
        : SplitAntennaName(s) is { } parts ? parts.Stream
        : s.Name;

    // An antenna series' name as the core's log reader makes it: the unit's name and a space when the log holds
    // several units (PlotSeries.AntennaLead, which the import sets), the stream's name, then a space and the
    // polarization letter.
    private static (string Lead, string Stream, string Polarization)? SplitAntennaName(PlotSeries s)
    {
        if (!s.IsPhasedArray) return null;
        string lead = s.AntennaLead;
        string polarization = " " + ChannelLabel(s.ChannelIndex, phasedArray: true);
        string name = s.Name;
        if (name.Length <= lead.Length + polarization.Length || !name.StartsWith(lead, StringComparison.Ordinal) ||
            !name.EndsWith(polarization, StringComparison.Ordinal)) return null;
        return (lead, name[lead.Length..^polarization.Length], polarization);
    }

    /// <summary>Recolors a series, and a Frame Sync Lock stream's other metric with it.</summary>
    public void RecolorSeries(int id, Color color)
    {
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is null) return;
        s.Color = color;
        if (s.IsStreamMetric)
            foreach (PlotSeries sibling in _series)
                if (IsSibling(s, sibling)) sibling.Color = color;
    }

    /// <summary>Whether Auto Color has anything to color: a series drawn now.</summary>
    public bool CanAutoColor => _series.Any(EffectiveVisible);

    /// <summary>
    /// Auto Color: gives each unit of color that has a series drawn now (<see cref="EffectiveVisible"/>) the
    /// next hue of <see cref="PlotColors.AutoColorHues"/>, in plot order, so the units shown are as different as the
    /// palette allows. A unit is what Customize View colors as one: a recording's Frame Sync Lock stream (its lock and
    /// missed-frames series, the one not shown too) or a Receiver SNR receiver or antenna channel (its combined
    /// channel the hue, its others the lighter shades of it, <see cref="PlotColors.Shade"/>). Solid and dotted stay as
    /// they are, and a unit with nothing drawn keeps its colors. One refresh; nothing when nothing is drawn.
    /// </summary>
    public void AutoColorVisible()
    {
        var units = new Dictionary<(bool Lock, PlotStream Stream, int Receiver), List<PlotSeries>>();
        var order = new List<List<PlotSeries>>();
        foreach (PlotSeries s in _series)
        {
            // A Frame Sync Lock stream by its stream; a receiver by its recording's channel and its index.
            var key = s.IsStreamMetric
                ? (true, s.Stream, 0)
                : (false, new PlotStream(s.StreamId, string.Empty), s.ReceiverIndex);
            if (!units.TryGetValue(key, out List<PlotSeries>? unit))
            {
                unit = new List<PlotSeries>();
                units[key] = unit;
                order.Add(unit);
            }
            unit.Add(s);
        }
        int next = 0;
        foreach (List<PlotSeries> unit in order)
        {
            if (!unit.Any(EffectiveVisible)) continue;
            Color hue = PlotColors.AutoHue(next++);
            foreach (PlotSeries s in unit)
                s.Color = s.IsStreamMetric ? hue : PlotColors.ChannelColor(hue, s.ChannelIndex);
        }
        if (next > 0) CommitAppearance();
    }

    /// <summary>
    /// Reset Colors: every series, shown or not, takes the color a plot of these series is first given
    /// (<see cref="PlotColors.Assign"/>, in plot order), whatever the
    /// user, Customize View, a template or Auto Color gave it; a stream added after takes the next color from there.
    /// One refresh.
    /// </summary>
    public void ResetColors()
    {
        if (_series.Count == 0) return;
        RecolorAll();
    }

    // Every series given the color a plot of them is first given, the Frame Sync Lock colors begun again, and one
    // refresh.
    private void RecolorAll()
    {
        _lockColors.Clear();
        PlotColors.Assign(_series, _lockColors);
        CommitAppearance();
    }

    /// <summary>Shows or hides a series without telling the chart: Customize View sets many at once, then calls
    /// <see cref="CommitAppearance"/>.</summary>
    public void SetSeriesVisibleQuiet(int id, bool visible)
    {
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is not null) s.Visible = visible;
    }

    /// <summary>One refresh after a batch of quiet edits, and the end of every change to the series (a run, an import,
    /// a plot set): the SNR range again, then the chart and the legend.</summary>
    public void CommitAppearance()
    {
        ComputeSnrRange();
        SeriesChanged?.Invoke(this, EventArgs.Empty);
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    public PlotSeries? SeriesById(int id) => _series.Find(x => x.Id == id);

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

    private static bool IsSibling(PlotSeries of, PlotSeries candidate) =>
        candidate.IsStreamMetric && candidate.Stream == of.Stream;

    public void Dispose() => _timeBase?.Dispose();
}

/// <summary>What became of a request to read a CSV for the plot.</summary>
public enum CsvLoad
{
    /// <summary>Read and shown.</summary>
    Loaded,
    /// <summary>Not an exported CSV (or unreadable): nothing changed.</summary>
    Failed,
    /// <summary>Ignored, because another was being read.</summary>
    Dropped,
}

/// <summary>One legend row: the series it stands for, its label, its full name (the row's tooltip), its color, and
/// whether it is read on the right.</summary>
public sealed record LegendEntry(int Id, string Label, string FullName, Color Color, bool Dotted = false,
                                 bool Strong = false, bool OnRight = false);
