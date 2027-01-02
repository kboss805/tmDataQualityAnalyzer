using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Models.Streams;
using TmDq.App.Platform;
using TmDq.App.Services;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Converters;
using TmDq.App.Views.Dialogs;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// Non-linear step calibration (plan step 4.6, US5.3): Extract Calibration, Apply
/// Cal in the Receiver SNR setup dialog and its report, and the time channel chosen in Configure Streams reaching the
/// extraction. The extraction itself is the core's, held to the core's own answers by the managed library's tests;
/// these hold what the dialogs do with it, against step_cal, as v2.x's stream setup cases did.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class CalibrationDialogTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("cal");

    public CalibrationDialogTests()
    {
        NativeCore.EnsureLoaded();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);


    private static string Shipped(string name) => Path.Combine(Repo.Root, "settings", "rcvr_cals", name);

    /// <summary>step_cal's stream as recorded: channel 26, the receiver frame sync, 800-bit frames at 0.8 Mbps.
    /// </summary>
    private static CalibrationBase StepCalBase(double rate = 0.8) =>
        new(1, 26, "FE6B2840", "", 800, false, false, rate, true, "", 16, 3);

    private static readonly int[] CalibratedWords = { 0, 1, 2, 6, 7, 8, 12, 13, 14, 15, 16, 17 };

    /// <summary>A run whose result the core cannot hand back (audit B4): it starts, runs, and throws on GetResult.
    /// </summary>
    private sealed class ResultlessRunner : ICalibrationRunner
    {
        public int Disposed;

        public ICalibrationRunning Start(CalibrationRequest request, IRunObserver observer) => new Running(this);

        private sealed class Running(ResultlessRunner owner) : ICalibrationRunning
        {
            public bool IsRunning => true;
            public void Cancel() { }
            public void Wait() { }
            public Exception? ObserverException => null;
            public CalibrationResult GetResult() =>
                throw new TmdqException(Status.Internal, "out of memory in the core");
            public void Dispose() => owner.Disposed++;
        }
    }

    /// <summary>A run whose observer threw (audit B4): the core kept the exception, and asking for the result would
    /// fail the test, because the view model must not get that far.</summary>
    private sealed class ObserverFailedRunner : ICalibrationRunner
    {
        public int Disposed;

        public ICalibrationRunning Start(CalibrationRequest request, IRunObserver observer) => new Running(this);

        private sealed class Running(ObserverFailedRunner owner) : ICalibrationRunning
        {
            public bool IsRunning => true;
            public void Cancel() { }
            public void Wait() { }
            public Exception? ObserverException => new InvalidOperationException("the observer broke");
            public CalibrationResult GetResult() => throw new InvalidOperationException("the result was asked for");
            public void Dispose() => owner.Disposed++;
        }
    }

    private sealed class FakeCalFiles : ICalibrationFilePicker
    {
        public readonly List<(string Kind, string? Folder)> Asked = new();
        public readonly Queue<string?> Answers = new();

        public Task<string?> OpenStepFileAsync(string? folder)
        {
            Asked.Add(("step", folder));
            return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : null);
        }

        public Task<string?> OpenCalibrationRecordingAsync(string? folder)
        {
            Asked.Add(("cal", folder));
            return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : null);
        }
    }

    // ---- Extract Calibration's state ------------------------------------------------------------------------------

    [Fact]
    public void TheDialogOpensOnTheStreamsStepFileElseTheShippedOne()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        Assert.Equal("Extract Calibration", ExtractCalibrationViewModel.Title);
        Assert.Equal(("default.toml", "✓ 11 steps parsed (loaded automatically).", CalibrationStatusKind.Ok),
                     (vm.StepName, vm.StepStatus, vm.StepKind));
        Assert.Equal(("", "No file selected.", CalibrationStatusKind.Pending), (vm.CalName, vm.CalStatus, vm.CalKind));
        Assert.Equal((0m, 0m), (vm.ClipStart, vm.ClipEnd));
        Assert.False(vm.CanAccept);
        Assert.False(vm.OkCommand.CanExecute(null));
        Assert.Null(vm.Extraction);   // nothing to extract until a recording is chosen

        // The file the stream last used, when it is there.
        var rasa = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, Shipped("RASA.toml"));
        Assert.Equal(("RASA.toml", "✓ 8 steps parsed (loaded automatically)."), (rasa.StepName, rasa.StepStatus));
        var gone = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, Path.Combine(_dir, "gone.toml"));
        Assert.Equal("default.toml", gone.StepName);
        var none = new ExtractCalibrationViewModel(StepCalBase(), null, null);
        Assert.Equal(("", "No file selected.", CalibrationStatusKind.Pending),
                     (none.StepName, none.StepStatus, none.StepKind));
    }

    [Fact]
    public async Task AResultTheCoreCannotHandBackIsACrossNotAProcessingThatNeverEnds()
    {
        var progress = new FakeProgressDialog();
        var runner = new ResultlessRunner();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null)
            { ProgressDialog = progress, Runner = runner };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal((CalibrationStatusKind.Fail, "✗ out of memory in the core"), (vm.CalKind, vm.CalStatus));
        Assert.Equal((1, 1), (progress.Shown.Count, progress.Closed));   // the dialog went, and the status says why
        Assert.Equal(1, runner.Disposed);
        Assert.False(vm.CanAccept);
        Assert.Empty(vm.Profiles);
    }

    [Fact]
    public async Task ARunWhoseObserverThrewIsACrossThatSaysSoAndShowsNoResult()
    {
        var progress = new FakeProgressDialog();
        var runner = new ObserverFailedRunner();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null)
            { ProgressDialog = progress, Runner = runner };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal((CalibrationStatusKind.Fail, "✗ A report from the core could not be handled: the observer broke"),
                     (vm.CalKind, vm.CalStatus));
        Assert.Equal((1, 1), (progress.Shown.Count, progress.Closed));
        Assert.Equal(1, runner.Disposed);
        Assert.False(vm.CanAccept);
        Assert.Empty(vm.Profiles);
    }

    [Fact]
    public async Task AStepFileThatCannotBeReadIsACrossAndHoldsTheExtractionBack()
    {
        string bad = Path.Combine(_dir, "bad.toml");
        File.WriteAllText(bad, "this is not = [ a step file");
        var progress = new FakeProgressDialog();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, bad) { ProgressDialog = progress };
        Assert.Equal(("bad.toml", CalibrationStatusKind.Fail), (vm.StepName, vm.StepKind));
        Assert.StartsWith("✗ ", vm.StepStatus);
        Assert.Empty(vm.ToRequest().Steps);

        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(("Select a valid step cal file to process this recording.", CalibrationStatusKind.Pending),
                     (vm.CalStatus, vm.CalKind));
        Assert.Empty(progress.Shown);
        Assert.False(vm.CanAccept);

        // A good one chosen by hand extracts at once, and does not say it was loaded automatically.
        await vm.LoadStepFileAsync(Shipped("default.toml"));
        Assert.Equal("✓ 11 steps parsed.", vm.StepStatus);
        Assert.Equal("✓ Calibrated 12 of 48 channel(s).", vm.CalStatus);
        Assert.True(vm.CanAccept);

        // A bad one after a good one: its steps are gone, and so is the calibration made with them.
        await vm.LoadStepFileAsync(bad);
        Assert.Empty(vm.ToRequest().Steps);
        Assert.Empty(vm.Profiles);
        Assert.False(vm.CanAccept);
    }

    [Fact]
    public async Task AnExtractionThatCalibratesNothingIsACrossAndHoldsOk()
    {
        // Thirty levels in the step file against eleven in the recording: no channel resolves them all.
        string many = Path.Combine(_dir, "many.toml");
        File.WriteAllText(many, string.Concat(Enumerable.Range(0, 30).Select(i => $"[[Step]]\ndb = {2 * i}.0\n\n")));
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, many)
            { ProgressDialog = new FakeProgressDialog() };
        Assert.Equal("✓ 30 steps parsed (loaded automatically).", vm.StepStatus);
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(("✗ Calibrated 0 of 48 channel(s).", CalibrationStatusKind.Fail), (vm.CalStatus, vm.CalKind));
        Assert.Empty(vm.Profiles);
        Assert.False(vm.CanAccept);
    }

    [Fact]
    public async Task TheCalibrationRecordingIsExtractedWithTheProgressDialogUp()
    {
        var progress = new FakeProgressDialog();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null) { ProgressDialog = progress };
        int closed = 0, okTold = 0;
        vm.CloseRequested += (_, _) => closed++;
        vm.OkCommand.CanExecuteChanged += (_, _) => okTold++;
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.True(okTold > 0);   // the OK button is told it may now be pressed
        Assert.Equal(("step_cal, example.ch10", Repo.StepCal), (vm.CalName, vm.CalPath));
        Assert.Equal(new[] { ExtractCalibrationViewModel.ProcessingText }, progress.Shown);
        Assert.Equal(1, progress.Closed);
        Assert.Equal(("✓ Calibrated 12 of 48 channel(s).", CalibrationStatusKind.Ok), (vm.CalStatus, vm.CalKind));
        Assert.Equal(CalibratedWords, vm.Profiles.Select(p => p.WordIndex));
        Assert.All(vm.Profiles, p => Assert.True(p.Valid));
        Assert.Contains("Applied non-linear calibration to 12 of 48 channel(s).", vm.Report);
        Assert.True(vm.CanAccept);
        Assert.True(vm.OkCommand.CanExecute(null));
        vm.OkCommand.Execute(null);
        Assert.Equal((true, 1), (vm.Accepted, closed));

        // A recording that then fails takes the calibration, and its report, away with it.
        string notRecording = Path.Combine(_dir, "not.ch10");
        File.WriteAllText(notRecording, "not a recording");
        await vm.LoadCalibrationAsync(notRecording);
        Assert.Equal(CalibrationStatusKind.Fail, vm.CalKind);
        Assert.Empty(vm.Profiles);
        Assert.Equal("", vm.Report);
        Assert.False(vm.CanAccept);

        var canceled = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        canceled.CancelCommand.Execute(null);
        Assert.False(canceled.Accepted);
    }

    public static IEnumerable<object[]> Unreadable() => new[]
    {
        new object[] { StepCalBase() with { SyncPattern = "XYZ" }, "Invalid frame sync pattern 'XYZ'." },
        new object[] { StepCalBase() with { SyncMask = "GG" }, "Invalid frame sync mask 'GG'." },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task ASettingThatCannotBeReadIsACrossBeforeAnythingStarts(CalibrationBase calibrationBase, string why)
    {
        var progress = new FakeProgressDialog();
        var vm = new ExtractCalibrationViewModel(calibrationBase, Repo.Root, null) { ProgressDialog = progress };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(("✗ " + why, CalibrationStatusKind.Fail), (vm.CalStatus, vm.CalKind));
        Assert.Empty(progress.Shown);
        Assert.False(vm.CanAccept);
        Assert.Empty(vm.Profiles);
    }

    [Fact]
    public async Task AFileThatIsNotARecordingOrNoSyncPatternIsACross()
    {
        string notRecording = Path.Combine(_dir, "notes.ch10");
        File.WriteAllText(notRecording, "not a recording");
        var progress = new FakeProgressDialog();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null) { ProgressDialog = progress };
        await vm.LoadCalibrationAsync(notRecording);
        Assert.Equal(CalibrationStatusKind.Fail, vm.CalKind);
        // the file is named, then the core's reason
        Assert.StartsWith("✗ notes.ch10 could not be opened: ", vm.CalStatus, StringComparison.Ordinal);
        Assert.False(vm.CanAccept);
        Assert.Empty(progress.Shown);   // over before it started: no progress dialog flashes up

        // Without a frame sync pattern, the recording is not even taken.
        var noSync = new ExtractCalibrationViewModel(StepCalBase() with { SyncPattern = "  " }, Repo.Root, null);
        await noSync.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal("✗ Set a frame sync pattern before loading the calibration file.", noSync.CalStatus);
        Assert.Equal("", noSync.CalName);
        var files = new FakeCalFiles();
        files.Answers.Enqueue(Repo.StepCal);
        var noSyncBrowse = new ExtractCalibrationViewModel(StepCalBase() with { SyncPattern = "  " }, Repo.Root, null,
                                                           files);
        await noSyncBrowse.BrowseCalCommand.ExecuteAsync(null);
        Assert.Empty(files.Asked);   // refused before the file dialog
        Assert.Equal("✗ Set a frame sync pattern before loading the calibration file.", noSyncBrowse.CalStatus);
    }

    [Theory]
    [InlineData(true, false, false, true)]    // as recorded
    [InlineData(false, false, false, false)]  // the other byte order
    [InlineData(true, true, false, false)]    // inverted
    [InlineData(true, false, true, false)]    // derandomized
    public async Task OnlyTheRecordingsOwnByteOrderInversionAndRandomizationCalibrate(
        bool swap, bool inverted, bool randomized, bool calibrates)
    {
        var vm = new ExtractCalibrationViewModel(
            StepCalBase() with { SwapBytes = swap, Inverted = inverted, Randomized = randomized },
            Repo.Root, null) { ProgressDialog = new FakeProgressDialog() };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(calibrates, vm.CanAccept);
        Assert.Equal(calibrates, vm.Profiles.Count > 0);
        Assert.Equal(calibrates ? CalibrationStatusKind.Ok : CalibrationStatusKind.Fail, vm.CalKind);
    }

    private static double RecordingSecondsIn(string status)
    {
        const string marker = "exceed the recording (";
        int at = status.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return double.Parse(status[at..status.IndexOf(" s)", at, StringComparison.Ordinal)],
                            CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task ClipsBeyondTheRecordingAreIgnoredAndSaySoAtTheStreamsDataRate()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null)
            { ProgressDialog = new FakeProgressDialog() };
        vm.ClipStart = 500m;
        vm.ClipEnd = 1000m;   // no recording yet: nothing extracted
        Assert.Null(vm.Extraction);
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(CalibrationStatusKind.Warn, vm.CalKind);
        Assert.StartsWith("⚠ Clip Start + Clip End (1500.0 s) exceed the recording (", vm.CalStatus);
        Assert.EndsWith(" s) - clips ignored. Calibrated 12 of 48 channel(s).", vm.CalStatus);
        Assert.Matches(@"exceed the recording \(\d+\.\d s\)", vm.CalStatus);   // to one decimal, as v2.14.2 gave it
        double atRate = RecordingSecondsIn(vm.CalStatus);
        Assert.InRange(atRate, 60, 70);
        vm.ClipStart = 0m;
        await vm.Extraction!;
        Assert.StartsWith(vm.CalStatus[2..vm.CalStatus.IndexOf(" Calibrated", StringComparison.Ordinal)] + "\n\n",
                          vm.Report);
        Assert.True(vm.CanAccept);   // still calibrated, over the whole recording

        // The recording's length follows the stream's rate: at half the rate it is twice as long.
        var half = new ExtractCalibrationViewModel(StepCalBase(0.4), Repo.Root, null)
            { ProgressDialog = new FakeProgressDialog(), ClipEnd = 1000m };
        await half.LoadCalibrationAsync(Repo.StepCal);
        Assert.InRange(RecordingSecondsIn(half.CalStatus) / atRate, 1.8, 2.2);

        // A change of either clip extracts again: each is held on its own.
        vm.ClipEnd = 0m;
        await vm.Extraction!;
        Assert.Equal(CalibrationStatusKind.Ok, vm.CalKind);
        Assert.DoesNotContain("clips ignored", vm.Report);
        vm.ClipStart = 5m;
        await vm.Extraction!;
        Assert.Equal((5.0, 0.0), (vm.ToRequest().ClipStartSec, vm.ToRequest().ClipEndSec));
        Assert.Equal(CalibrationStatusKind.Ok, vm.CalKind);
        vm.ClipStart = 2000m;
        await vm.Extraction!;
        Assert.Equal(CalibrationStatusKind.Warn, vm.CalKind);
    }

    [Theory]
    [InlineData("5", true)]
    [InlineData(" 5.25 ", true)]
    [InlineData(".5", true)]
    [InlineData("1e2", true)]
    [InlineData("0", true)]
    [InlineData("100000", true)]
    [InlineData("-0.1", false)]
    [InlineData("100000.1", false)]
    [InlineData("5,5", false)]
    [InlineData("five", false)]
    [InlineData("1e99", false)]
    [InlineData("", false)]
    public void AClipIsTakenOnlyWhenItsTextIsANumberFromZeroToTheMaximum(string text, bool valid)
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        vm.ClipStartText = text;
        Assert.Equal(valid, !vm.HasClipProblem);
        if (valid)
        {
            Assert.Equal(decimal.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture), vm.ClipStart);
            Assert.Equal("", vm.ClipProblemText);
        }
        else
        {
            Assert.Equal(0m, vm.ClipStart);   // the clip it had
            Assert.StartsWith("Clip Start ", vm.ClipProblemText);
        }
    }

    [Fact]
    public async Task ATextThatIsNoClipLeavesTheCalibrationAloneAndHoldsOkUntilItIsOne()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null)
            { ProgressDialog = new FakeProgressDialog() };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.True(vm.CanAccept);
        Task first = vm.Extraction!;
        vm.ClipEndText = "ten";
        Assert.Equal(("Clip End must be a number.", 0m), (vm.ClipProblemText, vm.ClipEnd));
        Assert.Same(first, vm.Extraction);   // nothing was extracted again
        Assert.Equal(CalibrationStatusKind.Ok, vm.CalKind);   // and the calibration is as it was
        Assert.False(vm.CanAccept);
        Assert.False(vm.OkCommand.CanExecute(null));
        vm.ClipEndText = "10";
        await vm.Extraction!;
        Assert.NotSame(first, vm.Extraction);
        Assert.True(vm.CanAccept);
        Assert.True(vm.OkCommand.CanExecute(null));
        Assert.Equal(10.0, vm.ToRequest().ClipEndSec);
    }

    [Fact]
    public void TheClipsAreShownToOneDecimalAndTypingThemDoesNotReformatThem()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        Assert.Equal(("0.0", "0.0"), (vm.ClipStartText, vm.ClipEndText));
        vm.ClipStart = 5m;
        vm.ClipEnd = 0.25m;
        Assert.Equal(("5.0", "0.25"), (vm.ClipStartText, vm.ClipEndText));   // a clip is not rounded to its display
        vm.ClipStartText = "7.";
        Assert.Equal((7m, "7."), (vm.ClipStart, vm.ClipStartText));
        vm.ClipStart = 7m;   // the same value again: neither moves
        Assert.Equal("7.0", vm.ClipStartText);
    }

    [Fact]
    public async Task TheExtractionIsAskedForWithTheBaseGivenAndTheTimeChannelIsUsed()
    {
        var calibrationBase = new CalibrationBase(7, 26, "FE6B2840", "FFFF0000", 800, true, true, 0.8, false,
                                                  Shipped("../receiver_params/RASA.toml"), 12, 3);
        // The listing stands in for the core: the stream's time channel 7 is one the calibration recording has, so it
        // is the one read.
        var recording = new RecordingChannels(new[] { new ChannelInfo(7, "TIME", 0) },
                                              new[] { new ChannelInfo(26, "PCM", 800000) }, 7);
        var vm = new ExtractCalibrationViewModel(calibrationBase, Repo.Root, null) { ReadChannels = _ => recording };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        CalibrationRequest r = vm.ToRequest();
        Assert.Equal((Repo.StepCal, 7, 26, "FE6B2840", "FFFF0000", 800),
                     (r.FileName, r.TimeChannelId, r.PcmChannelId, r.SyncPattern, r.SyncMask, r.BitsInMinorFrame));
        Assert.Equal((true, true, 0.8, false, 12, 3),
                     (r.Randomized, r.Inverted, r.DataRateMbps, r.SwapBytes, r.NumReceivers, r.ReceiverChannels));
        Assert.Equal((calibrationBase.ReceiverParamsToml, Repo.Root), (r.ReceiverParamsToml, r.AppRoot));
        Assert.Equal(11, r.Steps.Count);   // the shipped step file's levels
        // An empty mask and the default word map are left to the core.
        CalibrationRequest plain = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null).ToRequest();
        Assert.Equal(((string?)null, (string?)null), (plain.SyncMask, plain.ReceiverParamsToml));
        Assert.Equal(13, new ExtractCalibrationViewModel(StepCalBase() with { PcmChannelId = 13 }, Repo.Root, null)
                             .ToRequest().PcmChannelId);
        // The time channel only sets the reader's clock, and steps are found in elapsed time, so which one is read
        // cannot be seen in the outcome: the request is what holds it (and Configure Streams' choice reaching it,
        // below).
    }

    [Fact]
    public async Task CancelInTheProgressDialogStopsTheExtraction()
    {
        var progress = new FakeProgressDialog { OnShow = p => p.CancelCommand.Execute(null) };
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null) { ProgressDialog = progress };
        await vm.LoadCalibrationAsync(Repo.StepCal);
        Assert.Equal(1, progress.Closed);
        Assert.Equal(("✗ Calibration extraction canceled.", CalibrationStatusKind.Fail), (vm.CalStatus, vm.CalKind));
        Assert.Empty(vm.Profiles);
        Assert.False(vm.CanAccept);
    }

    [Fact]
    public async Task BrowseStartsInTheShippedStepFilesThenWhereItLastReadOne()
    {
        // A step file read: the step file's Browse starts in its folder from then on, and the recording's Browse too
        // until a recording has been read.
        var files = new FakeCalFiles();
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null, files)
            { ProgressDialog = new FakeProgressDialog() };
        Assert.True(vm.BrowseStepCommand.CanExecute(null));
        string mine = Path.Combine(_dir, "mine.toml");
        File.Copy(Shipped("TRC.toml"), mine);
        files.Answers.Enqueue(mine);
        await vm.BrowseStepCommand.ExecuteAsync(null);
        Assert.Equal(("step", (string?)Path.Combine(Repo.Root, "settings", "rcvr_cals")), files.Asked[0]);
        Assert.Equal(("mine.toml", "✓ 11 steps parsed."), (vm.StepName, vm.StepStatus));
        Assert.Equal(_dir, vm.Folders.FolderFor(FileDialog.StepFile));

        files.Answers.Enqueue(Repo.StepCal);
        await vm.BrowseCalCommand.ExecuteAsync(null);
        Assert.Equal(("cal", (string?)_dir), files.Asked[1]);
        Assert.Equal(CalibrationStatusKind.Ok, vm.CalKind);
        Assert.Equal(Path.GetDirectoryName(Repo.StepCal), vm.Folders.FolderFor(FileDialog.CalibrationRecording));

        await vm.BrowseStepCommand.ExecuteAsync(null);   // canceled: nothing changes
        await vm.BrowseCalCommand.ExecuteAsync(null);
        Assert.Equal(new[] { ("step", (string?)_dir), ("cal", (string?)Path.GetDirectoryName(Repo.StepCal)) },
                     files.Asked.Skip(2));
        Assert.Equal(Repo.StepCal, vm.CalPath);

        // A step file that does not parse, and a recording that cannot be opened, are not where Browse starts next.
        string bad = Path.Combine(_dir, "bad.toml"), notRecording = Path.Combine(_dir, "notes.ch10");
        File.WriteAllText(bad, "this is not = [ a step file");
        File.WriteAllText(notRecording, "not a recording");
        var failing = new FakeCalFiles();
        var unread = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null, failing)
            { ProgressDialog = new FakeProgressDialog() };
        failing.Answers.Enqueue(bad);
        await unread.BrowseStepCommand.ExecuteAsync(null);
        Assert.Equal(CalibrationStatusKind.Fail, unread.StepKind);
        failing.Answers.Enqueue(notRecording);
        await unread.BrowseCalCommand.ExecuteAsync(null);
        Assert.Equal(CalibrationStatusKind.Fail, unread.CalKind);
        Assert.Equal(((string?)null, (string?)null), (unread.Folders.FolderFor(FileDialog.StepFile),
                                                      unread.Folders.FolderFor(FileDialog.CalibrationRecording)));

        var noDialogs = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        Assert.False(noDialogs.BrowseStepCommand.CanExecute(null));
        Assert.False(noDialogs.BrowseCalCommand.CanExecute(null));
    }

    [Fact]
    public void EachStatusIsMarkedAndColoredByItsKind()
    {
        Assert.Equal(("✓ a", "⚠ a", "✗ a", "a"),
                     (ExtractCalibrationViewModel.Marked(CalibrationStatusKind.Ok, "a"),
                      ExtractCalibrationViewModel.Marked(CalibrationStatusKind.Warn, "a"),
                      ExtractCalibrationViewModel.Marked(CalibrationStatusKind.Fail, "a"),
                      ExtractCalibrationViewModel.Marked(CalibrationStatusKind.Pending, "a")));
        StatusLevel Of(CalibrationStatusKind k) => StatusPaint.Of(k);
        Assert.Equal((StatusLevel.Success, StatusLevel.Caution, StatusLevel.Critical, StatusLevel.Neutral),
                     (Of(CalibrationStatusKind.Ok), Of(CalibrationStatusKind.Warn), Of(CalibrationStatusKind.Fail),
                      Of(CalibrationStatusKind.Pending)));
    }

    // ---- Apply Calibration, in the Receiver SNR setup dialog ------------------------------------------------------

    private static StreamSetup StepCalRow(StreamMode mode = StreamMode.ReceiverChannelInfo) => new()
    {
        PcmChannelId = 26, Label = "CH-16 AGC STEP CALS 800K", Mode = mode, SettingsMode = mode, Process = true,
        TmatsDataRateMbps = 0.8, SyncPattern = "FE6B2840", BitsInMinorFrame = 800, DataRateMbps = 0.8,
    };

    [Fact]
    public async Task ApplyCalIsForAReceiverSnrStreamWithATimeChannelAndNoProblem()
    {
        var dialogs = new FakeStreamDialogs();
        var vm = new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, 1, true, dialogs);
        Assert.True(vm.CanApplyCal);
        Assert.True(vm.ApplyCalCommand.CanExecute(null));
        Assert.Equal(StreamSetupViewModel.ApplyCalTipText, vm.ApplyCalTip);
        Assert.Equal(("(none — using linear calibration)", false, 0),
                     (vm.CalibrationText, vm.IsCalibrated, vm.CalibratedChannels));

        Assert.False(new StreamSetupViewModel(StepCalRow(StreamMode.FrameSyncLock), null, Repo.Root, null, 1, true,
                                              dialogs).CanApplyCal);
        Assert.False(new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, 1, true, null).CanApplyCal);
        var noTime = new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, -1, true, dialogs);
        Assert.False(noTime.CanApplyCal);
        Assert.Equal("Select a Time Channel in the Configure Streams dialog before extracting calibration.",
                     noTime.ApplyCalTip);
        await noTime.ApplyCalCommand.ExecuteAsync(null);   // run anyway: it does nothing
        Assert.Empty(dialogs.Extracted);

        int told = 0;
        vm.ApplyCalCommand.CanExecuteChanged += (_, _) => told++;
        vm.SyncPattern = "";
        Assert.False(vm.CanApplyCal);
        Assert.False(vm.ApplyCalCommand.CanExecute(null));
        Assert.True(told > 0);
        Assert.Equal("Correct the settings above before extracting calibration.", vm.ApplyCalTip);
    }

    [Fact]
    public async Task ApplyCalExtractsWithTheSettingsAsTheyStandAndOkKeepsItsCalibration()
    {
        var dialogs = new FakeStreamDialogs();
        dialogs.OnExtract = async e =>
        {
            e.ProgressDialog = new FakeProgressDialog();
            await e.LoadStepFileAsync(Shipped("default.toml"));
            await e.LoadCalibrationAsync(Repo.StepCal);
            e.ClipStart = 2m;
            await e.Extraction!;
            e.ClipEnd = 1m;
            await e.Extraction!;
            e.OkCommand.Execute(null);
        };
        StreamSetup row = StepCalRow() with { StepTomlPath = Shipped("RASA.toml") };
        var vm = new StreamSetupViewModel(row, null, Repo.Root, null, 1, true, dialogs);
        vm.SyncPattern = " fe6b2840 ";
        vm.NumReceiversText = "16";
        var said = new List<string?>();
        vm.PropertyChanged += (_, args) => said.Add(args.PropertyName);
        await vm.ApplyCalCommand.ExecuteAsync(null);
        Assert.Contains(nameof(StreamSetupViewModel.CalibrationText), said);   // the label is told
        // The step file's folder is kept in the stream dialog's folders, for its next Extract Calibration; the
        // settings files keep their own.
        Assert.Equal(Path.GetDirectoryName(Shipped("default.toml")), vm.Folders.FolderFor(FileDialog.StepFile));
        Assert.Null(vm.Folders.FolderFor(FileDialog.FrameSyncFile));

        ExtractCalibrationViewModel e = Assert.Single(dialogs.Extracted);
        // Opened on the stream's last step file, with the settings as they stand, the time channel and the byte order.
        Assert.Equal(new CalibrationBase(1, 26, "FE6B2840", "FFFFFFFF", 800, false, false, 0.8, true, "", 16, 3),
                     e.Base);
        Assert.Equal(("12 channel(s) calibrated (non-linear)", true), (vm.CalibrationText, vm.IsCalibrated));
        Assert.Equal(new[] { ("Calibration Extracted", e.Report) }, dialogs.Reports);

        StreamSetup kept = vm.ToSetup();
        Assert.Equal(CalibratedWords, kept.Calibration.Select(p => p.WordIndex));
        Assert.Equal((Repo.StepCal, Shipped("default.toml"), 2.0, 1.0),
                     (kept.CalCh10Path, kept.StepTomlPath, kept.ClipStartSec, kept.ClipEndSec));

        // Opened again, it starts on the step file just used; canceled, it changes nothing.
        dialogs.OnExtract = e2 => { e2.CancelCommand.Execute(null); return Task.CompletedTask; };
        await vm.ApplyCalCommand.ExecuteAsync(null);
        Assert.Equal(Shipped("default.toml"), dialogs.Extracted[1].StepPath);
        Assert.Single(dialogs.Reports);
        Assert.Equal(12, vm.ToSetup().Calibration.Count);
    }

    [Fact]
    public void TheRowOpensWithTheCalibrationItHas()
    {
        var profile = new CalibrationProfile(3, true, new[] { new CalibrationPoint(1, 2), new CalibrationPoint(3, 4) });
        StreamSetup row = StepCalRow() with
        {
            Calibration = new[] { profile, profile with { WordIndex = 4, Valid = false } }
        };
        var vm = new StreamSetupViewModel(row, null, Repo.Root, null, 1, true, new FakeStreamDialogs());
        Assert.Equal(("1 channel(s) calibrated (non-linear)", 1), (vm.CalibrationText, vm.CalibratedChannels));
        Assert.Equal(row.Calibration, vm.ToSetup().Calibration);
    }

    [Fact]
    public async Task ApplyCalWithAReportlessExtractionSaysHowManyChannels()
    {
        var dialogs = new FakeStreamDialogs();
        var vm = new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, 1, true, dialogs);
        dialogs.OnExtract = async e =>
        {
            e.ProgressDialog = new FakeProgressDialog();
            await e.LoadCalibrationAsync(Repo.StepCal);
            typeof(ExtractCalibrationViewModel).GetProperty(nameof(ExtractCalibrationViewModel.Report))!
                .SetValue(e, "");
            e.OkCommand.Execute(null);
        };
        await vm.ApplyCalCommand.ExecuteAsync(null);
        Assert.Equal(new[] { ("Calibration Extracted", "Applied non-linear calibration to 12 channel(s).") },
                     dialogs.Reports);
    }

    // ---- from Configure Streams to the run ------------------------------------------------------------------------

    [Fact]
    public async Task ConfigureStreamsHandsTheChosenTimeChannelAndByteOrderToTheExtraction()
    {
        // The PRN sample with CH-04 retyped as a time channel (16): two time channels.
        string copy = Recordings.WriteTwoTimeChannels(Path.Combine(_dir, "two-time.ch10"));

        var dialogs = new FakeStreamDialogs
        {
            OnEdit = async setup =>
            {
                await setup.ApplyCalCommand.ExecuteAsync(null);
                setup.CancelCommand.Execute(null);
            },
            OnExtract = e => { e.CancelCommand.Execute(null); return Task.CompletedTask; },
        };
        var vm = new ConfigureStreamsViewModel(copy, StreamsRun.Open(copy), dialogs, null, Repo.Root);
        StreamRowViewModel row = vm.Rows[0];
        row.Process = true;
        row.ModeIndex = 3;   // Receiver SNR
        vm.TimeChannelIndex = 1;
        vm.LegacyChapter10 = true;
        await row.ConfigureCommand.ExecuteAsync(null);
        ExtractCalibrationViewModel e = Assert.Single(dialogs.Extracted);
        Assert.Equal((16, false), (e.Base.TimeChannelId, e.Base.SwapBytes));   // not the recording's first, not swapped

        vm.TimeChannelIndex = 0;
        vm.LegacyChapter10 = false;
        await row.ConfigureCommand.ExecuteAsync(null);
        Assert.Equal((1, true), (dialogs.Extracted[1].Base.TimeChannelId, dialogs.Extracted[1].Base.SwapBytes));
    }

    private sealed class RunLines : IRunLog
    {
        public readonly List<string> Lines = new();

        public void Line(string message)
        {
            lock (Lines) Lines.Add(message);
        }

        public void Error(string message) => Line(message);
    }

    [Fact]
    public async Task ACalibrationAppliedInTheDialogsReachesTheRun()
    {
        var calFiles = new FakeCalFiles();
        var dialogs = new FakeStreamDialogs
        {
            OnEdit = async setup =>
            {
                await setup.ApplyCalCommand.ExecuteAsync(null);
                setup.OkCommand.Execute(null);
            },
            OnExtract = async e =>
            {
                e.ProgressDialog = new FakeProgressDialog();
                calFiles.Answers.Enqueue(Repo.StepCal);
                await e.BrowseCalCommand.ExecuteAsync(null);
                e.OkCommand.Execute(null);
            },
        };
        var vm = new ConfigureStreamsViewModel(Repo.StepCal, StreamsRun.Open(Repo.StepCal), dialogs, null, Repo.Root,
                                               calFiles);
        StreamRowViewModel row = vm.Rows[0];
        row.Process = true;
        row.ModeIndex = 3;   // Receiver SNR
        await row.ConfigureCommand.ExecuteAsync(null);
        Assert.Equal(12, row.Setup.Calibration.Count);
        Assert.Equal(Repo.StepCal, row.Setup.CalCh10Path);

        RunRequest request = vm.ToRunRequest();
        Assert.Equal(CalibratedWords, request.Streams[0].Calibration.Select(p => p.WordIndex));
        var log = new RunLines();
        using RunOutcome outcome = StreamsRun.Run(request, null, log, TestContext.Current.CancellationToken);
        Assert.Single(outcome.Results);
        Assert.Contains(log.Lines, l => l.Contains("non-linear calibration — provided 12 profile(s), attached 12",
                                                   StringComparison.Ordinal));

        // The folder the recording came from is where the next dialog's Browse starts.
        await row.ConfigureCommand.ExecuteAsync(null);
        Assert.Equal(("cal", Path.GetDirectoryName(Repo.StepCal)), calFiles.Asked[^1]);
    }

    [Fact]
    public async Task TheConfiguratorGivesTheDialogsTheCalibrationFileDialogs()
    {
        bool canBrowse = false;
        var dialogs = new FakeStreamDialogs
        {
            OnConfigure = async c =>
            {
                StreamRowViewModel row = c.Rows[0];
                row.Process = true;
                row.ModeIndex = 3;   // Receiver SNR
                await row.ConfigureCommand.ExecuteAsync(null);
            },
            OnEdit = async setup =>
            {
                await setup.ApplyCalCommand.ExecuteAsync(null);
                setup.CancelCommand.Execute(null);
            },
            OnExtract = e =>
            {
                canBrowse = e.BrowseCalCommand.CanExecute(null);
                e.CancelCommand.Execute(null);
                return Task.CompletedTask;
            },
        };
        var configurator = new DialogConfigurator(dialogs, null, Repo.Root, new FakeCalFiles());
        Assert.Null(await configurator.ConfigureAsync(Repo.StepCal, StreamsRun.Open(Repo.StepCal)));
        Assert.Single(dialogs.Extracted);
        Assert.True(canBrowse);
    }

    // ---- the windows -----------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task TheExtractionsProgressReachesTheProgressDialog()
    {
        ProcessingViewModel? shown = null;
        var progress = new FakeProgressDialog { OnShow = p => shown = p };
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null) { ProgressDialog = progress };
        Task extraction = vm.LoadCalibrationAsync(Repo.StepCal);
        while (!extraction.IsCompleted) Dispatcher.UIThread.RunJobs();
        await extraction;
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(shown);
        Assert.Equal(ExtractCalibrationViewModel.ProcessingText, shown!.Text);
        Assert.True(shown.Progress > 0, $"the progress dialog stayed at {shown.Progress}");
        Assert.Throws<ObjectDisposedException>(() => shown.Token);   // released once the extraction is over
    }

    [AvaloniaFact]
    public void ExtractCalibrationAndItsReportSitOverTheSetupDialogThatOpenedThem()
    {
        var owner = new Window { Width = 400, Height = 300 };
        using var closing = new Closing(owner);
        owner.Show();
        var dialogs = new WindowStreamDialogs(owner);
        var setupVm = new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, 1, true, dialogs);
        Task editing = dialogs.EditStreamAsync(setupVm);
        Dispatcher.UIThread.RunJobs();
        var setup = Assert.IsType<StreamSetupWindow>(Assert.Single(owner.OwnedWindows));

        var extract = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        Task shown = dialogs.ExtractCalibrationAsync(extract);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<ExtractCalibrationWindow>(Assert.Single(setup.OwnedWindows));
        extract.CancelCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.IsCompleted, "Extract Calibration is still open.");

        Task report = dialogs.ShowReportAsync("Calibration Extracted", "text");
        Dispatcher.UIThread.RunJobs();
        var box = Assert.IsType<ReportWindow>(Assert.Single(setup.OwnedWindows));
        box.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(report.IsCompleted, "the report is still open.");

        setupVm.CancelCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(editing.IsCompleted, "the setup dialog is still open.");
    }

    [AvaloniaFact]
    public void TheExtractCalibrationWindowShowsTheDialogsState()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null, new FakeCalFiles());
        var window = new ExtractCalibrationWindow { DataContext = vm };
        using var closing = new Closing(window);
        Frames.Shown(window);
        Assert.Equal("Extract Calibration", window.Title);
        Assert.Equal("default.toml", window.FindControl<TextBlock>("StepName")!.Text);
        TextBlock step = window.FindControl<TextBlock>("StepStatus")!,
                  cal = window.FindControl<TextBlock>("CalStatus")!;
        Assert.Equal(("✓ 11 steps parsed (loaded automatically).", Color.Parse("#0F7B0F")),
                     (step.Text, ((ISolidColorBrush)step.Foreground!).Color));
        Assert.Equal(("No file selected.", Color.Parse("#72000000")),
                     (cal.Text, ((ISolidColorBrush)cal.Foreground!).Color));
        TextBox start = window.FindControl<TextBox>("ClipStart")!, end = window.FindControl<TextBox>("ClipEnd")!;
        Assert.Equal(("0.0", "0.0"), (start.Text, end.Text));
        Assert.False(window.FindControl<TextBlock>("ClipProblems")!.IsVisible);
        Assert.Same(vm.BrowseStepCommand, window.FindControl<Button>("BrowseStep")!.Command);
        Assert.Same(vm.BrowseCalCommand, window.FindControl<Button>("BrowseCal")!.Command);
        Button ok = window.FindControl<Button>("OkButton")!;
        Assert.True(ok.IsDefault);
        Assert.True(window.FindControl<Button>("CancelButton")!.IsCancel);
        Assert.False(ok.IsEffectivelyEnabled);
        end.Text = "12";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(12m, vm.ClipEnd);
        Assert.Equal("12", vm.ClipEndText);   // what is typed is not reformatted under the cursor
    }

    [AvaloniaFact]
    public void ATextThatIsNotAClipIsSaidSoAndHoldsOk()
    {
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null, new FakeCalFiles());
        var window = new ExtractCalibrationWindow { DataContext = vm };
        using var closing = new Closing(window);
        Frames.Shown(window);
        TextBlock problems = window.FindControl<TextBlock>("ClipProblems")!;
        window.FindControl<TextBox>("ClipStart")!.Text = "soon";
        window.FindControl<TextBox>("ClipEnd")!.Text = "100001";
        Dispatcher.UIThread.RunJobs();
        Assert.True(problems.IsVisible);
        Assert.Equal("Clip Start must be a number." + Environment.NewLine + "Clip End must be from 0 to 100000 s.",
                     problems.Text);
        // Fluent's critical, light
        Assert.Equal((Color.Parse("#C42B1C")), ((ISolidColorBrush)problems.Foreground!).Color);
        window.FindControl<TextBox>("ClipStart")!.Text = "1.5";
        window.FindControl<TextBox>("ClipEnd")!.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Clip End is empty.", problems.Text);
        window.FindControl<TextBox>("ClipEnd")!.Text = "2";
        Dispatcher.UIThread.RunJobs();
        Assert.False(problems.IsVisible);
        Assert.Equal((1.5m, 2m), (vm.ClipStart, vm.ClipEnd));
    }

    [AvaloniaFact]
    public void TheSetupWindowHasApplyCalWithItsCalibrationBesideIt()
    {
        var vm = new StreamSetupViewModel(StepCalRow(), null, Repo.Root, null, 1, true, new FakeStreamDialogs());
        var window = new StreamSetupWindow { DataContext = vm };
        using var closing = new Closing(window);
        Frames.Shown(window);
        Button apply = window.FindControl<Button>("ApplyCal")!;
        Assert.Equal("Apply Calibration", apply.Content);
        Assert.Same(vm.ApplyCalCommand, apply.Command);
        Assert.Equal(StreamSetupViewModel.ApplyCalTipText, ToolTip.GetTip(apply));
        Assert.True(apply.IsEffectivelyVisible);
        TextBlock label = window.FindControl<TextBlock>("CalibrationLabel")!;
        Assert.Equal("(none — using linear calibration)", label.Text);
        // Fluent's neutral, light
        Assert.Equal(Color.Parse("#72000000"), ((ISolidColorBrush)label.Foreground!).Color);
        window.Close();

        var calibrated = new StreamSetupViewModel(
            StepCalRow() with
            {
                Calibration = new[] { new CalibrationProfile(0, true, Array.Empty<CalibrationPoint>()) }
            },
            null, Repo.Root, null, 1, true, new FakeStreamDialogs());
        window = new StreamSetupWindow { DataContext = calibrated };
        Frames.Shown(window);
        label = window.FindControl<TextBlock>("CalibrationLabel")!;
        Assert.Equal("1 channel(s) calibrated (non-linear)", label.Text);
        Assert.NotEqual(Color.Parse("#72000000"), ((ISolidColorBrush)label.Foreground!).Color);   // the text's own
        window.Close();

        var lockStream = new StreamSetupViewModel(StepCalRow(StreamMode.FrameSyncLock), null, Repo.Root, null, 1, true,
                                                  new FakeStreamDialogs());
        window = new StreamSetupWindow { DataContext = lockStream };
        Frames.Shown(window);
        Assert.False(window.FindControl<Button>("ApplyCal")!.IsEffectivelyVisible);   // Receiver SNR only
    }

    [AvaloniaFact]
    public void ExtractCalibrationAndItsReportSitOverTheSetupDialogAndClose()
    {
        var owner = new Window { Width = 400, Height = 300 };
        using var closing = new Closing(owner);
        owner.Show();
        var dialogs = new WindowStreamDialogs(owner);
        var vm = new ExtractCalibrationViewModel(StepCalBase(), Repo.Root, null);
        Task shown = dialogs.ExtractCalibrationAsync(vm);
        Dispatcher.UIThread.RunJobs();
        var window = Assert.IsType<ExtractCalibrationWindow>(Assert.Single(owner.OwnedWindows));
        Assert.True(window.IsDialog);
        Assert.IsType<WindowProcessingDialog>(vm.ProgressDialog);
        vm.CancelCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.IsCompleted, "Extract Calibration is still open.");

        Task report = dialogs.ShowReportAsync("Calibration Extracted", "line one\nline two");
        Dispatcher.UIThread.RunJobs();
        var box = Assert.IsType<ReportWindow>(Assert.Single(owner.OwnedWindows));
        Assert.Equal(("Calibration Extracted", "line one\nline two"), (box.Title, box.Body.Text));
        Assert.True(box.OkButton.IsDefault);
        box.OkButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(report.IsCompleted, "the report is still open.");
    }
}
