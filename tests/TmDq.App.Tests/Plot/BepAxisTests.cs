using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TmDq.App.Models.Processing;
using TmDq.App.ViewModels.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;
using static TmDq.App.Tests.AroundTheChartSupport;

namespace TmDq.App.Tests;

/// <summary>
/// A DQM/DQE stream on the plot (version 4.0, US11.0): its BEP drawn on the lock % axis with that axis read in BEP,
/// its running total of estimated bit errors a view of its own, the readout, the legend, the CSV round trip and a
/// template's look. A BEP series holds its place on the axis (0 is BEP 0.5, 100 is 1e-12): the core makes it.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class BepAxisTests
{
    public BepAxisTests() => NativeCore.EnsureLoaded();

    private static readonly double[] X3 = { 0.0, 1.0, 2.0 };

    private static PlotSeries Bep(int id, string name, int order, int sequence, params double[] axis) =>
        PlotFixtures.Make(id, name, MetricType.Bep, order, sequence, X3, axis);

    private static PlotSeries BitErrors(int id, string name, int order, int sequence, params double[] ys) =>
        PlotFixtures.Make(id, name, MetricType.AccumulatedBitErrors, order, sequence, X3, ys);

    private static PlotViewModel DqePlot()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            Bep(0, "DQE 6", 6, 0, 0.0, 50.0, 75.0), BitErrors(1, "DQE 6", 6, 0, 2048.0, 2050.0, 2100.0),
        });
        return plot;
    }

    private static PlotViewModel BothPlot()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Lock(0, "Ch 5", 5, 0, X3, new[] { 90.0, 95.0, 99.0 }),
            PlotFixtures.Missed(1, "Ch 5", 5, 0, X3, new[] { 0.0, 3.0, 7.0 }),
            Bep(2, "DQE 6", 6, 1, 0.0, 50.0, 75.0), BitErrors(3, "DQE 6", 6, 1, 2048.0, 2050.0, 4000.0),
        });
        return plot;
    }

    [Fact]
    public void TheAxisIsReadInBepAtItsWholePowersOfTen()
    {
        Assert.Equal("0.5", BepAxis.Label(0));
        Assert.Equal("1e-3", BepAxis.Label(25));
        Assert.Equal("1e-6", BepAxis.Label(50));
        Assert.Equal("1e-9", BepAxis.Label(75));
        Assert.Equal("1e-12", BepAxis.Label(100));
        Assert.Equal("1e-12", BepAxis.Label(140));   // held at the top
        Assert.Equal("1e-1", BepAxis.Label(100.0 / 12));
        Assert.Equal("1e-4", BepAxis.Label(4 * 100.0 / 12));
        Assert.Equal("3.2e-5", BepAxis.Label(4.5 * 100.0 / 12));   // between them: two figures
        Assert.Equal(0.5, BepAxis.BepFromAxis(0));
        Assert.True(double.IsNaN(BepAxis.BepFromAxis(double.NaN)));
        Assert.Equal(1e-6 / (1 + 1e-6), BepAxis.BepFromAxis(50), 1e-18);
        Assert.Equal(BepAxis.BepFromAxis(100), BepAxis.BepFromAxis(250));
    }

    [AvaloniaFact]
    public void ABepAloneIsTickedEvery25AndLabeledInBepUnderItsOwnTitle()
    {
        PlotViewModel plot = DqePlot();
        using Shown s = Show(plot);
        Assert.True(plot.LeftAxisShowsBep);
        Assert.Equal(PlotViewModel.BepAxisLabel, plot.LeftAxisLabel);
        Assert.Equal(new[] { 0.0, 25, 50, 75, 100 }, s.View.Chart.LeftTicks);
        Assert.Equal(new[] { "0.5", "1e-3", "1e-6", "1e-9", "1e-12" },
                     s.View.Chart.LeftTicks.Select(plot.LeftTickLabel));
        Assert.Equal(PlotViewModel.DqeLegendTitle, s.View.FrameSyncLegend.Title);

        // A range the user narrowed keeps the steps of 25 inside it, unless fewer than two fit.
        plot.SetLeftMinOverride(30);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { 50.0, 75, 100 }, s.View.Chart.LeftTicks);
        plot.SetLeftMaxOverride(45);
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.Chart.LeftTicks.Length >= 2);   // the round ticks, as any other range
        Assert.DoesNotContain(50.0, s.View.Chart.LeftTicks);
        Assert.All(s.View.Chart.LeftTicks, t => Assert.InRange(t, 30.0, 45.0));
    }

    [AvaloniaFact]
    public void LockAndBepTogetherReadBothAndTheGutterMakesRoomForTheirLabels()
    {
        PlotViewModel lockOnly = LockPlot();
        using Shown plain = Show(lockOnly);
        Assert.False(lockOnly.LeftAxisShowsBep);
        Assert.Equal(new[] { 0.0, 20, 40, 60, 80, 100 }, plain.View.Chart.LeftTicks);
        Assert.Equal("40.0", lockOnly.LeftTickLabel(40));
        Assert.Equal(PlotViewModel.LockAxisLabel, lockOnly.LeftAxisLabel);
        Assert.Equal(PlotViewModel.FrameSyncLegendTitle, plain.View.FrameSyncLegend.Title);

        PlotViewModel both = BothPlot();
        using Shown s = Show(both);
        Assert.Equal(PlotViewModel.LockAndBepAxisLabel, both.LeftAxisLabel);
        Assert.Equal(new[] { "0 (0.5)", "25 (1e-3)", "50 (1e-6)", "75 (1e-9)", "100 (1e-12)" },
                     s.View.Chart.LeftTicks.Select(both.LeftTickLabel));
        Assert.Equal(PlotViewModel.BothLegendTitle, s.View.FrameSyncLegend.Title);
        // "100 (1e-12)" is far wider than "100.0": the plot area starts further right, so the labels stay in the
        // gutter.
        Assert.True(s.View.Chart.PlotArea.Left > plain.View.Chart.PlotArea.Left + 20,
                    $"{s.View.Chart.PlotArea.Left} against {plain.View.Chart.PlotArea.Left}");

        // In a running total's view the axis reads plain numbers again, in the plain gutter.
        both.SetLockAxisView(LockAxisView.BitErrors);
        Dispatcher.UIThread.RunJobs();
        Assert.False(both.LeftAxisShowsBep);
        Assert.Equal("1000.0", both.LeftTickLabel(1000));
        Assert.Equal(plain.View.Chart.PlotArea.Left, s.View.Chart.PlotArea.Left);
    }

    [AvaloniaFact]
    public void ARunningTotalInTheMillionsWidensTheGutterForItsLabelsMeasuringEachShapeOnce()
    {
        using Shown plain = Show(LockPlot());
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            Bep(0, "DQE 11", 11, 0, 66.7, 66.7, 0.0), BitErrors(1, "DQE 11", 11, 0, 0.0, 3_000_000.0, 6_100_000.0),
        });
        using Shown s = Show(plot);
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Dispatcher.UIThread.RunJobs();
        string[] labels = s.View.Chart.LeftTicks.Select(plot.LeftTickLabel).ToArray();
        Assert.Contains("6000000.0", labels);
        // Three figures more than the plain gutter's "-000.0" (once drawn over the axis's title): the plot area
        // starts further right by about their width.
        double plainLeft = plain.View.Chart.PlotArea.Left, left = s.View.Chart.PlotArea.Left;
        Assert.True(left > plainLeft + 15, $"{left} against {plainLeft}");

        // The shape is measured once: the layout asked again, and the view switched away and back, measure nothing.
        int measured = s.View.Chart.TextMeasurements;
        for (int i = 0; i < 5; i++) _ = s.View.Chart.PlotArea;
        plot.SetLockAxisView(LockAxisView.LockPercent);
        Dispatcher.UIThread.RunJobs();
        Assert.True(plot.LeftAxisShowsBep);
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(left, s.View.Chart.PlotArea.Left);
        Assert.Equal(measured, s.View.Chart.TextMeasurements);
    }

    [AvaloniaFact]
    public void WithBothKindsVStepsThroughThreeViewsEachTotalOnItsOwnScale()
    {
        PlotViewModel plot = BothPlot();
        using Shown s = Show(plot);
        s.View.Chart.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { LockAxisView.LockPercent, LockAxisView.MissedFrames, LockAxisView.BitErrors },
                     plot.AvailableViews);
        Assert.True(plot.CanSwitchViewMode);
        Button chip = s.View.ViewModeChip;
        Assert.Equal("Show Missed Frames", chip.Content);

        // Lock % and BEP share the first view; each running total is shown alone, on its own scale.
        int[] Shown() => plot.LegendEntries().Select(e => e.Id).Order().ToArray();
        Assert.Equal(new[] { 0, 2 }, Shown());
        Assert.Equal(100.0, plot.LeftMax);

        s.Key(Avalonia.Input.Key.V);
        Assert.Equal(LockAxisView.MissedFrames, plot.LockAxisView);
        Assert.Equal(new[] { 1 }, Shown());
        Assert.Equal(7.0 * 1.05, plot.LeftMax, 9);
        Assert.Equal(PlotViewModel.MissedFramesAxisLabel, plot.LeftAxisLabel);
        Assert.Equal("Show Bit Errors", chip.Content);

        s.Key(Avalonia.Input.Key.V);
        Assert.Equal(LockAxisView.BitErrors, plot.LockAxisView);
        Assert.Equal(new[] { 3 }, Shown());
        Assert.Equal(4000.0 * 1.05, plot.LeftMax, 9);
        Assert.Equal(PlotViewModel.BitErrorsAxisLabel, plot.LeftAxisLabel);
        Assert.Equal("Show Lock % / BEP", chip.Content);
        Assert.Equal(3, Assert.Single(plot.LegendEntries()).Id);
        Assert.Equal("Lock % / BEP", (s.View.Commands!).LockPercentViewName);

        s.Key(Avalonia.Input.Key.V);
        Assert.Equal(LockAxisView.LockPercent, plot.LockAxisView);
        Assert.Equal(new[] { 0, 2 }, plot.LegendEntries().Select(e => e.Id).Order());
    }

    [AvaloniaFact]
    public void ADqmDqeStreamAloneHasTwoViewsAndItsMenuOffersOnlyThem()
    {
        PlotViewModel plot = DqePlot();
        using Shown s = Show(plot);
        Assert.Equal(new[] { LockAxisView.LockPercent, LockAxisView.BitErrors }, plot.AvailableViews);
        Assert.Equal("Show Bit Errors", s.View.ViewModeChip.Content);
        plot.ToggleViewMode();
        Assert.Equal(LockAxisView.BitErrors, plot.LockAxisView);
        Assert.Equal(2100.0 * 1.05, plot.LeftMax, 9);
        plot.ToggleViewMode();
        Assert.Equal(LockAxisView.LockPercent, plot.LockAxisView);

        var commands = s.View.Commands!;
        Assert.Equal("BEP", commands.LockPercentViewName);
        Assert.True(commands.HasBitErrorsView);
        Assert.False(commands.HasMissedFramesView);
        Assert.False(commands.ShowMissedFramesCommand.CanExecute(null));
        Assert.True(commands.ShowBitErrorsCommand.CanExecute(null));

        // One kind with one view (a Frame Sync stream has two) has nothing to switch to.
        var lockOnly = new PlotViewModel();
        lockOnly.SetSeries(new[] { PlotFixtures.Lock(0, "Ch 5", 5, 0, X3, new[] { 90.0, 95.0, 99.0 }) });
        Assert.Equal(new[] { LockAxisView.LockPercent }, lockOnly.AvailableViews);
        Assert.False(lockOnly.CanSwitchViewMode);
    }

    [AvaloniaFact]
    public void ABatchsImagesAreNamedForTheirViews()
    {
        // Frame Sync's keep the names they always had; a DQM/DQE stream's are its own.
        PlotViewModel lockOnly = LockPlot(), dqe = DqePlot(), both = BothPlot();
        Assert.Equal(new[] { "_framesync_lock", "_missed_frames" },
                     lockOnly.AvailableViews.Select(lockOnly.ImageSuffix));
        Assert.Equal(new[] { "_bep", "_bit_errors" }, dqe.AvailableViews.Select(dqe.ImageSuffix));
        Assert.Equal(new[] { "_lock_bep", "_missed_frames", "_bit_errors" },
                     both.AvailableViews.Select(both.ImageSuffix));
    }

    [AvaloniaFact]
    public void TheReadoutGivesTheBepItselfAndTheTotalInBitErrors()
    {
        PlotViewModel plot = DqePlot();
        double Pixel(double x) => x * 10;
        string time1 = plot.FormatTime(1.0);
        Assert.Equal($"DQE 6\n{time1}\nBEP 1.00e-6", plot.Readout(1.0, 10, Pixel));
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal($"DQE 6\n{time1}\n2050.00 bit errors", plot.Readout(1.0, 10, Pixel));
    }

    [AvaloniaFact]
    public void ADqmDqeStreamsSeriesExportAsBepAndImportBackToTheirPlaces()
    {
        PlotViewModel plot = DqePlot();
        string path = TempFiles.NewPath("bep", ".csv");
        using var temp = new TempScope(path);
        Assert.True(plot.ExportCsv(path));
        string[] lines = TempFiles.ReadAllText(path).Split("\r\n");
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),DQE 6 BEP,DQE 6 Accumulated Estimated Bit Errors", lines[0]);
        Assert.EndsWith(",5.000000e-01,2048.000000", lines[1]);
        Assert.EndsWith(",9.999990e-07,2050.000000", lines[2]);

        var imported = new PlotViewModel();
        Assert.True(imported.LoadCsv(path));
        Assert.Equal(new[] { MetricType.Bep, MetricType.AccumulatedBitErrors }, imported.Series.Select(x => x.Metric));
        Assert.Equal(plot.Series[0].Y, imported.Series[0].Y.Select(y => Math.Round(y, 6)));
        Assert.Equal(plot.Series[1].Y, imported.Series[1].Y);
        Assert.Equal(new[] { true, false }, imported.Series.Select(x => x.Visible));   // the view in use: BEP's
        Assert.Equal(imported.Series[0].Color, imported.Series[1].Color);              // one stream, one hue
    }
}
