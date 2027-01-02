using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Export;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

// CSV export, and import of an exported CSV or an antenna's log.
public sealed partial class PlotViewModel
{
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
        if (PlotCsv.Parse(path, out _) is not { } parsed) return false;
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
            bool noReadableRow = false;
            if (await Task.Run(() => PlotCsv.Parse(path, out noReadableRow)) is not { } parsed)
                return noReadableRow ? CsvLoad.NoReadableRow : CsvLoad.Failed;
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
            (startAt, moved) = PlaceOnClock(data, fileName);
            (sourceId, sourceMap) = NameAddedSources(data, kind, sourceLabel);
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
        if (!added && sourceLabel is not null) NameReplacingSources(imported, sourceLabel);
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

    // By the clock, as the axis labels it (day of year and time of day): the file's first sample comes this many
    // seconds after elapsed zero, which is before it when the file starts earlier than everything shown. Where the
    // first sample sits on the elapsed axis, and how much later what was shown now sits.
    private (double StartAt, double Moved) PlaceOnClock(CsvData data, string fileName)
    {
        TimeBaseInfo clock = _timeBase!.Info;
        double start = (data.BaseDay - clock.BaseDay) * 86400.0 + (data.BaseTimeOffset - clock.BaseTimeOffset);
        double end = SpanOf(_series);
        if (start > end || start + data.XMax < 0.0)
        {
            // The file named, as a recording that does not overlap is (MainWindowViewModel: NonOverlappingSource).
            Warning?.Invoke(this, "The imported file's recording time ('" + fileName +
                                  "') does not overlap the data already shown. " + GapNotice);
        }
        if (start >= 0.0) return (start, 0.0);
        double moved = -start;
        MoveZeroEarlier(-start);
        // The base moves earlier by the same seconds, so a recording added next is placed against the log's clock.
        if (!_clockOnly) _timeBase.Adopt(_timeBase.Info.BaseAbsSeconds + start, hasSeries: true);
        _timeBase.SetClock(data.BaseDay, data.BaseTimeOffset);
        return (0.0, moved);
    }

    // The ids and Plot File names of a file added beside what is shown: a log's one id, or an export's numbers mapped
    // to free ones.
    private (int? SourceId, Dictionary<int, int>? SourceMap) NameAddedSources(CsvData data, CsvKind kind,
                                                                             string? sourceLabel)
    {
        int first = Sources.NextId;
        if (kind == CsvKind.PhasedArrayAntenna)
        {
            // A log is one recording, whatever its columns say.
            if (sourceLabel is not null) SetSourceLabel(first, sourceLabel);
            return (first, null);
        }
        // An export holds one recording or several (a batch's, each column qualified "S<n>| "): each of its numbers is
        // given the next free one, so that none is a recording already on the plot, and is named for the file.
        List<int> inFile = data.Series.Select(s => s.SourceId).Distinct().Order().ToList();
        var sourceMap = new Dictionary<int, int>();
        for (int i = 0; i < inFile.Count; i++)
        {
            sourceMap[inFile[i]] = first + i;
            if (sourceLabel is not null)
                SetSourceLabel(first + i, FileSourceLabel(sourceLabel, inFile.Count, inFile[i]));
        }
        return (null, sourceMap);
    }

    // A file that replaces the plot is named for its file in Plot File and Remove Files as one that is added beside it
    // is (NameAddedSources): a file of one recording by its name, one that holds several (a batch's export) by its
    // name and each recording's own number.
    private void NameReplacingSources(List<PlotSeries> imported, string sourceLabel)
    {
        List<int> inFile = imported.Select(s => s.SourceId).Distinct().ToList();
        foreach (int id in inFile) SetSourceLabel(id, FileSourceLabel(sourceLabel, inFile.Count, id));
    }

    /// <summary>What Plot File and Remove Files call a recording of an imported file: the file's name when it holds one
    /// recording, and when it holds several (a batch's export) the name and the recording's own number in the file,
    /// "batch, Source 3".</summary>
    private static string FileSourceLabel(string fileLabel, int recordingsInFile, int numberInFile) =>
        recordingsInFile == 1
            ? fileLabel
            : string.Create(CultureInfo.InvariantCulture, $"{fileLabel}, Source {numberInFile}");
}
