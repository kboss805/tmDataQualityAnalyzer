using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using TmDq.App.Models.Processing;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;
using static TmDq.App.Tests.AroundTheChartSupport;

namespace TmDq.App.Tests;

/// <summary>
/// The error rates on the plot (version 4.0): a DQM/DQE stream's BEP (US11.0) and a Bit Error Rate stream's measured
/// rate take the left axis, one scale for both, and send Frame Sync Lock to a scale of its own on the right beside
/// SNR's; the running totals of bit errors a view of their own; the readout, the legends, the menu and the CSV round
/// trip. An error rate's series holds its place on the axis (0 is 0.5, 100 is 1e-12): the core makes it.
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

    private static PlotSeries Ber(int id, string name, int order, int sequence, params double[] axis) =>
        PlotFixtures.Make(id, name, MetricType.BitErrorRate, order, sequence, X3, axis);

    private static PlotSeries Counted(int id, string name, int order, int sequence, params double[] ys) =>
        PlotFixtures.Make(id, name, MetricType.CountedBitErrors, order, sequence, X3, ys);

    private static PlotViewModel BerPlot()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            // Windows of a million bits: 1e-3, then one error and none, both at the least rate one can show.
            Ber(0, "PRN 13", 13, 0, 25.0, 50.0, 50.0), Counted(1, "PRN 13", 13, 0, 1000.0, 1001.0, 1001.0),
        });
        return plot;
    }

    /// <summary>One of each: lock (0), BEP (2), a measured rate (4) and SNR (6), with the streams' totals.</summary>
    private static PlotViewModel EveryKindPlot()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Lock(0, "Ch 5", 5, 0, X3, new[] { 90.0, 95.0, 99.0 }),
            PlotFixtures.Missed(1, "Ch 5", 5, 0, X3, new[] { 0.0, 3.0, 7.0 }),
            Bep(2, "DQE 6", 6, 1, 0.0, 50.0, 75.0), BitErrors(3, "DQE 6", 6, 1, 2048.0, 2050.0, 4000.0),
            Ber(4, "PRN 13", 13, 2, 25.0, 50.0, 50.0), Counted(5, "PRN 13", 13, 2, 1000.0, 1001.0, 5000.0),
            Snr(6, 40, 3, 1, 0),
        });
        return plot;
    }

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
        Assert.True(plot.LeftAxisShowsErrorRate);
        Assert.False(plot.LockAxisOnRight);
        Assert.Empty(s.View.Chart.LockTicks);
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
    public void WithAnErrorRateDrawnLockGoesToTheRightOnAScaleOfItsOwn()
    {
        PlotViewModel lockOnly = LockPlot();
        using Shown plain = Show(lockOnly);
        Assert.False(lockOnly.LeftAxisShowsErrorRate);
        Assert.False(lockOnly.LockAxisOnRight);
        Assert.Equal(PlotAxis.Left, lockOnly.AxisOf(lockOnly.Series[0]));
        Assert.Equal(new[] { 0.0, 20, 40, 60, 80, 100 }, plain.View.Chart.LeftTicks);
        Assert.Equal("40.0", lockOnly.LeftTickLabel(40));
        Assert.Equal(PlotViewModel.LockAxisLabel, lockOnly.LeftAxisLabel);
        Assert.Equal(PlotViewModel.FrameSyncLegendTitle, plain.View.FrameSyncLegend.Title);

        PlotViewModel both = BothPlot();
        using Shown s = Show(both);
        PlotChart chart = s.View.Chart;
        Assert.Equal(PlotViewModel.BepAxisLabel, both.LeftAxisLabel);
        Assert.Equal(new[] { "0.5", "1e-3", "1e-6", "1e-9", "1e-12" }, chart.LeftTicks.Select(both.LeftTickLabel));
        Assert.True(both.LockAxisOnRight);
        Assert.False(both.RightAxisVisible);   // no SNR: its axis stays away
        Assert.Equal(new[] { PlotAxis.RightLock, PlotAxis.Left },
                     new[] { 0, 2 }.Select(id => both.AxisOf(both.SeriesById(id)!)));
        // Lock is ticked where the error rates are, so that one grid serves both.
        Assert.Equal(chart.LeftTicks, chart.LockTicks);
        Assert.Equal(chart.LeftTicks.Select(chart.LeftToPixel), chart.LockTicks.Select(chart.LockToPixel));
        double plainRight = plain.Window.Bounds.Width - plain.View.Chart.PlotArea.Right;
        double room = s.Window.Bounds.Width - chart.PlotArea.Right;
        Assert.Equal(plain.View.Chart.PlotArea.Left - PlotChart.OuterMargin, room - plainRight, 0.5);

        // Each legend lists its side's series.
        Assert.Equal(PlotViewModel.DqeLegendTitle, s.View.FrameSyncLegend.Title);
        Assert.Equal(PlotViewModel.FrameSyncLegendTitle, s.View.SnrLegend.Title);
        Assert.Equal(new[] { 2 }, both.LegendEntries().Where(e => !e.OnRight).Select(e => e.Id));
        Assert.Equal(new[] { 0 }, both.LegendEntries().Where(e => e.OnRight).Select(e => e.Id));

        // In a running total's view the left axis reads plain numbers again, and nothing of lock is on the right.
        both.SetLockAxisView(LockAxisView.BitErrors);
        Dispatcher.UIThread.RunJobs();
        Assert.False(both.LeftAxisShowsErrorRate);
        Assert.False(both.LockAxisOnRight);
        Assert.Equal("1000.0", both.LeftTickLabel(1000));
        Assert.Equal(plain.View.Chart.PlotArea, chart.PlotArea);
    }

    [AvaloniaFact]
    public void LockAndSnrShareTheRightWithAScaleAndATitleEach()
    {
        PlotViewModel plot = EveryKindPlot();
        using Shown s = Show(plot);
        PlotChart chart = s.View.Chart;
        Assert.Equal(PlotViewModel.BothErrorRatesAxisLabel, plot.LeftAxisLabel);
        Assert.Equal(PlotViewModel.BitErrorsLegendTitle, s.View.FrameSyncLegend.Title);
        Assert.Equal(PlotViewModel.FrameSyncAndSnrLegendTitle, s.View.SnrLegend.Title);
        Assert.True(plot.LockAxisOnRight);
        Assert.True(plot.RightAxisVisible);
        Assert.Equal((0.0, 100.0), (plot.LockMin, plot.LockMax));
        Assert.Equal((40.0, 50.0), (plot.RightMin, plot.RightMax));
        Assert.Equal(PlotAxis.RightSnr, plot.AxisOf(plot.SeriesById(6)!));
        // Lock's scale is beside the plot, SNR's outside it, clear of its labels and title.
        Assert.True(chart.SnrAxisX > chart.PlotArea.Right + 50, $"{chart.SnrAxisX} against {chart.PlotArea.Right}");
        Assert.True(chart.SnrAxisX + 50 < s.Window.Bounds.Width);
        // Half way up is 50 % lock and 45 dB.
        Assert.Equal(chart.LockToPixel(50), chart.RightToPixel(45), 6);

        // With no error rate shown (Customize View), everything is where it always was.
        foreach (int id in new[] { 2, 4 }) plot.SetSeriesVisibleQuiet(id, false);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.False(plot.LeftAxisShowsErrorRate);
        Assert.False(plot.LockAxisOnRight);
        Assert.Equal(PlotViewModel.LockAxisLabel, plot.LeftAxisLabel);
        Assert.Equal("50.0", plot.LeftTickLabel(50));
        Assert.Equal(chart.PlotArea.Right, chart.SnrAxisX);
        Assert.Equal("SNR Series", s.View.SnrLegend.Title);

        // One error rate back: its own title, and lock to the right again.
        plot.SetSeriesVisibleQuiet(4, true);
        plot.CommitAppearance();
        Assert.Equal(PlotViewModel.BitErrorRateAxisLabel, plot.LeftAxisLabel);
        Assert.True(plot.LockAxisOnRight);
        // Lock hidden: its scale goes with it.
        plot.SetSeriesVisibleQuiet(0, false);
        plot.CommitAppearance();
        Assert.True(plot.LeftAxisShowsErrorRate);
        Assert.False(plot.LockAxisOnRight);
        // And with the rates hidden too, the axis is still the error rates' (there is no lock to give it to).
        plot.SetSeriesVisibleQuiet(4, false);
        plot.CommitAppearance();
        Assert.True(plot.LeftAxisShowsErrorRate);
    }

    [AvaloniaFact]
    public void ClearingForgetsALimitSetOnTheErrorRates()
    {
        PlotViewModel plot = EveryKindPlot();
        Assert.True(plot.LeftAxisShowsErrorRate);
        plot.SetLeftMinOverride(25);
        Assert.True(plot.HasRangeOverride);
        plot.Clear();
        Assert.False(plot.HasRangeOverride);   // or the next plot opens under it, the Reset View chip showing
    }

    [AvaloniaFact]
    public async System.Threading.Tasks.Task LocksLimitsGoWithItToTheRightAndTheErrorRatesHaveTheirOwn()
    {
        PlotViewModel plot = EveryKindPlot();
        foreach (int id in new[] { 2, 4 }) plot.SetSeriesVisibleQuiet(id, false);
        plot.CommitAppearance();
        using Shown s = Show(plot);
        PlotCommands commands = s.View.Commands!;
        Assert.False(commands.IsLockAxisOnRight);
        Assert.False(commands.SetLockMinCommand.CanExecute(null));
        plot.SetLeftMinOverride(98);   // of lock %, on the left

        foreach (int id in new[] { 2, 4 }) plot.SetSeriesVisibleQuiet(id, true);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((98.0, 100.0), (plot.LockMin, plot.LockMax));
        Assert.Equal((0.0, 100.0), (plot.LeftMin, plot.LeftMax));
        Assert.True(s.View.Chart.LockTicks.Length >= 2);   // too narrow for the steps: round values
        Assert.All(s.View.Chart.LockTicks, t => Assert.InRange(t, 98.0, 100.0));

        // The error rates' limits are the left axis's; lock's have items of their own while it is on the right.
        var prompts = new FakePrompts();
        s.View.Prompts = prompts;
        commands = s.View.Commands!;
        Assert.True(commands.IsLockAxisOnRight);
        prompts.Answers.Enqueue(25.0);
        await commands.SetLeftMinCommand.ExecuteAsync(null);
        Assert.Equal("Minimum % of the axis (0 is 0.5, 100 is 1e-12):", prompts.LastNumber.Label);
        prompts.Answers.Enqueue(75.0);
        await commands.SetLeftMaxCommand.ExecuteAsync(null);
        Assert.Equal((25.0, 75.0), (plot.LeftMin, plot.LeftMax));
        Assert.Equal((98.0, 100.0), (plot.LockMin, plot.LockMax));
        prompts.Answers.Enqueue(90.0);
        await commands.SetLockMinCommand.ExecuteAsync(null);
        Assert.Equal(("Set Lock Y-Axis Minimum", "Minimum lock %:", 98.0, 0.0, 99.0, 0), prompts.LastNumber);
        prompts.Answers.Enqueue(99.0);
        await commands.SetLockMaxCommand.ExecuteAsync(null);
        Assert.Equal(("Set Lock Y-Axis Maximum", "Maximum lock %:", 100.0, 91.0, 100.0, 0), prompts.LastNumber);
        Assert.Equal((90.0, 99.0), (plot.LockMin, plot.LockMax));
        Assert.Equal((25.0, 75.0), (plot.LeftMin, plot.LeftMax));

        plot.ResetYRange();
        Assert.False(plot.HasRangeOverride);
        Assert.Equal((0.0, 100.0), (plot.LockMin, plot.LockMax));
        Assert.Equal((0.0, 100.0), (plot.LeftMin, plot.LeftMax));
        // One of the error rates' alone is a changed view, which Reset View puts back.
        plot.SetLeftMinOverride(10);
        Assert.True(plot.CanResetView);
        // Each view keeps its own limits: the error rates' come back with their view, and neither of another view's
        // is read as one of them.
        plot.SetLeftMaxOverride(80);
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal(0.0, plot.LeftMin);
        plot.SetLeftMinOverride(3);
        plot.SetLeftMaxOverride(7);
        Assert.Equal((3.0, 7.0), (plot.LeftMin, plot.LeftMax));
        plot.SetLockAxisView(LockAxisView.MissedFrames);
        Assert.Equal(0.0, plot.LeftMin);
        plot.SetLeftMinOverride(4);
        plot.SetLeftMaxOverride(9);
        Assert.Equal((4.0, 9.0), (plot.LeftMin, plot.LeftMax));
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal((3.0, 7.0), (plot.LeftMin, plot.LeftMax));
        plot.SetLockAxisView(LockAxisView.LockPercent);
        Assert.Equal((10.0, 80.0), (plot.LeftMin, plot.LeftMax));
        plot.ResetYRange();
        Assert.False(plot.HasRangeOverride);
        // A limit of a view not shown is still a changed view.
        plot.SetLockAxisView(LockAxisView.MissedFrames);
        plot.SetLeftMaxOverride(9);
        plot.SetLockAxisView(LockAxisView.LockPercent);
        Assert.True(plot.HasRangeOverride);
    }

    [AvaloniaFact]
    public void LocksLineOnTheRightIsDrawnOnItsOwnScale()
    {
        // Lock flat at 99 % on a scale narrowed to 98 to 100 lies half way up; on the error rates' it would be at the
        // top. The BEP is at the bottom, out of its way.
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Lock(0, "Ch 5", 5, 0, X3, new[] { 99.0, 99.0, 99.0 }), Bep(1, "DQE 6", 6, 1, 0.0, 0.0, 0.0),
        });
        using Shown s = Show(plot);
        plot.SetLockMinOverride(98);
        Dispatcher.UIThread.RunJobs();
        PlotChart chart = s.View.Chart;
        Avalonia.Rect area = chart.PlotArea;
        Assert.Equal(area.Bottom, chart.LockToPixel(98), 6);
        Assert.Equal(area.Center.Y, chart.LockToPixel(99), 6);

        Avalonia.Point at = Frames.InWindow(chart, s.Window).Position;
        var row = new Avalonia.Rect(at.X + area.Left + 5, at.Y + area.Center.Y - 3, area.Width - 10, 6);
        using WriteableBitmap frame = Frames.Capture(s.Window);
        using ILockedFramebuffer fb = frame.Lock();
        int drawn = Frames.Near(fb, row, plot.SeriesById(0)!.Color);
        Assert.True(drawn > area.Width / 2, $"{drawn} pixels of lock's color along the middle of {area.Width}");
    }

    [AvaloniaFact]
    public void AMeasuredRatesReadoutTellsNoErrorsFromOne()
    {
        PlotViewModel plot = BerPlot();
        double Pixel(double x) => x * 10;
        string At(double x) => plot.Readout(x, x * 10, Pixel)!.Split('\n')[^1];
        Assert.Equal("BER 9.99e-4", At(0.0));
        Assert.Equal("BER 1.00e-6", At(1.0));
        Assert.Equal("BER < 1.00e-6 (no bit errors)", At(2.0));
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal("1001.00 bit errors", At(2.0));

        // A first window with no errors counted none either; one that compared nothing is 0.5 and says no such thing.
        var other = new PlotViewModel();
        other.SetSeries(new[]
        {
            Counted(2, "Other", 14, 0, 5.0, 6.0, 6.0),   // another stream's total, first: it says nothing of this one
            Ber(0, "PRN", 13, 1, 50.0, 0.0, 50.0), Counted(1, "PRN", 13, 1, 0.0, 0.0, 1.0),
        });
        plot = other;
        plot.SetSeriesVisibleQuiet(1, false);
        plot.SetSeriesVisibleQuiet(2, false);
        Assert.Equal("BER < 1.00e-6 (no bit errors)", At(0.0));
        Assert.Equal("BER 5.00e-1", At(1.0));
        Assert.Equal("BER 1.00e-6", At(2.0));
    }

    [AvaloniaFact]
    public void EstimatedAndCountedBitErrorsShareOneViewNamedForWhatItHolds()
    {
        PlotViewModel plot = EveryKindPlot(), dqe = DqePlot(), ber = BerPlot();
        using Shown s = Show(plot);
        PlotCommands commands = s.View.Commands!;
        Assert.Equal("Lock % / BEP / BER", commands.LockPercentViewName);
        Assert.Equal("Bit Errors", commands.BitErrorsViewName);
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal(new[] { 3, 5, 6 }, plot.LegendEntries().Select(e => e.Id).Order());
        Assert.Equal(5000.0 * 1.05, plot.LeftMax, 9);   // the larger of the two
        Assert.Equal(PlotViewModel.BitErrorsAxisLabel, plot.LeftAxisLabel);
        Assert.Equal("Switch the left axis to BEP / Bit Error Rate", commands.ViewModeChipTip);

        dqe.SetLockAxisView(LockAxisView.BitErrors);
        Assert.Equal(PlotViewModel.EstimatedBitErrorsAxisLabel, dqe.LeftAxisLabel);
        using Shown d = Show(dqe);
        Assert.Equal("Estimated Bit Errors", d.View.Commands!.BitErrorsViewName);

        using Shown b = Show(ber);
        Assert.Equal("BER", b.View.Commands!.LockPercentViewName);
        Assert.Equal("Show Bit Errors", b.View.ViewModeChip.Content);   // counted, so not "Estimated"
        Assert.Equal(PlotViewModel.BitErrorRateAxisLabel, ber.LeftAxisLabel);
        Assert.Equal(PlotViewModel.BitErrorRateLegendTitle, b.View.FrameSyncLegend.Title);
        Assert.Equal(new[] { LockAxisView.LockPercent, LockAxisView.BitErrors }, ber.AvailableViews);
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
        Assert.True(plot.LeftAxisShowsErrorRate);
        plot.SetLockAxisView(LockAxisView.BitErrors);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(left, s.View.Chart.PlotArea.Left);
        Assert.Equal(measured, s.View.Chart.TextMeasurements);

        // Another plot in the chart brings its own labels: the plain gutter again.
        s.View.Chart.Plot = LockPlot();
        Assert.Equal(plainLeft, s.View.Chart.PlotArea.Left);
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

        // Lock % and BEP share the first view, an axis each; each running total is shown alone, on its own scale.
        int[] Shown() => plot.LegendEntries().Select(e => e.Id).Order().ToArray();
        Assert.Equal(new[] { 0, 2 }, Shown());
        Assert.Equal(100.0, plot.LeftMax);

        s.Key(Avalonia.Input.Key.V);
        Assert.Equal(LockAxisView.MissedFrames, plot.LockAxisView);
        Assert.Equal(new[] { 1 }, Shown());
        Assert.Equal(7.0 * 1.05, plot.LeftMax, 9);
        Assert.Equal(PlotViewModel.MissedFramesAxisLabel, plot.LeftAxisLabel);
        Assert.Equal("Show Estimated Bit Errors", chip.Content);

        s.Key(Avalonia.Input.Key.V);
        Assert.Equal(LockAxisView.BitErrors, plot.LockAxisView);
        Assert.Equal(new[] { 3 }, Shown());
        Assert.Equal(4000.0 * 1.05, plot.LeftMax, 9);
        Assert.Equal(PlotViewModel.EstimatedBitErrorsAxisLabel, plot.LeftAxisLabel);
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
        Assert.Equal("Show Estimated Bit Errors", s.View.ViewModeChip.Content);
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
        PlotViewModel ber = BerPlot(), every = EveryKindPlot();
        Assert.Equal(new[] { "_ber", "_bit_errors" }, ber.AvailableViews.Select(ber.ImageSuffix));
        Assert.Equal(new[] { "_lock_bep_ber", "_missed_frames", "_bit_errors" },
                     every.AvailableViews.Select(every.ImageSuffix));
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

    [AvaloniaFact]
    public void ABitErrorRateStreamsSeriesExportAsTheRateAndImportBackToTheirPlaces()
    {
        PlotViewModel plot = BerPlot();
        string path = TempFiles.NewPath("ber", ".csv");
        using var temp = new TempScope(path);
        Assert.True(plot.ExportCsv(path));
        string[] lines = TempFiles.ReadAllText(path).Split("\r\n");
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),PRN 13 Bit Error Rate,PRN 13 Accumulated Bit Errors", lines[0]);
        Assert.EndsWith(",9.990010e-04,1000.000000", lines[1]);
        Assert.EndsWith(",9.999990e-07,1001.000000", lines[3]);

        var imported = new PlotViewModel();
        Assert.True(imported.LoadCsv(path));
        Assert.Equal(new[] { MetricType.BitErrorRate, MetricType.CountedBitErrors },
                     imported.Series.Select(x => x.Metric));
        Assert.Equal(plot.Series[0].Y, imported.Series[0].Y.Select(y => Math.Round(y, 6)));
        Assert.Equal(new[] { true, false }, imported.Series.Select(x => x.Visible));
        Assert.True(imported.LeftAxisShowsErrorRate);
        // The totals came with it, so the readout still tells no errors from one.
        Assert.EndsWith("(no bit errors)", imported.Readout(2.0, 20, x => x * 10));
    }

    [AvaloniaFact]
    public void OneChannelsLockAndItsBitErrorRateAreTwoColorsAndEachKeepsItsOwnTotals()
    {
        // The same channel of the same recording, opened twice: once as Frame Sync Lock and once as Bit Error Rate. On
        // two axes, both solid, in one hue they could not be told apart.
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Lock(0, "Ch 13", 13, 0, X3, new[] { 90.0, 95.0, 99.0 }),
            PlotFixtures.Missed(1, "Ch 13", 13, 0, X3, new[] { 0.0, 3.0, 7.0 }),
            PlotFixtures.Make(2, "Ch 13", MetricType.BitErrorRate, 13, 1, X3, new[] { 25.0, 50.0, 50.0 }, source: 1),
            PlotFixtures.Make(3, "Ch 13", MetricType.CountedBitErrors, 13, 1, X3, new[] { 9.0, 9.0, 9.0 }, source: 1),
        });
        Assert.Equal(PlotColors.StreamHues[0], plot.SeriesById(0)!.Color);
        Assert.Equal(PlotColors.StreamHues[1], plot.SeriesById(2)!.Color);
        Assert.Equal(plot.SeriesById(0)!.Color, plot.SeriesById(1)!.Color);
        Assert.Equal(plot.SeriesById(2)!.Color, plot.SeriesById(3)!.Color);
    }

    [AvaloniaFact]
    public void CustomizeViewNamesTheKindsPlottedAndKeepsAStreamAsOne()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(EveryKindPlot().Series);
        Assert.Equal(CustomizeViewModel.EveryKindDescription,
                     new CustomizeViewModel(plot, new FakePrompts()).LockSectionDescription);
        Assert.Equal(CustomizeViewModel.LockAndDqeDescription,
                     new CustomizeViewModel(DqePlot(), new FakePrompts()).LockSectionDescription);
        Assert.Equal(CustomizeViewModel.LockDescription,
                     new CustomizeViewModel(LockPlot(), new FakePrompts()).LockSectionDescription);
        // A stream's rate and total are one row, one name and one color.
        var c = new CustomizeViewModel(plot, new FakePrompts());
        Assert.Equal(new[] { "Ch 5", "DQE 6", "PRN 13" }, c.LockRows.Select(r => r.Name));
        plot.RenameSeries(4, "Link");
        Assert.Equal("Link", plot.SeriesById(5)!.Name);
        Assert.Equal(plot.SeriesById(4)!.Color, plot.SeriesById(5)!.Color);
    }
}
