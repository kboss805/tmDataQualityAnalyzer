using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

// Appearance, from Customize View: names, colors and what is shown.
public sealed partial class PlotViewModel
{
    // ---- appearance, from Customize View ------------------------------------------------------------------------

    /// <summary>Renames a series to <paramref name="name"/>, trimmed; a Frame Sync Lock stream's lock and
    /// missed-frames series are renamed together, so the name survives a switch of the view. Nothing for an id that is
    /// gone, or for an empty name: a series with no name has no CSV header (Customize View's emptied box, and a
    /// template look that holds none, keep the name it had).</summary>
    public void RenameSeries(int id, string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is null) return;
        s.Name = trimmed;
        if (s.IsStreamMetric)
            foreach (PlotSeries sibling in _series)
                if (IsSibling(s, sibling)) sibling.Name = trimmed;
    }

    /// <summary>
    /// Names one group of a Receiver SNR stream as Customize View shows it, from the name box every such group has: a
    /// receiver (of a recording or of any SNR CSV) or a phased array antenna's stream (US10.0). Each SNR series of
    /// <paramref name="sourceId"/>'s stream <paramref name="streamOrder"/>, group <paramref name="receiverIndex"/>,
    /// takes <paramref name="name"/> (trimmed) as <see cref="PlotSeries.ReceiverName"/>, both kinds alike: the series
    /// keep their own names (a receiver's are what the CSV columns read back by), and the name given is what the
    /// legend, the readout and the Readout menu read (<see cref="LegendLabel"/>: "Pod A L", an antenna's "Pod A H"),
    /// so it is the plot's and the dialog's only. The group's own name (<see cref="GroupOwnName"/>) takes it away: a
    /// receiver's "RCVR n" (or "RCVR1"), an antenna stream's name in its log (as does any name for an antenna series
    /// whose name has not the log's shape, which has no stream to name). Nothing for an empty name.
    /// </summary>
    public void RenameReceiver(int sourceId, int streamOrder, int receiverIndex, string name)
    {
        string given = name.Trim();
        if (given.Length == 0) return;
        foreach (PlotSeries s in _series)
        {
            if (s.Metric != MetricType.Snr || s.ReceiverId != (sourceId, streamOrder, receiverIndex)) continue;
            bool own = given == GroupOwnName(s) ||
                       (s.IsPhasedArray ? SplitAntennaName(s) is null : given == ReceiverTag(receiverIndex));
            s.ReceiverName = own ? null : given;
        }
    }

    /// <summary>Recolors a series, and a Frame Sync Lock stream's other metric with it.</summary>
    public void RecolorSeries(int id, Color color)
    {
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is null) return;
        s.Color = color;
        if (s.IsStreamMetric)
            foreach (PlotSeries sibling in _series)
                if (IsSibling(s, sibling)) sibling.Color = color;
    }

    /// <summary>Whether Auto Color has anything to color: a series drawn now.</summary>
    public bool CanAutoColor => _series.Any(EffectiveVisible);

    /// <summary>
    /// Auto Color: gives each unit of color that has a series drawn now (<see cref="EffectiveVisible"/>) the
    /// next hue of <see cref="PlotColors.AutoColorHues"/>, in plot order, so the units shown are as different as the
    /// palette allows. A unit is what Customize View colors as one: a recording's Frame Sync Lock stream (its lock and
    /// missed-frames series, the one not shown too) or a Receiver SNR receiver or antenna channel (its combined
    /// channel the hue, its others the lighter shades of it, <see cref="PlotColors.Shade"/>). Solid and dotted stay as
    /// they are, and a unit with nothing drawn keeps its colors. One refresh; nothing when nothing is drawn.
    /// </summary>
    public void AutoColorVisible()
    {
        var units = new Dictionary<(bool Lock, PlotStream Stream, int Receiver), List<PlotSeries>>();
        var order = new List<List<PlotSeries>>();
        foreach (PlotSeries s in _series)
        {
            // A Frame Sync Lock stream by its stream; a receiver by its recording's channel and its index.
            var key = s.IsStreamMetric
                ? (true, s.Stream, 0)
                : (false, new PlotStream(s.StreamId, string.Empty), s.ReceiverIndex);
            if (!units.TryGetValue(key, out List<PlotSeries>? unit))
            {
                unit = new List<PlotSeries>();
                units[key] = unit;
                order.Add(unit);
            }
            unit.Add(s);
        }
        int next = 0;
        foreach (List<PlotSeries> unit in order)
        {
            if (!unit.Any(EffectiveVisible)) continue;
            Color hue = PlotColors.AutoHue(next++);
            foreach (PlotSeries s in unit)
                s.Color = s.IsStreamMetric ? hue : PlotColors.ChannelColor(hue, s.ChannelIndex);
        }
        if (next > 0) CommitAppearance();
    }

    /// <summary>
    /// Reset Colors: every series, shown or not, takes the color a plot of these series is first given
    /// (<see cref="PlotColors.Assign"/>, in plot order), whatever the
    /// user, Customize View, a template or Auto Color gave it; a stream added after takes the next color from there.
    /// One refresh.
    /// </summary>
    public void ResetColors()
    {
        if (_series.Count == 0) return;
        RecolorAll();
    }

    // Every series given the color a plot of them is first given, the Frame Sync Lock colors begun again, and one
    // refresh.
    private void RecolorAll()
    {
        _lockColors.Clear();
        PlotColors.Assign(_series, _lockColors);
        CommitAppearance();
    }

    /// <summary>Shows or hides a series without telling the chart: Customize View sets many at once, then calls
    /// <see cref="CommitAppearance"/>.</summary>
    public void SetSeriesVisibleQuiet(int id, bool visible)
    {
        PlotSeries? s = _series.Find(x => x.Id == id);
        if (s is not null) s.Visible = visible;
    }

    /// <summary>One refresh after a batch of quiet edits, and the end of every change to the series (a run, an import,
    /// a plot set): the SNR range again, then the chart and the legend.</summary>
    public void CommitAppearance()
    {
        ComputeSnrRange();
        SeriesChanged?.Invoke(this, EventArgs.Empty);
        RangesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsSibling(PlotSeries of, PlotSeries candidate) =>
        candidate.IsStreamMetric && candidate.Stream == of.Stream;
}
