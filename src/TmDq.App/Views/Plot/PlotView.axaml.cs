using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TmDq.App.Services;
using TmDq.App.ViewModels.Plot;

namespace TmDq.App.Views.Plot;

/// <summary>
/// The plot window's whole content (plan step 4.4), less the drawing (4.3b's
/// <see cref="PlotChart"/>) and export (4.5): the chart, with nothing around it (US4.1), and over it the chip bar at
/// the top left and the legends, one for each side's axes, at the top left and the top right of the plot area.
/// Every control is in the right-click menu or on a chip, and the most used have single keys: all of them declared in
/// the AXAML and bound to the plot's <see cref="PlotCommands"/>, which this view makes for its plot with its
/// <see cref="Prompts"/>.
/// </summary>
public sealed partial class PlotView : UserControl
{
    public static readonly StyledProperty<PlotViewModel?> PlotProperty =
        AvaloniaProperty.Register<PlotView, PlotViewModel?>(nameof(Plot));

    private PlotViewModel? _watched;
    private IPlotPrompts? _prompts;

    public PlotView()
    {
        InitializeComponent();
        // Without a plot there is no menu; with one, a readout pin gone stale is dropped first.
        ChartMenu.Opening += (_, e) =>
        {
            if (Commands is { } commands) commands.MenuOpening();
            else e.Cancel = true;
        };
        Overlay.SizeChanged += (_, e) =>
        {
            FrameSyncLegend.HostResized(e.NewSize, Chart.LegendLeftEdge(e.NewSize), Chart.LegendTop(e.NewSize));
            SnrLegend.HostResized(e.NewSize, Chart.LegendRightEdge(e.NewSize), Chart.LegendTop(e.NewSize));
        };
        // Seen however the key's route treats it (something on the way may have handled it already): what matters is
        // that the chart hears of the step before it next paints, which comes after both.
        Root.AddHandler(KeyDownEvent, OnKeyDownSteps, RoutingStrategies.Tunnel, handledEventsToo: true);
        Root.AddHandler(KeyUpEvent, OnKeyUpSettles, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private Key? _steppingKey;

    /// <summary>
    /// A key bound to panning or zooming the time window is a step of a gesture, as a wheel notch is, and a held one
    /// repeats: the chart drafts a heavy plot until it is released (<see cref="PlotChart.Moving"/>). Which keys those
    /// are is read from the key bindings in the AXAML, the one place that says, and only a command that can run counts.
    /// </summary>
    private void OnKeyDownSteps(object? sender, KeyEventArgs e)
    {
        if (Commands is not { } commands) return;
        foreach (KeyBinding binding in Root.KeyBindings)
        {
            if (binding.Gesture is not { } gesture || !gesture.Matches(e)) continue;
            if (binding.Command is { } command && IsStep(commands, command) &&
                command.CanExecute(binding.CommandParameter))
            {
                Chart.Moving();
                _steppingKey = e.Key;
            }
            return;
        }
    }

    /// <summary>The key that stepped is released: the full picture at once, as for a released drag.</summary>
    private void OnKeyUpSettles(object? sender, KeyEventArgs e)
    {
        if (_steppingKey != e.Key) return;
        _steppingKey = null;
        Chart.Settle();
    }

    private static bool IsStep(PlotCommands commands, ICommand command) =>
        command == commands.PanEarlierCommand || command == commands.PanLaterCommand ||
        command == commands.ZoomInCommand || command == commands.ZoomOutCommand;

    public PlotViewModel? Plot
    {
        get => GetValue(PlotProperty);
        set => SetValue(PlotProperty, value);
    }

    /// <summary>The questions the menu asks: the application hands it the windows that ask the user, and until it does
    /// every question is answered "cancel" (<see cref="NoPlotPrompts"/>).</summary>
    public IPlotPrompts Prompts
    {
        get => _prompts ??= new NoPlotPrompts();
        set
        {
            _prompts = value;
            MakeCommands();
        }
    }

    /// <summary>What the menu, the chips and the keys are bound to; null without a plot.</summary>
    public PlotCommands? Commands => Root.DataContext as PlotCommands;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PlotProperty) return;
        if (_watched is not null)
        {
            _watched.SeriesChanged -= OnSeriesChanged;
            _watched.RangesChanged -= OnRangesChanged;
            _watched.PropertyChanged -= OnPlotPropertyChanged;
        }
        _watched = Plot;
        Chart.Plot = Plot;
        if (_watched is not null)
        {
            _watched.SeriesChanged += OnSeriesChanged;
            _watched.RangesChanged += OnRangesChanged;
            _watched.PropertyChanged += OnPlotPropertyChanged;
        }
        MakeCommands();
        ShowLegend();
    }

    private void MakeCommands()
    {
        Commands?.Dispose();
        Root.DataContext = Plot is { } plot ? new PlotCommands(plot, Prompts) : null;
    }

    // The legend lists the series shown of the metric in view, and is shown or not as the user chose: it depends on the
    // series (their set, names, colors and visibility, and the lock axis's view, which all raise SeriesChanged) and on
    // LegendVisible, and on neither the window nor the axes: RangesChanged only re-places it (the left gutter can
    // widen). A pan or a zoom step raises RangesChanged and CanZoomBack, and rebuilding every row there did it twice.
    private void OnPlotPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlotViewModel.LegendVisible)) ShowLegend();
    }

    private void OnSeriesChanged(object? sender, EventArgs e) => ShowLegend();

    // A range can change the left gutter's width (Set Left Max on a running total), and the left legend stands at the
    // gutter's edge. Placed again only when that edge moved, so that a pan or a zoom step rebuilds nothing. (The chart
    // subscribed first, so its ticks are already the new ones.)
    private void OnRangesChanged(object? sender, EventArgs e)
    {
        if (Chart.LegendLeftEdge(Overlay.Bounds.Size) != _legendLeft) ShowLegend();
    }

    private double _legendLeft;

    /// <summary>The legends for the plot as it is now, each listing the series of its side's axes: Receiver SNR on the
    /// right, with Frame Sync Lock while an error rate has the left axis; the rest on the left. A legend with
    /// nothing to list is not drawn, and the user's choice to hide the legend hides both.</summary>
    private void ShowLegend()
    {
        PlotViewModel? vm = Plot;
        bool hasData = vm?.HasData == true;
        Size host = Overlay.Bounds.Size;
        IReadOnlyList<LegendEntry> all = hasData ? vm!.LegendEntries() : Array.Empty<LegendEntry>();
        bool wanted = vm?.LegendVisible ?? true;
        FrameSyncLegend.Title = vm?.LeftLegendTitle ?? PlotViewModel.FrameSyncLegendTitle;
        _legendLeft = Chart.LegendLeftEdge(host);
        FrameSyncLegend.Show(all.Where(e => !e.OnRight).ToList(), wanted, host, _legendLeft,
                             Chart.LegendTop(host));
        SnrLegend.Title = vm?.RightLegendTitle ?? PlotViewModel.SnrLegendTitle;
        SnrLegend.Show(all.Where(e => e.OnRight).ToList(), wanted, host, Chart.LegendRightEdge(host),
                       Chart.LegendTop(host));
    }
}
