using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Streams;
using TmDq.Core;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Dialogs;
using TmDq.App.Views.Plot;
using Xunit;
using static TmDq.App.Tests.AroundTheChartSupport;

namespace TmDq.App.Tests;

/// <summary>
/// What a screen reader is told about the controls: every control a person operates has a name that says what it is,
/// and no two in one window say the same. A control gets its name from its own text; a text box or a combo box has
/// none, because the label beside it is a separate element, and a button drawn as an icon font glyph is named by a
/// private-use character no screen reader can say. Held for every window the application has, and for the windows
/// that are filled with rows (the streams of a recording, the series of a plot), whose controls are made per row.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class AccessibleNamesTests
{
    public AccessibleNamesTests() => NativeCore.EnsureLoaded();

    private static bool IsOperated(Control c) =>
        c is TextBox or ComboBox or Button or CheckBox or ToggleButton or RadioButton or Slider or ToggleSwitch
        && c is not RepeatButton
        // The parts of a control Avalonia draws (a ComboBox's drop-down button, the color picker's) are named by it.
        && !(c.Name is { } n && n.StartsWith("PART_", StringComparison.Ordinal));

    /// <summary>Said aloud: it holds a letter or a digit. A glyph from an icon font does not.</summary>
    private static bool CanBeSpoken(string name) => name.Any(char.IsLetterOrDigit);

    /// <summary>The problems of <paramref name="window"/>, one line each: a control with no name that can be spoken,
    /// and a name two controls share.</summary>
    private static List<string> Problems(string what, Window window)
    {
        var problems = new List<string>();
        var seen = new Dictionary<string, string>();
        foreach (Control c in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsVisible && IsOperated(c)))
        {
            // What the picker draws inside itself is Avalonia's, with names of its own.
            if (c.GetVisualAncestors().Any(a => a is ColorView)) continue;
            string name = ControlAutomationPeer.CreatePeerForElement(c).GetName();
            string where = $"{what}: {c.GetType().Name}{(string.IsNullOrEmpty(c.Name) ? "" : " " + c.Name)}";
            if (!CanBeSpoken(name))
            {
                problems.Add($"{where} has no name a screen reader can say (it is '{name}')");
            }
            else if (seen.TryGetValue(name, out string? first))
            {
                problems.Add($"{where} has the name '{name}', which {first} has too");
            }
            else
            {
                seen[name] = where;
            }
        }
        return problems;
    }

    private static List<string> ProblemsOfShown(string what, Window window)
    {
        Frames.Shown(window);
        using var closing = new Closing(window);
        return Problems(what, window);
    }

    [AvaloniaFact]
    public void EveryWindowNamesWhatItOffers()
    {
        var problems = new List<string>();
        foreach ((Type kind, Window window) in IconTests.EveryWindowKind())
        {
            // The setup dialogs take their words from their view models (the "Apply to all" box reads "Apply to all
            // Frame Sync Lock Rate streams"), so a window with none has a box with no text: the test below holds them,
            // each with one.
            if (kind == typeof(StreamSetupWindow) || kind == typeof(BerSetupWindow) || kind == typeof(DqeSetupWindow))
            {
                window.Close();
                continue;
            }
            problems.AddRange(ProblemsOfShown(kind.Name, window));
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [AvaloniaFact]
    public void TheRowsAndTheSetupDialogsOfARecordingAreNamed()
    {
        string prn = Repo.Prn;
        var configure = new ConfigureStreamsViewModel(prn, StreamsRun.Open(prn), new FakeStreamDialogs(), null,
                                                      Repo.Root);
        Assert.NotEmpty(configure.Rows);
        var problems = new List<string>(ProblemsOfShown("ConfigureStreamsWindow with rows",
                                                        new ConfigureStreamsWindow { DataContext = configure }));

        var customize = new CustomizeViewModel(Mixed(), new FakePrompts());
        Assert.NotEmpty(customize.LockRows);
        problems.AddRange(ProblemsOfShown("CustomizeViewWindow with rows",
                                          new CustomizeViewWindow { DataContext = customize }));

        // Its Receiver SNR Streams tab, every receiver open: each receiver's channels are "L", "R" and "C" on screen,
        // so their boxes need names that say whose they are (the tab was never shown here, and three receivers' "L"
        // went unheard as one).
        var snr = new CustomizeViewModel(Mixed(), new FakePrompts());
        Assert.NotNull(snr.SelectedSnrStream);
        foreach (ReceiverGroup g in snr.SelectedSnrStream!.Receivers) g.IsExpanded = true;
        var snrWindow = new CustomizeViewWindow { DataContext = snr };
        snrWindow.Show();
        try
        {
            snrWindow.FindControl<TabControl>("Tabs")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(9,
                         snrWindow.GetVisualDescendants().OfType<CheckBox>().Count(c => c.DataContext is ChannelItem));
            // A receiver's open/close toggle says what it does: read from its header alone it would be "RCVR 1", a
            // name unique and speakable, so the rules below would not miss it.
            Assert.Equal(new[] { "Open or close RCVR 1", "Open or close RCVR 2", "Open or close RCVR 3" },
                         snrWindow.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.Name == "ExpanderHeader")
                             .Select(t => ControlAutomationPeer.CreatePeerForElement(t).GetName()));
            problems.AddRange(Problems("CustomizeViewWindow, Receiver SNR Streams tab", snrWindow));
        }
        finally
        {
            snrWindow.Close();
        }

        // The stream setup dialog of a frame sync stream, and of a receiver one (which shows the receiver half too).
        Ch10File file = StreamsRun.Open(prn);
        Ch10File step = StreamsRun.Open(Repo.StepCal);
        StreamSetup lockRow = StreamRules.ForEditing(
            StreamDefaults.NewStream(file.PcmChannels[0]) with { Process = true }, Repo.Root);
        problems.AddRange(ProblemsOfShown("StreamSetupWindow, lock", new StreamSetupWindow
        {
            DataContext = new StreamSetupViewModel(lockRow, null, Repo.Root, null, file.DefaultTimeChannel, true,
                                                   new FakeStreamDialogs(), null),
        }));
        StreamSetup snrRow = StreamRules.ForEditing(
            StreamRules.WithMode(StreamDefaults.NewStream(step.PcmChannels[0]), StreamMode.ReceiverChannelInfo)
                with { Process = true }, Repo.Root);
        problems.AddRange(ProblemsOfShown("StreamSetupWindow, receiver", new StreamSetupWindow
        {
            DataContext = new StreamSetupViewModel(snrRow, null, Repo.Root, null, step.DefaultTimeChannel, true,
                                                   new FakeStreamDialogs(), null),
        }));
        problems.AddRange(ProblemsOfShown("BerSetupWindow", new BerSetupWindow
        {
            DataContext = new BerSetupViewModel(StreamRules.WithMode(lockRow, StreamMode.BitErrorRate)),
        }));
        problems.AddRange(ProblemsOfShown("DqeSetupWindow", new DqeSetupWindow
        {
            DataContext = new DqeSetupViewModel(StreamRules.WithMode(lockRow, StreamMode.DqmDqe)),
        }));

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [AvaloniaFact]
    public void TheGuardSeesAControlWithNoName()
    {
        // The guard is only worth having if it can fail: a text box beside a label, and a button drawn as a glyph.
        var window = new Window
        {
            Content = new StackPanel
            {
                Children = { new TextBlock { Text = "Rate" }, new TextBox(),
                             new Button { Content = "" }, new Button { Content = "Go" },
                             new Button { Content = "Go" } },
            },
        };
        List<string> problems = ProblemsOfShown("test window", window);
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("TextBox", StringComparison.Ordinal));
        Assert.Contains(problems,
                        p => p.Contains("Button", StringComparison.Ordinal) &&
                             p.Contains("no name", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'Go', which", StringComparison.Ordinal));
    }
}
