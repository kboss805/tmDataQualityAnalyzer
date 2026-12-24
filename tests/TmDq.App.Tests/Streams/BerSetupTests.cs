using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Streams;
using TmDq.App.Platform;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Dialogs;
using TmDq.Core;
using Xunit;
using static TmDq.App.Tests.Frames;

namespace TmDq.App.Tests;

/// <summary>
/// A Bit Error Rate stream in Configure Streams (version 4.0, docs/future_plans/v4-prn-bit-errors.md, phase 3): its own
/// setup dialog (the view model, then the window), Apply to all among Bit Error Rate rows, and the whole path from Open
/// to the plot on the committed PRN sample, whose channel 13 carries PRN15 and channel 15 PRN11. The Mode list is
/// DqeSetupTests'; the rules behind it all are StreamRulesTests'.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class BerSetupTests
{
    public BerSetupTests() => NativeCore.EnsureLoaded();

    private static StreamSetup Row() => new()
    {
        PcmChannelId = 13, Label = "Ch 13", Mode = StreamMode.BitErrorRate, Process = true, TmatsDataRateMbps = 5,
    };

    private static ConfigureStreamsViewModel Configure(FakeStreamDialogs dialogs) =>
        new(Repo.Prn, StreamsRun.Open(Repo.Prn), dialogs, new FakeFilePicker(), Repo.Root);

    // --- the dialog ---

    [Fact]
    public void TheDialogOpensOnPrn15()
    {
        var vm = new BerSetupViewModel(Row());
        Assert.Equal("Configure Bit Error Rate — Ch 13", vm.Title);
        Assert.Equal("Apply to all Bit Error Rate streams", vm.ApplyToAllText);
        Assert.Equal("Copy these settings to every other selected stream currently set to Bit Error Rate mode.",
                     vm.ApplyToAllTip);
        Assert.Equal(new[] { "PRN11", "PRN15" }, BerSetupViewModel.Patterns);
        Assert.Equal((1, "0.000", 0, false, false), (vm.PatternIndex, vm.DataRateText, vm.PeriodIndex, vm.Randomized,
                                                     vm.Inverted));
        Assert.Equal("0 = TMATS (5.000 Mbps)", vm.DataRateHint);
        Assert.True(vm.CanAccept);
    }

    [Fact]
    public void WhatIsChosenIsTheRowItGivesBackAndNothingElseOfTheRowChanges()
    {
        StreamSetup row = Row() with { SyncPattern = "A345CA5C", BitsInMinorFrame = 800, DqeSyncWord = "EB90" };
        var vm = new BerSetupViewModel(row)
        {
            PatternIndex = 0, DataRateText = "2.5", PeriodIndex = 2, Randomized = true, Inverted = true,
        };
        StreamSetup expected = row with
        {
            PrnPattern = PrnPattern.Prn11, DataRateMbps = 2.5, SamplePeriod = SamplePeriod.TenMilliseconds,
            Randomized = true, Inverted = true,
        };
        Assert.Equal(expected, vm.ToSetup());
        vm.PatternIndex = -1;   // the combo box between two lists: nothing changes
        Assert.Equal(expected, vm.ToSetup());
        // Opened again, it shows what it gave back.
        var again = new BerSetupViewModel(expected);
        Assert.Equal((0, "2.500", 2, true, true), (again.PatternIndex, again.DataRateText, again.PeriodIndex,
                                                   again.Randomized, again.Inverted));
    }

    [Fact]
    public void AProblemIsShownAsItArisesAndHoldsOk()
    {
        var vm = new BerSetupViewModel(Row()) { DataRateText = "fast" };
        Assert.Equal(new[] { "Data Rate must be a number." }, vm.Problems);
        Assert.False(vm.OkCommand.CanExecute(null));
        vm.OkCommand.Execute(null);
        Assert.False(vm.Accepted);
        vm.DataRateText = "1001";
        Assert.Equal("Data Rate must be from 0 (the TMATS rate) to 1000 Mbps.", vm.ProblemText);
        vm.DataRateText = "5";
        vm.OkCommand.Execute(null);
        Assert.True(vm.Accepted);
    }

    // --- Configure Streams ---

    [Fact]
    public async Task TheGearOfABitErrorRateRowOpensItsOwnDialogAndApplyToAllReachesTheOtherBitErrorRateRows()
    {
        var dialogs = new FakeStreamDialogs
        {
            OnEditBer = FakeStreamDialogs.OkBer(d => { d.PatternIndex = 0; d.ApplyToAll = true; }),
        };
        ConfigureStreamsViewModel vm = Configure(dialogs);
        foreach (StreamRowViewModel r in vm.Rows) r.Process = true;
        vm.Rows[1].ModeIndex = 1;
        vm.Rows[3].ModeIndex = 1;
        await vm.Rows[3].ConfigureCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Edited);
        Assert.Empty(dialogs.EditedDqe);
        Assert.Single(dialogs.EditedBer);
        Assert.Equal(vm.Rows.Select((_, i) => i is 1 or 3 ? PrnPattern.Prn11 : PrnPattern.Prn15),
                     vm.Rows.Select(r => r.Setup.PrnPattern));
        Assert.Equal(vm.Rows.Select((_, i) => i is 1 or 3), vm.Rows.Select(r => r.IsReady));
    }

    [Fact]
    public async Task ACanceledDialogLeavesTheRowAsItWas()
    {
        var dialogs = new FakeStreamDialogs
        {
            OnEditBer = d =>
            {
                d.PatternIndex = 0;
                d.CancelCommand.Execute(null);
                return Task.CompletedTask;
            },
        };
        ConfigureStreamsViewModel vm = Configure(dialogs);
        vm.Rows[0].Process = true;
        vm.Rows[0].ModeIndex = 1;
        StreamSetup before = vm.Rows[0].Setup;
        await vm.Rows[0].ConfigureCommand.ExecuteAsync(null);
        Assert.Single(dialogs.EditedBer);
        Assert.Same(before, vm.Rows[0].Setup);
        Assert.False(vm.Rows[0].IsReady);
    }

    [Fact]
    public async Task BitErrorRateStreamsRunFromConfigureStreamsToThePlot()
    {
        var dialogs = new FakeStreamDialogs();
        dialogs.OnConfigure = async c =>
        {
            foreach ((int channel, int pattern) in new[] { (13, 1), (15, 0) })
            {
                StreamRowViewModel row = c.Rows.Single(r => r.Setup.PcmChannelId == channel);
                row.Process = true;
                row.ModeIndex = 1;
                dialogs.OnEditBer = FakeStreamDialogs.OkBer(d => d.PatternIndex = pattern);
                await row.ConfigureCommand.ExecuteAsync(null);
            }
            c.ProcessCommand.Execute(null);
        };
        var vm = new MainWindowViewModel(
            new MainWindowServices { Configurator = new DialogConfigurator(dialogs, null, Repo.Root) });
        await vm.LoadAsync(Repo.Prn);

        // Both lined up, each on its own pattern: a stream checked against the other pattern fails.
        Assert.EndsWith(": 2 streams.", vm.Status);
        Assert.Empty(PlotFixtures.Locks(vm));
        Assert.Equal(new[] { 13, 15 }, vm.Plot.Series.Where(s => s.Metric == MetricType.BitErrorRate)
                                                     .Select(s => s.StreamOrder).Order());
        // The totals the native suite holds to an independent count (docs/future_plans/v4-prn-bit-errors.md) are less
        // the bits not compared, which each add half: no total is under its count.
        Assert.Equal(2, vm.Plot.Series.Count(s => s.Metric == MetricType.CountedBitErrors));
        Assert.All(vm.Plot.Series.Where(s => s.Metric == MetricType.CountedBitErrors),
                   s => Assert.True(s.Y[^1] >= (s.StreamOrder == 13 ? 36_532 : 7_771), $"{s.Name}: {s.Y[^1]}"));
        Assert.Equal(new[] { LockAxisView.LockPercent, LockAxisView.BitErrors }, vm.Plot.AvailableViews);
        Assert.DoesNotContain(vm.Log.Entries, e => e.Text.Contains("channel(s)", StringComparison.Ordinal));
    }

    // --- the window ---

    [AvaloniaFact]
    public void TheWindowShowsOnlyWhatTheAnalysisNeeds()
    {
        var vm = new BerSetupViewModel(Row());
        var w = Shown(new BerSetupWindow { DataContext = vm });
        Assert.Equal("Configure Bit Error Rate — Ch 13", w.Title);
        ComboBox pattern = w.FindControl<ComboBox>("Pattern")!;
        Assert.Equal("PRN15", pattern.SelectedItem);
        TextBox rate = w.FindControl<TextBox>("DataRate")!;
        Assert.Equal("0.000", rate.Text);
        Assert.Equal("0 = TMATS (5.000 Mbps)", w.FindControl<TextBlock>("DataRateHint")!.Text);
        ComboBox period = w.FindControl<ComboBox>("Period")!;
        Assert.Equal("1 s", period.SelectedItem);
        CheckBox applyToAll = w.FindControl<CheckBox>("ApplyToAll")!;
        Assert.Equal("Apply to all Bit Error Rate streams", applyToAll.Content);
        // No frame sync, no DQE settings, no Load or Save, no receiver settings.
        string[] names = w.GetVisualDescendants().OfType<Control>().Select(c => c.Name ?? "").ToArray();
        foreach (string absent in new[] { "SyncPattern", "SyncMask", "BitsPerFrame", "SyncWord", "PayloadSize",
                                          "LoadFrameSync", "SaveFrameSync", "ReceiverGroup" })
            Assert.DoesNotContain(absent, names);
        double gap = InWindow(w.FindControl<Button>("OkButton")!, w).X - InWindow(applyToAll, w).Right;
        Assert.True(gap >= 12, $"Apply to all ends {gap} px before OK");

        // Chosen and typed, held by the view model; a problem shown and OK held.
        pattern.SelectedIndex = 0;
        period.SelectedIndex = 1;
        w.FindControl<ToggleSwitch>("Derandomize")!.IsChecked = true;
        applyToAll.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((0, 1, true, false, true), (vm.PatternIndex, vm.PeriodIndex, vm.Randomized, vm.Inverted,
                                                 vm.ApplyToAll));
        w.FindControl<ToggleSwitch>("InvertData")!.IsChecked = true;
        TextBlock problems = w.FindControl<TextBlock>("Problems")!;
        Assert.False(problems.IsVisible);
        rate.Text = "-1";
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Inverted);
        Assert.True(problems.IsVisible);
        Assert.Equal("Data Rate must be from 0 (the TMATS rate) to 1000 Mbps.", problems.Text);
        Assert.False(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheDialogOpensModallyAndClosesOnOk()
    {
        var owner = Shown(new Window());
        var vm = new BerSetupViewModel(Row());
        Task edit = new WindowStreamDialogs(owner).EditBerStreamAsync(vm);
        Dispatcher.UIThread.RunJobs();
        Window open = Assert.IsType<BerSetupWindow>(owner.OwnedWindows.Single());
        Assert.False(edit.IsCompleted);
        vm.OkCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await StreamWindowsTests.Closed(edit, "the Bit Error Rate dialog");
        Assert.True(vm.Accepted);
        Assert.False(open.IsVisible);
    }
}
