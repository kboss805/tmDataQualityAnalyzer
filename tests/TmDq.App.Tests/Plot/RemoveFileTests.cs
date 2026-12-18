using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TmDq.App.Models.Processing;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Dialogs;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;
using static TmDq.App.Tests.AroundTheChartSupport;

namespace TmDq.App.Tests;

/// <summary>
/// Remove Files: every series of the recordings, batch files and imported CSVs removed leaves the plot, Customize
/// View, the readout and the next CSV export, and the other recordings' stay. It is the plot's own
/// (<see cref="PlotViewModel.RemoveSources"/>) and the right-click menu's Remove Files...
/// (<see cref="PlotCommands.RemoveFileAsync"/>), which asks which ones in a checklist (<c>ChecklistWindow</c>).
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class RemoveFileTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("removefile");

    public RemoveFileTests()
    {
        NativeCore.EnsureLoaded();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);

    /// <summary>Three recordings: 0 ("flight 1", 0 to 2 s), 1 ("flight 2", 5 to 9 s) and 2 ("imported", 0 to 20 s),
    /// one SNR series each.</summary>
    private static PlotViewModel ThreeRecordings()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 20.0 }, source: 0),
            PlotFixtures.Make(1, "b", MetricType.Snr, 1, 1, new[] { 5.0, 9.0 }, new[] { 40.0, 60.0 }, source: 1),
            PlotFixtures.Make(2, "c", MetricType.Snr, 1, 2, new[] { 0.0, 20.0 }, new[] { 12.0, 14.0 }, source: 2),
        });
        plot.SetSourceLabel(0, "flight 1");
        plot.SetSourceLabel(1, "flight 2");
        plot.SetSourceLabel(2, "imported");
        return plot;
    }

    [Fact]
    public void ARecordingsSeriesAndItsNameGoAndTheOthersStay()
    {
        PlotViewModel plot = ThreeRecordings();
        int told = 0;
        plot.SeriesChanged += (_, _) => told++;

        Assert.True(plot.RemoveSource(1));

        Assert.Equal(new[] { 0, 2 }, plot.Series.Select(s => s.SourceId));
        Assert.Equal(new[] { (0, "flight 1"), (2, "imported") }, plot.SourceList());
        Assert.True(plot.HasData);
        Assert.True(told > 0);   // the view and the menus are told

        // A recording that is not there changes nothing and tells no one.
        told = 0;
        Assert.False(plot.RemoveSource(1));
        Assert.False(plot.RemoveSource(99));
        Assert.Equal((0, 2), (told, plot.Series.Count));

        // Its name went with it: a recording that comes later by the same id is not called "flight 2".
        plot.SetSeries(plot.Series
                           .Append(PlotFixtures.Make(5, "d", MetricType.Snr, 1, 3, new[] { 1.0, 2.0 },
                                                     new[] { 1.0, 2.0 }, source: 1))
                           .ToList());
        Assert.Equal(new[] { (0, "flight 1"), (2, "imported"), (1, "Source 1") }, plot.SourceList());
    }

    [Fact]
    public void RemovingTheRecordingShownShowsEveryOtherOneAndFitsTheWindowToThem()
    {
        PlotViewModel plot = ThreeRecordings();
        plot.SetVisibleSource(1);
        Assert.Equal((5.0, 9.0), (plot.XViewMin, plot.XViewMax));
        int told = 0;
        plot.PropertyChanged += (_, e) => told += e.PropertyName == nameof(PlotViewModel.VisibleSource) ? 1 : 0;

        plot.RemoveSource(1);

        Assert.Equal(-1, plot.VisibleSource);   // none is left to show alone: every one is overlaid
        Assert.Equal(1, told);
        Assert.Equal((0.0, 20.0), (plot.XViewMin, plot.XViewMax));
        Assert.All(plot.Series, s => Assert.True(plot.EffectiveVisible(s)));
    }

    [Fact]
    public void RemovingAnotherRecordingLeavesTheOneShownAndItsView()
    {
        PlotViewModel plot = ThreeRecordings();
        plot.SetVisibleSource(0);
        plot.ApplyTimeWindow(0.5, 1.5, "0.5", "1.5");
        (double min, double max) = (plot.XViewMin, plot.XViewMax);
        Assert.NotEqual((0.0, 2.0), (min, max));   // a zoomed view, which a refit would lose

        plot.RemoveSource(2);

        Assert.Equal(0, plot.VisibleSource);
        Assert.Equal((min, max), (plot.XViewMin, plot.XViewMax));
        Assert.Equal(new[] { (0, "flight 1"), (1, "flight 2") }, plot.SourceList());
    }

    [Fact]
    public void WithEveryRecordingOverlaidTheWindowSpansThoseLeft()
    {
        PlotViewModel plot = ThreeRecordings();
        Assert.Equal((0.0, 20.0), (plot.XViewMin, plot.XViewMax));

        plot.RemoveSource(2);   // the widest one

        Assert.Equal(-1, plot.VisibleSource);
        Assert.Equal((0.0, 9.0), (plot.XViewMin, plot.XViewMax));
    }

    [Fact]
    public void TheOnlyRecordingLeavesAnEmptyPlotLikeANewOne()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 20.0 }, source: 3)
        });
        plot.SetSourceLabel(3, "only");
        string untitled = plot.Title;
        plot.Title = "my flight";
        plot.ReadoutSeriesId = 0;

        Assert.True(plot.RemoveSource(3));

        Assert.False(plot.HasData);
        Assert.Empty(plot.Series);
        Assert.Empty(plot.SourceList());
        Assert.Equal(-1, plot.VisibleSource);
        // as Clear leaves it: the title, the view and the readout pin start again
        Assert.Equal(untitled, plot.Title);
        Assert.Null(plot.ReadoutSeriesId);
    }

    [Fact]
    public void TheNextCsvExportHasOnlyWhatWasKept()
    {
        PlotViewModel plot = ThreeRecordings();
        string before = Path.Combine(_dir, "before.csv"), after = Path.Combine(_dir, "after.csv");
        Assert.True(plot.ExportCsv(before));
        Assert.Equal(3, File.ReadAllLines(before)[0].Split(',').Length - 1);

        plot.RemoveSource(1);
        Assert.True(plot.ExportCsv(after));

        string[] header = File.ReadAllLines(after)[0].Split(',');
        Assert.Equal(2, header.Length - 1);   // the time column and two series
        Assert.Contains("40", File.ReadAllText(before), StringComparison.Ordinal);   // flight 2's values were in it
        // flight 2's values are nowhere in it
        Assert.DoesNotContain("40", File.ReadAllText(after), StringComparison.Ordinal);
    }

    [Fact]
    public void AReadoutPinnedToARemovedSeriesIsDropped()
    {
        PlotViewModel plot = ThreeRecordings();
        plot.ReadoutSeriesId = 1;

        plot.RemoveSource(1);

        Assert.Null(plot.ReadoutSeriesId);

        plot.ReadoutSeriesId = 2;
        plot.RemoveSource(0);
        Assert.Equal(2, plot.ReadoutSeriesId);   // a pin on a series that stays is kept
    }

    // ---- the menu item -----------------------------------------------------------------------------------------

    [Fact]
    public async Task RemoveFilesAsksWhichRecordingsAndRemovesTheOneChecked()
    {
        PlotViewModel plot = ThreeRecordings();
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(new[] { 1 });   // "flight 2"
        using var commands = new PlotCommands(plot, prompts);

        await commands.RemoveFileCommand.ExecuteAsync(null);

        Assert.Equal("Remove Files", prompts.LastChecklist.Title);
        Assert.Equal(new[] { "flight 1", "flight 2", "imported" }, prompts.LastChecklist.Choices);
        Assert.Equal("Remove", prompts.LastChecklist.Verb);
        Assert.Contains("keep the others", prompts.LastChecklist.Label, StringComparison.Ordinal);
        Assert.Equal(new[] { (0, "flight 1"), (2, "imported") }, plot.SourceList());
    }

    [Fact]
    public async Task EveryRecordingCheckedGoesInOneRedrawAndTheOthersStay()
    {
        PlotViewModel plot = ThreeRecordings();
        int redrawn = 0;
        plot.SeriesChanged += (_, _) => redrawn++;
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(new[] { 0, 2, 7 });   // "flight 1", "imported", and one past the list, passed over
        using var commands = new PlotCommands(plot, prompts);

        await commands.RemoveFileCommand.ExecuteAsync(null);

        Assert.Equal(new[] { (1, "flight 2") }, plot.SourceList());
        Assert.Equal(new[] { 1 }, plot.Series.Select(s => s.SourceId));
        Assert.Equal(1, redrawn);
    }

    [Fact]
    public async Task CancelRemovesNothingAndOneRecordingIsAskedAboutAsTheWholePlot()
    {
        PlotViewModel plot = ThreeRecordings();
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(null);   // Cancel
        using (var commands = new PlotCommands(plot, prompts))
        {
            await commands.RemoveFileCommand.ExecuteAsync(null);
        }
        Assert.Equal(3, plot.Series.Count);

        var single = new PlotViewModel();
        single.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 20.0 })
        });
        var singlePrompts = new FakePrompts();
        singlePrompts.Answers.Enqueue(new[] { 0 });
        using var singleCommands = new PlotCommands(single, singlePrompts);
        await singleCommands.RemoveFileCommand.ExecuteAsync(null);
        Assert.Contains("everything of this file", singlePrompts.LastChecklist.Label, StringComparison.Ordinal);
        Assert.False(single.HasData);
    }

    [Fact]
    public async Task ClearPlotAsksOnceWithNothingChosenAndOnYesEmptiesThePlotWithItsTitle()
    {
        PlotViewModel plot = ThreeRecordings();
        plot.Title = "three";
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(0);   // "Everything on the plot"
        using var commands = new PlotCommands(plot, prompts);

        await commands.ClearPlotCommand.ExecuteAsync(null);

        Assert.Equal("Clear Plot", prompts.LastChoice.Title);
        Assert.Equal(new[] { "Everything on the plot" }, prompts.LastChoice.Choices);
        Assert.Equal(-1, prompts.LastChoice.Selected);          // nothing to press Enter on: it removes every series
        Assert.Contains("All 3 files", prompts.LastChoice.Label, StringComparison.Ordinal);
        Assert.False(plot.HasData);
        Assert.Empty(plot.SourceList());
        Assert.Equal(PlotViewModel.DefaultTitle, plot.Title);   // the title goes with what it named
    }

    [Fact]
    public async Task CancelingClearPlotChangesNothingAndOneFileIsAskedAboutInTheSingular()
    {
        PlotViewModel plot = ThreeRecordings();
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(null);   // Cancel
        using (var commands = new PlotCommands(plot, prompts))
        {
            await commands.ClearPlotCommand.ExecuteAsync(null);
        }
        Assert.Equal(3, plot.Series.Count);
        Assert.Equal(3, plot.SourceList().Count);

        var single = new PlotViewModel();
        single.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 20.0 })
        });
        var singlePrompts = new FakePrompts();
        singlePrompts.Answers.Enqueue(0);
        using var singleCommands = new PlotCommands(single, singlePrompts);
        await singleCommands.ClearPlotCommand.ExecuteAsync(null);
        Assert.Contains("Its one file", singlePrompts.LastChoice.Label, StringComparison.Ordinal);
        Assert.False(single.HasData);
    }

    [Fact]
    public async Task ClearPlotIsUnavailableWithoutData()
    {
        var prompts = new FakePrompts();
        using var commands = new PlotCommands(new PlotViewModel(), prompts);
        Assert.False(commands.ClearPlotCommand.CanExecute(null));
        await commands.ClearPlotAsync();   // asked directly, it still asks nothing

        Assert.Empty(prompts.Asked);
    }

    [Fact]
    public async Task RemoveFileIsUnavailableWithoutData()
    {
        var prompts = new FakePrompts();
        using var commands = new PlotCommands(new PlotViewModel(), prompts);
        Assert.False(commands.RemoveFileCommand.CanExecute(null));
        await commands.RemoveFileAsync();   // asked directly, it still asks nothing

        Assert.Empty(prompts.Asked);
    }

    // ---- what keeps a record of the recordings, the title, and what Remove Files starts on ----------------------

    [Fact]
    public void SeveralRecordingsRemovedAtOnceAreRedrawnOnceAndEachIsTold()
    {
        PlotViewModel plot = ThreeRecordings();
        int redrawn = 0;
        var told = new List<int>();
        plot.SeriesChanged += (_, _) => redrawn++;
        plot.SourceRemoved += (_, id) => told.Add(id);

        Assert.True(plot.RemoveSources(new[] { 1, 0, 1, 99 }));   // a repeat and one that is not there are passed over

        Assert.Equal(1, redrawn);                                 // one redraw for both, not one each
        Assert.Equal(new[] { 1, 0 }, told);
        Assert.Equal(new[] { (2, "imported") }, plot.SourceList());
        Assert.Equal((0.0, 20.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(plot.RemoveSources(new[] { 98, 99 }));
    }

    [Fact]
    public void ThePlotTellsWhichRecordingWasRemovedOnlyWhenOneWas()
    {
        PlotViewModel plot = ThreeRecordings();
        var told = new List<int>();
        plot.SourceRemoved += (_, id) => told.Add(id);

        plot.RemoveSource(99);
        Assert.Empty(told);

        plot.RemoveSource(1);
        plot.RemoveSource(0);
        plot.RemoveSource(2);   // the last one: the plot is cleared, and it is told as well

        Assert.Equal(new[] { 1, 0, 2 }, told);
    }

    [Fact]
    public void TheTitleThatNamedARemovedRecordingNamesTheFirstOneLeftAndAWrittenTitleStays()
    {
        PlotViewModel plot = ThreeRecordings();
        plot.Title = "flight 2";   // as a recording's title is: its name

        plot.RemoveSource(1);

        Assert.Equal("flight 1", plot.Title);

        plot.Title = "my own title";
        plot.RemoveSource(0);

        Assert.Equal("my own title", plot.Title);
        Assert.Equal("imported", Assert.Single(plot.SourceList()).Label);
    }

    [Fact]
    public async Task ATimeThatIsNotANumberInWhatIsLeftStillMovesZeroUpToTheFirstSampleLeft()
    {
        // Removing the recording that started first moves elapsed zero up to the earliest sample left. An imported
        // CSV can hold a time that is not a number (its seconds read "nan"). The earliest time of a series whose
        // times are not in order (B) was its Min(), which one NaN makes NaN; and a series whose first sample is on
        // that row (C) counts as in order, which does not look at the first time, so its first time was the NaN.
        // Either way zero stayed where the removed one started.
        string early = TempFiles.WriteText("remove-early", ".csv",
            "Time (DOY:HH:MM:SS.mmm),A Lock (%)\r\n" +
            "001:10:00:00.000,90.000000\r\n" +
            "001:10:00:01.000,91.000000\r\n");
        string late = TempFiles.WriteText("remove-late", ".csv",
            "Time (DOY:HH:MM:SS.mmm),B Lock (%),C Lock (%)\r\n" +
            "001:10:00:05.000,80.000000,\r\n" +
            "001:10:00:nan,81.000000,70.000000\r\n" +
            "001:10:00:07.000,82.000000,71.000000\r\n");
        using var temp = new TempScope(early, late);
        var vm = new MainWindowViewModel();
        await vm.ImportCsvAsync(early);
        await vm.ImportCsvAsync(late);
        PlotSeries b = vm.Plot.Series.Single(s => s.Name == "B");
        PlotSeries c = vm.Plot.Series.Single(s => s.Name == "C");
        Assert.Equal(5.0, b.X[0], 6);
        Assert.True(double.IsNaN(b.X[1]));   // the row is kept, with a time that is not a number
        Assert.False(b.SortedX);
        Assert.True(double.IsNaN(c.X[0]));
        Assert.True(c.SortedX);

        Assert.True(vm.Plot.RemoveSource(vm.Plot.Series.Single(s => s.Name == "A").SourceId));

        Assert.Equal(0.0, b.X[0], 9);
        Assert.Equal(2.0, b.X[^1], 9);
        Assert.Equal(2.0, c.X[^1], 9);
        Assert.Equal("001:10:00:05", vm.Plot.FormatTime(0.0));
    }

    [Fact]
    public async Task WhatIsLeftWithNoTimeThatIsANumberLeavesZeroWhereItWas()
    {
        // The only series left has its one sample on a row whose time is not a number: there is no earliest time to
        // move zero to, so it stays (an earliest of double.MaxValue moved the clock to the end of time).
        string early = TempFiles.WriteText("remove-early-only", ".csv",
            "Time (DOY:HH:MM:SS.mmm),A Lock (%)\r\n" +
            "001:10:00:00.000,90.000000\r\n" +
            "001:10:00:01.000,91.000000\r\n");
        string late = TempFiles.WriteText("remove-late-nan", ".csv",
            "Time (DOY:HH:MM:SS.mmm),D Lock (%)\r\n" +
            "001:10:00:05.000,\r\n" +
            "001:10:00:nan,50.000000\r\n");
        using var temp = new TempScope(early, late);
        var vm = new MainWindowViewModel();
        await vm.ImportCsvAsync(early);
        await vm.ImportCsvAsync(late);
        PlotSeries d = vm.Plot.Series.Single(s => s.Name == "D");
        Assert.True(double.IsNaN(Assert.Single(d.X)));

        Assert.True(vm.Plot.RemoveSource(vm.Plot.Series.Single(s => s.Name == "A").SourceId));

        Assert.Equal("001:10:00:00", vm.Plot.FormatTime(0.0));
    }

    [Fact]
    public async Task RemoveFilesStartsOnTheFirstWithSeveralOverlaidOnTheOneShownAndOnTheOnlyOne()
    {
        PlotViewModel plot = ThreeRecordings();
        var prompts = new FakePrompts();
        prompts.Answers.Enqueue(null);
        prompts.Answers.Enqueue(null);
        prompts.Answers.Enqueue(null);
        using var commands = new PlotCommands(plot, prompts);

        await commands.RemoveFileCommand.ExecuteAsync(null);
        Assert.Equal(-1, plot.VisibleSource);                   // every one overlaid
        // the list does not open with nothing checked: the first file is
        Assert.Equal(new[] { 0 }, prompts.LastChecklist.Checked);

        plot.SetVisibleSource(1);
        await commands.RemoveFileCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 1 }, prompts.LastChecklist.Checked);   // the one being looked at

        var single = new PlotViewModel();
        single.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 20.0 })
        });
        var singlePrompts = new FakePrompts();
        singlePrompts.Answers.Enqueue(null);
        using var singleCommands = new PlotCommands(single, singlePrompts);
        await singleCommands.RemoveFileCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 0 }, singlePrompts.LastChecklist.Checked);   // the only one there is
    }

    // ---- the checklist window ----------------------------------------------------------------------------------

    /// <summary>A checklist of <paramref name="files"/> files, the second with a name far too long for the
    /// window.</summary>
    private static ChecklistWindow Checklist(int files, params int[] checkedAtStart) =>
        new("Remove Files", "Which?",
            Enumerable.Range(1, files)
                      .Select(i => i == 2 ? "flight 2 " + string.Concat(Enumerable.Repeat("receiver long name ", 8))
                                          : $"flight {i}")
                      .ToList(),
            checkedAtStart, "Remove");

    /// <summary>A click on the box as the pointer gives it: the box toggles itself, then its Click runs.</summary>
    private static void ClickBox(CheckBox box)
    {
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void TheChecklistStartsWithTheOnesGivenAndOkNamesHowManyGoOrIsHeld()
    {
        ChecklistWindow w = Checklist(3, 1, 9);   // 9 is not in the list: passed over

        Assert.Equal(new bool?[] { false, true, false }, w.Boxes.Select(b => b.IsChecked));
        Assert.Equal("Remove 1 File", w.OkButton.Content);
        Assert.True(w.OkButton.IsEnabled);
        Assert.Equal("1 of 3", w.Count.Text);
        Assert.Null(w.SelectAll.IsChecked);   // some: partly filled
        // A name cut short is whole in its tooltip, and each box is named for its file.
        string longName = (string)w.Boxes[1].GetValue(ToolTip.TipProperty)!;
        Assert.StartsWith("flight 2 receiver long name", longName, StringComparison.Ordinal);
        Assert.Equal(longName, Avalonia.Automation.AutomationProperties.GetName(w.Boxes[1]));

        w.Boxes[2].IsChecked = true;
        Assert.Equal("Remove 2 Files", w.OkButton.Content);
        Assert.Equal("2 of 3", w.Count.Text);

        w.Boxes[1].IsChecked = false;
        w.Boxes[2].IsChecked = false;
        Assert.False(w.OkButton.IsEnabled);   // nothing to remove: OK is held
        Assert.Equal("Remove", w.OkButton.Content);
        Assert.False(w.SelectAll.IsChecked);
        Assert.Equal("0 of 3", w.Count.Text);
    }

    [AvaloniaFact]
    public void SelectAllChecksEveryFileFromSomeOrNoneAndClearsThemFromAll()
    {
        ChecklistWindow w = Checklist(4, 0);

        ClickBox(w.SelectAll);   // from some
        Assert.All(w.Boxes, b => Assert.True(b.IsChecked));
        Assert.True(w.SelectAll.IsChecked);
        Assert.Equal("Remove 4 Files", w.OkButton.Content);

        ClickBox(w.SelectAll);   // from all
        Assert.All(w.Boxes, b => Assert.False(b.IsChecked));
        Assert.False(w.SelectAll.IsChecked);
        Assert.False(w.OkButton.IsEnabled);

        ClickBox(w.SelectAll);   // from none
        Assert.All(w.Boxes, b => Assert.True(b.IsChecked));

        w.Boxes[3].IsChecked = false;   // one cleared by hand: partly filled again
        Assert.Null(w.SelectAll.IsChecked);
    }

    [AvaloniaFact]
    public async Task OkGivesTheFilesCheckedInTheListsOrderAndCancelGivesNothing()
    {
        Window owner = Owner();
        var prompts = new TmDq.App.Platform.WindowPlotPrompts(owner);
        Task<IReadOnlyList<int>?> asked =
            prompts.ChooseManyAsync("Remove Files", "Which?", new[] { "a", "b", "c", "d" }, new[] { 3 }, "Remove");
        Dispatcher.UIThread.RunJobs();
        var w = Assert.IsType<ChecklistWindow>(Assert.Single(owner.OwnedWindows));
        Assert.Equal("Remove Files", w.Title);
        w.Boxes[1].IsChecked = true;
        Press(w.OkButton);
        Assert.Equal(new[] { 1, 3 }, await Closed(asked, "Remove Files"));

        asked = prompts.ChooseManyAsync("Remove Files", "Which?", new[] { "a", "b" }, new[] { 0 }, "Remove");
        Dispatcher.UIThread.RunJobs();
        Press(((ChecklistWindow)owner.OwnedWindows.Single()).CancelButton);
        Assert.Null(await Closed(asked, "Remove Files"));
        owner.Close();
    }

    [AvaloniaFact]
    public void ALongListScrollsInsideAWindowThatKeepsItsSizeAndAShortOneDoesNot()
    {
        Window owner = Owner();
        ChecklistWindow small = Checklist(3, 0), large = Checklist(40, 0);
        _ = small.ShowDialog<IReadOnlyList<int>?>(owner);
        _ = large.ShowDialog<IReadOnlyList<int>?>(owner);
        Dispatcher.UIThread.RunJobs();
        try
        {
            // Three files take only the room they need, and do not scroll.
            Assert.True(small.List.Bounds.Height < ChecklistWindow.ListMaxHeight / 2,
                        "three files: " + small.List.Bounds.Height);
            Assert.True(small.List.Extent.Height <= small.List.Viewport.Height + 0.5);

            // Forty stop at the list's height and scroll; the window grows by no more than that.
            Assert.Equal(ChecklistWindow.ListMaxHeight, large.List.Bounds.Height, 1);
            Assert.True(large.List.Extent.Height > 3 * large.List.Viewport.Height,
                        $"forty files: {large.List.Extent.Height} in {large.List.Viewport.Height}");
            Assert.True(large.Bounds.Height - small.Bounds.Height <= ChecklistWindow.ListMaxHeight,
                        $"the window: {small.Bounds.Height} to {large.Bounds.Height}");

            // A long name is cut short on one line (the box's template would wrap it), and ends before the scroll
            // bar's gutter, so the bar never covers it.
            foreach (ChecklistWindow w in new[] { small, large })
            {
                Assert.Equal(w.Boxes[0].Bounds.Height, w.Boxes[1].Bounds.Height, 1);
                Assert.True(Frames.InWindow((Control)w.Boxes[1].Content!, w).Right
                            <= Frames.InWindow(w.List, w).Right - ChecklistWindow.ScrollGutter + 0.5,
                            "the long name runs under the scroll bar");
            }

            // The last file can be scrolled to and checked.
            large.List.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Assert.True(large.List.Offset.Y > 0);
            large.Boxes[^1].IsChecked = true;
            Assert.Equal("Remove 2 Files", large.OkButton.Content);
        }
        finally
        {
            small.Close();
            large.Close();
            owner.Close();
        }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void TheChoiceWindowHoldsOkUntilSomethingIsChosenWhenNothingStartsChosen()
    {
        var none = new TmDq.App.Views.Dialogs.ChoiceWindow("Remove File", "Which?", new[] { "a", "b" }, -1);
        Assert.Equal(-1, none.Choices.SelectedIndex);
        Assert.False(none.OkButton.IsEnabled);
        none.Choices.SelectedIndex = 1;
        Assert.True(none.OkButton.IsEnabled);

        // as a caller that gives no choice does
        var first = new TmDq.App.Views.Dialogs.ChoiceWindow("Choose", "Which?", new[] { "a", "b" });
        Assert.Equal(0, first.Choices.SelectedIndex);
        Assert.True(first.OkButton.IsEnabled);

        var empty = new TmDq.App.Views.Dialogs.ChoiceWindow("Nothing", "Which?", System.Array.Empty<string>());
        Assert.False(empty.OkButton.IsEnabled);
    }
}
