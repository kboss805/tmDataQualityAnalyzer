using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Export;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Models.Templates;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.ViewModels.Plot;

namespace TmDq.App.ViewModels;

// Save Template and Process Multiple Files (plan step 4.7, US1.1).
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Save Template (US1.1): with several recordings processed, which to
    /// capture from; then where; then the template, with the series' names and colors as they are now.
    /// </summary>
    private async Task SaveTemplateAsync()
    {
        if (_sources.Count == 0)
        {
            Report("Nothing to save as a template yet.", LogLevel.Warning);
            Log.Warning("Nothing to save as a template -- no sources have finished processing yet.");
            return;
        }
        int index = 0;
        if (_sources.Count > 1)
        {
            if (_templateDialogs is null) return;
            var choices = _sources.Select(s => Path.GetFileName(s.FilePath) +
                                               string.Create(CultureInfo.InvariantCulture, $" (source {s.SourceId})"))
                                   .ToList();
            if (await _templateDialogs.ChooseSourceAsync(choices) is not int chosen) return;
            index = chosen;
        }
        string? path = await _templateFiles!.SaveTemplateAsync(FolderFor(FileDialog.SaveTemplate));
        if (string.IsNullOrEmpty(path)) return;
        SaveTemplate(_sources[index], path);
    }

    /// <summary>Writes the template captured from <paramref name="source"/> to <paramref name="path"/>, and says
    /// so.</summary>
    public bool SaveTemplate(ProcessedSource source, string path)
    {
        try
        {
            TemplateFile.Write(path, PlotTemplates.Build(source, Plot));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                                      NotSupportedException)
        {
            Report("Could not save the template. See the log.", LogLevel.Error);
            Log.Error("Could not write template file: " + path + new WriteResult(e.Message).Suffix);
            return false;
        }
        RememberFolderOf(FileDialog.SaveTemplate, path);
        Report("Saved template " + Path.GetFileName(path) + ".", LogLevel.Success);
        Log.Success("Template saved: " + Path.GetFileName(path));
        return true;
    }

    /// <summary>
    /// Process Multiple Files (US1.1): a template, read with its errors in
    /// the log; then the recordings; each checked against the template; the confirmation; then the batch.
    /// </summary>
    private async Task ApplyTemplateAsync()
    {
        if (IsBusy) return;
        string? templatePath = await _templateFiles!.OpenTemplateAsync(FolderFor(FileDialog.BatchTemplate));
        if (string.IsNullOrEmpty(templatePath)) return;
        if (ReadTemplate(templatePath) is not { } template) return;
        RememberFolderOf(FileDialog.BatchTemplate, templatePath);

        IReadOnlyList<string> picked = await _templateFiles.OpenRecordingsAsync(FolderFor(FileDialog.BatchRecordings));
        if (picked.Count == 0) return;
        IReadOnlyList<FileCheck> checks;
        // The check runs off the UI thread with no dialog up, so Open, a drop and the rest would still be there to
        // start another load; one that did would leave the batch, once confirmed, to refuse itself (RunBatchAsync) and
        // say nothing.
        // Busy for the check; not for the confirmation, whose dialog is modal, nor for the batch, which is busy itself.
        IsBusy = true;
        try
        {
            NativeCore.EnsureLoaded();
            checks = await Task.Run(() => TemplateBatch.Validate(template, picked));
        }
        catch (Exception e) when (IsCoreNotLoaded(e))
        {
            // As Open, Import CSV and the batch say it: reported, not thrown out of the command.
            ReportError(CoreNotLoaded + e.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }
        // The output folder where it was last used, else where these recordings are (not remembered yet: that waits
        // for the confirmation).
        string output = _shell.Folders.FolderFor(FileDialog.BatchOutput, DialogFolders.FolderOf(picked[0]))!;
        var confirm = new BatchApplyViewModel(checks, output, _templateFiles, TemplateBatch.NetworkFiles(template));
        await _templateDialogs!.ConfirmBatchAsync(confirm);
        if (!confirm.Accepted || confirm.Matched.Count == 0) return;
        // The recordings and the output folder are used once the batch is confirmed, and only then remembered.
        RememberFolderOf(FileDialog.BatchRecordings, picked[0]);
        string? outputFolder = confirm.ExportPerFile ? confirm.OutputFolder.Trim() : null;
        if (outputFolder is not null) _shell.Folders.Remember(FileDialog.BatchOutput, Path.GetFullPath(outputFolder));
        await RunBatchAsync(template, confirm.Matched, outputFolder, confirm.ReuseAppearance);
    }

    /// <summary>The template at <paramref name="path"/>, or null with the reason in the log, in v2.14.2's
    /// words.</summary>
    public ProcessingTemplate? ReadTemplate(string path)
    {
        TemplateLoad load;
        ProcessingTemplate? template;
        string error;
        try
        {
            load = TemplateFile.Read(path, out template, out error);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return CouldNotRead("Could not open template file: " + path + new WriteResult(e.Message).Suffix);
        }
        switch (load)
        {
            case TemplateLoad.InvalidJson:
                return CouldNotRead("Template file is not valid JSON: " + error);
            case TemplateLoad.UnsupportedSchemaVersion:
                return CouldNotRead("Template file uses an unsupported schema version.");
            case TemplateLoad.InvalidFormat:
                return CouldNotRead("Template file is not a valid template (unrecognized format).");
        }
        if (template!.Entries.Count == 0) return CouldNotRead("Template has no stream entries.");
        IReadOnlyList<string> problems = TemplateBatch.Problems(template);
        if (problems.Count > 0)
        {
            string rest = problems.Count <= MaxProblemsLogged ? "" : string.Create(
                CultureInfo.InvariantCulture, $"\nand {problems.Count - MaxProblemsLogged} more.");
            return CouldNotRead("Template has settings that cannot be processed:\n" +
                                string.Join("\n", problems.Take(MaxProblemsLogged)) + rest);
        }
        return template;
    }

    /// <summary>How many of a template's problems the log lists; the rest are counted.</summary>
    private const int MaxProblemsLogged = 10;

    /// <summary>The log gets the reason, in v2.14.2's words; the status bar says only that the template could not be
    /// read.</summary>
    private ProcessingTemplate? CouldNotRead(string reason)
    {
        Report("Could not read the template. See the log.", LogLevel.Error);
        Log.Error(reason);
        return null;
    }

    /// <summary>
    /// Runs <paramref name="template"/> over <paramref name="files"/>, one after another, as v2.x's
    /// batch did: a fresh plot; each file checked again and run with the template's rows, kept in the
    /// plot as a recording of its own, named for the Plot File selector, with the template's names and colors when
    /// asked; a file that is gone, no longer matches, or fails is skipped and said so. Then, when a folder is given, a
    /// CSV and plot images per file; the plot left on the first file; and the summary.
    /// </summary>
    /// <param name="outputFolder">Where each file's CSV and images go; null exports nothing.</param>
    public async Task RunBatchAsync(ProcessingTemplate template, IReadOnlyList<string> files, string? outputFolder,
                                    bool reuseAppearance)
    {
        if (files.Count == 0 || IsBusy) return;
        IsBusy = true;
        try
        {
            ClearRun();
            BatchResult result = await _batch.RunAsync(template, files, outputFolder, reuseAppearance);
            SetSources(result.Sources);
            // The bar says how many; the log also says where the output went. Neither is green when a file was
            // skipped, a stream did not complete, or an export could not be written.
            bool incomplete = result.Skipped > 0 || result.FailedStreams > 0 || result.FailedExports > 0;
            string exports = result.FailedExports > 0 ? " Some exports failed." : "";
            string where = result.FailedStreams > 0 || result.FailedExports > 0 ? " See the log." : "";
            Report(result.Headline + exports + where, incomplete ? LogLevel.Warning : LogLevel.Success);
            if (result.Canceled || incomplete) Log.Warning(result.Summary);
            else Log.Success(result.Summary);
        }
        catch (Exception e) when (IsCoreNotLoaded(e))
        {
            ReportError(CoreNotLoaded + e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
