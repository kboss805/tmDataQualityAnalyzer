using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Services;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

/// <summary>
/// The Customize View dialog's state (plan step 4.4, US4.0) without its widgets: which
/// series are shown, and their names and colors, edited as a copy of the plot and applied only on OK. Rows hold
/// series ids, not positions, so a list that changed while the dialog was open cannot send an edit to another series.
/// </summary>
public sealed class CustomizeViewModel : ObservableObject
{
    public const string Title = "Customize View";
    public const string LockDescription =
        "Select the streams to display Frame Sync Lock data for.\n(This toggles both Lock % and Missed Frames plots)";
    public const string LockAndDqeDescription =
        "Select the streams to display Frame Sync Lock and DQM/DQE data for.\n" +
        "(This toggles each stream's Lock % or BEP plot and its running total)";
    public const string EveryKindDescription =
        "Select the streams to display Frame Sync Lock, bit error rate and DQM/DQE data for.\n" +
        "(This toggles each stream's Lock %, bit error rate or BEP plot and its running total)";

    /// <summary>The Frame Sync Lock section's line: as it always read, or naming the error rates when a stream with
    /// one is plotted.</summary>
    public string LockSectionDescription =>
        _plot.HasBitErrorRateSeries || _plot.HasCountedBitErrorsSeries ? EveryKindDescription
        : _plot.HasBepSeries || _plot.HasBitErrorsSeries ? LockAndDqeDescription
        : LockDescription;

    private readonly PlotViewModel _plot;
    private IPlotPrompts _prompts;
    private SnrStreamGroup? _selectedSnrStream;

    public CustomizeViewModel(PlotViewModel plot, IPlotPrompts prompts)
    {
        _plot = plot;
        _prompts = prompts;
        SelectAllLockCommand = new RelayCommand(() => SetAllLock(true));
        SelectNoneLockCommand = new RelayCommand(() => SetAllLock(false));
        SelectAllSnrCommand = new RelayCommand(() => SetAllSnr(true));
        SelectNoneSnrCommand = new RelayCommand(() => SetAllSnr(false));
        ToggleExpandCommand = new RelayCommand(ToggleExpand);

        // Grouped by PCM channel, the groups in ascending stream order, as v2.x's dialog grouped them; with several
        // recordings on the plot (several recordings opened, a batch, an antenna's log beside a recording), by
        // recording first, in Plot File's order, each row and group named for its recording, so that one recording's
        // CH 1 is never another's.
        IReadOnlyList<(int Id, string Label)> recordings = plot.SourceList();
        var place = new Dictionary<int, int>();
        foreach ((int id, _) in recordings) place.TryAdd(id, place.Count);
        string Recording(int sourceId) =>
            recordings.Count > 1 ? recordings.First(r => r.Id == sourceId).Label + ": " : string.Empty;

        var labels = new Dictionary<StreamId, string>();
        foreach (PlotSeries s in plot.Series)
            labels.TryAdd(s.StreamId, s.StreamLabel);

        // The plot's series that satisfy `where`, grouped by `key`, in the order the dialog lists them: by recording,
        // then by stream order.
        IEnumerable<IGrouping<TKey, PlotSeries>> StreamsOf<TKey>(System.Func<PlotSeries, bool> where,
                                                                 System.Func<PlotSeries, TKey> key) =>
            plot.Series.Where(where).GroupBy(key).OrderBy(g => place[g.First().SourceId])
                .ThenBy(g => g.First().StreamOrder);

        // A Frame Sync Lock row is a stream (PlotSeries.Stream), the label included, as the plot renames and colors
        // one: a channel run twice under two labels is two rows.
        foreach (IGrouping<PlotStream, PlotSeries> stream in StreamsOf(s => s.IsStreamMetric, s => s.Stream))
        {
            PlotSeries first = stream.First();
            LockRows.Add(new LockStreamRow(this, first.StreamOrder, stream.Select(s => s.Id).ToList(),
                                           stream.Any(s => s.Visible), first.Name, first.Color,
                                           Recording(first.SourceId)));
        }

        // A Receiver SNR stream by its recording's channel, as its receivers are named (PlotViewModel.RenameReceiver).
        foreach (IGrouping<StreamId, PlotSeries> stream in StreamsOf(s => s.Metric == MetricType.Snr, s => s.StreamId))
        {
            // A phased array antenna's series (US10.0) are grouped the same way, a group to a channel of the antenna,
            // but read as the antenna's: its log's stream name with H, V and C, and the unit's name for the group, not
            // CH, RCVR, L, R and C. Each group's label and name are the plot's (GroupOwnName, GroupName), so the label
            // beside a box is the name that clears it.
            PlotSeries first = stream.First();
            bool phasedArray = first.IsPhasedArray;
            List<ReceiverGroup> receivers = stream.GroupBy(s => s.ReceiverIndex).OrderBy(g => g.Key)
                .Select(r => new ReceiverGroup(r.Key,
                                               r.OrderBy(s => s.ChannelIndex).Select(s => new ChannelItem(this, s))
                                                .ToList(),
                                               phasedArray,
                                               PlotViewModel.GroupOwnName(r.First()),
                                               PlotViewModel.GroupName(r.First())))
                .ToList();
            // The receivers in two columns, the first taking the odd one.
            int split = (receivers.Count + 1) / 2;
            // A recording's stream by its TMATS title, or the name a template gave it; an antenna's by its unit.
            string label = !phasedArray && PlotViewModel.IsSnrStreamRenamed(first)
                ? PlotViewModel.SnrStreamName(first)
                : labels.GetValueOrDefault(stream.Key, "");
            string streamLabel = Recording(stream.Key.Source) + (phasedArray
                ? label is { Length: > 0 } unit ? unit : "Phased array antenna"
                : $"{PlotViewModel.PcmChannelLabel(stream.Key.Stream)} — {label}");
            SnrStreams.Add(new SnrStreamGroup(streamLabel, receivers.Take(split).ToList(),
                                              receivers.Skip(split).ToList(), stream.Key.Source, stream.Key.Stream));
        }
        _selectedSnrStream = SnrStreams.FirstOrDefault();
    }

    public ObservableCollection<LockStreamRow> LockRows { get; } = new();

    public ObservableCollection<SnrStreamGroup> SnrStreams { get; } = new();

    public bool HasSnrStreams => SnrStreams.Count > 0;

    /// <summary>The stream whose receivers the SNR tab shows.</summary>
    public SnrStreamGroup? SelectedSnrStream
    {
        get => _selectedSnrStream;
        set
        {
            if (SetProperty(ref _selectedSnrStream, value)) OnPropertyChanged(nameof(ExpandText));
        }
    }

    /// <summary>"Expand All" while any receiver of the stream shown is collapsed, else "Collapse All".</summary>
    public string ExpandText =>
        SelectedSnrStream?.Receivers.Any(r => !r.IsExpanded) != false ? "Expand All" : "Collapse All";

    public IRelayCommand SelectAllLockCommand { get; }

    public IRelayCommand SelectNoneLockCommand { get; }

    /// <summary>Every channel of the stream shown; the other streams are left as they are.</summary>
    public IRelayCommand SelectAllSnrCommand { get; }

    public IRelayCommand SelectNoneSnrCommand { get; }

    /// <summary>Expands every receiver of the stream shown if any is collapsed, else collapses them all.</summary>
    public IRelayCommand ToggleExpandCommand { get; }

    private void SetAllLock(bool value)
    {
        foreach (LockStreamRow row in LockRows) row.IsChecked = value;
    }

    private void SetAllSnr(bool value)
    {
        if (SelectedSnrStream is null) return;
        // Through SetAll, not IsChecked: a click on a partly checked receiver's box checks it, which is right for a
        // click and wrong for Select None, which made every partly checked receiver fully checked and needed a second
        // press.
        foreach (ReceiverGroup r in SelectedSnrStream.Receivers) r.SetAll(value);
    }

    private void ToggleExpand()
    {
        if (SelectedSnrStream is null) return;
        bool expand = SelectedSnrStream.Receivers.Any(r => !r.IsExpanded);
        // each says ExpandText changed
        foreach (ReceiverGroup r in SelectedSnrStream.Receivers) r.IsExpanded = expand;
    }

    /// <summary>Asks the dialog's own question (a color) through <paramref name="prompts"/>: the dialog's window
    /// sets this, so they sit over it rather than over the main window.</summary>
    public void AskThrough(IPlotPrompts prompts) => _prompts = prompts;

    internal void ExpansionChanged() => OnPropertyChanged(nameof(ExpandText));

    /// <summary>Asks for a color starting from <paramref name="initial"/>, and gives the one chosen to
    /// <paramref name="apply"/>; a canceled prompt gives nothing.</summary>
    internal async Task AskColorAsync(Color initial, System.Action<Color> apply)
    {
        if (await _prompts.PickColorAsync(initial) is Color picked) apply(picked);
    }

    /// <summary>
    /// OK, in one pass over the copy: the Frame Sync Lock streams' boxes and the SNR channels' boxes show or hide their
    /// series (a lock stream's only for the metric of the view in use: the other is on another scale); a lock stream's
    /// name (an empty one changes nothing) and color go to its series; an SNR stream, and each receiver or antenna
    /// stream, takes its new name; a receiver's new color goes to its channels, as shades of it; then one refresh.
    /// Series gone since the dialog opened are skipped.
    /// </summary>
    public void Apply()
    {
        foreach (LockStreamRow row in LockRows)
            foreach (int id in row.SeriesIds)
            {
                PlotSeries? s = _plot.SeriesById(id);
                if (s is null) continue;
                _plot.SetSeriesVisibleQuiet(
                    id, row.IsChecked && PlotViewModel.ShownInView(s.Metric, _plot.LockAxisView));
            }
        foreach (ChannelItem ch in AllChannels())
            _plot.SetSeriesVisibleQuiet(ch.SeriesId, ch.IsChecked);

        // Every series of the row, which are its recording's stream's only (its lock and its missed frames). An
        // emptied box keeps the name the series had (RenameSeries).
        foreach (LockStreamRow row in LockRows)
            foreach (int id in row.SeriesIds)
            {
                _plot.RenameSeries(id, row.Name);
                _plot.RecolorSeries(id, row.Color);
            }
        // The groups one by one, a recording's receivers and an antenna's streams alike; the stream itself keeps its
        // name.
        foreach (SnrStreamGroup stream in SnrStreams)
            foreach (ReceiverGroup receiver in stream.Receivers.Where(r => r.IsRenamed))
                _plot.RenameReceiver(stream.SourceId, stream.StreamOrder, receiver.Index, receiver.Name);
        foreach (ReceiverGroup receiver in SnrStreams.SelectMany(s => s.Receivers))
        {
            if (receiver.PendingColor is null) continue;
            foreach (ChannelItem ch in receiver.Channels) _plot.RecolorSeries(ch.SeriesId, ch.Color);
        }
        _plot.CommitAppearance();
    }

    private IEnumerable<ChannelItem> AllChannels() =>
        SnrStreams.SelectMany(s => s.Receivers).SelectMany(r => r.Channels);
}

/// <summary>A Frame Sync Lock stream's row: its box (both metrics), its color and its name.</summary>
public sealed class LockStreamRow : ObservableObject
{
    private readonly CustomizeViewModel _owner;
    private readonly string _recording;

    private bool _isChecked;
    private Color _color;
    private string _name;

    internal LockStreamRow(CustomizeViewModel owner, int order, IReadOnlyList<int> seriesIds, bool isChecked,
                           string name, Color color, string recording)
    {
        _owner = owner;
        Order = order;
        _recording = recording;
        SeriesIds = seriesIds;
        _isChecked = isChecked;
        _name = name;
        _color = color;
        PickColorCommand = new AsyncRelayCommand(() => _owner.AskColorAsync(Color, picked => Color = picked));
    }

    public int Order { get; }

    /// <summary>"CH n", after its recording's name ("flight 2: CH n") when the plot holds more than one.</summary>
    public string Label => _recording + PlotViewModel.PcmChannelLabel(Order);

    public IReadOnlyList<int> SeriesIds { get; }

    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }

    public Color Color { get => _color; set => SetProperty(ref _color, value); }

    public string Name { get => _name; set => SetProperty(ref _name, value); }

    public IAsyncRelayCommand PickColorCommand { get; }
}

/// <summary>One Receiver SNR stream in the SNR tab, of a recording, an SNR CSV or a phased array antenna's log
/// (US10.0): its label in the stream list and its receivers in two columns. The stream keeps its name; its receivers
/// are named.</summary>
public sealed class SnrStreamGroup
{
    internal SnrStreamGroup(string label, IReadOnlyList<ReceiverGroup> left, IReadOnlyList<ReceiverGroup> right,
                            int sourceId, int streamOrder)
    {
        Label = label;
        LeftReceivers = left;
        RightReceivers = right;
        SourceId = sourceId;
        StreamOrder = streamOrder;
    }

    public string Label { get; }

    public int SourceId { get; }

    /// <summary>The stream's PCM channel id: which of its recording's streams it is.</summary>
    public int StreamOrder { get; }

    public IReadOnlyList<ReceiverGroup> LeftReceivers { get; }

    public IReadOnlyList<ReceiverGroup> RightReceivers { get; }

    public IEnumerable<ReceiverGroup> Receivers => LeftReceivers.Concat(RightReceivers);

    public override string ToString() => Label;
}

/// <summary>A receiver's group: a box for all its channels (partly checked when only some are), collapsed at first, its
/// color, which its channels follow, and its name, in the box beside its color. A phased array antenna's stream
/// (US10.0) is the same group, with the same boxes, read in its log's words (its stream's name, and H, V and
/// C).</summary>
public sealed class ReceiverGroup : ObservableObject
{
    private readonly string _originalName;
    private string _name;

    /// <param name="label">The group's own name (<see cref="PlotViewModel.GroupOwnName"/>), shown beside its
    /// box.</param>
    /// <param name="name">The name in its box (<see cref="PlotViewModel.GroupName"/>): the one it was given, else its
    /// label.</param>
    internal ReceiverGroup(int index, IReadOnlyList<ChannelItem> channels, bool phasedArray, string label, string name)
    {
        Label = label;
        _originalName = _name = name;
        Index = index;
        Channels = channels;
        IsPhasedArray = phasedArray;
        foreach (ChannelItem ch in channels) ch.Group = this;
        PickColorCommand = new AsyncRelayCommand(() => Channels[0].Owner.AskColorAsync(Color, SetColor),
                                                 () => Channels.Count > 0);
    }

    public int Index { get; }

    /// <summary>Whether the group is a channel of a phased array antenna (US10.0), not a receiver.</summary>
    public bool IsPhasedArray { get; }

    /// <summary>The group's own name: "RCVR n" for a receiver, the name its log gives a phased array antenna's stream
    /// (US10.0).</summary>
    public string Label { get; }

    /// <summary>The name in the box beside the group's color, an antenna's stream (its H, V and C together) and a
    /// receiver (its L, R and C) alike: the one it has, or what has been typed; what OK gives the group when
    /// changed.</summary>
    public string Name { get => _name; set => SetProperty(ref _name, value); }

    /// <summary>Whether OK renames the group: its name, trimmed, is another and not empty.</summary>
    public bool IsRenamed => Name.Trim() is { Length: > 0 } given && given != _originalName;

    /// <summary>What the name box's tip says it renames.</summary>
    public string RenameTip => IsPhasedArray
        ? "Rename this stream (its H, V and C series)"
        : "Rename this receiver (its L, R and C series): the legend and the readout use the name";

    public IReadOnlyList<ChannelItem> Channels { get; }

    /// <summary>The receiver's color: its combined channel's (C), the full color its other channels are lighter shades
    /// of; without a combined channel, its first channel's. The group's text and its swatch are in it.</summary>
    public Color Color =>
        Channels.FirstOrDefault(c => c.ChannelIndex == PlotColors.CombinedChannelIndex) is { } combined ? combined.Color
        : Channels.Count > 0 ? Channels[0].Color : Colors.Gray;

    /// <summary>The color chosen for the receiver, given on OK; null until one is.</summary>
    public Color? PendingColor { get; private set; }

    /// <summary>Asks for the receiver's color, starting from the one it has.</summary>
    public IAsyncRelayCommand PickColorCommand { get; }

    /// <summary>Makes <paramref name="color"/> the receiver's: its combined channel takes it, and each other channel
    /// the lighter shade its place gives (<see cref="PlotColors.ChannelColor"/>), as a receiver's colors are made when
    /// it is first drawn. Given to the series on OK.</summary>
    public void SetColor(Color color)
    {
        PendingColor = color;
        foreach (ChannelItem ch in Channels) ch.SetColor(PlotColors.ChannelColor(color, ch.ChannelIndex));
        OnPropertyChanged(nameof(Color));
    }

    /// <summary>True when every channel is checked, false when none is, null when some are. Setting it checks or clears
    /// them all; a click on a partly checked box checks them all, as v2.x's did (AroundTheChartTests).</summary>
    public bool? IsChecked
    {
        get
        {
            int n = Channels.Count(c => c.IsChecked);
            return n == 0 ? false : n == Channels.Count ? true : null;
        }
        set
        {
            bool check = value ?? true;
            if (value == false && IsChecked is null) check = true;
            foreach (ChannelItem ch in Channels) ch.SetChecked(check);
            OnPropertyChanged();
        }
    }

    /// <summary>Checks or clears every channel, whatever they were: what Select All and Select None do, which a click
    /// on the group's box (<see cref="IsChecked"/>) does not when the group is partly checked.</summary>
    public void SetAll(bool value)
    {
        foreach (ChannelItem ch in Channels) ch.SetChecked(value);
        OnPropertyChanged(nameof(IsChecked));
    }

    public bool IsExpanded
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && Channels.Count > 0) Channels[0].Owner.ExpansionChanged();
        }
    }

    internal void ChildChanged() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>One SNR channel: its box, in its color, which follows its receiver's
/// (<see cref="ReceiverGroup.SetColor"/>).</summary>
public sealed class ChannelItem : ObservableObject
{
    private bool _isChecked;
    private Color _color;

    internal ChannelItem(CustomizeViewModel owner, PlotSeries s)
    {
        Owner = owner;
        SeriesId = s.Id;
        ChannelIndex = s.ChannelIndex;
        Label = PlotViewModel.ChannelLabel(s.ChannelIndex, s.IsPhasedArray);
        _isChecked = s.Visible;
        _color = s.Color;
    }

    internal CustomizeViewModel Owner { get; }

    internal ReceiverGroup? Group { get; set; }

    public int SeriesId { get; }

    /// <summary>The channel's place in its receiver: 0 (L or H), 1 (R or V), 2 (C, the combined one).</summary>
    public int ChannelIndex { get; }

    public string Label { get; }

    /// <summary>What a screen reader says for the channel's box: its label and its receiver's ("L of RCVR 3"), since
    /// every receiver has an "L".</summary>
    public string AccessibleName => Group is { } g ? $"{Label} of {g.Label}" : Label;

    /// <summary>The channel's color: its series', or its shade of the color chosen for its receiver.</summary>
    public Color Color => _color;

    internal void SetColor(Color color)
    {
        _color = color;
        OnPropertyChanged(nameof(Color));
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetChecked(value)) Group?.ChildChanged();
        }
    }

    internal bool SetChecked(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
}
