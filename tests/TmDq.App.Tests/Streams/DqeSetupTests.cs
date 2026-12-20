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
/// A DQM/DQE stream in Configure Streams (version 4.0, phase 5): the Mode list's third entry, its own setup dialog (the
/// view model, then the window), Apply to all among DQM/DQE rows, and the whole path from Open to the plot on the
/// synthetic DQE recording. The rules behind them are StreamRulesTests'.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class DqeSetupTests
{
    public DqeSetupTests() => NativeCore.EnsureLoaded();

    private static StreamSetup Row(bool packets = false) => new()
    {
        PcmChannelId = 6, Label = "Ch 06", Mode = StreamMode.DqmDqe, Process = true, TmatsDataRateMbps = 5,
        HoldsDqePackets = packets,
    };

    private static ConfigureStreamsViewModel Configure(FakeStreamDialogs dialogs) =>
        new(Repo.DqeSynthetic, StreamsRun.Open(Repo.DqeSynthetic), dialogs, new FakeFilePicker(), Repo.Root);

    // --- the dialog ---

    [Fact]
    public void TheDialogOpensOnTheStandardsSyncWordAndPayloadSize()
    {
        var vm = new DqeSetupViewModel(Row());
        Assert.Equal("Configure DQM/DQE — Ch 06", vm.Title);
        Assert.Equal("Apply to all DQM/DQE streams", DqeSetupViewModel.ApplyToAllText);
        Assert.Equal(("FAC4", "4096", "0.000", 0, false), (vm.SyncWord, vm.PayloadBitsText, vm.DataRateText,
                                                       vm.PeriodIndex, vm.Inverted));
        Assert.Equal("0 = TMATS (5.000 Mbps)", vm.DataRateHint);
        Assert.Equal((true, "1024–16384, steps of 32"), (vm.CanEditPayloadSize, vm.PayloadSizeHint));
        Assert.Equal(new[] { "1 s", "100 ms", "10 ms" }, DqeSetupViewModel.Periods);
        Assert.True(vm.CanAccept);
        Assert.Empty(vm.Problems);
    }

    [Fact]
    public void WhatIsTypedIsTheRowItGivesBackAndNothingElseOfTheRowChanges()
    {
        StreamSetup row = Row() with { SyncPattern = "A345CA5C", BitsInMinorFrame = 800, Randomized = true };
        var vm = new DqeSetupViewModel(row)
        {
            SyncWord = "eb90", PayloadBitsText = "2048", DataRateText = "2.5", PeriodIndex = 2, Inverted = true,
        };
        Assert.True(vm.CanAccept);
        Assert.Equal(row with
        {
            DqeSyncWord = "eb90", DqePayloadBits = 2048, DataRateMbps = 2.5,
            SamplePeriod = SamplePeriod.TenMilliseconds, Inverted = true,
        }, vm.ToSetup());
        Assert.Equal("EB90", StreamRules.ToStreamConfig(vm.ToSetup()).DqeSyncWord);
    }

    [Fact]
    public void AProblemIsShownAsItArisesAndHoldsOk()
    {
        var vm = new DqeSetupViewModel(Row()) { PayloadBitsText = "" };
        Assert.Equal(new[] { "Payload Size is empty." }, vm.Problems);
        vm.PayloadBitsText = "4k";
        Assert.Equal(new[] { "Payload Size must be a whole number." }, vm.Problems);
        vm.PayloadBitsText = "4100";
        Assert.Equal(new[] { "Payload Size must be from 1024 to 16384 bits, in steps of 32." }, vm.Problems);
        vm.SyncWord = "FAC";
        vm.DataRateText = "fast";
        Assert.Equal(new[]
        {
            "Data Rate must be a number.",
            "The DQE sync word must be 4 hexadecimal digits (16 bits).",
            "Payload Size must be from 1024 to 16384 bits, in steps of 32.",
        }, vm.Problems);
        Assert.Equal(string.Join(Environment.NewLine, vm.Problems), vm.ProblemText);
        Assert.False(vm.CanAccept);
        Assert.False(vm.OkCommand.CanExecute(null));
        vm.OkCommand.Execute(null);
        Assert.False(vm.Accepted);

        vm.SyncWord = "FAC4";
        vm.DataRateText = "0";
        vm.PayloadBitsText = "1024";
        Assert.True(vm.OkCommand.CanExecute(null));
        vm.OkCommand.Execute(null);
        Assert.True(vm.Accepted);
    }

    [Fact]
    public void OnAChannelOfDqePacketsThePacketsGiveThePayloadSize()
    {
        var vm = new DqeSetupViewModel(Row(packets: true));
        Assert.Equal((true, false, "Set by each DQE packet"),
                     (vm.PayloadSizeFromPackets, vm.CanEditPayloadSize, vm.PayloadSizeHint));
        Assert.True(vm.CanAccept);
    }

    // --- Configure Streams ---

    [Fact]
    public void TheModeListHasThreeEntriesAndAChannelOfDqePacketsStartsInDqmDqe()
    {
        Assert.Equal(new[] { "Frame Sync Lock", "DQM/DQE", "Receiver SNR" }, StreamRowViewModel.Modes);
        ConfigureStreamsViewModel vm = Configure(new FakeStreamDialogs());
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, vm.Rows.Select(r => r.Setup.PcmChannelId));
        Assert.Equal(new[] { 0, 0, 0, 0, 1 }, vm.Rows.Select(r => r.ModeIndex));
        Assert.True(vm.Rows[4].Setup.HoldsDqePackets);

        StreamRowViewModel row = vm.Rows[0];
        row.ModeIndex = 1;
        Assert.Equal(StreamMode.DqmDqe, row.Setup.Mode);
        row.ModeIndex = 2;
        Assert.Equal(StreamMode.ReceiverChannelInfo, row.Setup.Mode);
        row.ModeIndex = -1;   // the combo box between two lists: nothing changes
        Assert.Equal(StreamMode.ReceiverChannelInfo, row.Setup.Mode);
        row.ModeIndex = 0;
        Assert.Equal(StreamMode.FrameSyncLock, row.Setup.Mode);
    }
    [Fact]
    public void AChannelTmatsMarksAsDqePacketsStartsInDqmDqe()
    {
        StreamSetup dqe = StreamDefaults.NewStream(new ChannelInfo(6, "DQE", 5e6, DataTypeFormat: 2));
        Assert.Equal((StreamMode.DqmDqe, true, false), (dqe.Mode, dqe.HoldsDqePackets, dqe.Configured));
        Assert.Equal(("FAC4", 4096), (dqe.DqeSyncWord, dqe.DqePayloadBits));
        StreamSetup pcm = StreamDefaults.NewStream(new ChannelInfo(7, "PCM", 5e6, DataTypeFormat: 1));
        Assert.Equal((StreamMode.FrameSyncLock, false), (pcm.Mode, pcm.HoldsDqePackets));
    }

    [Fact]
    public async Task TheGearOfADqmDqeRowOpensItsOwnDialogAndApplyToAllReachesTheOtherDqmDqeRows()
    {
        var dialogs = new FakeStreamDialogs
        {
            OnEditDqe = FakeStreamDialogs.OkDqe(d => { d.SyncWord = "EB90"; d.ApplyToAll = true; }),
        };
        ConfigureStreamsViewModel vm = Configure(dialogs);
        foreach (StreamRowViewModel r in vm.Rows) r.Process = true;
        vm.Rows[1].ModeIndex = 1;
        await vm.Rows[4].ConfigureCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Edited);
        DqeSetupViewModel shown = Assert.Single(dialogs.EditedDqe);
        Assert.True(shown.PayloadSizeFromPackets);
        // The DQM/DQE rows take it; the Frame Sync Lock rows do not.
        Assert.Equal(new[] { "FAC4", "EB90", "FAC4", "FAC4", "EB90" }, vm.Rows.Select(r => r.Setup.DqeSyncWord));
        Assert.Equal(new[] { false, true, false, false, true }, vm.Rows.Select(r => r.Setup.Configured));
        Assert.Equal(new[] { false, true, false, false, true }, vm.Rows.Select(r => r.IsReady));
    }

    [Fact]
    public async Task DqmDqeStreamsRunFromConfigureStreamsToThePlot()
    {
        var dialogs = new FakeStreamDialogs();
        dialogs.OnConfigure = async c =>
        {
            StreamRowViewModel three = c.Rows[1], six = c.Rows[4];
            six.Process = true;
            dialogs.OnEditDqe = FakeStreamDialogs.OkDqe();
            await six.ConfigureCommand.ExecuteAsync(null);
            three.Process = true;
            three.ModeIndex = 1;
            dialogs.OnEditDqe = FakeStreamDialogs.OkDqe(d => d.PayloadBitsText = "1024");   // its blocks' size
            await three.ConfigureCommand.ExecuteAsync(null);
            c.ProcessCommand.Execute(null);
        };
        var vm = new MainWindowViewModel(
            new MainWindowServices { Configurator = new DialogConfigurator(dialogs, null, Repo.Root) });
        await vm.LoadAsync(Repo.DqeSynthetic);

        Assert.Equal("Finished processing dqe_synthetic.ch10: 2 streams.", vm.Status);
        Assert.Empty(PlotFixtures.Locks(vm));
        Assert.Equal(new[] { 3, 6 }, vm.Plot.Series.Where(s => s.Metric == MetricType.Bep)
                                                   .OrderBy(s => s.StreamOrder).Select(s => s.StreamOrder));
        Assert.Equal(2, vm.Plot.Series.Count(s => s.Metric == MetricType.AccumulatedBitErrors));
        Assert.All(vm.Plot.Series.Where(s => s.Metric == MetricType.Bep),
                   s => Assert.All(s.Y, y => Assert.InRange(y, 0.0, 100.0)));
        Assert.Equal(new[] { LockAxisView.LockPercent, LockAxisView.BitErrors }, vm.Plot.AvailableViews);
        Assert.Contains(vm.Log.Entries, e => e.Text.Contains("DQM/DQE, sync word FAC4, 1024-bit payload",
                                                             StringComparison.Ordinal));
        // Each stream's line counts its samples, and no receiver channels: a DQM/DQE stream has none.
        Assert.Equal(2, vm.Log.Entries.Count(e => e.Text.EndsWith(" samples", StringComparison.Ordinal)));
        Assert.DoesNotContain(vm.Log.Entries, e => e.Text.Contains("channel(s)", StringComparison.Ordinal));
    }

    // --- the window ---

    [AvaloniaFact]
    public void TheWindowShowsOnlyWhatTheAnalysisNeeds()
    {
        var vm = new DqeSetupViewModel(Row());
        var w = Shown(new DqeSetupWindow { DataContext = vm });
        Assert.Equal("Configure DQM/DQE — Ch 06", w.Title);
        Assert.Equal("FAC4", w.FindControl<TextBox>("SyncWord")!.Text);
        TextBox payload = w.FindControl<TextBox>("PayloadSize")!;
        Assert.Equal(("4096", true), (payload.Text, payload.IsEffectivelyEnabled));
        Assert.Equal("0.000", w.FindControl<TextBox>("DataRate")!.Text);
        Assert.Equal("1 s", w.FindControl<ComboBox>("Period")!.SelectedItem);
        Assert.False(w.FindControl<ToggleSwitch>("InvertData")!.IsChecked);
        Assert.Equal("Apply to all DQM/DQE streams", w.FindControl<CheckBox>("ApplyToAll")!.Content);
        // No frame sync, no Derandomize, no Load or Save, no receiver settings.
        string[] names = w.GetVisualDescendants().OfType<Control>().Select(c => c.Name ?? "").ToArray();
        foreach (string absent in new[] { "SyncPattern", "SyncMask", "BitsPerFrame", "Derandomize", "LoadFrameSync",
                                          "SaveFrameSync", "ReceiverGroup" })
            Assert.DoesNotContain(absent, names);
        Assert.False(w.FindControl<TextBlock>("Problems")!.IsVisible);
        Assert.True(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);
        // Apply to all's label ends clear of OK (it once ran into it, the window too narrow for it).
        double gap = InWindow(w.FindControl<Button>("OkButton")!, w).X -
                     InWindow(w.FindControl<CheckBox>("ApplyToAll")!, w).Right;
        Assert.True(gap >= 12, $"Apply to all ends {gap} px before OK");

        // Typed, held by the view model; a problem shown and OK held.
        payload.Text = "100";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("100", vm.PayloadBitsText);
        TextBlock problems = w.FindControl<TextBlock>("Problems")!;
        Assert.True(problems.IsVisible);
        Assert.Equal("Payload Size must be from 1024 to 16384 bits, in steps of 32.", problems.Text);
        Assert.False(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);
        w.FindControl<ToggleSwitch>("InvertData")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Inverted);
        w.Close();
    }

    [AvaloniaFact]
    public void OnAChannelOfDqePacketsThePayloadSizeCannotBeTyped()
    {
        var w = Shown(new DqeSetupWindow { DataContext = new DqeSetupViewModel(Row(packets: true)) });
        Assert.False(w.FindControl<TextBox>("PayloadSize")!.IsEffectivelyEnabled);
        Assert.Equal("Set by each DQE packet", w.FindControl<TextBlock>("PayloadSizeHint")!.Text);
        w.Close();
    }

    [AvaloniaFact]
    public async Task TheDialogOpensModallyAndClosesOnOk()
    {
        var owner = Shown(new Window());
        var vm = new DqeSetupViewModel(Row());
        Task edit = new WindowStreamDialogs(owner).EditDqeStreamAsync(vm);
        Dispatcher.UIThread.RunJobs();
        Window open = Assert.IsType<DqeSetupWindow>(owner.OwnedWindows.Single());
        Assert.False(edit.IsCompleted);
        vm.OkCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await StreamWindowsTests.Closed(edit, "the DQM/DQE dialog");
        Assert.True(vm.Accepted);
        Assert.False(open.IsVisible);
    }
}
