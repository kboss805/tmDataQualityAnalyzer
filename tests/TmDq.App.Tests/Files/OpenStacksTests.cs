using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using TmDq.App.Models.Processing;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// Open stacks: a recording opened with something on the plot is processed and added beside it (the recordings
/// processed before and what was imported), each recording its own entry in Plot File and Remove File, and nothing on
/// the plot is replaced. An empty plot is where a recording starts.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class OpenStacksTests : IClassFixture<ShortRecordings>
{
    private readonly ShortRecordings _recordings;

    public OpenStacksTests(ShortRecordings recordings)
    {
        NativeCore.EnsureLoaded();
        _recordings = recordings;
    }

    // A short recording, and the same again under another name, so that processing one costs a fraction of the whole
    // sample.
    private string Prn => _recordings.First;

    private string Second => _recordings.Second;

    private static string AntennaLog => Repo.Recording("av_snr_log.csv");

    private static string NameOf(string path) => MainWindowViewModel.BaseName(Path.GetFileName(path));

    [AvaloniaFact]
    public async Task AStreamAddedByARunTellsTheChartAndTheLegendThePlotChanged()
    {
        var vm = new MainWindowViewModel();
        // Only the notices raised with the stream's series already on the plot count: the run starts by clearing the
        // plot, which tells the chart too, and that says nothing about the series that arrive.
        int seriesTold = 0, rangesTold = 0;
        vm.Plot.SeriesChanged += (_, _) => seriesTold += vm.Plot.HasData ? 1 : 0;
        vm.Plot.RangesChanged += (_, _) => rangesTold += vm.Plot.HasData ? 1 : 0;

        await vm.LoadAsync(Prn);

        Assert.True(vm.Plot.HasData);
        Assert.True(seriesTold > 0, "the chart and the legend were not told the series arrived");
        Assert.True(rangesTold > 0, "the chart was not told the ranges changed when the series arrived");
    }

    [AvaloniaFact]
    public async Task ARecordingWhoseResultsCannotBeShownLeavesAnEmptyPlotAsEveryFailedOpenDoes()
    {
        // The core refusing a stream's series is stood in for by the notice the plot raises with the stream just
        // drawn: thrown there, the failure leaves AddStream with that stream's series on the plot, as a refusal of the
        // next stream would.
        var vm = new MainWindowViewModel();
        bool thrown = false;
        vm.Plot.SeriesChanged += (_, _) =>
        {
            if (thrown || !vm.Plot.HasData) return;
            thrown = true;
            throw new TmdqException(Status.Internal, "stand-in refusal");
        };

        await vm.LoadAsync(Prn);

        Assert.True(thrown);
        Assert.False(vm.Plot.HasData);          // what was drawn before the failure is gone (it stayed)
        Assert.Empty(vm.Plot.Series);
        Assert.Empty(vm.Sources);
        Assert.Contains(vm.Log.Entries,
                        e => e.Text.Contains("could not be shown: stand-in refusal", System.StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task ARecordingAddedWhoseResultsCannotBeShownLeavesThePlotAsItWasBeforeIt()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        int firstId = vm.Sources[0].SourceId;
        PlotSeries[] before = vm.Plot.Series.ToArray();
        double span = vm.Plot.XMax;
        bool thrown = false;
        vm.Plot.SeriesChanged += (_, _) =>
        {
            if (thrown || vm.Plot.Series.All(s => s.SourceId == firstId)) return;
            thrown = true;
            throw new TmdqException(Status.Internal, "stand-in refusal");
        };

        await vm.LoadAsync(Second);

        Assert.True(thrown);
        // the first recording's series, the same ones, and nothing of the second
        Assert.Equal(before, vm.Plot.Series);
        Assert.Equal(new[] { firstId }, vm.Sources.Select(s => s.SourceId));
        Assert.Equal(new[] { NameOf(Prn) }, vm.Plot.SourceList().Select(x => x.Label));
        Assert.Equal(NameOf(Prn), vm.Plot.Title);
        Assert.Equal(span, vm.Plot.XMax);                // and the time axis spans what it did
    }

    [AvaloniaFact]
    public async Task OpeningASecondRecordingKeepsTheOneOnThePlotAndAddsTheNewBesideIt()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        PlotSeries first = Assert.Single(PlotFixtures.Locks(vm));
        int onePlot = vm.Plot.Series.Count;
        int firstId = vm.Sources[0].SourceId;

        await vm.LoadAsync(Second);

        // untouched
        Assert.Same(first,
                    Assert.Single(vm.Plot.Series, s => s.SourceId == firstId && s.Metric == MetricType.FrameSyncLock));
        Assert.True(vm.Plot.Series.Count > onePlot);
        Assert.Equal(2, vm.Sources.Count);                              // Save Template is offered both
        Assert.Equal(new[] { NameOf(Prn), NameOf(Second) }, vm.Plot.SourceList().Select(x => x.Label));
        Assert.Equal(2, vm.Sources.Select(s => s.SourceId).Distinct().Count());
        Assert.Equal(NameOf(Prn), vm.Plot.Title);                       // the plot's title is the first's
        Assert.Equal(new[] { Prn, Second }, vm.Sources.Select(s => s.FilePath));
    }

    [AvaloniaFact]
    public async Task OpeningASecondRecordingLeavesTheColorsShownAndColorsTheNewOneAsItWouldBeAlone()
    {
        var alone = new MainWindowViewModel();
        await alone.LoadAsync(Second);
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        PlotSeries first = Assert.Single(PlotFixtures.Locks(vm));
        vm.Plot.RecolorSeries(first.Id, Avalonia.Media.Colors.Teal);   // as Customize View or a template recolors it
        int firstId = first.SourceId;

        await vm.LoadAsync(Second);

        Assert.All(vm.Plot.Series.Where(s => s.SourceId == firstId && s.IsLeftAxis),
                   s => Assert.Equal(Avalonia.Media.Colors.Teal, s.Color));
        Assert.Equal(alone.Plot.Series.Select(s => (s.Metric, s.Color, s.Dotted, s.Strong)),
                     vm.Plot.Series.Where(s => s.SourceId != firstId)
                                   .Select(s => (s.Metric, s.Color, s.Dotted, s.Strong)));
    }

    [AvaloniaFact]
    public async Task OpeningWithNothingOnThePlotTitlesItAndNumbersItFromZero()
    {
        var vm = new MainWindowViewModel();

        await vm.LoadAsync(Prn);

        Assert.Equal(NameOf(Prn), vm.Plot.Title);
        Assert.Single(vm.Sources);
        Assert.Equal(NameOf(Prn), Assert.Single(vm.Plot.SourceList()).Label);
        Assert.Equal(0, vm.Sources[0].SourceId);
        // there was nothing to add to
        Assert.Contains(vm.Log.Entries, e => e.Text.Contains("Opening: ", System.StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task OpenNoLongerReplacesAnythingAndAThirdOpenIsStackedToo()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Second);
        Assert.Equal(2, vm.Sources.Count);
        int series = vm.Plot.Series.Count;

        await vm.LoadAsync(Prn);

        // what was there stays, and the third is beside it
        Assert.Equal(3, vm.Sources.Count);
        Assert.True(vm.Plot.Series.Count > series);
        Assert.Equal(NameOf(Prn), vm.Plot.Title);
        Assert.Equal(new[] { Prn, Second, Prn }, vm.Sources.Select(s => s.FilePath));
    }

    [AvaloniaFact]
    public async Task TheSameRecordingOpenedAgainIsNamedApartInPlotFileAndRemoveFile()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Prn);

        string name = NameOf(Prn);
        Assert.Equal(new[] { name, name + " (2)", name + " (3)" }, vm.Plot.SourceList().Select(x => x.Label));
        Assert.Equal(3, vm.Sources.Count);
        Assert.Equal(3, vm.Sources.Select(s => s.SourceId).Distinct().Count());

        // Removing the middle one with Remove File leaves the other two.
        vm.Plot.RemoveSource(vm.Sources[1].SourceId);
        Assert.Equal(new[] { name, name + " (3)" }, vm.Plot.SourceList().Select(x => x.Label));
    }

    [AvaloniaFact]
    public async Task TwoFilesWhoseNamesDifferOnlyInCaseAreNamedApartAsWindowsTellsFileNames()
    {
        // From two folders, since one cannot hold both: the same name to Windows, and to a batch (which already
        // compared this way).
        string a = TempFiles.NewPath("case-a"), b = TempFiles.NewPath("case-b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        try
        {
            string first = Path.Combine(a, "Flight.ch10"), second = Path.Combine(b, "flight.ch10");
            File.Copy(Prn, first);
            File.Copy(Prn, second);
            var vm = new MainWindowViewModel();
            await vm.LoadAsync(first);
            await vm.LoadAsync(second);

            Assert.Equal(new[] { "Flight", "flight (2)" }, vm.Plot.SourceList().Select(x => x.Label));
        }
        finally
        {
            TempFiles.DeleteDirectory(a, recursive: true);
            TempFiles.DeleteDirectory(b, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task OpeningKeepsWhatWasImportedAsWellAsWhatWasProcessed()
    {
        var vm = new MainWindowViewModel();
        await vm.ImportCsvAsync(AntennaLog);
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Second);

        Assert.Equal(90, vm.Plot.Series.Count(s => s.IsPhasedArray));
        Assert.Equal(3, vm.Plot.SourceList().Count);                    // the log and the two recordings
        Assert.Equal(2, vm.Sources.Count);
    }

    /// <summary>The first sample of each source on the plot, in the order the sources were added.</summary>
    private static double[] StartsBySource(MainWindowViewModel vm) =>
        vm.Plot.Series.GroupBy(s => s.SourceId).OrderBy(g => g.Key).Select(g => g.Min(s => s.X[0])).ToArray();

    [AvaloniaFact]
    public async Task ARecordingOpenedAfterALogIsPlacedByTheClockAsAnImportAfterItWouldBe()
    {
        // An import states a day and a time of day and no absolute time, so the recording was placed by its epoch
        // seconds, a lifetime after the log (found reading v3.5.0: the log at 0 to 2478 s, the recording at 1.78e9 s, a
        // 56-year axis).
        var after = new MainWindowViewModel();
        await after.LoadAsync(Prn);
        await after.ImportCsvAsync(AntennaLog);
        double[] expected = StartsBySource(after);      // the recording at 0, the log by its clock

        var before = new MainWindowViewModel();
        await before.ImportCsvAsync(AntennaLog);
        await before.LoadAsync(Prn);
        double[] starts = StartsBySource(before);       // the log first (source 0), the recording second

        Assert.Equal(2, starts.Length);
        Assert.Equal(expected[0], starts[1], 1);        // the recording
        Assert.Equal(expected[1], starts[0], 1);        // the log
        Assert.True(before.Plot.XViewMax < 1.0e8, $"the axis spans {before.Plot.XViewMax} s");
    }

    [AvaloniaFact]
    public async Task AnImportedFilesSeriesStayBeforeARecordingProcessedAfterItWhateverItsStreamsAre()
    {
        // A run keeps its streams in job order by sorting every series on its job sequence, and an imported series has
        // none (0): given another, a recording processed after the import would be sorted in front of it.
        string csv = TempFiles.NewPath("import-first", ".csv");
        try
        {
            var maker = new MainWindowViewModel();
            await maker.LoadAsync(Prn);
            Assert.True(maker.Plot.ExportCsv(csv));

            var vm = new MainWindowViewModel();
            await vm.ImportCsvAsync(csv);
            int imported = vm.Plot.Series.Count;
            int importedSource = vm.Plot.Series[0].SourceId;
            await vm.LoadAsync(Second);

            Assert.True(vm.Plot.Series.Count > imported);
            // the import first, as it was shown
            Assert.All(vm.Plot.Series.Take(imported), s => Assert.Equal(importedSource, s.SourceId));
            Assert.All(vm.Plot.Series.Skip(imported), s => Assert.NotEqual(importedSource, s.SourceId));
        }
        finally
        {
            TempFiles.Delete(csv);
        }
    }

    [AvaloniaFact]
    public async Task ARecordingOpenedAfterAnImportThatStartsEarlierIsPlacedByTheSameClock()
    {
        // Importing a file that starts before everything shown moves the clock earlier; the base must move with it, or
        // the next recording is placed by the old one.
        string csv = TempFiles.NewPath("earlier-export", ".csv");
        try
        {
            var maker = new MainWindowViewModel();
            await maker.LoadAsync(Prn);
            Assert.True(maker.Plot.ExportCsv(csv));
            string text = File.ReadAllText(csv);
            string earlier = System.Text.RegularExpressions.Regex.Replace(text, @"^(\d{3}):(\d\d:\d\d:\d\d\.\d{3})",
                m => $"{int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                        - 1:D3}:{m.Groups[2].Value}",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(csv, earlier);

            var vm = new MainWindowViewModel();
            await vm.LoadAsync(Prn);
            await vm.ImportCsvAsync(csv);
            await vm.LoadAsync(Second);

            double[] starts = StartsBySource(vm);       // the first recording, the import, the second recording
            Assert.Equal(3, starts.Length);
            // a day after the file (the export snaps to its sample grid: within a second)
            Assert.Equal(86400.0, starts[0], 0);
            Assert.Equal(0.0, starts[1], 1);
            Assert.Equal(starts[0], starts[2], 1);      // the same recording again, at the same clock time
        }
        finally
        {
            TempFiles.Delete(csv);
        }
    }

    [AvaloniaFact]
    public async Task ARecordingThatStartsEarlierThanWhatIsShownLeavesNoZoomHistoryInTheOldSeconds()
    {
        // Opening one that starts before everything shown moves every series later, so each remembered view is `shift`
        // seconds early and Zoom Back would land there. An export a day later than the recording stands for the
        // earlier-starting one.
        string csv = TempFiles.NewPath("later-export", ".csv");
        try
        {
            var maker = new MainWindowViewModel();
            await maker.LoadAsync(Prn);
            Assert.True(maker.Plot.ExportCsv(csv));
            string later = System.Text.RegularExpressions.Regex.Replace(
                File.ReadAllText(csv), @"^(\d{3}):(\d\d:\d\d:\d\d\.\d{3})",
                m => $"{int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                        + 1:D3}:{m.Groups[2].Value}",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(csv, later);

            var vm = new MainWindowViewModel();
            await vm.ImportCsvAsync(csv);
            vm.Plot.ZoomWindow(2.0);
            Assert.True(vm.Plot.CanZoomBack);

            await vm.LoadAsync(Prn);

            Assert.False(vm.Plot.CanZoomBack);
            Assert.Equal(0.0, vm.Plot.XViewMin);
        }
        finally
        {
            TempFiles.Delete(csv);
        }
    }

    [AvaloniaFact]
    public async Task ARecordingAddedWhileZoomedInKeepsTheWindowOnTheSameTimesAndOtherwiseShowsTheWholeSpan()
    {
        // Zoomed in on part of what is shown, a recording added must not take the window away (US4.1).
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        double span = vm.Plot.XViewMax;
        vm.Plot.SetXViewByUser(span * 0.25, span * 0.5);
        await vm.LoadAsync(Second);   // the same times: elapsed zero stays where it was
        Assert.Equal((span * 0.25, span * 0.5), (vm.Plot.XViewMin, vm.Plot.XViewMax));
        Assert.True(vm.Plot.IsZoomed);

        // Not zoomed, the window takes in the whole span with what was added, as before.
        var whole = new MainWindowViewModel();
        await whole.LoadAsync(Prn);
        await whole.LoadAsync(Second);
        Assert.False(whole.Plot.IsZoomed);
        Assert.Equal(0.0, whole.Plot.XViewMin);
    }

    [AvaloniaFact]
    public async Task ARecordingThatStartsEarlierMovesAKeptWindowWithTheTimesItShowed()
    {
        // A recording that starts before everything shown moves every series later by the difference: a window kept for
        // the user moves with them, so it still shows the same clock times. An export a day later stands for the later
        // data, as above.
        string csv = TempFiles.NewPath("later-export-kept", ".csv");
        try
        {
            var maker = new MainWindowViewModel();
            await maker.LoadAsync(Prn);
            Assert.True(maker.Plot.ExportCsv(csv));
            string later = System.Text.RegularExpressions.Regex.Replace(
                File.ReadAllText(csv), @"^(\d{3}):(\d\d:\d\d:\d\d\.\d{3})",
                m => $"{int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                        + 1:D3}:{m.Groups[2].Value}",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            File.WriteAllText(csv, later);

            var vm = new MainWindowViewModel();
            await vm.ImportCsvAsync(csv);
            double span = vm.Plot.XViewMax;
            vm.Plot.SetXViewByUser(span * 0.25, span * 0.5);

            await vm.LoadAsync(Prn);

            double moved = vm.Plot.XViewMin - span * 0.25;
            // a day later, the export snapped to its grid
            Assert.Equal(86400.0, moved, 0);
            // the same width
            Assert.Equal(span * 0.25, vm.Plot.XViewMax - vm.Plot.XViewMin, 6);
            Assert.True(vm.Plot.IsZoomed);
        }
        finally
        {
            TempFiles.Delete(csv);
        }
    }

    [AvaloniaFact]
    public async Task APlotClearedWhileConfigureStreamsIsUpIsWhereTheRecordingStarts()
    {
        // The plot's menu stays live while a recording opens, so Clear Plot can empty the plot under it: the run then
        // starts the plot (titled and named for the recording), not one added beside what is no longer there.
        MainWindowViewModel? vm = null;
        int asked = 0;
        var configurator = FakeConfigurator.Choosing((path, file) =>
        {
            // Clear Plot, meanwhile
            if (asked++ == 1) vm!.Plot.RemoveSources(vm.Plot.SourceList().Select(s => s.Id).ToList());
            return new StreamsChoice(FirstChannelRun.Request(path, file),
                                     System.Array.Empty<TmDq.App.Models.Streams.StreamSetup>(), 0);
        });
        vm = new MainWindowViewModel(new MainWindowServices { Configurator = configurator });
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Second);

        Assert.Equal(NameOf(Second), vm.Plot.Title);
        Assert.Equal(NameOf(Second), Assert.Single(vm.Plot.SourceList()).Label);
        Assert.Single(vm.Sources);
    }

    [AvaloniaFact]
    public async Task ARecordingThatFailsToOpenOrIsCanceledLeavesTheWholePlotAsItWas()
    {
        string junk = TempFiles.NewPath("add-junk", ".ch10");
        File.WriteAllText(junk, "not a recording");
        try
        {
            bool cancel = false;
            var configurator = FakeConfigurator.From((path, file) =>
                cancel ? Task.FromResult<StreamsChoice?>(null) : new FirstChannelRun().ConfigureAsync(path, file));
            var vm = new MainWindowViewModel(new MainWindowServices { Configurator = configurator });
            await vm.LoadAsync(Prn);
            int series = vm.Plot.Series.Count;

            await vm.LoadAsync(junk);                        // not a recording
            Assert.Equal((series, 1), (vm.Plot.Series.Count, vm.Sources.Count));

            cancel = true;
            await vm.LoadAsync(Second);                     // Configure Streams canceled
            Assert.Equal((series, 1), (vm.Plot.Series.Count, vm.Sources.Count));
            Assert.Equal(NameOf(Prn), vm.Plot.Title);
        }
        finally
        {
            TempFiles.Delete(junk);
        }
    }

    [AvaloniaFact]
    public async Task ARunCanceledInTheProgressDialogLeavesTheWholePlotAsItWas()
    {
        bool cancelRun = false;
        var progress = new FakeProgressDialog { OnShow = run => { if (cancelRun) run.CancelCommand.Execute(null); } };
        var vm = new MainWindowViewModel(new MainWindowServices { ProcessingDialog = progress });
        await vm.LoadAsync(Prn);
        int series = vm.Plot.Series.Count;

        cancelRun = true;
        await vm.LoadAsync(Second);

        Assert.Equal((series, 1), (vm.Plot.Series.Count, vm.Sources.Count));
        Assert.Equal(NameOf(Prn), Assert.Single(vm.Plot.SourceList()).Label);
        Assert.StartsWith("Canceled.", vm.Status, System.StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task TheMenuEntryIsTheViewModelsAndAsksThePickerEachTimeAndStacks()
    {
        var picker = new FakeRecordingPicker();
        var vm = new MainWindowViewModel(new MainWindowServices { Picker = picker });
        Assert.True(vm.OpenCommand.CanExecute(null));

        picker.Answers.Enqueue(Prn);
        await vm.OpenCommand.ExecuteAsync(null);
        picker.Answers.Enqueue(Second);
        await vm.OpenCommand.ExecuteAsync(null);                        // with something on the plot: added beside it

        Assert.Equal(2, picker.Asked);
        Assert.Equal(2, vm.Sources.Count);

        // Without a picker there is nothing to ask.
        Assert.False(new MainWindowViewModel().OpenCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ARecordingTakenOutWithRemoveFileIsNoLongerOneSaveTemplateCaptures()
    {
        var vm = new MainWindowViewModel();
        await vm.LoadAsync(Prn);
        await vm.LoadAsync(Second);
        Assert.Equal(2, vm.Sources.Count);

        vm.Plot.RemoveSource(vm.Sources[1].SourceId);
        Assert.Equal(new[] { Prn }, vm.Sources.Select(s => s.FilePath));

        vm.Plot.RemoveSource(vm.Sources[0].SourceId);
        Assert.Empty(vm.Sources);
    }

    [AvaloniaFact]
    public async Task TheWarningThatARecordingDoesNotOverlapNamesTheRecordingAdded()
    {
        string safran = Repo.Recording("safran_testfile, sample.ch10");
        var vm = new MainWindowViewModel(
            new MainWindowServices { Configurator = FakeConfigurator.SafranOrDefault(), AppRoot = Repo.Root });
        await vm.LoadAsync(Prn);

        await vm.LoadAsync(safran);

        Assert.Equal(2, vm.Sources.Count);
        // The two recordings are from different days: the warning names the one just added, not nothing or a batch's
        // last file.
        Assert.Contains(vm.Log.Entries, e => e.Text.Contains("does not overlap", System.StringComparison.Ordinal)
                                             && e.Text.Contains("('" + Path.GetFileName(safran) + "')",
                                                                System.StringComparison.Ordinal));
    }
}
