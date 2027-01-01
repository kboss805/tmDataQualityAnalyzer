using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Streams;
using TmDq.App.Platform;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Converters;
using TmDq.App.Views.Dialogs;
using TmDq.Core;
using Xunit;
using static TmDq.App.Tests.Frames;

namespace TmDq.App.Tests;

/// <summary>
/// The stream dialogs as windows on the headless platform (plan step 4.1b): what each shows and how its controls are
/// bound, laid out by the real theme, and the windows opened and closed modally by <see cref="WindowStreamDialogs"/>.
/// The rules behind them are tested without windows (StreamRulesTests, ConfigureStreamsTests,
/// StreamSetupViewModelTests); these hold the windows to them.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class StreamWindowsTests
{

    public StreamWindowsTests() => NativeCore.EnsureLoaded();

    private static ConfigureStreamsViewModel Configure(FakeStreamDialogs? dialogs = null) =>
        new(Repo.Prn, StreamsRun.Open(Repo.Prn), dialogs ?? new FakeStreamDialogs(), new FakeFilePicker(), Repo.Root);

    private static StreamSetup Row(StreamMode mode) =>
        new()
        {
            PcmChannelId = 13, Label = "CH-01 PRN 15 5M", Mode = mode, SettingsMode = mode, Process = true,
            TmatsDataRateMbps = 5
        };

    private static List<Grid> RowGrids(Window w) =>
        w.FindControl<ItemsControl>("Rows")!.GetVisualDescendants().OfType<Grid>()
         .Where(g => g.DataContext is StreamRowViewModel && g.Parent is ContentPresenter).ToList();

    private static T InRow<T>(Grid row, int column) where T : Control =>
        row.Children.OfType<T>().Single(c => Grid.GetColumn(c) == column);

    [AvaloniaFact]
    public void ConfigureStreamsShowsARowPerChannelAndTheRecordingsSettings()
    {
        ConfigureStreamsViewModel vm = Configure();
        var w = Shown(new ConfigureStreamsWindow { DataContext = vm });
        using var closing = new Closing(w);
        Assert.Equal("Configure Streams", w.Title);
        List<Grid> rows = RowGrids(w);
        Assert.Equal(4, rows.Count);
        Assert.Equal(new[] { "CH-01 PRN 15 5M", "CH-02 PRN 15 20M", "CH-03 PRN 11 1M", "CH-04 PRN 11 5M" },
                     rows.Select(r => InRow<TextBlock>(r, 1).Text));
        Assert.All(rows, r => Assert.Equal("Frame Sync Lock Rate", InRow<ComboBox>(r, 3).SelectedItem));
        Assert.All(rows, r => Assert.False(InRow<Button>(r, 4).IsEffectivelyEnabled));

        ComboBox time = w.FindControl<ComboBox>("TimeChannel")!;
        Assert.Equal("1 - IRIG-B", time.SelectedItem);
        Assert.False(w.FindControl<ToggleSwitch>("LegacyChapter10")!.IsChecked);
        Assert.False(w.FindControl<Button>("ProcessButton")!.IsEffectivelyEnabled);
        Assert.True(w.FindControl<Button>("CancelButton")!.IsEffectivelyEnabled);
        Assert.Equal("Check at least one stream to process.", w.FindControl<TextBlock>("WhyNot")!.Text);
    }

    [AvaloniaFact]
    public void EveryModesNameFitsItsBox()
    {
        // "Frame Sync Lock Rate" lost its last letter in the box "Frame Sync Lock" had fitted.
        var w = Shown(new ConfigureStreamsWindow { DataContext = Configure() });
        using var closing = new Closing(w);
        ComboBox mode = InRow<ComboBox>(RowGrids(w)[0], 3);
        for (int i = 0; i < StreamRowViewModel.Modes.Count; i++)
        {
            mode.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
            TextBlock text = mode.GetVisualDescendants().OfType<TextBlock>()
                                 .Single(t => t.Text == StreamRowViewModel.Modes[i]);
            double room = text.GetVisualAncestors().OfType<ContentPresenter>().First().Bounds.Width;
            Assert.True(text.TextLayout.Width <= room,
                        $"{text.Text} takes {text.TextLayout.Width} px of the {room} px its box has");
        }
    }

    [AvaloniaFact]
    public void TheRecordingsSettingsShareOneRowCenteredOnOneLine()
    {
        // Fluent stacks a ToggleSwitch's Content above the switch, which once made this row 56 px tall with the time
        // channel's label, its box and the switch's label each on a different center line. The label is its own
        // TextBlock now, and every item in the row is centered on the box's center.
        var w = Shown(new ConfigureStreamsWindow { DataContext = Configure() });
        using var closing = new Closing(w);
        ComboBox time = w.FindControl<ComboBox>("TimeChannel")!;
        ToggleSwitch legacy = w.FindControl<ToggleSwitch>("LegacyChapter10")!;
        double Center(Control c) => InWindow(c, w).Center.Y;
        TextBlock Label(string text) =>
            w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text);

        double line = Center(time);
        Assert.Equal(line, Center(Label("Time Channel:")), 0.5);
        Assert.Equal(line, Center(Label("Legacy Chapter 10")), 0.5);
        Assert.Equal(line, Center(legacy), 0.5);
        Assert.Equal(time.Bounds.Height, legacy.Bounds.Height, 0.5);   // no taller than the box: the row is one line
        Assert.True(InWindow(Label("Legacy Chapter 10"), w).Right <= InWindow(legacy, w).X,
                    "the label is beside the switch, not over it");

        // Legacy Chapter 10 is docked to the right edge, in line with the stream list's last column, and well clear of
        // the time channel's box.
        Grid header = w.GetVisualDescendants().OfType<Grid>()
            .Single(g => g.Children.OfType<TextBlock>().Any(t => t.Text == "Process"));
        Assert.Equal(InWindow(header, w).Right, InWindow(legacy, w).Right, 0.5);
        double gap = InWindow(Label("Legacy Chapter 10"), w).X - InWindow(time, w).Right;
        Assert.True(gap >= 48, $"the two groups are {gap} px apart");
    }

    [AvaloniaFact]
    public void TheHeaderAndTheRowsOfTheStreamListHaveTheSameColumns()
    {
        // The two grids each spell their columns in the XAML (a header and a row template cannot share one), and the
        // header sits over the rows only while the two spellings are one.
        var w = Shown(new ConfigureStreamsWindow { DataContext = Configure() });
        using var closing = new Closing(w);
        Grid header = w.GetVisualDescendants().OfType<Grid>()
            .Single(g => g.Children.OfType<TextBlock>().Any(t => t.Text == "Process"));
        List<Grid> rows = RowGrids(w);
        Assert.NotEmpty(rows);
        string Widths(Grid g) => string.Join(",", g.ColumnDefinitions.Select(c => c.Width.ToString()));
        Assert.Equal(6, header.ColumnDefinitions.Count);
        Assert.All(rows, r => Assert.Equal(Widths(header), Widths(r)));
    }

    [AvaloniaFact]
    public void AChannelNameTooLongForItsColumnIsTrimmedWithTheWholeNameAsItsTooltip()
    {
        // A short name shows in full; a long one is elided, with the whole name as its tooltip.
        ConfigureStreamsViewModel vm = Configure();
        string longName = "CH-02 PRN 15 20M, recorded on the second antenna of the far ground station";
        vm.Rows[1].Setup = vm.Rows[1].Setup with { Label = longName };
        var w = Shown(new ConfigureStreamsWindow { DataContext = vm });
        using var closing = new Closing(w);
        TextBlock shortLabel = InRow<TextBlock>(RowGrids(w)[0], 1), longLabel = InRow<TextBlock>(RowGrids(w)[1], 1);

        Assert.False(shortLabel.TextLayout.TextLines.Any(l => l.HasCollapsed), "a short name was trimmed");
        Assert.Equal(longName, longLabel.Text);
        Assert.True(longLabel.TextLayout.TextLines.Single().HasCollapsed, "a long name was not trimmed");
        Assert.True(longLabel.Bounds.Width <= 260, "the name runs past its column");
        Assert.Equal(longName, ToolTip.GetTip(longLabel));
        Assert.Equal("CH-01 PRN 15 5M", ToolTip.GetTip(shortLabel));
    }

    [AvaloniaFact]
    public void TheColumnHeadersReadInEitherTheme()
    {
        // The headers take the theme's text color, light
        // on the dark theme and dark on the light, rather than one color of their own.
        var app = (App)Application.Current!;
        using var themeScope = ThemeScope.Keep();
        foreach (bool dark in new[] { true, false })
        {
            app.ApplyTheme(dark);
            var w = Shown(new ConfigureStreamsWindow { DataContext = Configure() });
            TextBlock[] headers = w.GetVisualDescendants().OfType<TextBlock>()
                                   .Where(t => t.Classes.Contains("header")).ToArray();
            Assert.Equal(new[] { "Process", "Channel", "Mode", "Configure", "Ready" }, headers.Select(h => h.Text));
            Assert.All(headers, h =>
            {
                Color c = Assert.IsAssignableFrom<ISolidColorBrush>(h.Foreground).Color;
                double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
                Assert.True(dark ? luminance > 0.6 : luminance < 0.4,
                            $"'{h.Text}' is {c} in the {(dark ? "dark" : "light")} theme");
            });
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheReadyColumnAndProcessFollowTheRows()
    {
        var dialogs = new FakeStreamDialogs { OnEdit = FakeStreamDialogs.Ok() };
        ConfigureStreamsViewModel vm = Configure(dialogs);
        var w = Shown(new ConfigureStreamsWindow { DataContext = vm });
        using var closing = new Closing(w);
        Grid first = RowGrids(w)[0];
        TextBlock ready = InRow<TextBlock>(first, 5);
        Assert.Equal(StatusLevel.Neutral, StatusPaint.GetLevel(ready));

        InRow<CheckBox>(first, 0).IsChecked = true;   // as a click does
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Rows[0].Process);
        Assert.Equal(StatusLevel.Critical, StatusPaint.GetLevel(ready));
        Assert.Equal("✗", ready.Text);
        Assert.Equal("Click the gear icon to configure this stream.", ToolTip.GetTip(ready));
        Button gear = InRow<Button>(first, 4);
        Assert.True(gear.IsEffectivelyEnabled);

        await vm.Rows[0].ConfigureCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("✓", ready.Text);
        Assert.Equal(StatusLevel.Success, StatusPaint.GetLevel(ready));
        Assert.True(w.FindControl<Button>("ProcessButton")!.IsEffectivelyEnabled);
        Assert.Equal("", w.FindControl<TextBlock>("WhyNot")!.Text);

        InRow<ComboBox>(first, 3).SelectedIndex = 3;   // Receiver SNR
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StreamMode.ReceiverChannelInfo, vm.Rows[0].Setup.Mode);
        Assert.Equal(StatusLevel.Critical, StatusPaint.GetLevel(ready));
        Assert.False(w.FindControl<Button>("ProcessButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void TheAllBoxAndLegacyChapter10ReachTheViewModel()
    {
        ConfigureStreamsViewModel vm = Configure();
        var w = Shown(new ConfigureStreamsWindow { DataContext = vm });
        using var closing = new Closing(w);
        w.FindControl<CheckBox>("All")!.IsChecked = true;
        w.FindControl<ToggleSwitch>("LegacyChapter10")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.All(vm.Rows, r => Assert.True(r.Process));
        Assert.All(RowGrids(w), r => Assert.True(InRow<CheckBox>(r, 0).IsChecked));
        Assert.True(vm.LegacyChapter10);
    }

    [AvaloniaFact]
    public async Task EachRowsReadyMarkIsInTheStatusColorOfItsState()
    {
        // Light theme: Fluent's success (ready), critical (blocks processing) and neutral (the rest).
        ConfigureStreamsViewModel vm = Configure(
            new FakeStreamDialogs { OnEdit = FakeStreamDialogs.Ok(d => d.DataRateText = "4") });
        vm.Rows[0].Process = true;
        await vm.Rows[0].ConfigureCommand.ExecuteAsync(null);   // configured: ready
        vm.Rows[1].Process = true;                              // selected, not configured: blocks
        var w = Shown(new ConfigureStreamsWindow { DataContext = vm });
        using var closing = new Closing(w);
        var seen = new List<(string, string)>();
        foreach (Grid row in RowGrids(w))
        {
            var r = (StreamRowViewModel)row.DataContext!;
            TextBlock mark = InRow<TextBlock>(row, 5);
            string expected = r.IsReady ? "#0F7B0F" : r.Readiness != Readiness.Idle ? "#C42B1C" : "#72000000";
            Assert.Equal((r.Label, Color.Parse(expected)), (r.Label, ((ISolidColorBrush)mark.Foreground!).Color));
            seen.Add((mark.Text!, expected));
        }
        // The three states are all on show, so the mapping is held for each.
        Assert.Equal(new[] { "#0F7B0F", "#72000000", "#C42B1C" },
                     seen.Select(x => x.Item2).Distinct().OrderBy(x => x, StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public void TheOnOffSettingsAreSwitchesAndTheChoicesAreBoxes()
    {
        // Fluent's toggle switch is for a setting that is on or off (Derandomize, Invert Data, Legacy Chapter 10); a
        // box is for choosing among several (a stream to process, Apply to all, All).
        var vm = new StreamSetupViewModel(Row(StreamMode.FrameSyncLock), new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        var derandomize = w.FindControl<ToggleSwitch>("Derandomize")!;
        var invert = w.FindControl<ToggleSwitch>("InvertData")!;
        derandomize.IsChecked = true;
        invert.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, true), (vm.Randomized, vm.Inverted));
        vm.Randomized = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(derandomize.IsChecked);
        Assert.True(invert.IsChecked);
        Assert.IsType<CheckBox>(w.FindControl<Control>("ApplyToAll"));
        w.Close();

        var configure = Shown(new ConfigureStreamsWindow { DataContext = Configure() });
        using var closing = new Closing(configure);
        Assert.IsType<ToggleSwitch>(configure.FindControl<Control>("LegacyChapter10"));
        Assert.IsType<CheckBox>(configure.FindControl<Control>("All"));
        Assert.All(RowGrids(configure), r => Assert.IsType<CheckBox>(r.Children[0]));
    }

    [AvaloniaFact]
    public void TheFrameSyncLockDialogHidesTheReceiverSettings()
    {
        var vm = new StreamSetupViewModel(Row(StreamMode.FrameSyncLock), new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        using var closing = new Closing(w);
        Assert.Equal("Configure Frame Sync Lock Rate — CH-01 PRN 15 5M", w.Title);
        Assert.False(w.FindControl<Control>("ReceiverGroup")!.IsVisible);
        Assert.Equal("334AABBF", w.FindControl<TextBox>("SyncPattern")!.Text);
        Assert.Equal("32767", w.FindControl<TextBox>("BitsPerFrame")!.Text);
        Assert.Equal("1 s", w.FindControl<ComboBox>("Period")!.SelectedItem);
        Assert.Equal("Apply to all Frame Sync Lock Rate streams", w.FindControl<CheckBox>("ApplyToAll")!.Content);
        Assert.Equal("0 = TMATS (5.000 Mbps)", w.FindControl<TextBlock>("DataRateHint")!.Text);
        Assert.False(w.FindControl<TextBlock>("Problems")!.IsVisible);
        Assert.True(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void TheSetupDialogsHaveNoSpinnersAndTheNumberFieldsAreTextBoxes()
    {
        // The user's decision of 2026-11-21: no up/down arrows in either stream-setup dialog, only validation.
        foreach (StreamMode mode in new[] { StreamMode.FrameSyncLock, StreamMode.ReceiverChannelInfo })
        {
            var w = Shown(new StreamSetupWindow
            {
                DataContext = new StreamSetupViewModel(Row(mode), new FakeFilePicker(), null, null)
            });
            Assert.Empty(w.GetVisualDescendants().OfType<NumericUpDown>());
            Assert.Empty(w.GetVisualDescendants().OfType<ButtonSpinner>());
            Assert.Empty(w.GetVisualDescendants().OfType<RepeatButton>());
            foreach (string name in new[] { "BitsPerFrame", "DataRate", "Scale", "NumReceivers", "ReceiverChannels" })
            {
                TextBox box = Assert.IsType<TextBox>(w.FindControl<Control>(name));
                Assert.Equal(150, box.Width);   // as wide as the spin boxes were, and as the other fields of the form
            }
            w.Close();
        }
    }

    [AvaloniaFact]
    public void TypingTextThatIsNotANumberIsRefusedLikeAValueOutOfRange()
    {
        var vm = new StreamSetupViewModel(Row(StreamMode.ReceiverChannelInfo), new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        using var closing = new Closing(w);
        TextBlock problems = w.FindControl<TextBlock>("Problems")!;
        Button ok = w.FindControl<Button>("OkButton")!;
        Assert.True(ok.IsEffectivelyEnabled);

        (string Box, string Typed, string Message)[] refused =
        {
            ("BitsPerFrame", "800.5", "Bits Per Frame must be a whole number."),
            ("BitsPerFrame", "63", "Bits Per Frame must be from 64 to 65536."),
            ("DataRate", "fast", "Data Rate must be a number."),
            ("DataRate", "1001", "Data Rate must be from 0 (the TMATS rate) to 1000 Mbps."),
            ("Scale", "1,5", "Scale (dB/V) must be a number."),
            ("NumReceivers", "two", "Num Rcvrs must be a whole number."),
            ("NumReceivers", "101", "Num Rcvrs must be from 1 to 100."),
            ("ReceiverChannels", "3.5", "Num Channels must be a whole number."),
            ("ReceiverChannels", "", "Num Channels is empty."),
        };
        foreach ((string name, string typed, string message) in refused)
        {
            TextBox box = w.FindControl<TextBox>(name)!;
            string before = box.Text!;
            box.Text = typed;
            Dispatcher.UIThread.RunJobs();
            Assert.True(problems.IsVisible, name + " = " + typed);
            Assert.Equal(message, problems.Text);
            Assert.False(ok.IsEffectivelyEnabled, name + " = " + typed);
            box.Text = before;
            Dispatcher.UIThread.RunJobs();
            Assert.False(problems.IsVisible, name + " restored");
            Assert.True(ok.IsEffectivelyEnabled);
        }
    }

    [AvaloniaFact]
    public void ATypedNumberReachesTheRowTheDialogGivesBack()
    {
        var vm = new StreamSetupViewModel(Row(StreamMode.ReceiverChannelInfo), new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        using var closing = new Closing(w);
        foreach ((string name, string typed) in new[]
                 {
                     ("BitsPerFrame", "800"), ("DataRate", "0.8"), ("Scale", "12.5"), ("NumReceivers", "4"),
                     ("ReceiverChannels", "5")
                 })
            w.FindControl<TextBox>(name)!.Text = typed;
        Dispatcher.UIThread.RunJobs();
        StreamSetup s = vm.ToSetup();
        Assert.Equal((800, 0.8, 12.5, 4, 5),
                     (s.BitsInMinorFrame, s.DataRateMbps, s.ScaleDdBPerV, s.NumReceivers, s.ReceiverChannels));
    }

    [AvaloniaFact]
    public void TheReceiverSnrDialogShowsTheReceiverSettingsLaidOut()
    {
        var vm = new StreamSetupViewModel(
            Row(StreamMode.ReceiverChannelInfo) with { PolarityIndex = 1, SlopeIndex = 2 },
            new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        using var closing = new Closing(w);
        Control group = w.FindControl<Control>("ReceiverGroup")!;
        Assert.True(group.IsVisible);
        Assert.True(group.Bounds.Height > 60, $"receiver group {group.Bounds}");
        Assert.Equal("Negative", w.FindControl<ComboBox>("Polarity")!.SelectedItem);
        Assert.Equal("0–10 V", w.FindControl<ComboBox>("Slope")!.SelectedItem);
        Assert.Equal("20.000", w.FindControl<TextBox>("Scale")!.Text);
        Assert.Equal("16", w.FindControl<TextBox>("NumReceivers")!.Text);
        Assert.Equal("3", w.FindControl<TextBox>("ReceiverChannels")!.Text);
        // Everything fits in the window the content sized.
        foreach (string name in new[]
                 {
                     "SyncPattern", "LoadFrameSync", "SaveReceiverParams", "OkButton", "CancelButton"
                 })
        {
            Rect r = Frames.InWindow(w.FindControl<Control>(name)!, w);
            Assert.True(r.Right <= w.ClientSize.Width + 0.5 && r.Bottom <= w.ClientSize.Height + 0.5,
                        $"{name} {r} in {w.ClientSize}");
        }
    }

    [AvaloniaFact]
    public void TypingAnInvalidPatternShowsTheProblemAndHoldsOk()
    {
        var vm = new StreamSetupViewModel(Row(StreamMode.FrameSyncLock), new FakeFilePicker(), null, null);
        var w = Shown(new StreamSetupWindow { DataContext = vm });
        using var closing = new Closing(w);
        TextBox sync = w.FindControl<TextBox>("SyncPattern")!;
        sync.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", vm.SyncPattern);
        TextBlock problems = w.FindControl<TextBlock>("Problems")!;
        Assert.True(problems.IsVisible);
        Assert.Equal(StreamRules.PatternRequired, problems.Text);
        // Fluent's critical, light
        Assert.Equal(Color.Parse("#C42B1C"), ((ISolidColorBrush)problems.Foreground!).Color);
        Assert.False(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);

        sync.Text = "FE6B2840";
        Dispatcher.UIThread.RunJobs();
        Assert.False(problems.IsVisible);
        Assert.True(w.FindControl<Button>("OkButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task TheDialogsOpenModallyAndCloseOnOkOrCancel()
    {
        var owner = Shown(new Window());
        using var closing = new Closing(owner);
        var dialogs = new WindowStreamDialogs(owner);

        var setup = new StreamSetupViewModel(Row(StreamMode.FrameSyncLock), new FakeFilePicker(), null, null);
        Task edit = dialogs.EditStreamAsync(setup);
        Dispatcher.UIThread.RunJobs();
        Window open = Assert.IsType<StreamSetupWindow>(owner.OwnedWindows.Single());
        Assert.False(edit.IsCompleted);
        setup.OkCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Closed(edit, "the setup dialog");
        Assert.True(setup.Accepted);
        Assert.False(open.IsVisible);

        ConfigureStreamsViewModel configure = Configure();
        Task shown = dialogs.ConfigureStreamsAsync(configure);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<ConfigureStreamsWindow>(owner.OwnedWindows.Single());
        configure.CancelCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Closed(shown, "Configure Streams (Cancel)");
        Assert.False(configure.Accepted);
        Assert.Empty(owner.OwnedWindows);

        ConfigureStreamsViewModel ready = Configure(new FakeStreamDialogs { OnEdit = FakeStreamDialogs.Ok() });
        ready.Rows[0].Process = true;
        await ready.Rows[0].ConfigureCommand.ExecuteAsync(null);
        shown = dialogs.ConfigureStreamsAsync(ready);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(owner.OwnedWindows);
        ready.ProcessCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await Closed(shown, "Configure Streams (Process)");
        Assert.True(ready.Accepted);
        Assert.Empty(owner.OwnedWindows);
    }

    // A dialog that is not closed would leave its task pending, and awaiting it would hang the run;
    // once the dispatcher has run, the task must already be done.
    internal static async Task Closed(Task dialog, string what)
    {
        Assert.True(dialog.IsCompleted, what + " is still open.");
        await dialog;
    }
}
