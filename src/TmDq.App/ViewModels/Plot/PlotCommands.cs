using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Services;

namespace TmDq.App.ViewModels.Plot;

/// <summary>
/// What the controls around the chart bind to (plan step 4.4, US4.0): the right-click menu, the chips and the keys.
/// Each command does nothing without data, as in v2.x, and says so (its CanExecute), which disables its menu item
/// and lets its key go on unhandled. The items that ask the user (Set Plot Title, Remove Files, Clear Plot, Set Time
/// Window, the axis limits, Customize View and Reset Colors) ask through <see cref="IPlotPrompts"/>. It follows
/// the plot's notices until <see cref="Dispose"/>.
/// </summary>
public sealed class PlotCommands : ObservableObject, IDisposable
{
    private readonly PlotViewModel _plot;
    private readonly IPlotPrompts _prompts;
    private readonly IRelayCommand[] _all;
    private IReadOnlyList<MenuChoice> _plotFiles = Array.Empty<MenuChoice>();
    private IReadOnlyList<MenuChoice> _readoutChoices = Array.Empty<MenuChoice>();

    public PlotCommands(PlotViewModel plot, IPlotPrompts prompts)
    {
        _plot = plot;
        _prompts = prompts;
        Func<bool> hasData = () => _plot.HasData;
        SetTitleCommand = new AsyncRelayCommand(SetTitleAsync, hasData);
        CustomizeCommand = new AsyncRelayCommand(CustomizeAsync, hasData);
        SetTimeWindowCommand = new AsyncRelayCommand(SetTimeWindowAsync, hasData);
        SetLeftMinCommand = new AsyncRelayCommand(SetLeftMinAsync, hasData);
        SetLeftMaxCommand = new AsyncRelayCommand(SetLeftMaxAsync, hasData);
        SetLockMinCommand = new AsyncRelayCommand(SetLockMinAsync, () => _plot.LockAxisOnRight);
        SetLockMaxCommand = new AsyncRelayCommand(SetLockMaxAsync, () => _plot.LockAxisOnRight);
        SetRightMinCommand = new AsyncRelayCommand(SetRightMinAsync, hasData);
        SetRightMaxCommand = new AsyncRelayCommand(SetRightMaxAsync, hasData);
        ToggleLegendCommand = new RelayCommand(() => _plot.LegendVisible = !_plot.LegendVisible, hasData);
        ToggleViewModeCommand = new RelayCommand(_plot.ToggleViewMode, hasData);
        ShowLockPercentCommand = new RelayCommand(() => _plot.SetLockAxisView(LockAxisView.LockPercent),
                                                  () => _plot.CanSwitchViewMode);
        ShowMissedFramesCommand = new RelayCommand(() => _plot.SetLockAxisView(LockAxisView.MissedFrames),
                                                   () => _plot.CanSwitchViewMode && _plot.HasMissedFramesSeries);
        ShowBitErrorsCommand = new RelayCommand(() => _plot.SetLockAxisView(LockAxisView.BitErrors),
                                                () => _plot.CanSwitchViewMode && _plot.HasBitErrorsSeries);
        ZoomBackCommand = new RelayCommand(_plot.ZoomBack, () => _plot.HasData && _plot.CanZoomBack);
        ResetSpanCommand = new RelayCommand(_plot.ResetXRange, hasData);
        ResetYCommand = new RelayCommand(_plot.ResetYRange, hasData);
        ResetViewCommand = new RelayCommand(_plot.ResetView, hasData);
        PanEarlierCommand = new RelayCommand(() => _plot.PanWindow(-PlotViewModel.KeyPanFraction), hasData);
        PanLaterCommand = new RelayCommand(() => _plot.PanWindow(PlotViewModel.KeyPanFraction), hasData);
        ZoomInCommand = new RelayCommand(() => _plot.ZoomWindow(PlotViewModel.KeyZoomFactor), hasData);
        ZoomOutCommand = new RelayCommand(() => _plot.ZoomWindow(1.0 / PlotViewModel.KeyZoomFactor), hasData);
        RemoveFileCommand = new AsyncRelayCommand(RemoveFileAsync, hasData);
        ClearPlotCommand = new AsyncRelayCommand(ClearPlotAsync, hasData);
        AutoColorCommand = new RelayCommand(_plot.AutoColorVisible, () => _plot.CanAutoColor);
        ResetColorsCommand = new AsyncRelayCommand(ResetColorsAsync, hasData);
        ShowSourceCommand = new RelayCommand<int>(_plot.SetVisibleSource);
        PinReadoutCommand = new RelayCommand<int?>(id => _plot.ReadoutSeriesId = id);
        _all = new IRelayCommand[]
        {
            SetTitleCommand, CustomizeCommand, SetTimeWindowCommand, SetLeftMinCommand, SetLeftMaxCommand,
            SetRightMinCommand, SetRightMaxCommand, ToggleLegendCommand, ToggleViewModeCommand, ShowLockPercentCommand,
            ShowMissedFramesCommand, ShowBitErrorsCommand, ZoomBackCommand, ResetSpanCommand, ResetYCommand,
            ResetViewCommand, PanEarlierCommand, PanLaterCommand, ZoomInCommand, ZoomOutCommand, RemoveFileCommand,
            ClearPlotCommand, AutoColorCommand, ResetColorsCommand, SetLockMinCommand, SetLockMaxCommand,
        };
        SyncChoices();
        _plot.SeriesChanged += OnSeriesChanged;
        _plot.RangesChanged += OnRangesChanged;
        _plot.PropertyChanged += OnPlotPropertyChanged;
    }

    // ---- what the menu and the chips show -----------------------------------------------------------------------

    public bool HasData => _plot.HasData;

    /// <summary>Whether there is another left-axis metric to switch to: the View Mode menu and its chip.</summary>
    public bool CanSwitchViewMode => _plot.CanSwitchViewMode;

    /// <summary>The Reset View chip: only once the view differs from the default.</summary>
    public bool CanResetView => _plot.CanResetView;

    /// <summary>Plot File: something to choose between only with more than one recording (a batch, a second Open, an
    /// import).</summary>
    public bool CanChoosePlotFile => _plot.HasData && _plot.SourceList().Count > 1;

    public bool LegendVisible => _plot.LegendVisible;

    public bool IsLockPercentView => _plot.LockAxisView == LockAxisView.LockPercent;

    public bool IsMissedFramesView => _plot.LockAxisView == LockAxisView.MissedFrames;

    public bool IsBitErrorsView => _plot.LockAxisView == LockAxisView.BitErrors;

    /// <summary>Whether the menu offers the bit errors view: a DQM/DQE or a Bit Error Rate stream is plotted.</summary>
    public bool HasBitErrorsView => _plot.HasBitErrorsSeries;

    /// <summary>The bit errors view's name in the menu: "Estimated Bit Errors", or "Bit Errors" once a stream's are
    /// counted.</summary>
    public string BitErrorsViewName => _plot.HasCountedBitErrorsSeries ? "Bit Errors" : "Estimated Bit Errors";

    /// <summary>Whether lock % is on the right: the menu then offers its limits beside the left axis's and
    /// SNR's.</summary>
    public bool IsLockAxisOnRight => _plot.LockAxisOnRight;

    /// <summary>Whether the menu offers the missed frames view: a Frame Sync stream is plotted.</summary>
    public bool HasMissedFramesView => _plot.HasMissedFramesSeries;

    /// <summary>The first view's name in the menu and on the chip, by which kinds are plotted: "Lock %", "BEP", "BER",
    /// or those of them there are, "Lock % / BEP / BER".</summary>
    public string LockPercentViewName
    {
        get
        {
            var kinds = new List<string>(3);
            if (_plot.HasLockSeries || !_plot.HasErrorRateSeries) kinds.Add("Lock %");
            if (_plot.HasBepSeries) kinds.Add("BEP");
            if (_plot.HasBitErrorRateSeries) kinds.Add("BER");
            return string.Join(" / ", kinds);
        }
    }

    /// <summary>The View Mode chip is named for the view it switches TO
    /// (<see cref="PlotViewModel.NextView"/>).</summary>
    public string ViewModeChipText => _plot.NextView switch
    {
        LockAxisView.MissedFrames => "Show Missed Frames",
        LockAxisView.BitErrors => "Show Bit Errors",
        _ => "Show " + LockPercentViewName,
    };

    public string ViewModeChipTip => _plot.NextView switch
    {
        LockAxisView.MissedFrames => "Switch the left axis to Accumulated Missed Frames",
        LockAxisView.BitErrors => "Switch the left axis to " + BitErrorsLabel,
        _ => "Switch the left axis to " + _plot.LockViewAxisLabel,
    };

    private string BitErrorsLabel => _plot.HasCountedBitErrorsSeries
        ? PlotViewModel.BitErrorsAxisLabel
        : PlotViewModel.EstimatedBitErrorsAxisLabel;

    /// <summary>Whether a CSV is being read for the plot (the "Loading..." overlay).</summary>
    public bool IsLoading => _plot.IsLoading;

    /// <summary>Plot File's entries: every recording overlaid, then each one.</summary>
    public IReadOnlyList<MenuChoice> PlotFiles => _plotFiles;

    /// <summary>Readout's entries, with data: the nearest series, then each series shown, to pin it to.</summary>
    public IReadOnlyList<MenuChoice> ReadoutChoices => _readoutChoices;

    /// <summary>The menu is opening: a readout pin whose series is gone or hidden is dropped, so the Readout menu never
    /// opens with nothing chosen.</summary>
    public void MenuOpening()
    {
        if (_plot.HasData) _plot.DropStaleReadoutPin();
    }

    // ---- the commands --------------------------------------------------------------------------------------------

    public IAsyncRelayCommand SetTitleCommand { get; }
    public IAsyncRelayCommand CustomizeCommand { get; }
    public IAsyncRelayCommand SetTimeWindowCommand { get; }
    public IAsyncRelayCommand SetLeftMinCommand { get; }
    public IAsyncRelayCommand SetLeftMaxCommand { get; }
    /// <summary>Lock %'s limits while it is on the right (<see cref="IsLockAxisOnRight"/>).</summary>
    public IAsyncRelayCommand SetLockMinCommand { get; }
    public IAsyncRelayCommand SetLockMaxCommand { get; }
    public IAsyncRelayCommand SetRightMinCommand { get; }
    public IAsyncRelayCommand SetRightMaxCommand { get; }

    /// <summary>Show Legend, and L.</summary>
    public IRelayCommand ToggleLegendCommand { get; }

    /// <summary>The View Mode chip, and V.</summary>
    public IRelayCommand ToggleViewModeCommand { get; }

    public IRelayCommand ShowLockPercentCommand { get; }
    public IRelayCommand ShowMissedFramesCommand { get; }
    public IRelayCommand ShowBitErrorsCommand { get; }

    /// <summary>One zoom back: X Axis &gt; Zoom Back, and Backspace.</summary>
    public IRelayCommand ZoomBackCommand { get; }

    /// <summary>The whole span, a Y limit kept: X Axis &gt; Reset Span, and Home.</summary>
    public IRelayCommand ResetSpanCommand { get; }

    /// <summary>Both axes scaled to the data again, the window kept: Y Axes &gt; Reset.</summary>
    public IRelayCommand ResetYCommand { get; }

    /// <summary>Both at once: the Reset View chip, Reset View, and R.</summary>
    public IRelayCommand ResetViewCommand { get; }

    /// <summary>The arrow keys: a tenth of the window earlier or later.</summary>
    public IRelayCommand PanEarlierCommand { get; }
    public IRelayCommand PanLaterCommand { get; }

    /// <summary>+ and -: the window scaled about its center.</summary>
    public IRelayCommand ZoomInCommand { get; }
    public IRelayCommand ZoomOutCommand { get; }

    /// <summary>Plot File's entries: a recording's id, or -1 for every one.</summary>
    public IRelayCommand<int> ShowSourceCommand { get; }

    /// <summary>Remove Files...: asks which recordings, batch files and imported CSVs to remove from the plot, and
    /// removes every series of them (<see cref="PlotViewModel.RemoveSources"/>).</summary>
    public IAsyncRelayCommand RemoveFileCommand { get; }

    /// <summary>Clear Plot...: asks, and on a deliberate yes removes everything from the plot: every recording, batch
    /// file and imported CSV, the title and the view with them (<see cref="ClearPlotAsync"/>).</summary>
    public IAsyncRelayCommand ClearPlotCommand { get; }

    /// <summary>Auto Color: the units drawn now take the most different hues of the palette
    /// (<see cref="PlotViewModel.AutoColorVisible"/>). Available while a series is drawn; it asks nothing.</summary>
    public IRelayCommand AutoColorCommand { get; }

    /// <summary>Reset Colors...: asks, and on OK every series takes its first color again
    /// (<see cref="ResetColorsAsync"/>).</summary>
    public IAsyncRelayCommand ResetColorsCommand { get; }

    /// <summary>Readout's entries: a series' id, or null for the nearest.</summary>
    public IRelayCommand<int?> PinReadoutCommand { get; }

    /// <summary>Remove Files...: the recordings, batch files and imported CSVs the plot holds, asked as a checklist
    /// (one starts checked), and on OK every series of each one checked goes from the plot and from what the next
    /// export writes, in one redraw. Nothing on disk changes; processing the recordings again brings them back. Cancel
    /// changes nothing.</summary>
    public async Task RemoveFileAsync()
    {
        IReadOnlyList<(int Id, string Label)> sources = _plot.SourceList();
        if (sources.Count == 0) return;
        string label = sources.Count == 1
            ? "Remove everything of this file from the plot? Process it again to bring it back."
            : "Remove every series of the checked files from the plot, and keep the others? " +
              "Process them again to bring them back.";
        // The one shown alone starts checked; with several overlaid (or only one there), the first does, so the list
        // never opens with nothing checked (the user's choice: OK still asks before anything goes).
        int shown = sources.ToList().FindIndex(s => s.Id == _plot.VisibleSource);
        int selected = Math.Max(shown, 0);
        IReadOnlyList<int>? chosen = await _prompts.ChooseManyAsync(
            "Remove Files", label, sources.Select(s => s.Label).ToList(), new[] { selected }, "Remove");
        if (chosen is null) return;
        _plot.RemoveSources(chosen.Where(i => i >= 0 && i < sources.Count).Select(i => sources[i].Id));
    }

    private static readonly string[] ClearPlotChoices = { "Everything on the plot" };

    /// <summary>Clear Plot...: the way to start again now that nothing replaces the plot (Open and imports stack). It
    /// asks as Remove Files does, with nothing chosen for the operator to press Enter on, since it removes every
    /// series: the one entry, "Everything on the plot", has to be picked before OK is offered. On OK every recording,
    /// batch file and imported CSV goes from the plot and from what the next export writes, and the title, the view
    /// and the zoom history with them. Nothing on disk changes; process or import the files again to bring them back.
    /// Cancel changes nothing.</summary>
    public async Task ClearPlotAsync()
    {
        IReadOnlyList<(int Id, string Label)> sources = _plot.SourceList();
        if (sources.Count == 0) return;
        string label = sources.Count == 1
            ? "Clear the plot? Its one file is removed, with the title and the view. " +
              "Process or import it again to bring it back."
            : string.Create(CultureInfo.InvariantCulture,
                            $"Clear the plot? All {sources.Count} files are removed, with the title and the view. " +
                            $"Process or import them again to bring them back.");
        int? chosen = await _prompts.ChooseAsync("Clear Plot", label, ClearPlotChoices, -1);
        if (chosen is 0) _plot.RemoveSources(sources.Select(s => s.Id));
    }

    private static readonly string[] ResetColorsChoices = { "Every series on the plot" };

    /// <summary>Reset Colors...: asks as Remove Files does, its one entry chosen (a color is set again in a moment, so
    /// Enter may confirm), since it replaces colors the user, Customize View, a template or Auto Color set; on OK every
    /// series, shown or not, takes the color it was first given (<see cref="PlotViewModel.ResetColors"/>). Cancel
    /// changes nothing.</summary>
    public async Task ResetColorsAsync()
    {
        if (!_plot.HasData) return;
        int? chosen = await _prompts.ChooseAsync("Reset Colors",
            "Give every series its first color again? " +
            "Colors set in Customize View, by a template or by Auto Color are replaced.",
            ResetColorsChoices, 0);
        if (chosen is 0) _plot.ResetColors();
    }

    public async Task SetTitleAsync()
    {
        if (!_plot.HasData) return;
        string? title = await _prompts.AskTextAsync("Set Plot Title", "Plot title:", _plot.Title);
        if (title is not null) _plot.Title = title;
    }

    /// <summary>Two fields seeded with the window shown; what is entered is clamped into the recording, with a warning
    /// for each end that had to be.</summary>
    public async Task SetTimeWindowAsync()
    {
        if (!_plot.HasData) return;
        var entered = await _prompts.AskTimeWindowAsync(_plot.FormatTime(_plot.XViewMin),
                                                        _plot.FormatTime(_plot.XViewMax));
        if (entered is not (string start, string stop)) return;
        _plot.ApplyTimeWindow(_plot.ParseTime(start), _plot.ParseTime(stop), start, stop);
    }

    /// <summary>The left minimum, bounded above by the maximum less the least span, so the dialog cannot invert the
    /// axis.</summary>
    public async Task SetLeftMinAsync()
    {
        if (!_plot.HasData) return;
        double? value = await _prompts.AskNumberAsync("Set Left Y-Axis Minimum", "Minimum " + LeftAxisQuantity() + ":",
            _plot.LeftMin, 0.0, _plot.LeftMax - PlotViewModel.MinAxisSpan, 0);
        if (value is double v) _plot.SetLeftMinOverride(v);
    }

    /// <summary>The left maximum: up to 100 for lock percentage, which is a percentage, and the error rates, whose axis
    /// is set by its percentage; far higher for missed frames, and higher still for bit errors.</summary>
    public async Task SetLeftMaxAsync()
    {
        if (!_plot.HasData) return;
        double limit = _plot.LockAxisView switch
        {
            LockAxisView.MissedFrames => PlotViewModel.MissedFramesOverrideMax,
            LockAxisView.BitErrors => PlotViewModel.BitErrorsOverrideMax,
            _ => PlotViewModel.LockAxisMax,
        };
        double? value = await _prompts.AskNumberAsync("Set Left Y-Axis Maximum", "Maximum " + LeftAxisQuantity() + ":",
            _plot.LeftMax, _plot.LeftMin + PlotViewModel.MinAxisSpan, limit, 0);
        if (value is double v) _plot.SetLeftMaxOverride(v);
    }

    /// <summary>What the left axis measures, as its prompts name it. An error rate's limit is the axis's percentage (0
    /// is 0.5, 100 is 1e-12).</summary>
    private string LeftAxisQuantity() => _plot.LockAxisView switch
    {
        LockAxisView.MissedFrames => "accumulated missed frames",
        LockAxisView.BitErrors => BitErrorsLabel.ToLowerInvariant(),
        _ when _plot.LeftAxisShowsErrorRate => "% of the axis (0 is 0.5, 100 is 1e-12)",
        _ => "lock %",
    };

    /// <summary>Lock %'s minimum on the right, bounded as the left's.</summary>
    public async Task SetLockMinAsync()
    {
        if (!_plot.LockAxisOnRight) return;
        double? value = await _prompts.AskNumberAsync("Set Lock Y-Axis Minimum", "Minimum lock %:",
            _plot.LockMin, PlotViewModel.LockAxisMin, _plot.LockMax - PlotViewModel.MinAxisSpan, 0);
        if (value is double v) _plot.SetLockMinOverride(v);
    }

    public async Task SetLockMaxAsync()
    {
        if (!_plot.LockAxisOnRight) return;
        double? value = await _prompts.AskNumberAsync("Set Lock Y-Axis Maximum", "Maximum lock %:",
            _plot.LockMax, _plot.LockMin + PlotViewModel.MinAxisSpan, PlotViewModel.LockAxisMax, 0);
        if (value is double v) _plot.SetLockMaxOverride(v);
    }

    /// <summary>The right minimum: SNR is negative on a weak link, so it is not floored at zero.</summary>
    public async Task SetRightMinAsync()
    {
        if (!_plot.HasData) return;
        double? value = await _prompts.AskNumberAsync("Set Right Y-Axis Minimum", "Minimum SNR (dB):",
            _plot.RightMin, -PlotViewModel.SnrOverrideLimit, _plot.RightMax - PlotViewModel.MinAxisSpan, 1);
        if (value is double v) _plot.SetRightMinOverride(v);
    }

    public async Task SetRightMaxAsync()
    {
        if (!_plot.HasData) return;
        double? value = await _prompts.AskNumberAsync("Set Right Y-Axis Maximum", "Maximum SNR (dB):",
            _plot.RightMax, _plot.RightMin + PlotViewModel.MinAxisSpan, PlotViewModel.SnrOverrideLimit, 1);
        if (value is double v) _plot.SetRightMaxOverride(v);
    }

    /// <summary>Customize View: the dialog edits a copy, and only OK applies it, in one refresh.</summary>
    public async Task CustomizeAsync()
    {
        if (!_plot.HasData) return;
        var customize = new CustomizeViewModel(_plot, _prompts);
        if (await _prompts.CustomizeAsync(customize)) customize.Apply();
    }

    /// <summary>A number field's value: clamped to its range (a maximum below the minimum taken as the
    /// minimum), then rounded to its decimals, half away from zero. AroundTheChartTests holds it.</summary>
    public static double SpinValue(double value, double min, double max, int decimals) =>
        Math.Round(Math.Clamp(value, min, Math.Max(min, max)), decimals, MidpointRounding.AwayFromZero);

    // ---- following the plot --------------------------------------------------------------------------------------

    private void OnRangesChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanResetView));
        ZoomBackCommand.NotifyCanExecuteChanged();
    }

    private void OnSeriesChanged(object? sender, EventArgs e) => Refresh();

    private void OnPlotPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Nothing here shows the title; and CanZoomBack changes with every move of the window, which RangesChanged
            // brings too (and tells Zoom Back), so a full refresh for it would be one per step of a drag.
            case nameof(PlotViewModel.Title):
            case nameof(PlotViewModel.CanZoomBack):
                return;
            case nameof(PlotViewModel.LegendVisible):
                OnPropertyChanged(nameof(LegendVisible));
                return;
            case nameof(PlotViewModel.IsLoading):
                OnPropertyChanged(nameof(IsLoading));
                return;
            default:
                Refresh();
                return;
        }
    }

    private void Refresh()
    {
        SyncChoices();
        foreach (string name in new[]
        {
            nameof(HasData), nameof(CanSwitchViewMode), nameof(CanResetView), nameof(CanChoosePlotFile),
            nameof(LegendVisible), nameof(IsLockPercentView), nameof(IsMissedFramesView), nameof(IsBitErrorsView),
            nameof(HasBitErrorsView), nameof(HasMissedFramesView), nameof(LockPercentViewName),
            nameof(BitErrorsViewName), nameof(IsLockAxisOnRight),
            nameof(ViewModeChipText), nameof(ViewModeChipTip), nameof(IsLoading),
        })
            OnPropertyChanged(name);
        foreach (IRelayCommand command in _all) command.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Plot File's and Readout's entries for the plot as it is now. A list is made again only when its entries
    /// change (a recording or a series comes or goes); otherwise only which one is chosen moves.
    /// </summary>
    private void SyncChoices()
    {
        var files = new List<(string Header, object? Parameter, bool Checked)>
        {
            ("All files (overlaid)", -1, _plot.VisibleSource < 0)
        };
        foreach ((int id, string label) in _plot.SourceList()) files.Add((label, id, _plot.VisibleSource == id));
        if (Sync(ref _plotFiles, files, ShowSourceCommand)) OnPropertyChanged(nameof(PlotFiles));

        var readout = new List<(string, object?, bool)>();
        if (_plot.HasData)
        {
            readout.Add(("Nearest series (automatic)", null, _plot.ReadoutSeriesId is null));
            foreach (PlotSeries s in _plot.Series)
                if (_plot.EffectiveVisible(s))
                    readout.Add((PlotViewModel.ReadoutName(s), s.Id, _plot.ReadoutSeriesId == s.Id));
        }
        if (Sync(ref _readoutChoices, readout, PinReadoutCommand)) OnPropertyChanged(nameof(ReadoutChoices));
    }

    // The first entry, then a separator, then the rest; none at all for none. True when the list was made again.
    private static bool Sync(ref IReadOnlyList<MenuChoice> current,
                             List<(string Header, object? Parameter, bool Checked)> wanted,
                             System.Windows.Input.ICommand command)
    {
        MenuChoice[] entries = current.Where(c => !c.IsSeparator).ToArray();
        bool same = entries.Length == wanted.Count &&
                    entries.Zip(wanted).All(p => p.First.Header == p.Second.Header &&
                                                 Equals(p.First.Parameter, p.Second.Parameter));
        if (same)
        {
            for (int i = 0; i < entries.Length; i++) entries[i].IsChecked = wanted[i].Checked;
            return false;
        }
        var list = new List<MenuChoice>();
        for (int i = 0; i < wanted.Count; i++)
        {
            list.Add(new MenuChoice(wanted[i].Header, command, wanted[i].Parameter) { IsChecked = wanted[i].Checked });
            if (i == 0) list.Add(MenuChoice.Separator());
        }
        current = list;
        return true;
    }

    public void Dispose()
    {
        _plot.SeriesChanged -= OnSeriesChanged;
        _plot.RangesChanged -= OnRangesChanged;
        _plot.PropertyChanged -= OnPlotPropertyChanged;
    }
}
