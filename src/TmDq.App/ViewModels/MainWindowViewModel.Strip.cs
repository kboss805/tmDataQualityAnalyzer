using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.ViewModels.Dialogs;
using TmDq.Core;

namespace TmDq.App.ViewModels;

// File > Strip DQM/DQE Header... (version 4.0, US11.1): a recording written again without its DQE headers. It writes
// a file and analyzes nothing; the plot is not touched unless the offer to open the file is taken.
public sealed partial class MainWindowViewModel
{
    /// <summary>What the progress dialog says while a strip runs.</summary>
    public const string StrippingText = "Stripping DQM/DQE headers...";

    /// <summary>Strip DQM/DQE Header: a recording, then the dialog, then the strip with the progress dialog up, the
    /// log's lines a channel, and the offer to open what it wrote. Unavailable while busy.</summary>
    public IAsyncRelayCommand StripHeaderCommand { get; }

    private async Task PickAndStripAsync()
    {
        if (IsBusy) return;
        string? path = await _picker!.PickRecordingAsync(FolderFor(FileDialog.Open));
        if (!string.IsNullOrEmpty(path)) await StripHeaderAsync(path);
    }

    /// <summary>Strip DQM/DQE Header on <paramref name="path"/>: its PCM channels read, the dialog, then the strip.
    /// Failures are said in the status bar and the log, never thrown.</summary>
    public async Task StripHeaderAsync(string path)
    {
        if (IsBusy || _stripDialogs is null) return;
        string name = Path.GetFileName(path);
        List<StripChannelRow> rows;
        IsBusy = true;
        try
        {
            NativeCore.EnsureLoaded();
            rows = await Task.Run(() => ChannelRows(path));
        }
        catch (TmdqException e)
        {
            ReportError($"ERROR: {name} could not be read: {e.Message}");
            return;
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidOperationException)
        {
            ReportError(CoreNotLoaded + e.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }
        if (rows.Count == 0)
        {
            ReportError($"ERROR: {name} has no PCM channels: there is nothing to strip.");
            return;
        }

        var dialog = new StripHeaderViewModel(path, rows, _stripDialogs);
        await _stripDialogs.ShowStripAsync(dialog);
        if (!dialog.Accepted || IsBusy) return;
        RememberFolderOf(FileDialog.Open, path);
        StripRequest request = dialog.ToRequest();
        StripResult? result = await RunStripAsync(request);
        if (result is not { Succeeded: true }) return;
        string output = request.Output;
        Report("Wrote " + Path.GetFileName(output) + ".");
        if (await _stripDialogs.OfferOpenAsync(output)) await OpenPathAsync(output);
    }

    /// <summary>A row a PCM channel.</summary>
    private static List<StripChannelRow> ChannelRows(string path) =>
        Ch10File.Open(path).PcmChannels.Select(c => new StripChannelRow(c)).ToList();

    /// <summary>Runs the strip with the progress dialog up; the core's lines go to the log as they come. Null when it
    /// could not start (said in the status bar and the log).</summary>
    private async Task<StripResult?> RunStripAsync(StripRequest request)
    {
        IsBusy = true;
        Log.Add($"Stripping DQM/DQE headers from {Path.GetFileName(request.Input)} into {request.Output}...");
        using var progress = new ProcessingViewModel(StrippingText);
        try
        {
            var observer = new StripObserver(Log, progress);
            StripRun run;
            try
            {
                run = StripRun.Start(request, observer);
            }
            catch (TmdqException e)
            {
                ReportError("ERROR: Strip DQM/DQE Header: " + e.Message);
                return null;
            }
            StripResult result;
            using (run)
            {
                _processingDialog?.Show(progress);
                try
                {
                    // Cancel in the progress dialog stops it; the core deletes the partial file.
                    using (progress.Token.Register(run.Cancel))
                        await Task.Run(run.Wait, CancellationToken.None);
                }
                finally
                {
                    _processingDialog?.Close();
                }
                // A report the core made that the observer could not handle was caught at the boundary and kept:
                // said here, as a run's is, or a line of the strip's would be missing with no reason.
                if (run.ObserverException is { } failure) Log.Error(StreamsRun.UnhandledReport + failure.Message);
                try
                {
                    result = run.GetResult();
                }
                catch (TmdqException e)
                {
                    // The core could not give the result: said, not thrown out of the command to the crash report.
                    ReportError("ERROR: Strip DQM/DQE Header: " + e.Message);
                    return null;
                }
            }
            // The core's own lines (a channel each and the file, or why it stopped) are in the log already.
            if (result.Canceled) Report("Strip canceled; the partial file was deleted.", LogLevel.Warning);
            else if (!result.Succeeded) Report("ERROR: Strip DQM/DQE Header: " + result.Error, LogLevel.Error);
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The strip's reports, which come on the core's thread, posted to the log and the progress dialog on
    /// the thread that made it, in order.</summary>
    private sealed class StripObserver(SessionLog log, ProcessingViewModel progress) : IRunObserver
    {
        private readonly SessionLog _log = log;
        private readonly ProcessingViewModel _progress = progress;
        private readonly UiPoster _ui = new();

        public void OnLog(string message) => _ui.Post(() => _log.Add(message));

        public void OnError(string message) => _ui.Post(() => _log.Error(message));

        public void OnProgress(int percent) => _ui.Post(() => _progress.Progress = percent);
    }
}
