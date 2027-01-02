using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using Avalonia.Threading;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Streams;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views;
using TmDq.App.Views.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// Open to chart, end to end: open a recording, process its first PCM channel with the Frame Sync Lock defaults
/// through the native core, and show the lock percentage (plan step 3.4 built this first). The committed PRN
/// sample's first PCM channel is 13, "CH-01 PRN 15 5M", whose numbers with these settings the managed tests already
/// pin (116 one-second windows, mean 93.735278 %), so the app is held to a known answer, and to the core's own
/// result for the same run. One class on purpose: a test here points TMDQ_CORE_DLL elsewhere, and xunit runs a
/// class's tests one at a time (and the classes of <see cref="NativeCoreCollection"/> one at a time with it).
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class OpenToChartTests
{

    [AvaloniaFact]
    public async Task OpeningTheSampleShowsItsFirstChannelsLockPercentage()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Repo.Prn);

        PlotSeries s = Assert.Single(PlotFixtures.Locks(vm));
        Assert.Equal("CH-01 PRN 15 5M", s.StreamLabel);
        Assert.Equal(13, s.StreamOrder);
        Assert.Equal(116, s.Y.Length);
        Assert.Equal(116, s.X.Length);
        Assert.Equal(93.735278, s.Y.Average(), 6);
        Assert.Equal(0.0, s.Y.Min());
        Assert.Equal(100.0, s.Y.Max());
        Assert.False(vm.IsBusy);
        // The bar's sentence: that it finished and how many streams. Its numbers are on the plot and in the log.
        Assert.Equal(("Finished processing prn_testfile, sample.ch10: 1 stream.", LogLevel.Success),
                     (vm.Status, vm.StatusLevel));
    }

    [AvaloniaFact]
    public async Task TheSeriesIsExactlyWhatTheCoreMakesForTheSameRun()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Repo.Prn);
        PlotSeries s = Assert.Single(PlotFixtures.Locks(vm));

        // The same run straight through TmDq.Core, with the settings written out here rather than taken from the app.
        NativeCore.EnsureLoaded();
        Ch10File file = Ch10File.Open(Repo.Prn);
        var config = new StreamConfig
        {
            PcmChannelId = 13, Label = "CH-01 PRN 15 5M", Mode = StreamMode.FrameSyncLock, SyncPattern = "334AABBF",
            SyncMask = "FFFFFFFF", BitsInMinorFrame = 32767, SamplePeriod = SamplePeriod.OneSecond,
        };
        var collector = new Collector();
        using (ProcessingRun run = ProcessingRun.Start(
                   new RunRequest(Repo.Prn, file.DefaultTimeChannel, new[] { config }), collector))
            run.Wait();
        ProcessedStream direct = Assert.Single(collector.Results);
        // The plot's values are the core's, one point a window.
        Assert.Equal(direct.LockPercent, s.Y);
        Assert.Equal(direct.TimesSec.Length, s.X.Length);
    }

    private sealed class Collector : IRunObserver
    {
        public List<ProcessedStream> Results { get; } = new();
        public void OnStreamCompleted(StreamResult result)
        {
            using (result) lock (Results) Results.Add(result.ToProcessed());
        }
    }

    [AvaloniaFact]
    public async Task BusyIsSetForTheRunOnly()
    {
        // The progress itself is the dialog's (ProcessingTests.TheProgressDialogIsUpForTheRunAndShowsTheCoresProgress).
        var vm = new MainWindowViewModel();
        var busy = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsBusy)) busy.Add(vm.IsBusy);
        };
        await vm.LoadAsync(Repo.Prn);

        Assert.Equal(new[] { true, false }, busy);
    }

    [AvaloniaFact]
    public async Task AFileThatIsNotARecordingSaysSoAndShowsNothing()
    {
        string junk = TempFiles.NewPath("app-junk", ".ch10");
        File.WriteAllBytes(junk, new byte[4096]);
        using var temp = new TempScope(junk);
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(junk);
        Assert.Null(Startup.FirstLockSeries(vm.Plot));
        Assert.False(vm.IsBusy);
        Assert.StartsWith(Path.GetFileName(junk) + " could not be opened: ", vm.Status);
    }

    [AvaloniaFact]
    public async Task DefaultsThatFindNoSyncSayWhichStreamAndWhyAndShowNothing()
    {
        // step_cal's PCM channel is a Receiver SNR stream (FE6B2840, 800-bit frames): the PRN15 defaults find nothing.
        string stepCal = Repo.StepCal;
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(stepCal);
        Assert.Null(Startup.FirstLockSeries(vm.Plot));
        Assert.False(vm.IsBusy);

        // The reason is the core's own, as the core gives it for the same run.
        NativeCore.EnsureLoaded();
        Ch10File file = Ch10File.Open(stepCal);
        var errors = new ErrorCollector();
        using (ProcessingRun run = ProcessingRun.Start(new RunRequest(stepCal, file.DefaultTimeChannel,
                   new[] { FirstChannelRun.DefaultStream(file.PcmChannels[0]) }), errors))
            run.Wait();
        Assert.NotEmpty(errors.Errors);
        Assert.Equal($"{file.PcmChannels[0].Name} (channel 26): {string.Join(" ", errors.Errors)}", vm.Status);
    }

    private sealed class ErrorCollector : IRunObserver
    {
        public List<string> Errors { get; } = new();
        public void OnError(string message) { lock (Errors) Errors.Add(message); }
    }

    [AvaloniaFact]
    public async Task ARecordingWithNoPcmChannelSaysSo()
    {
        // step_cal with its one PCM channel disabled in TMATS (R-1\CHE-27:T -> F), a same-length edit, so no packet
        // length or checksum moves (the native reader's tests make the same edit). The file still opens: it simply
        // offers nothing to process, which must be said, not crash the app on an empty channel list.
        byte[] bytes = File.ReadAllBytes(Repo.StepCal);
        byte[] from = System.Text.Encoding.ASCII.GetBytes(@"R-1\CHE-27:T;"),
               to = System.Text.Encoding.ASCII.GetBytes(@"R-1\CHE-27:F;");
        int at = IndexOf(bytes, from);
        Assert.True(at >= 0 && IndexOf(bytes, from, at + 1) < 0,
                    "the channel-enabled key is not in the recording exactly once");
        to.CopyTo(bytes, at);
        string copy = TempFiles.NewPath("app-nopcm", ".ch10");
        File.WriteAllBytes(copy, bytes);
        using var temp = new TempScope(copy);
        NativeCore.EnsureLoaded();
        Assert.Empty(Ch10File.Open(copy).PcmChannels);
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(copy);
        Assert.Null(Startup.FirstLockSeries(vm.Plot));
        Assert.False(vm.IsBusy);
        Assert.Equal(Path.GetFileName(copy) + " has no PCM channel to process.", vm.Status);
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start = 0)
    {
        for (int i = start; i <= haystack.Length - needle.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && haystack[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }

    [AvaloniaFact]
    public async Task AFailedLoadLeavesThePreviousRecordingsSeriesWhereTheyWere()
    {
        // Open stacks, so a recording that fails is one that was not added: what was on the plot is still there, and
        // the status says which one failed.
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Repo.Prn);
        var first = Startup.FirstLockSeries(vm.Plot);
        Assert.NotNull(first);
        string title = vm.Plot.Title;
        await vm.LoadAsync(Repo.StepCal);
        Assert.Same(first, Startup.FirstLockSeries(vm.Plot));
        Assert.True(vm.Plot.HasData);
        Assert.Equal(title, vm.Plot.Title);
        Assert.Equal(LogLevel.Error, vm.StatusLevel);
    }

    [Fact]
    public async Task TheRunReportsTheCoresProgressToTheCaller()
    {
        // A recorder that keeps every report as it arrives (Progress<T> would post them to a context instead).
        var reports = new List<int>();
        var recorder = new SyncProgress(p => { lock (reports) reports.Add(p); });
        Ch10File file = await StreamsRun.OpenAsync(Repo.Prn);
        using RunOutcome outcome = await StreamsRun.RunAsync(FirstChannelRun.Request(Repo.Prn, file), recorder,
                                                             cancel: TestContext.Current.CancellationToken);
        Assert.Equal(116, outcome.Results[0].LockPercent.Length);
        // The core's reader reports 100 once at the end of every run; the view model sets 100 itself as well, so
        // only this shows the core's reports reach the caller.
        Assert.Contains(100, reports);
        Assert.All(reports, p => Assert.InRange(p, 0, 100));
    }

    private sealed class SyncProgress : IProgress<int>
    {
        private readonly Action<int> _report;
        public SyncProgress(Action<int> report) => _report = report;
        public void Report(int value) => _report(value);
    }

    [AvaloniaFact]
    public async Task AMissingNativeCoreIsReportedNotThrown()
    {
        string? before = Environment.GetEnvironmentVariable("TMDQ_CORE_DLL");
        Environment.SetEnvironmentVariable("TMDQ_CORE_DLL",
                                           Path.Combine(Path.GetTempPath(), "tmdq-no-such-core", "tmdq_core.dll"));
        try
        {
            var vm = new MainWindowViewModel();
            await vm.LoadAsync(Repo.Prn);
            Assert.Null(Startup.FirstLockSeries(vm.Plot));
            Assert.False(vm.IsBusy);
            Assert.StartsWith("The processing core could not be loaded: ", vm.Status);
            Assert.Equal((vm.Status, Models.Logging.LogLevel.Error),
                         (vm.Log.Entries[^1].Text, vm.Log.Entries[^1].Level));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMDQ_CORE_DLL", before);
        }
    }

    [AvaloniaFact]
    public async Task OpenAsksThePickerAndACancelChangesNothing()
    {
        var picker = new FakeRecordingPicker();
        var vm = new MainWindowViewModel(new MainWindowServices { Picker = picker });
        string status = vm.Status;
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(1, picker.Asked);
        Assert.Null(Startup.FirstLockSeries(vm.Plot));
        Assert.Equal(status, vm.Status);
    }

    [AvaloniaFact]
    public async Task OpenProcessesTheChosenRecording()
    {
        var vm = new MainWindowViewModel(new MainWindowServices { Picker = new FakeRecordingPicker(Repo.Prn) });
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(116, Startup.FirstLockSeries(vm.Plot)?.Y.Length);
    }

    [AvaloniaFact]
    public async Task OpenIsDisabledWhileARecordingIsProcessedAndASecondLoadIsIgnored()
    {
        var vm = new MainWindowViewModel(new MainWindowServices { Picker = new FakeRecordingPicker(Repo.Prn) });
        Assert.True(vm.OpenCommand.CanExecute(null));
        Task first = vm.LoadAsync(Repo.Prn);
        Assert.True(vm.IsBusy);
        Assert.False(vm.OpenCommand.CanExecute(null));
        await vm.LoadAsync(Repo.StepCal);   // ignored: returns at once
        Assert.True(vm.IsBusy);
        await first;
        Assert.True(vm.OpenCommand.CanExecute(null));
        Assert.Equal(13, Startup.FirstLockSeries(vm.Plot)?.StreamOrder);
    }

    [AvaloniaFact]
    public void WithoutAPickerOpenIsUnavailable()
    {
        Assert.False(new MainWindowViewModel().OpenCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task TheChartDrawsTheSeriesOnceItIsProcessed()
    {
        (MainWindow window, MainWindowViewModel vm) = Frames.ShowMain();
        using var closing = new Closing(window);
        PlotChart chart = window.FindControl<PlotView>("PlotView")!.Chart;
        Assert.Same(vm.Plot, chart.Plot);
        Rect area = Frames.InWindow(chart, window);
        Rect plot = new Rect(area.X + chart.PlotArea.X + 2, area.Y + chart.PlotArea.Y + 2, chart.PlotArea.Width - 4,
                             chart.PlotArea.Height - 4);

        // The series are drawn in color; the grid, the axes and the background are grays.
        static int Colored(ILockedFramebuffer fb, Rect r)
        {
            int n = 0;
            for (int y = (int)r.Top; y < (int)r.Bottom; y++)
                for (int x = (int)r.Left; x < (int)r.Right; x++)
                {
                    uint p = Frames.Pixel(fb, x, y);
                    int red = (int)(p >> 16) & 0xFF, green = (int)(p >> 8) & 0xFF, blue = (int)p & 0xFF;
                    if (Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue)) > 30) n++;
                }
            return n;
        }
        int before;
        using (ILockedFramebuffer fb = Frames.Capture(window).Lock())
            before = Colored(fb, plot);

        await vm.LoadAsync(Repo.Prn);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Plot.HasData);
        Assert.Equal("prn_testfile, sample", vm.Plot.Title);
        int after;
        using (ILockedFramebuffer fb = Frames.Capture(window).Lock())
            after = Colored(fb, plot);

        // An empty chart is its grid with nothing plotted; 116 points across the plot are a line hundreds of pixels
        // long.
        Assert.Equal(0, before);
        Assert.True(after > 500, $"only {after} pixels of the plot were drawn");
    }

    [Fact]
    public void TheDefaultsComeFromTheHeader()
    {
        string header = File.ReadAllText(Repo.File(Path.Combine("src", "core", "include", "constants.h")));
        string Text(string name) => Regex.Match(header, name + @"\s*=\s*""([0-9A-Fa-f]+)""").Groups[1].Value;
        int Number(string name) =>
            int.Parse(Regex.Match(header, @"int\s+" + name + @"\s*=\s*(\d+)\s*;").Groups[1].Value,
                      CultureInfo.InvariantCulture);
        Assert.Equal(FrameSyncDefaults.Pattern, Text("kDefaultFrameSyncLockPattern"));
        Assert.Equal(FrameSyncDefaults.Mask, Text("kDefaultFrameSyncMask"));
        Assert.Equal(FrameSyncDefaults.BitsInMinorFrame, Number("kDefaultFrameSyncLockBits"));
    }

    [Fact]
    public void TheDefaultStreamCarriesTheDefaultsAndTheChannel()
    {
        StreamConfig c = FirstChannelRun.DefaultStream(new ChannelInfo(13, "CH-01 PRN 15 5M", 5_000_000));
        Assert.Equal(13, c.PcmChannelId);
        Assert.Equal("CH-01 PRN 15 5M", c.Label);
        Assert.Equal(StreamMode.FrameSyncLock, c.Mode);
        Assert.Equal("334AABBF", c.SyncPattern);
        Assert.Equal("FFFFFFFF", c.SyncMask);
        Assert.Equal(32767, c.BitsInMinorFrame);
        Assert.Equal(SamplePeriod.OneSecond, c.SamplePeriod);
        Assert.False(c.Randomized);
        Assert.False(c.Inverted);
        Assert.Equal(0.0, c.DataRateMbps);   // the rate TMATS declares
    }

    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { @"C:\rec\a.ch10" }, @"C:\rec\a.ch10")]
    [InlineData(new[] { "--verbose", @"C:\rec\a.ch10", "b.ch10" }, @"C:\rec\a.ch10")]
    [InlineData(new[] { "", "  ", "-x" }, null)]
    public void TheCommandLinesFirstNonOptionIsTheRecording(string[] args, string? expected)
    {
        Assert.Equal(expected, Startup.RecordingFromArguments(args));
    }

    [AvaloniaFact]
    public async Task AnExportedCsvOnTheCommandLineIsImportedAsRecentFilesAndADropImportIt()
    {
        // A CSV is imported (this one is not there, so the import fails, which is all this needs to see), not opened.
        var vm = new MainWindowViewModel();

        await Startup.OpenAsync(vm, @"C:\exports\flight.csv");

        Assert.Contains(vm.Log.Entries, e => e.Text == "Importing CSV: flight.csv");
        Assert.DoesNotContain(vm.Log.Entries, e => e.Text.StartsWith("Opening: ", StringComparison.Ordinal));

        // A recording is opened as one.
        string missing = Path.Combine(Path.GetTempPath(), "no such recording.ch10");
        await Startup.OpenAsync(vm, missing);
        Assert.Single(vm.Log.Entries, e => e.Text.StartsWith("Importing CSV: ", StringComparison.Ordinal));
        Assert.Contains(vm.Log.Entries, e => e.Text == "Opening: no such recording.ch10");
    }

    [Fact]
    public void ARecordingThatCannotBeReadForItsSizeIsTheRecordingThatFailedNotTheCore()
    {
        // Read after the core opened it: a file gone (or locked) since is a FileNotFoundException, which the window
        // took for the core missing ("The processing core could not be loaded").
        string gone = Path.Combine(Path.GetTempPath(), "gone since it was opened.ch10");
        RecordingException e = Assert.Throws<RecordingException>(() => StreamsRun.FileSize(gone));
        Assert.StartsWith("gone since it was opened.ch10 could not be read: ", e.Message, StringComparison.Ordinal);
        Assert.IsType<FileNotFoundException>(e.InnerException);
        Assert.Equal(new FileInfo(Repo.Prn).Length, StreamsRun.FileSize(Repo.Prn));
    }

    [Fact]
    public void TheSmokeReportSaysWhatHappenedInOneLine()
    {
        var vm = new MainWindowViewModel();
        Assert.Equal("failed | Open a Chapter 10 recording.", Startup.SmokeReport(vm));
    }

    [AvaloniaFact]
    public async Task TheSmokeRunExitsZeroAndWritesTheReportWhenTheStreamIsProcessed()
    {
        string file = TempFiles.NewPath("smoke", ".txt");
        using var temp = new TempScope(file);
        var vm = new MainWindowViewModel();
        Assert.Equal(0, await Startup.RunSmokeAsync(vm, Repo.Prn, file));
        Assert.Equal(Startup.SmokeReport(vm) + Environment.NewLine + Startup.SmokeFrame() + Environment.NewLine,
                     File.ReadAllText(file));
        Assert.StartsWith("ok samples=116 ", File.ReadAllText(file));
        // The second line: where a crash report would place this frame. The tests run from IL, so an IL offset; the
        // release (Native AOT) gives an offset in the exe, which deploy\build_package.ps1 requires of it.
        Assert.Matches(@"\ncrash-report frame: IL_[0-9a-f]{4}\r?\n$", File.ReadAllText(file));
    }

    [AvaloniaFact]
    public async Task TheSmokeRunExitsOneAndStillReportsWhenTheRecordingIsNotProcessed()
    {
        string junk = TempFiles.NewPath("smoke-junk", ".ch10"), file = TempFiles.NewPath("smoke", ".txt");
        File.WriteAllText(junk, "not a recording");
        using var temp = new TempScope(junk, file);
        var vm = new MainWindowViewModel();
        Assert.Equal(1, await Startup.RunSmokeAsync(vm, junk, file));
        Assert.StartsWith("failed | ", File.ReadAllText(file));
    }

    [AvaloniaFact]
    public async Task TheSmokeRunWithAReportPathItCannotWriteExitsTwoNotCrashes()
    {
        // The report goes into a folder that is not there: the write throws, and that must be the exit code, not an
        // exception out of the window's Opened handler (an async void, where it would end the process unreported).
        string unwritable = Path.Combine(TempFiles.NewPath("smoke-nofolder"), "report.txt");
        var vm = new MainWindowViewModel();
        Assert.Equal(2, await Startup.RunSmokeAsync(vm, Repo.Prn, unwritable));
        Assert.False(File.Exists(unwritable));
    }

    [AvaloniaFact]
    public async Task TheSmokeRunNeverWritesOverAFileThatIsThere()
    {
        string junk = TempFiles.NewPath("smoke-junk", ".ch10"), file = TempFiles.NewPath("smoke", ".txt");
        File.WriteAllText(junk, "not a recording");
        File.WriteAllText(file, "someone's");
        using var temp = new TempScope(junk, file);
        Assert.Equal(Startup.ExitNoReport, await Startup.RunSmokeAsync(new MainWindowViewModel(), junk, file));
        Assert.Equal("someone's", File.ReadAllText(file));
    }

    [AvaloniaFact]
    public async Task TheSmokeReportOfAProcessedRecordingCarriesItsNumbers()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Repo.Prn);
        string report = Startup.SmokeReport(vm);
        Assert.StartsWith("ok samples=116 mean=93.735 channel=13 | Finished processing prn_testfile, sample.ch10: ",
                          report);
        string file = TempFiles.NewPath("smoke", ".txt");
        using var temp = new TempScope(file);
        Startup.WriteSmokeReport(file, vm);
        Assert.Equal(report + Environment.NewLine + Startup.SmokeFrame() + Environment.NewLine, File.ReadAllText(file));
    }
}
