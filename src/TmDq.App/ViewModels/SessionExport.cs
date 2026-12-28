using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Export;
using TmDq.App.Models.Logging;
using TmDq.App.Services;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.ViewModels.Plot;

namespace TmDq.App.ViewModels;

/// <summary>
/// The session written out (US6.0 to US6.2): the plot's data as CSV, the plot as an image and the log as text, each
/// saying in the log where it went or that it failed, in v2.14.2's words.
/// </summary>
/// <param name="report">The status line: what the Export dialog did, in a sentence.</param>
internal sealed class SessionExport(PlotViewModel plot, SessionLog log, IPlotImageExporter? images,
                                    Action<string, LogLevel> report)
{
    private readonly PlotViewModel _plot = plot;
    private readonly SessionLog _log = log;
    private readonly IPlotImageExporter? _images = images;
    private readonly Action<string, LogLevel> _report = report;

    /// <summary>Whether there is anything to write an image with.</summary>
    public bool CanWriteImages => _images is not null;

    /// <summary>
    /// Writes what <paramref name="choice"/> asks for, in v2.x's order (the data, the image, then the log, which so
    /// carries the lines about the other two); a failure does not stop the rest. Nothing without data.
    /// </summary>
    /// <returns>The first file written, in that order (the data, the image, the log); null when nothing was.</returns>
    public async Task<string?> WriteAsync(ExportViewModel choice)
    {
        if (!_plot.HasData) return null;
        var done = new List<string>();
        var failed = new List<string>();
        string? first = null;
        void Note(bool ok, string what, string path)
        {
            (ok ? done : failed).Add(what);
            if (ok) first ??= path;
        }
        if (choice.ExportData)
        {
            _report("Exporting data...", LogLevel.Info);
            Note(await CsvAsync(choice.DataPath, -1, "Data exported to ", "Error: Failed to export data to "), "data",
                 choice.DataPath);
        }
        if (choice.ExportImage) Note(await ImageAsync(choice.ImagePath), "plot image", choice.ImagePath);
        if (choice.ExportLog)
        {
            WriteResult written = _log.WriteTo(choice.LogPath);
            if (written.Ok) _log.Success("Log exported to " + choice.LogPath);
            else _log.Error("Error: Failed to export log to " + choice.LogPath + written.Suffix);
            Note(written.Ok, "log file", choice.LogPath);
        }
        // One sentence for the status bar (the log has each path): what was written, and what was not.
        if (failed.Count == 0) _report("Exported " + Sentence(done) + ".", LogLevel.Success);
        else if (done.Count == 0) _report("Could not export " + Sentence(failed) + ". See the log.", LogLevel.Error);
        else _report("Exported " + Sentence(done) + ". Could not export " + Sentence(failed) + ". See the log.",
                     LogLevel.Warning);
        return first;
    }

    /// <summary>"data", "data and log file", "data, plot image and log file".</summary>
    private static string Sentence(List<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    /// <summary>One recording's series as CSV, as a batch writes each file's: "Exported:" or "Failed to export
    /// CSV:".</summary>
    public Task<bool> SourceCsvAsync(string path, int sourceId) =>
        CsvAsync(path, sourceId, "Exported: ", "Failed to export CSV: ");

    /// <summary>The plot as an image at <paramref name="path"/> (its format by its suffix), and the log told which,
    /// or that it failed and why.</summary>
    public async Task<bool> ImageAsync(string path)
    {
        if (_images is null)
        {
            _log.Error("Error: Failed to export plot to " + ImageFiles.Resolve(path).Path);
            return false;
        }
        (string file, ImageFormat format, WriteResult written) = await _images.ExportAsync(path);
        if (written.Ok) _log.Success($"Plot exported as {format.ToString().ToUpperInvariant()} to {file}");
        else _log.Error("Error: Failed to export plot to " + file + written.Suffix);
        return written.Ok;
    }

    private async Task<bool> CsvAsync(string path, int sourceId, string done, string failed)
    {
        WriteResult written = await _plot.ExportCsvAsync(path, sourceId);
        if (written.Ok) _log.Success(done + path);
        else _log.Error(failed + path + written.Suffix);
        return written.Ok;
    }
}
