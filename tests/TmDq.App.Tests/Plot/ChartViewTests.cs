using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Processing;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Plot;
using TmDq.Core;
using Xunit;
using static TmDq.App.Tests.AroundTheChartSupport;

namespace TmDq.App.Tests;

/// <summary>
/// The chart's view (plan step 4.4): the legend, the chip bar, the right-click menu and the keys, read from the
/// controls and, where it is drawing that matters, from rendered frames.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class ChartViewTests
{
    public ChartViewTests() => NativeCore.EnsureLoaded();

    [AvaloniaFact]
    public void TheChipBarIsOverTheChartAtTheTopLeftAndOnlyWithData()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        Assert.False(s.View.ChipBar.IsVisible);
        Assert.Same(s.View.Overlay, s.View.ChipBar.Parent);
        Assert.Same(s.View.ChipBar, s.View.ViewModeChip.Parent);
        Assert.Same(s.View.ChipBar, s.View.ResetChip.Parent);

        plot.SetSeries(LockStream(0, "Ch 5", 5, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.ChipBar.IsVisible);
        Rect chip = Frames.InWindow(s.View.ViewModeChip, s.Window), view = Frames.InWindow(s.View, s.Window);
        Assert.Equal(view.X + 8, chip.X, 6);
        Assert.Equal(view.Y + 8, chip.Y, 6);
        Assert.Equal(26, chip.Height, 6);
        // The Framesync legend, top left, does not meet it: it starts at the plot area, under the chips.
        Assert.False(chip.Intersects(Frames.InWindow(s.View.FrameSyncLegend, s.Window)));

        // Neither chip has anything to do for one SNR stream at rest: the bar takes no room.
        plot.SetSeries(SnrOnly().Series.ToArray());
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.ChipBar.IsVisible);
        Assert.False(s.View.ViewModeChip.IsVisible);
        Assert.False(s.View.ResetChip.IsVisible);
        Assert.Equal(new Size(0, 0), s.View.ChipBar.Bounds.Size);
    }

    [AvaloniaFact]
    public void ThePlotViewIsTheChartWithItsControlsOverItAndNothingAround()
    {
        // No control row around the chart (US4.0, US4.1). The chart
        // fills the view, and every control the view holds is in the overlay over it.
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Grid root = Assert.IsType<Grid>(s.View.Content);
        Assert.Equal(new Control[] { s.View.Chart, s.View.Overlay, s.View.LoadingLabel }, root.Children);
        Assert.Equal(s.View.Bounds.Size, s.View.Chart.Bounds.Size);
        Assert.Equal(s.View.Bounds.Size, s.View.Overlay.Bounds.Size);

        TemplatedControl[] controls = s.View.GetLogicalDescendants().OfType<TemplatedControl>().ToArray();
        Assert.Contains(s.View.ViewModeChip, controls);   // the walk reaches the chips
        Assert.All(controls, c => Assert.True(c.GetLogicalAncestors().Contains(s.View.Overlay),
                                              c.GetType().Name + " is outside the overlay"));
        Assert.False(s.View.LoadingLabel.IsHitTestVisible);
    }

    [AvaloniaFact]
    public void TheViewModeChipSwitchesTheLeftAxisAndIsNamedForWhereItGoes()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Button chip = s.View.ViewModeChip;
        Assert.True(chip.IsVisible);
        Assert.Equal("Show Missed Frames", chip.Content);
        Assert.Equal("Switch the left axis to Accumulated Missed Frames", ToolTip.GetTip(chip));

        s.Click(chip);
        Assert.Equal(LockAxisView.MissedFrames, plot.LockAxisView);
        Assert.Equal("Show Lock %", chip.Content);
        Assert.Equal("Switch the left axis to Frame Sync Lock (%)", ToolTip.GetTip(chip));
        // The click was the chip's: the chart under it did not pan or zoom.
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        s.Click(chip);
        Assert.Equal(LockAxisView.LockPercent, plot.LockAxisView);
    }

    [AvaloniaFact]
    public void TheResetChipAppearsOnlyOnceTheViewHasChanged()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Button chip = s.View.ResetChip;
        Assert.False(chip.IsVisible);
        Assert.Equal("Reset View", chip.Content);
        Assert.Equal("Restore the full time span and automatic axis scaling (or double-click the chart)",
                     ToolTip.GetTip(chip));

        plot.SetXViewByUser(0.5, 1.5);
        Dispatcher.UIThread.RunJobs();
        Assert.True(chip.IsVisible);
        s.Click(chip);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(chip.IsVisible);

        plot.SetLeftMaxOverride(42);
        Dispatcher.UIThread.RunJobs();
        Assert.True(chip.IsVisible);
        s.Click(chip);
        Assert.False(plot.HasRangeOverride);
        Assert.False(chip.IsVisible);
    }

    [AvaloniaFact]
    public void TheFramesyncLegendFloatsAtTheTopLeftOfThePlotAreaUnderItsTitleWithARowPerSeriesShown()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        PlotLegend legend = s.View.FrameSyncLegend;
        Assert.False(legend.IsVisible);
        Assert.Equal("Frame Sync Series", legend.Title);

        plot.SetSeries(LockStream(0, "CH-01 PRN 15 5M", 1, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.True(legend.IsVisible);
        Assert.Equal(1, legend.RowCount);
        Rect box = Frames.InWindow(legend, s.Window), view = Frames.InWindow(s.View, s.Window);
        Rect area = s.View.Chart.PlotArea;
        // In the plot area's top left corner, a margin in: clear of the left axis's labels and of the chips above the
        // area.
        Assert.Equal(view.X + area.Left + PlotLegend.EdgeMargin, box.Left, 6);
        Assert.Equal(view.Y + area.Top + PlotLegend.EdgeMargin, box.Top, 6);
        // A real row, well beyond the frame's own padding, under a title that does not scroll with the rows.
        Assert.True(box.Width > 2 * PlotLegend.ContentMargin + 40, $"the legend is {box.Width} wide");
        Assert.True(box.Height > 2 * PlotLegend.ContentMargin + 8, $"the legend is {box.Height} high");
        TextBlock title = legend.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "Frame Sync Series");
        Assert.Equal(FontWeight.SemiBold, title.FontWeight);
        Assert.True(Frames.InWindow(title, s.Window).Bottom <= Frames.InWindow(legend.Rows[0], s.Window).Top,
                    "the title is not above the first row");
        // The title's room is counted in the legend's height: a row that fits is not scrolled under it.
        Assert.True(legend.Scroll.Extent.Height <= legend.Scroll.Viewport.Height + 0.5, "a legend of one row scrolls");

        plot.SetSeries(LockStream(0, "CH-01 PRN 15 5M", 1, 0).Concat(LockStream(2, "CH-02 PRN 15 20M", 2, 1)));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, legend.RowCount);
        // A row: the swatch in the series' color, then the label.
        var row = (StackPanel)legend.Rows[1];
        Border swatch = Assert.IsType<Border>(row.Children[0]);
        Assert.Equal((PlotLegend.SwatchLength, PlotLegend.SwatchThickness), (swatch.Width, swatch.Height));
        Assert.Equal(plot.Series[2].Color, ((ISolidColorBrush)swatch.Background!).Color);
        Assert.Equal("CH-02 PRN 15 20M", Assert.IsType<TextBlock>(row.Children[1]).Text);
        Assert.Null(ToolTip.GetTip(row));   // its label is its whole name
        Assert.Equal(3,
                     Frames.InWindow(legend.Rows[1], s.Window).Top - Frames.InWindow(legend.Rows[0], s.Window).Bottom,
                     6);

        plot.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(legend.IsVisible);
        Assert.Equal(0, legend.RowCount);
    }

    [AvaloniaFact]
    public void TheLeftLegendStaysAtThePlotAreasEdgeWhenAWiderAxisMovesIt()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        plot.SetSeries(LockStream(0, "CH-01 PRN 15 5M", 1, 0));
        plot.SetLockAxisView(LockAxisView.MissedFrames);
        Dispatcher.UIThread.RunJobs();
        double before = s.View.Chart.PlotArea.Left;

        plot.SetLeftMaxOverride(PlotViewModel.MissedFramesOverrideMax);
        Frames.Capture(s.Window).Dispose();
        Dispatcher.UIThread.RunJobs();

        double area = s.View.Chart.PlotArea.Left;
        Assert.True(area > before, $"the axis did not widen: {before} then {area}");
        Rect view = Frames.InWindow(s.View, s.Window);
        Assert.Equal(view.X + area + PlotLegend.EdgeMargin,
                     Frames.InWindow(s.View.FrameSyncLegend, s.Window).Left, 6);
    }

    [AvaloniaFact]
    public void TheSnrLegendFloatsAtTheTopRightOfThePlotAreaWithAShortRowPerSeriesAndTheFullNameAHoverAway()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        PlotLegend legend = s.View.SnrLegend;
        Assert.False(legend.IsVisible);
        Assert.Equal("SNR Series", legend.Title);

        plot.SetSeries(new[] { Snr(0, 40, 0, 3, 0, "40 - CH-01 2250.5MHZ AGC 800Kbps RNRZ-L L_RCVR3") });
        Dispatcher.UIThread.RunJobs();
        Assert.True(legend.IsVisible);
        Assert.Equal(1, legend.RowCount);
        var row = (StackPanel)legend.Rows[0];
        Assert.Equal("CH40 L_RCVR3", ((TextBlock)row.Children[1]).Text);
        Assert.Equal("40 - CH-01 2250.5MHZ AGC 800Kbps RNRZ-L L_RCVR3", ToolTip.GetTip(row));
        Rect box = Frames.InWindow(legend, s.Window), view = Frames.InWindow(s.View, s.Window);
        Rect area = s.View.Chart.PlotArea;
        // In the plot area's top right corner, a margin in: clear of the right axis's labels, level with the left
        // legend's place.
        Assert.Equal(view.X + area.Right - PlotLegend.EdgeMargin, box.Right, 6);
        Assert.Equal(view.Y + area.Top + PlotLegend.EdgeMargin, box.Top, 6);
        Assert.NotNull(legend.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(b => b.Text == "SNR Series"));

        plot.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(legend.IsVisible);
        Assert.Equal(0, legend.RowCount);
    }

    [AvaloniaFact]
    public void TheTwoLegendsListEachOnesOwnMetricAndALegendWithNothingToListIsNotDrawn()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        PlotLegend frameSync = s.View.FrameSyncLegend, snr = s.View.SnrLegend;

        plot.SetSeries(LockStream(0, "Ch 5", 5, 0).Concat(new[] { Snr(10, 40, 0, 1, 0), Snr(11, 40, 0, 1, 2) }));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, true), (frameSync.IsVisible, snr.IsVisible));
        Assert.Equal(new[] { "Ch 5" },
                     frameSync.Rows.Select(r => ((Panel)r).Children.OfType<TextBlock>().Single().Text));
        Assert.Equal(new[] { "CH40 L_RCVR1", "CH40 C_RCVR1" },
                     snr.Rows.Select(r => ((Panel)r).Children.OfType<TextBlock>().Single().Text));
        // Side by side, in their own corners, level, and not on each other.
        Rect left = Frames.InWindow(frameSync, s.Window), right = Frames.InWindow(snr, s.Window);
        Assert.True(left.Right < right.Left, $"the legends meet: {left} and {right}");
        Assert.Equal(left.Top, right.Top, 6);

        // A plot with only one metric draws only its legend.
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, false), (frameSync.IsVisible, snr.IsVisible));
        plot.SetSeries(new[] { Snr(10, 40, 0, 1, 0) });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, true), (frameSync.IsVisible, snr.IsVisible));

        // Show Legend hides the two together, and brings both back.
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0).Concat(new[] { Snr(10, 40, 0, 1, 0) }));
        plot.LegendVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, false), (frameSync.IsVisible, snr.IsVisible));
        plot.LegendVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, true), (frameSync.IsVisible, snr.IsVisible));
    }

    [AvaloniaFact]
    public void AFramesyncLegendDraggedOffTheChartStopsAMarginInsideItsCorner()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotLegend legend = s.View.FrameSyncLegend;
        Point grab = s.At(legend);
        s.Window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(grab + new Point(-2000, -2000), RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(grab + new Point(-2000, -2000), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(legend.UserMoved);
        Assert.Equal(new Point(PlotLegend.EdgeMargin, PlotLegend.EdgeMargin), legend.Position);
        // Moved, it stays where it was put when the chart changes size.
        s.View.Width = 800;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Point(PlotLegend.EdgeMargin, PlotLegend.EdgeMargin), legend.Position);
    }

    [AvaloniaFact]
    public void TheYAxesAreTickedAtRoundValuesWhateverTheirRange()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Assert.Equal(new[] { 0.0, 20, 40, 60, 80, 100 }, s.View.Chart.LeftTicks);
        Assert.Empty(s.View.Chart.RightTicks);   // no Receiver SNR, no right axis

        // A maximum of 42 (a range as arbitrary as an accumulation's 1155) was ticked at 8.4, 16.8, 25.2...
        plot.SetLeftMaxOverride(42);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { 0.0, 10, 20, 30, 40 }, s.View.Chart.LeftTicks);

        plot.SetSeries(new[] { PlotFixtures.Snr(0, "red", 40, 0, 1, 0, new[] { 0.0, 2.0 }, new[] { 0.0, 50.0 }) });
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(s.View.Chart.LeftTicks);   // the left axis is hidden with nothing on it
        plot.SetRightMaxOverride(42);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { 0.0, 10, 20, 30, 40 }, s.View.Chart.RightTicks);
    }

    [AvaloniaFact]
    public void ATwoSecondViewIsTickedOnRoundFractionsOfASecondLabeledToTheMillisecondWithNoLabelOverAnother()
    {
        // A 2 s view was divided into ten ticks 0.22 s apart, each labeled to the second: the same time repeated, and
        // the last label, always drawn, drawn over the one before it.
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        AssertLabelsApart(s);
        Assert.Equal(new[] { "000:00:00:00.000", "000:00:00:00.500", "000:00:00:01.000", "000:00:00:01.500",
                             "000:00:00:02.000" },
                     plot.XTickLabels(ChartGeometry.TimeTicks(0.0, 2.0, PlotChart.XTickCount, plot.TimeOrigin)));

        // A view of whole seconds a tick (232 s of data) keeps the seconds alone.
        plot.SetSeries(new[] { PlotFixtures.Snr(0, "red", 40, 0, 1, 0, new[] { 0.0, 232.0 }, new[] { 50.0, 50.0 }) });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((0.0, 232.0), (plot.XViewMin, plot.XViewMax));
        AssertLabelsApart(s);
        Assert.All(s.View.Chart.DrawnXLabels, l => Assert.DoesNotContain(".", l.Text, StringComparison.Ordinal));

        // A tenth of a second: 20 ms ticks (every other one labeled where they are too close for all).
        plot.SetXViewByUser(0.5, 0.6);
        Dispatcher.UIThread.RunJobs();
        AssertLabelsApart(s);
        Assert.Equal(new[] { "000:00:00:00.500", "000:00:00:00.520", "000:00:00:00.540", "000:00:00:00.560",
                             "000:00:00:00.580", "000:00:00:00.600" },
                     plot.XTickLabels(ChartGeometry.TimeTicks(0.5, 0.6, PlotChart.XTickCount, plot.TimeOrigin)));
    }

    /// <summary>A frame drawn, the chart drew at least three X labels, each its own time, and no two overlap.</summary>
    private static void AssertLabelsApart(Shown s)
    {
        Frames.Capture(s.Window).Dispose();
        PlotChart chart = s.View.Chart;
        IReadOnlyList<(string Text, Rect Bounds)> labels = chart.DrawnXLabels;
        Assert.True(labels.Count >= 3, $"{labels.Count} labels drawn");
        Assert.Equal(labels.Count, labels.Select(l => l.Text).Distinct(StringComparer.Ordinal).Count());
        for (int i = 1; i < labels.Count; i++)
            Assert.True(labels[i].Bounds.Left >= labels[i - 1].Bounds.Right - 1e-9,
                        $"{labels[i - 1].Text} ends at {labels[i - 1].Bounds.Right}, {labels[i].Text} starts at " +
                        $"{labels[i].Bounds.Left}");
        Assert.True(labels[^1].Bounds.Right <= chart.Bounds.Width + 1e-9);
    }

    [AvaloniaFact]
    public void TheLastTimeLabelIsAlwaysDrawnAndTheLabelsItWouldRunIntoGiveWay()
    {
        double[] hundreds = { 100.0, 100, 100, 100 };
        // Labels 100 wide, the right edge at 300: the first at 0 to 100, the second at 140 to 240, the third (180)
        // skipped as it runs into the second. The last, centered at 290, is pulled inside the edge to 200 to 300, over
        // the second: the second gives way, and the first and last are left.
        Assert.Equal(new[] { (0, 0.0), (3, 200.0) },
                     PlotChart.XLabelPlaces(new[] { 50.0, 190.0, 230.0, 290.0 }, hundreds, 300));
        // A last label pulled in that clears the one before takes nothing away.
        Assert.Equal(new[] { (0, 0.0), (1, 110.0), (2, 300.0) },
                     PlotChart.XLabelPlaces(new[] { 50.0, 160.0, 395.0 }, hundreds, 400));
        // Nor does one that fits where it is; and a label off the left edge is pulled in to 0.
        Assert.Equal(new[] { (0, 0.0), (1, 150.0) },
                     PlotChart.XLabelPlaces(new[] { 20.0, 200.0 }, hundreds, 400));
        Assert.Empty(PlotChart.XLabelPlaces(Array.Empty<double>(), Array.Empty<double>(), 300));
    }

    [AvaloniaFact]
    public void TheSnrLegendSitsLeftOfTheRightAxisLabelsAndTheFramesyncOneRightOfTheLeftAxisLabels()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        PlotLegend right = s.View.SnrLegend, left = s.View.FrameSyncLegend;

        // Receiver SNR is on the right axis, whose labels and title are in the gutter beyond the plot area: the legend
        // ends a margin inside the plot area, so it covers none of them (it covered them once: v3.0 to v3.2).
        plot.SetSeries(new[] { PlotFixtures.Snr(0, "red", 40, 0, 1, 0, new[] { 0.0, 2.0 }, new[] { 50.0, 50.0 }) });
        Dispatcher.UIThread.RunJobs();
        Assert.True(plot.RightAxisVisible);
        Rect area = s.View.Chart.PlotArea;
        Assert.True(area.Right < s.View.Bounds.Width - 40, $"the gutter is {s.View.Bounds.Width - area.Right} wide");
        Assert.Equal(area.Right - PlotLegend.EdgeMargin, right.Position.X + right.Bounds.Width, 6);

        // Resized, it follows the plot area, not the chart.
        s.View.Width = 800;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(s.View.Chart.PlotArea.Right - PlotLegend.EdgeMargin, right.Position.X + right.Bounds.Width, 6);

        // The left legend starts a margin inside the plot area, which leaves the left axis's labels and title
        // uncovered.
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.True(plot.LeftAxisVisible);
        Assert.True(s.View.Chart.PlotArea.Left > 40, $"the left gutter is {s.View.Chart.PlotArea.Left} wide");
        Assert.Equal(s.View.Chart.PlotArea.Left + PlotLegend.EdgeMargin, left.Position.X, 6);
    }

    [AvaloniaFact]
    public void TheLegendIsBuiltAgainForWhatItListsAndNotWhenTheWindowOrAnAxisMoves()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotLegend legend = s.View.FrameSyncLegend;
        Control row = legend.Rows[0];
        string Label() => ((Panel)legend.Rows[0]).Children.OfType<TextBlock>().Single().Text!;
        Assert.Equal("Ch 5", Label());

        // The window and the axes have nothing to do with the rows: a pan step must not rebuild them (twice a step, it
        // once did: every row, for the notifications of the window and of the properties it raised).
        double span = plot.XViewMax - plot.XViewMin;
        plot.SetXViewByUser(plot.XViewMin + span * 0.1, plot.XViewMax - span * 0.1);
        plot.ApplyTimeWindow(plot.XViewMin + span * 0.05, plot.XViewMax - span * 0.05, "a", "b");
        plot.ZoomBack();
        plot.SetLeftMinOverride(10.0);
        plot.ResetXRange();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(row, legend.Rows[0]);

        // What it lists does rebuild them: a rename, the metric in view, a series hidden, the legend switched off.
        plot.RenameSeries(0, "Renamed");
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.NotSame(row, legend.Rows[0]);
        Assert.Equal("Renamed", Label());

        plot.SetLockAxisView(LockAxisView.MissedFrames);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, legend.RowCount);
        Assert.Equal("Renamed", Label());   // the missed-frames series: a stream's two are renamed together

        plot.SetSeriesVisibleQuiet(1, false);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, legend.RowCount);
        Assert.False(legend.IsVisible);

        plot.SetSeriesVisibleQuiet(1, true);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.True(legend.IsVisible);
        plot.LegendVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(legend.IsVisible);
        plot.LegendVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(legend.IsVisible);
    }

    [AvaloniaFact]
    public void TheDataLayerIsPaintedAgainForAWindowOrATitleAndNotForAPropertyItDoesNotDraw()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotChart chart = s.View.Chart;
        Frames.Capture(s.Window);
        int renders = chart.DataLayerRenders;

        // The legend's switch is a property of the plot the chart does not draw, and so is a zoom's history: the cached
        // layer stays (a toggle with L on a heavy plot repainted every line).
        plot.LegendVisible = false;
        Frames.Capture(s.Window);
        plot.LegendVisible = true;
        Frames.Capture(s.Window);
        Assert.Equal(renders, chart.DataLayerRenders);

        // What it does draw: the window, and the title.
        double span = plot.XViewMax - plot.XViewMin;
        plot.SetXViewByUser(plot.XViewMin + span * 0.1, plot.XViewMax - span * 0.1);
        Frames.Capture(s.Window);
        Assert.Equal(renders + 1, chart.DataLayerRenders);
        plot.Title = "A different title";
        Frames.Capture(s.Window);
        Assert.Equal(renders + 2, chart.DataLayerRenders);
    }

    [AvaloniaFact]
    public void TheDataLayersBitmapIsPaintedAgainAtTheSameSizeAndMadeAgainOnlyForANewSize()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotChart chart = s.View.Chart;
        Frames.Capture(s.Window);
        int made = chart.BackingBitmapsMade, renders = chart.DataLayerRenders;
        Color lockColor = plot.Series[0].Color;
        Rect area = Frames.InWindow(chart, s.Window);
        Rect plotArea = chart.PlotArea;
        // Pixels of the plot area in the lock series' color, or within a little of it.
        int Colored()
        {
            using ILockedFramebuffer fb = Frames.Capture(s.Window).Lock();
            int n = 0;
            for (int y = (int)(area.Top + plotArea.Top); y < (int)(area.Top + plotArea.Bottom); y++)
                for (int x = (int)(area.Left + plotArea.Left); x < (int)(area.Left + plotArea.Right); x++)
                {
                    uint p = Frames.Pixel(fb, x, y);
                    int d = Math.Abs((int)((p >> 16) & 0xFF) - lockColor.R) +
                            Math.Abs((int)((p >> 8) & 0xFF) - lockColor.G) +
                            Math.Abs((int)(p & 0xFF) - lockColor.B);
                    if (d < 40) n++;
                }
            return n;
        }
        Assert.True(Colored() > 20);

        // Painted again for a title and for the series gone: the same bitmap, cleared first, so the line drawn before
        // is not left.
        plot.Title = "Another title";
        Frames.Capture(s.Window);
        plot.SetSeriesVisibleQuiet(plot.Series[0].Id, false);
        plot.CommitAppearance();
        Assert.Equal(0, Colored());
        Assert.Equal(renders + 2, chart.DataLayerRenders);
        Assert.Equal(made, chart.BackingBitmapsMade);

        // A new size is a new bitmap.
        s.View.Width = 700;
        Frames.Capture(s.Window);
        Assert.Equal(made + 1, chart.BackingBitmapsMade);
    }

    [AvaloniaFact]
    public void TheTextTheLayoutIsMadeOfIsMeasuredOnceUntilTheThemeChanges()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotChart chart = s.View.Chart;
        Frames.Capture(s.Window);
        int measured = chart.TextMeasurements;
        Rect area = chart.PlotArea;

        // A cursor move asks for the layout several times over; the text was measured once already.
        for (int i = 0; i < 20; i++) s.Window.MouseMove(s.At(chart) + new Point(i, 0), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(area, chart.PlotArea);
        Assert.Equal(measured, chart.TextMeasurements);

        var app = (App)Application.Current!;
        using var themeScope = ThemeScope.Keep();
        app.ApplyTheme(app.ActualThemeVariant != ThemeVariant.Dark);
        Dispatcher.UIThread.RunJobs();
        _ = chart.PlotArea;
        Assert.Equal(measured + 1, chart.TextMeasurements);
        Assert.Equal(area, chart.PlotArea);   // the same font: the same layout
    }

    [AvaloniaFact]
    public void TheLeftAxisLabelsAreReadForTheWidestOnceUntilARangeChanges()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        PlotChart chart = s.View.Chart;
        Frames.Capture(s.Window);
        int scans = chart.LeftLabelScans;
        Assert.True(scans > 0);

        // A cursor move asks for the layout several times over, and each asking took the axis's ticks and labels.
        for (int i = 0; i < 20; i++) s.Window.MouseMove(s.At(chart) + new Point(i, 0), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        _ = chart.PlotArea;
        Assert.Equal(scans, chart.LeftLabelScans);

        plot.SetLeftMaxOverride(80);   // other ticks, so perhaps a wider label
        _ = chart.PlotArea;
        Assert.Equal(scans + 1, chart.LeftLabelScans);
    }

    [AvaloniaFact]
    public void ADenseLegendIsCappedAndScrollsWithoutCoveringALabel()
    {
        PlotViewModel plot = SnrOnly(48);
        using Shown s = Show(plot);
        PlotLegend legend = s.View.SnrLegend;
        Assert.Equal(48, legend.RowCount);
        Assert.Equal(240, legend.Bounds.Height, 6);   // 60 % of the chart's 400
        Assert.True(legend.Scroll.Extent.Height > legend.Scroll.Viewport.Height);
        ScrollBar bar = legend.GetVisualDescendants().OfType<ScrollBar>()
                              .Single(b => b.Orientation == Orientation.Vertical);
        Assert.True(bar.IsVisible);
        Assert.False(legend.Scroll.AllowAutoHide);   // always shown, as v2.14.2's was
        Rect barBox = Frames.InWindow(bar, s.Window);
        Assert.Equal(PlotLegend.ScrollGutter, barBox.Width, 6);   // the theme's bar fills the gutter left for it
        foreach (Control row in legend.Rows)
        {
            Rect text = Frames.InWindow(((StackPanel)row).Children[1], s.Window);
            Assert.True(text.Right <= barBox.Left,
                        $"a label ends at {text.Right}, under the scroll bar at {barBox.Left}");
        }

        // A drag on the scroll bar scrolls the rows and leaves the legend where it is.
        Point at = legend.Position;
        Rect thumb = Frames.InWindow(bar.GetVisualDescendants().OfType<Thumb>().Single(), s.Window);
        s.Window.MouseDown(thumb.Center, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(thumb.Center + new Point(-100, 40), RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(thumb.Center + new Point(-100, 40), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(at, legend.Position);
        Assert.False(legend.UserMoved);
        Assert.True(legend.Scroll.Offset.Y > 0);

        // So wide a name is capped too, at a fraction of the chart's width.
        plot.SetSeries(new[] { PlotFixtures.Lock(0, new string('W', 300), 1, 0, X3, X3) });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(270, s.View.FrameSyncLegend.Bounds.Width, 6);   // 45 % of the chart's 600
    }

    [AvaloniaFact]
    public void TheLegendIsDraggedAnywhereInsideTheChartAndKeptThere()
    {
        PlotViewModel plot = SnrOnly();
        using Shown s = Show(plot);
        PlotLegend legend = s.View.SnrLegend;
        Point start = legend.Position;
        Assert.False(legend.UserMoved);

        Point grab = s.At(legend);
        s.Window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(grab + new Point(-200, 100), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(start + new Point(-200, 100), legend.Position);
        Assert.True(legend.UserMoved);
        // Dragged off the chart, it stops a margin inside it.
        s.Window.MouseMove(grab + new Point(-2000, 2000), RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(grab + new Point(-2000, 2000), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Point(PlotLegend.EdgeMargin, 400 - legend.Bounds.Height - PlotLegend.EdgeMargin),
                     legend.Position);
        // The drag was the legend's: the chart under it did not pan.
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        // Moving the mouse after the release moves nothing.
        s.Window.MouseMove(grab, RawInputModifiers.None);
        Assert.Equal(PlotLegend.EdgeMargin, legend.Position.X);

        // A smaller chart keeps it inside; a new series leaves it where it was put.
        s.View.Height = 200;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(200 - legend.Bounds.Height - PlotLegend.EdgeMargin, legend.Position.Y, 6);
        plot.SetSeries(new[] { Snr(0, 41, 0, 2, 0) });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(PlotLegend.EdgeMargin, legend.Position.X);

        // Off the other corner, it stops a margin inside that one too.
        grab = s.At(legend);
        s.Window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(grab + new Point(2000, -2000), RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(grab + new Point(2000, -2000), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Point(600 - legend.Bounds.Width - PlotLegend.EdgeMargin, PlotLegend.EdgeMargin),
                     legend.Position);
    }

    [AvaloniaFact]
    public void AnUndraggedLegendFollowsItsCornerWhenTheChartIsResized()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0).Concat(new[] { Snr(10, 40, 0, 1, 0) }));
        using Shown s = Show(plot);
        s.View.Width = 800;
        Dispatcher.UIThread.RunJobs();
        PlotLegend left = s.View.FrameSyncLegend, right = s.View.SnrLegend;
        Rect area = s.View.Chart.PlotArea;
        Assert.Equal(area.Left + PlotLegend.EdgeMargin, left.Position.X, 6);
        Assert.Equal(area.Right - right.Bounds.Width - PlotLegend.EdgeMargin, right.Position.X, 6);
        Assert.Equal(area.Top + PlotLegend.EdgeMargin, left.Position.Y, 6);
        Assert.Equal(left.Position.Y, right.Position.Y, 6);
    }

    [AvaloniaFact]
    public void ALegendSwatchIsInTheColorTheLineIsDrawnInAndFollowsAChangeOfTheme()
    {
        // the gold: pale on the light theme; a lock curve, so a solid line and a bar swatch
        Color yellow = PlotColors.StreamHues[9];
        var plot = new PlotViewModel();
        plot.SetSeries(new[] { PlotFixtures.Lock(0, "yellow", 1, 0, new[] { 0.0, 2.0 }, new[] { 50.0, 50.0 }) });
        plot.RecolorSeries(0, yellow);
        using Shown s = Show(plot);
        Color Swatch() =>
            ((ImmutableSolidColorBrush)((Border)((Panel)s.View.FrameSyncLegend.Rows[0]).Children[0]).Background!).Color;
        Assert.Equal(ChartPalette.Light.SeriesColor(yellow), Swatch());
        Assert.NotEqual(yellow, Swatch());
        // A row built after the view is shown (a recolor rebuilds them) is in the theme's version of its color from
        // the start.
        Color pale = Color.FromRgb(250, 250, 150);
        plot.RecolorSeries(0, pale);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ChartPalette.Light.SeriesColor(pale), Swatch());
        Assert.NotEqual(pale, Swatch());
        plot.RecolorSeries(0, yellow);
        plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        s.Window.RequestedThemeVariant = ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(yellow, Swatch());
        s.Window.RequestedThemeVariant = ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ChartPalette.Light.SeriesColor(yellow), Swatch());
    }

    [AvaloniaFact]
    public void ADottedSeriesHasADottedSwatchAndAStrongOneAThickerOne()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Lock(0, "plain", 1, 0, new[] { 0.0, 2.0 }, new[] { 50.0, 50.0 }),
            PlotFixtures.Snr(1, "dotted", 1, 0, 16, 0, new[] { 0.0, 2.0 }, new[] { 60.0, 60.0 }),
            PlotFixtures.Snr(2, "dotted and strong", 1, 0, 16, 2, new[] { 0.0, 2.0 }, new[] { 70.0, 70.0 }),
        });
        using Shown s = Show(plot);
        Dispatcher.UIThread.RunJobs();
        Border Swatch(int row) => Assert.IsType<Border>(
            ((StackPanel)(row == 0 ? s.View.FrameSyncLegend : s.View.SnrLegend)
                .Rows[row == 0 ? 0 : row - 1]).Children[0]);

        // A Frame Sync Lock series is solid: a bar in its color.
        Assert.IsType<ImmutableSolidColorBrush>(Swatch(0).Background);
        Assert.Null(Swatch(0).Child);
        Assert.Equal(PlotLegend.SwatchThickness, Swatch(0).Height);

        // Every Receiver SNR series is dotted: dots with the line's own dots, in its color; and the strong one
        // thicker, as its line is.
        var dots = Assert.IsType<Avalonia.Controls.Shapes.Line>(Swatch(1).Child);
        Assert.Equal(PlotChart.SeriesDots, dots.StrokeDashArray!);
        Assert.Equal(PlotLegend.SwatchThickness, dots.StrokeThickness);
        Assert.Equal(PlotLegend.SwatchLength, dots.EndPoint.X - dots.StartPoint.X);
        Assert.Null(Swatch(1).Background);
        Assert.Equal(PlotLegend.StrongSwatchThickness, Swatch(2).Height);
        Assert.Equal(PlotLegend.StrongSwatchThickness,
                     Assert.IsType<Avalonia.Controls.Shapes.Line>(Swatch(2).Child).StrokeThickness);

        // The dots follow the theme as a bar does: a pale color is drawn darker in the light theme.
        Color own = plot.Series[1].Color;
        Assert.Equal(ChartPalette.Light.SeriesColor(own), ((ISolidColorBrush)dots.Stroke!).Color);
    }

    [AvaloniaFact]
    public void TheLegendIsTranslucentSoTheDataBehindItShows()
    {
        var plot = new PlotViewModel();
        // A red series flat across the middle of the plot.
        plot.SetSeries(new[] { PlotFixtures.Snr(0, "red", 40, 0, 1, 0, new[] { 0.0, 2.0 }, new[] { 50.0, 50.0 }) });
        plot.RecolorSeries(0, Color.FromRgb(204, 0, 0));
        plot.SetRightMinOverride(0);
        plot.SetRightMaxOverride(100);
        using Shown s = Show(plot);
        PlotLegend legend = s.View.SnrLegend;
        Assert.Equal(ChartPalette.Light.LegendBackground, ((ImmutableSolidColorBrush)legend.Background!).Color);
        Assert.Equal(185, ChartPalette.Light.LegendBackground.A);

        // Dragged so that it lies across the line.
        double lineY = s.View.Chart.RightToPixel(50);
        Point grab = s.At(legend);
        Point to = s.At(300, lineY);
        s.Window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Rect box = Frames.InWindow(legend, s.Window).Deflate(2);
        Assert.True(box.Top < s.At(0, lineY).Y && box.Bottom > s.At(0, lineY).Y);
        using ILockedFramebuffer fb = Frames.Capture(s.Window).Lock();
        int reddish = 0;
        for (int y = (int)box.Top; y < (int)box.Bottom; y++)
            for (int x = (int)box.Left; x < (int)box.Right; x++)
            {
                uint p = Frames.Pixel(fb, x, y);
                int r = (int)(p >> 16) & 0xFF, g = (int)(p >> 8) & 0xFF, b = (int)p & 0xFF;
                if (r > g + 40 && r > b + 40) reddish++;
            }
        Assert.True(reddish > 10, $"only {reddish} pixels of the line show through the legend");
    }

    [AvaloniaFact]
    public void AHiddenLegendStaysHiddenUntilShownAgain()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        Assert.True(s.View.FrameSyncLegend.IsVisible);
        plot.LegendVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(s.View.FrameSyncLegend.IsVisible);
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0).Concat(LockStream(2, "Ch 6", 6, 1)));
        Dispatcher.UIThread.RunJobs();
        Assert.False(s.View.FrameSyncLegend.IsVisible);
        Assert.Equal(2, s.View.FrameSyncLegend.RowCount);
        plot.Clear();   // a new recording keeps the choice
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.False(s.View.FrameSyncLegend.IsVisible);
        plot.LegendVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.FrameSyncLegend.IsVisible);
    }

    private static MenuItem Item(ItemsControl menu, string header) => Menus.Item(menu, header);

    private static string[] Headers(ItemsControl menu) => Menus.Headers(menu);

    // What a click on the item runs, with its parameter; an item that asks the user is waited for.
    private static async Task Choose(MenuItem item)
    {
        Assert.True(item.Command!.CanExecute(item.CommandParameter), item.Header + " cannot run");
        if (item.Command is IAsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync(item.CommandParameter);
        else item.Command.Execute(item.CommandParameter);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void TheMenuLeadsWithTheTitleAndHoldsEveryPlotControlAndNoExport()
    {
        using Shown s = Show(LockPlot(), prompts: new FakePrompts());
        ContextMenu menu = Menus.Open(s.View);
        Assert.Equal(new[]
        {
            "Set Plot Title...", "-", "Plot File", "Remove Files...", "Clear Plot...", "View Mode  (V)", "-",
            "Customize View", "Show Legend", "Readout", "-", "X Axis", "Y Axes", "Reset View",
        }, Headers(menu));
        // The series' look, three ways, under Customize View: the dialog first, then the two that need no dialog.
        MenuItem customize = Item(menu, "Customize View");
        Assert.Equal(new[] { "Manual Override...", "Auto Color", "Reset Colors..." }, Headers(customize));
        Assert.Same(s.View.Commands!.CustomizeCommand, Item(customize, "Manual Override...").Command);
        Assert.Same(s.View.Commands!.AutoColorCommand, Item(customize, "Auto Color").Command);
        Assert.Same(s.View.Commands!.ResetColorsCommand, Item(customize, "Reset Colors...").Command);
        Assert.Equal(new[] { "Set Time Window...", "Zoom Back", "Reset Span" }, Headers(Item(menu, "X Axis")));
        Assert.Equal(new[]
                     {
                         "Set Left Min...", "Set Left Max...", "-", "Set Lock Min...", "Set Lock Max...", "-",
                         "Set Right Min...", "Set Right Max...", "-", "Reset"
                     },
                     Headers(Item(menu, "Y Axes")));
        // Lock %'s limits are offered while an error rate has sent it to the right: here it is on the left.
        Assert.Equal(new[] { true, true, false, false, false, true, true, true, true, true },
                     Item(menu, "Y Axes").Items.OfType<Control>().Select(i => i.IsVisible));
        // A view for each running total; a Frame Sync plot offers its two, the DQM/DQE stream's is hidden.
        MenuItem viewMode = Item(menu, "View Mode  (V)");
        Assert.Equal(new[] { "Lock %", "Missed Frames", "Estimated Bit Errors" }, Headers(viewMode));
        Assert.Equal(new[] { true, true, false }, viewMode.Items.OfType<MenuItem>().Select(i => i.IsVisible));
        Assert.DoesNotContain(Headers(menu), h => h.Contains("Export"));
        // Plot File waits for batch runs (plan step 4.7): one recording has nothing to switch between.
        Assert.False(Item(menu, "Plot File").IsEnabled);
        Assert.True(Item(menu, "Remove Files...").IsEnabled);   // with a plot there is always something to remove
        Assert.Same(s.View.Commands!.RemoveFileCommand, Item(menu, "Remove Files...").Command);
        Assert.True(Item(menu, "Clear Plot...").IsEnabled);
        Assert.Same(s.View.Commands!.ClearPlotCommand, Item(menu, "Clear Plot...").Command);
        s.Window.Close();

        // Without a plot there is nothing to bind to, and no menu.
        using Shown bare = Show(null);
        Assert.Null(bare.View.Commands);
        Assert.False(bare.View.ChipBar.IsVisible);
        Assert.False(bare.View.LoadingLabel.IsVisible);
        Point p = bare.At(300, 200);
        bare.Window.MouseDown(p, MouseButton.Right, RawInputModifiers.None);
        bare.Window.MouseUp(p, MouseButton.Right, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(bare.View.ChartMenu.IsOpen);
    }

    [AvaloniaFact]
    public void TheMenuAdvertisesEveryKeyOfThePlot()
    {
        using Shown s = Show(LockPlot(), prompts: new FakePrompts());
        ContextMenu menu = Menus.Open(s.View);
        Assert.Contains("(V)", (string)Item(menu, "View Mode  (V)").Header!);
        Assert.Equal(new KeyGesture(Key.L), Item(menu, "Show Legend").InputGesture);
        Assert.Equal(new KeyGesture(Key.R), Item(menu, "Reset View").InputGesture);
        Assert.Equal(new KeyGesture(Key.Home), Item(Item(menu, "X Axis"), "Reset Span").InputGesture);
        Assert.Equal(new KeyGesture(Key.Back), Item(Item(menu, "X Axis"), "Zoom Back").InputGesture);
        // Advertised only: the keys are the plot's, so a menu item's gesture must not be a hot key of its own.
        Assert.All(new[] { Item(menu, "Show Legend"), Item(menu, "Reset View") }, i => Assert.Null(i.HotKey));
    }

    [AvaloniaFact]
    public void TheMenusDataItemsWaitForData()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot, prompts: new FakePrompts());
        ContextMenu empty = Menus.Open(s.View);
        foreach (string h in new[]
                 {
                     "Set Plot Title...", "Plot File", "View Mode  (V)", "Customize View", "Show Legend", "Readout",
                     "X Axis", "Y Axes", "Reset View"
                 })
            Assert.False(Item(empty, h).IsEffectivelyEnabled, h + " is enabled without data");
        foreach (string h in new[] { "Manual Override...", "Auto Color", "Reset Colors..." })
            Assert.False(Item(Item(empty, "Customize View"), h).IsEffectivelyEnabled, h + " is enabled without data");
        Assert.Empty(Item(empty, "Readout").Items);

        plot.SetSeries(LockStream(0, "Ch 5", 5, 0));
        ContextMenu menu = Menus.Open(s.View);
        foreach (string h in new[]
                 {
                     "Set Plot Title...", "View Mode  (V)", "Customize View", "Show Legend", "Readout", "X Axis",
                     "Y Axes", "Reset View"
                 })
            Assert.True(Item(menu, h).IsEffectivelyEnabled, h + " is disabled with data");
        foreach (string h in new[] { "Manual Override...", "Auto Color", "Reset Colors..." })
            Assert.True(Item(Item(menu, "Customize View"), h).IsEffectivelyEnabled, h + " is disabled with data");
        // One metric only: nothing to switch to.
        plot.SetSeries(SnrOnly().Series.ToArray());
        Assert.False(Item(Menus.Open(s.View), "View Mode  (V)").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task TheMenuSetsTheViewModeAndTheLegend()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot, prompts: new FakePrompts());
        ContextMenu menu = Menus.Open(s.View);
        MenuItem lockItem = Item(Item(menu, "View Mode  (V)"), "Lock %");
        MenuItem accum = Item(Item(menu, "View Mode  (V)"), "Missed Frames");
        Assert.Equal(MenuItemToggleType.Radio, accum.ToggleType);
        Assert.True(lockItem.IsChecked);
        Assert.False(accum.IsChecked);
        await Choose(accum);
        Assert.Equal(LockAxisView.MissedFrames, plot.LockAxisView);
        Assert.True(Item(Item(Menus.Open(s.View), "View Mode  (V)"), "Missed Frames").IsChecked);
        await Choose(Item(Item(Menus.Open(s.View), "View Mode  (V)"), "Lock %"));
        Assert.Equal(LockAxisView.LockPercent, plot.LockAxisView);

        MenuItem legend = Item(menu, "Show Legend");
        Assert.Equal(MenuItemToggleType.CheckBox, legend.ToggleType);
        Assert.True(legend.IsChecked);
        await Choose(legend);
        Assert.False(plot.LegendVisible);
        Assert.False(s.View.FrameSyncLegend.IsVisible);
        Assert.False(Item(Menus.Open(s.View), "Show Legend").IsChecked);
        await Choose(Item(Menus.Open(s.View), "Show Legend"));
        Assert.True(s.View.FrameSyncLegend.IsVisible);
    }

    [AvaloniaFact]
    public async Task TheMenusAxisItemsResetZoomBackAndAsk()
    {
        PlotViewModel plot = LockPlot();
        var prompts = new FakePrompts();
        using Shown s = Show(plot, prompts: prompts);

        Assert.False(Item(Item(Menus.Open(s.View), "X Axis"), "Zoom Back").IsEffectivelyEnabled);
        plot.ApplyBandZoom(0.2, 1.8);
        MenuItem back = Item(Item(Menus.Open(s.View), "X Axis"), "Zoom Back");
        Assert.True(back.IsEffectivelyEnabled);
        await Choose(back);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(plot.CanZoomBack);

        plot.SetXViewByUser(0.5, 1.5);
        plot.SetLeftMinOverride(10);
        plot.SetLeftMaxOverride(42);
        plot.SetRightMinOverride(2);
        plot.SetRightMaxOverride(24);
        ContextMenu menu = Menus.Open(s.View);
        await Choose(Item(Item(menu, "X Axis"), "Reset Span"));
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.True(plot.HasRangeOverride);   // the span only
        plot.SetXViewByUser(0.5, 1.5);
        await Choose(Item(Item(menu, "Y Axes"), "Reset"));
        Assert.False(plot.HasRangeOverride);
        Assert.Equal((0.5, 1.5), (plot.XViewMin, plot.XViewMax));   // the limits only

        plot.SetXViewByUser(0.5, 1.5);
        plot.SetRightMaxOverride(24);
        await Choose(Item(Menus.Open(s.View), "Reset View"));
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(plot.HasRangeOverride);

        // Each asking item reaches its question.
        menu = Menus.Open(s.View);
        await Choose(Item(menu, "Set Plot Title..."));
        await Choose(Item(Item(menu, "X Axis"), "Set Time Window..."));
        await Choose(Item(Item(menu, "Y Axes"), "Set Left Min..."));
        await Choose(Item(Item(menu, "Y Axes"), "Set Left Max..."));
        await Choose(Item(Item(menu, "Y Axes"), "Set Right Min..."));
        await Choose(Item(Item(menu, "Y Axes"), "Set Right Max..."));
        await Choose(Item(Item(menu, "Customize View"), "Manual Override..."));
        Assert.Equal(new[]
        {
            "Set Plot Title", "Set Time Window", "Set Left Y-Axis Minimum", "Set Left Y-Axis Maximum",
            "Set Right Y-Axis Minimum", "Set Right Y-Axis Maximum", "Customize",
        }, prompts.Asked);
    }

    [AvaloniaFact]
    public async Task TheReadoutMenuListsTheSeriesShownAndPinsOne()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(LockStream(0, "Ch 5", 5, 0).Append(Snr(2, 40, 1, 1, 0)));
        using Shown s = Show(plot, prompts: new FakePrompts());
        MenuItem readout = Item(Menus.Open(s.View), "Readout");
        Assert.Equal(new[] { "Nearest series (automatic)", "-", "Ch 5", plot.Series[2].Name }, Headers(readout));
        Assert.True(Item(readout, "Nearest series (automatic)").IsChecked);
        Assert.All(readout.Items.OfType<MenuItem>(), i => Assert.Equal(MenuItemToggleType.Radio, i.ToggleType));

        await Choose(Item(readout, plot.Series[2].Name));
        Assert.Equal(2, plot.ReadoutSeriesId);
        readout = Item(Menus.Open(s.View), "Readout");
        Assert.True(Item(readout, plot.Series[2].Name).IsChecked);
        Assert.False(Item(readout, "Nearest series (automatic)").IsChecked);
        await Choose(Item(readout, "Nearest series (automatic)"));
        Assert.Null(plot.ReadoutSeriesId);

        // A receiver given a name is listed by it, as its legend row is, and is named back for the rest of this test.
        string own = plot.Series[2].Name;
        plot.RenameReceiver(0, 40, 1, "Pod A"); plot.CommitAppearance();
        Assert.Equal(new[] { "Nearest series (automatic)", "-", "Ch 5", "Pod A L" },
                     Headers(Item(Menus.Open(s.View), "Readout")));
        plot.RenameReceiver(0, 40, 1, "RCVR 1"); plot.CommitAppearance();
        Assert.Equal(new[] { "Nearest series (automatic)", "-", "Ch 5", own },
                     Headers(Item(Menus.Open(s.View), "Readout")));

        // A pin to a series since hidden is dropped when the menu opens, so it opens with automatic chosen.
        plot.ReadoutSeriesId = 2;
        plot.SetSeriesVisibleQuiet(2, false); plot.CommitAppearance();
        readout = Item(Menus.Open(s.View), "Readout");
        Assert.Null(plot.ReadoutSeriesId);
        Assert.True(Item(readout, "Nearest series (automatic)").IsChecked);
        Assert.Equal(new[] { "Nearest series (automatic)", "-", "Ch 5" }, Headers(readout));
    }

    [AvaloniaFact]
    public void ARightClickOnTheChartOpensTheMenu()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot, prompts: new FakePrompts());
        Point p = s.At(300, 200);
        s.Window.MouseDown(p, MouseButton.Right, RawInputModifiers.None);
        s.Window.MouseUp(p, MouseButton.Right, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        ContextMenu? menu = s.View.Chart.ContextMenu;
        Assert.NotNull(menu);
        Assert.True(menu!.IsOpen);
        Assert.Equal("Set Plot Title...", ((MenuItem)menu.Items[0]!).Header);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));   // no pan from the right button
        menu.Close();
    }

    [AvaloniaFact]
    public void TheKeysDriveTheViewWhileTheChartHasFocus()
    {
        PlotViewModel plot = LockPlot();
        using Shown s = Show(plot);
        s.View.Chart.Focus();
        Dispatcher.UIThread.RunJobs();
        int reachedWindow = 0;
        s.Window.KeyDown += (_, _) => reachedWindow++;   // keys the plot did not take

        s.Key(Key.L);
        Assert.False(plot.LegendVisible);
        s.Key(Key.L);
        Assert.True(plot.LegendVisible);

        s.Key(Key.V);
        Assert.Equal(LockAxisView.MissedFrames, plot.LockAxisView);
        s.Key(Key.V);
        Assert.Equal(LockAxisView.LockPercent, plot.LockAxisView);

        plot.SetXViewByUser(0.4, 0.6);
        s.Key(Key.Right);
        Assert.Equal(0.42, plot.XViewMin, 12);
        s.Key(Key.Left);
        Assert.Equal(0.4, plot.XViewMin, 12);
        s.Key(Key.OemPlus);
        Assert.Equal(0.16, plot.XViewMax - plot.XViewMin, 12);
        s.Key(Key.OemMinus);
        Assert.Equal(0.2, plot.XViewMax - plot.XViewMin, 12);
        s.Key(Key.Add);
        Assert.Equal(0.16, plot.XViewMax - plot.XViewMin, 12);
        s.Key(Key.Subtract);
        Assert.Equal(0.2, plot.XViewMax - plot.XViewMin, 12);
        Assert.Equal(0.5, (plot.XViewMin + plot.XViewMax) / 2, 12);

        // Backspace steps back one zoom: to the window before the last key's.
        s.Key(Key.Back);
        Assert.Equal(0.16, plot.XViewMax - plot.XViewMin, 12);

        // Home: the whole span, a Y limit kept. R: both.
        plot.SetXViewByUser(0.4, 0.6);
        plot.SetLeftMaxOverride(42);
        s.Key(Key.Home);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.True(plot.HasRangeOverride);
        plot.SetXViewByUser(0.4, 0.6);
        s.Key(Key.R);
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(plot.HasRangeOverride);

        // Each key the plot used stopped there; one it has no use for goes on.
        Assert.Equal(0, reachedWindow);
        s.Key(Key.Q);
        Assert.Equal(1, reachedWindow);

        // "+" is Shift with = on most keyboards; any other key with a modifier is not the plot's (Ctrl+R is not R).
        plot.SetXViewByUser(0.4, 0.6);
        s.Key(Key.OemPlus, RawInputModifiers.Shift);
        Assert.Equal(0.16, plot.XViewMax - plot.XViewMin, 12);
        Assert.Equal(1, reachedWindow);
        s.Key(Key.R, RawInputModifiers.Control);
        s.Key(Key.L, RawInputModifiers.Control);
        Assert.Equal(0.16, plot.XViewMax - plot.XViewMin, 12);
        Assert.True(plot.LegendVisible);
        Assert.Equal(3, reachedWindow);
    }

    [AvaloniaFact]
    public void ThePlotsCommandsAreItsOwnAndLetGoOfAPlotReplaced()
    {
        PlotViewModel first = LockPlot();
        using Shown s = Show(first, prompts: new FakePrompts());
        PlotCommands old = s.View.Commands!;
        Assert.Same(old, s.View.Root.DataContext);
        Assert.True(old.CanSwitchViewMode);

        PlotViewModel second = LockPlot();
        s.View.Plot = second;
        Assert.NotSame(old, s.View.Commands);
        Assert.Same(s.View.Commands, s.View.Root.DataContext);
        var told = new List<string?>();
        old.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        first.SetLockAxisView(LockAxisView.MissedFrames);
        first.SetXViewByUser(0.5, 1.5);
        Assert.Empty(told);   // the old plot's changes reach nothing

        // The chip follows the plot shown, not the one replaced.
        Assert.Equal("Show Missed Frames", s.View.ViewModeChip.Content);
        second.SetLockAxisView(LockAxisView.MissedFrames);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Show Lock %", s.View.ViewModeChip.Content);

        // Prompts set later are the ones asked.
        var prompts = new FakePrompts();
        s.View.Prompts = prompts;
        s.View.Commands!.SetTitleCommand.Execute(null);
        Assert.Equal(new[] { "Set Plot Title" }, prompts.Asked);
    }

    [AvaloniaFact]
    public void TheKeysDoNothingWithoutData()
    {
        var plot = new PlotViewModel();
        using Shown s = Show(plot);
        s.View.Chart.Focus();
        foreach (Key k in new[]
                 {
                     Key.L, Key.V, Key.R, Key.Home, Key.Back, Key.Left, Key.Right, Key.OemPlus, Key.OemMinus
                 })
            s.Key(k);
        Assert.True(plot.LegendVisible);
        Assert.False(plot.HasData);
    }

    [AvaloniaFact]
    public void TheKeysAreTheChartsAndNotTheWindows()
    {
        // A bare letter taken application-wide would be lost to every text box: typing "Lock" must reach the box.
        PlotViewModel plot = LockPlot();
        var view = new PlotView { Width = 400, Height = 300, Plot = plot };
        var box = new TextBox();
        var window = new Window
        {
            Content = new StackPanel { Children = { view, box } }, SizeToContent = SizeToContent.WidthAndHeight
        };
        using var closing = new Closing(window);
        window.Show();
        box.Focus();
        Dispatcher.UIThread.RunJobs();
        foreach (char ch in "Lock")
        {
            window.KeyPress(Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), RawInputModifiers.None,
                            PhysicalKey.None, ch.ToString());
            window.KeyTextInput(ch.ToString());
            window.KeyRelease(Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), RawInputModifiers.None,
                              PhysicalKey.None, ch.ToString());
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Lock", box.Text);
        Assert.True(plot.LegendVisible);
    }

    [AvaloniaFact]
    public void AClickOnTheChartGivesItTheKeys()
    {
        PlotViewModel plot = LockPlot();
        var view = new PlotView { Width = 400, Height = 300, Plot = plot };
        var box = new TextBox();
        var window = new Window
        {
            Content = new StackPanel { Children = { view, box } }, SizeToContent = SizeToContent.WidthAndHeight
        };
        using var closing = new Closing(window);
        window.Show();
        box.Focus();
        Dispatcher.UIThread.RunJobs();
        Point p = Frames.InWindow(view, window).Center;
        window.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
        window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(plot.LegendVisible);
    }
}
