using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Templates;
using TmDq.App.ViewModels.Plot;
using TmDq.Core;

namespace TmDq.App.ViewModels;

/// <summary>What a batch needs from the window it runs in: the status line (information; the batch's own end is its
/// result), and a run with the progress dialog up (which also notes the file being run, named in the warning that a
/// recording shares no time with the others).</summary>
internal interface IRunHost
{
    void SetStatus(string status);

    Task<RunOutcome> RunWithDialogAsync(RunRequest request);
}

/// <summary>
/// What a batch did: the recordings it kept, the summary for the log (the headline, and what became of the output),
/// the headline for the status line, how many files it skipped, how many of its exports (a CSV or an image each) could
/// not be written, how many streams of the files it kept did not complete, and whether Cancel stopped it.
/// </summary>
internal sealed record BatchResult(IReadOnlyList<ProcessedSource> Sources, string Summary, string Headline, int Skipped,
                                   int FailedExports, int FailedStreams, bool Canceled);

/// <summary>
/// Apply Template's batch (US1.1), as v2.x's ran it: the template over several recordings, one after another, each
/// kept in the plot as a recording of its own; then, when a folder is given, a CSV and plot images per file.
/// </summary>
internal sealed class BatchRunner(
    IRunHost host, PlotViewModel plot, SessionLog log, SessionExport export, string appRoot)
{
    private readonly IRunHost _host = host;
    private readonly PlotViewModel _plot = plot;
    private readonly SessionLog _log = log;
    private readonly SessionExport _export = export;
    private readonly string _appRoot = appRoot;

    /// <summary>
    /// Runs <paramref name="template"/> over <paramref name="files"/> on a cleared plot: each file checked again and
    /// run with the template's rows, kept in the plot as a recording of its own, named for the Plot File selector,
    /// with the template's names and colors when asked; a file that is gone, no longer matches, or fails is skipped
    /// and said so, and nothing of it stays on the plot. Cancel in the progress dialog stops the batch: the files after
    /// it are skipped and the ones processed stay. Then, when a folder is given, each processed file's CSV and images;
    /// and the plot left on the first file.
    /// </summary>
    /// <param name="outputFolder">Where each file's CSV and images go; null exports nothing.</param>
    public async Task<BatchResult> RunAsync(ProcessingTemplate template, IReadOnlyList<string> files,
                                            string? outputFolder, bool reuseAppearance)
    {
        int processed = 0, skipped = 0, failedStreams = 0, nextSourceId = 0;
        bool canceled = false;
        var sources = new List<ProcessedSource>();
        // Each file's name in Plot File and for its CSV and images: its name up to the first dot, made different from
        // every one given before in this batch ("2024 (2)"), so two files of one base name (2024.11.05_run1 and _run2)
        // never write one CSV.
        var names = new Dictionary<int, string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // as Windows compares file names
        _log.Success(string.Create(CultureInfo.InvariantCulture, $"Processing {files.Count} file(s)..."));
        foreach (string path in files)
        {
            if (canceled)
            {
                skipped++;
                continue;
            }
            if (!await Task.Run(() => File.Exists(path)))   // a share that cannot be reached would hold the window
            {
                _log.Warning("Skipped missing batch file: " + path);
                skipped++;
                continue;
            }
            string name = Path.GetFileName(path), baseName = MainWindowViewModel.BaseName(name);
            int sourceId = nextSourceId++;
            string label = MainWindowViewModel.UniqueName(baseName, taken);
            try
            {
                _host.SetStatus($"Opening {name}...");
                _log.Add("Opening: " + name);
                Ch10File file = await StreamsRun.OpenAsync(path);
                // Checked again at its turn: the file may have changed since it was chosen.
                if (!TemplateBatch.Match(template, file.PcmChannels.Select(c => c.Id)).Ok)
                {
                    _log.Warning("Skipped (channels no longer match template): " + name);
                    skipped++;
                    continue;
                }
                _host.SetStatus($"Processing {name}...");
                RunRequest request = TemplateBatch.ToRunRequest(template, path, file, sourceId, _appRoot);
                using RunOutcome outcome = await _host.RunWithDialogAsync(request);
                foreach (StreamResult result in outcome.Results) _plot.AddStream(result);
                processed++;
                // The file is kept for the streams that completed. The others are missing from the plot and from its
                // CSV, so they are counted against the batch, as Open counts them.
                int asked = request.Streams.Count, missing = asked - outcome.Results.Count;
                if (missing > 0)
                {
                    failedStreams += missing;
                    _log.Warning(string.Create(CultureInfo.InvariantCulture,
                                               $"{name}: {missing} of {asked} stream(s) not processed."));
                }
                sources.Add(new ProcessedSource(sourceId, path, template.TimeChannelIndex, template.SwapBytes,
                                                template.Entries.Select(e => e.Config).ToList()));
                taken.Add(label);
                names[sourceId] = label;
                _plot.SetSourceLabel(sourceId, label);
                if (reuseAppearance) PlotTemplates.ApplyAppearance(template, sourceId, _plot);
                // A cancel as this file's last stream completed: the file is whole and stays, and the batch stops,
                // unless it was the last and nothing is left to stop.
                canceled = outcome.Canceled && processed + skipped < files.Count;
                if (canceled)
                    _log.Warning("Batch canceled after " + name + ": the files after it were not processed.");
            }
            catch (OperationCanceledException)
            {
                // Cancel stops the batch, as a Cancel button is expected to: this file and the ones after it are not
                // processed.
                skipped++;
                canceled = true;
                _log.Warning("Batch canceled at " + name + ": the files after it were not processed.");
            }
            catch (Exception e) when (e is RecordingException or TmdqException or IOException)
            {
                // A file the core or the disk could not finish is skipped like one that failed, so the batch, and the
                // record of the files it did keep (for Save Template), carry on. The streams of it already drawn (the
                // core refused a later one's series) go with it, as an open's do: the plot holds the files the batch
                // kept and nothing of this one.
                skipped++;
                _plot.RemoveSource(sourceId);
                // With the reason, as Open gives it. A run in which nothing completed has logged the core's own
                // reasons already, line by line.
                _log.Error("Batch file failed to process: " + name +
                           (e is NothingProcessedException ? "" : ": " + e.Message));
            }
        }

        (int exports, int failedExports) = outputFolder is null
            ? (0, 0)
            : await ExportEachAsync(sources, names, outputFolder);

        // The plot opens on the first file; "All files (overlaid)" is in the Plot File selector.
        if (sources.Count > 1) _plot.SetVisibleSource(sources[0].SourceId);
        // the first file's name is never changed: none came before it
        if (sources.Count > 0) _plot.Title = names[sources[0].SourceId];
        string headline = string.Create(
            CultureInfo.InvariantCulture,
            $"Batch {(canceled ? "canceled" : "complete")}: {processed} processed, {skipped} skipped") +
            (failedStreams == 0
                ? "."
                : string.Create(CultureInfo.InvariantCulture, $", {failedStreams} stream(s) not processed."));
        string summary = headline + (outputFolder is null ? "" : OutputText(outputFolder, exports, failedExports));
        return new BatchResult(sources, summary, headline, skipped, failedExports, failedStreams, canceled);
    }

    /// <summary>What the summary says of the output folder: where the output went, and how many of the exports
    /// (the log has a line for each) could not be written, so that a batch whose every export failed, or that kept
    /// no file to export, does not end saying its output was written.</summary>
    internal static string OutputText(string folder, int exports, int failed)
    {
        if (exports == 0) return " No output was written to " + folder + ": no file was processed.";
        if (failed == 0) return " Output written to " + folder + ".";
        string count = string.Create(CultureInfo.InvariantCulture, $"{failed} of {exports} export(s) failed");
        return failed == exports
            ? " No output was written to " + folder + ": " + count + "."
            : " Output written to " + folder + ", but " + count + ".";
    }

    /// <summary>
    /// Each recording on its own, as v2.x's batch wrote it: its CSV (every series of that recording), then with
    /// frame-sync data an image of the lock % and one of the missed frames, else one image; the view put back after.
    /// Each file's are named with its name in Plot File (<paramref name="names"/>), which no other file of the batch
    /// has.
    /// </summary>
    /// <returns>How many files it set out to write, and how many of them could not be written.</returns>
    private async Task<(int Exports, int Failed)> ExportEachAsync(
        IReadOnlyList<ProcessedSource> sources, Dictionary<int, string> names, string folder)
    {
        int exports = 0, failed = 0;
        void Count(bool written)
        {
            exports++;
            if (!written) failed++;
        }
        LockAxisView original = _plot.LockAxisView;
        // One image a left-axis view (Frame Sync's two keep the names they always had; an error rate adds its
        // own), or one image when there is none.
        IReadOnlyList<LockAxisView> views = _plot.AvailableViews;
        foreach (ProcessedSource source in sources)
        {
            string baseName = names[source.SourceId];
            _plot.SetVisibleSource(source.SourceId);
            Count(await _export.SourceCsvAsync(Path.Combine(folder, baseName + ".csv"), source.SourceId));

            if (!_export.CanWriteImages) continue;
            if (views.Count == 0)
            {
                Count(await _export.ImageAsync(Path.Combine(folder, baseName + ".png")));
                continue;
            }
            foreach (LockAxisView view in views)
            {
                _plot.SetLockAxisView(view);
                Count(await _export.ImageAsync(Path.Combine(folder, baseName + _plot.ImageSuffix(view) + ".png")));
            }
        }
        _plot.SetLockAxisView(original);
        return (exports, failed);
    }

}
