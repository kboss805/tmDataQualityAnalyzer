using System;
using Avalonia.Media;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

/// <summary>One plotted series: its identity, its samples on the shared elapsed axis, and how it is shown.</summary>
public sealed class PlotSeries
{
    private string _name = string.Empty;
    private string? _originalName;

    public required int Id { get; init; }

    /// <summary>The series' name: a run's, a CSV column's, or the one the user (Customize View) or a template gave it.</summary>
    public required string Name
    {
        get => _name;
        set
        {
            _originalName ??= value;
            _name = value;
        }
    }

    /// <summary>The name the series was made with, before any rename: what tells a renamed SNR stream from one left alone.</summary>
    public string OriginalName => _originalName ?? _name;

    public required string StreamLabel { get; init; }
    public required MetricType Metric { get; init; }
    public int ReceiverIndex { get; init; }
    public int ChannelIndex { get; init; }
    public int StreamOrder { get; init; }
    public int StreamSequence { get; init; }
    public int SourceId { get; init; }

    /// <summary>The name a recording's receiver was given in Customize View, in place of "RCVR&lt;n&gt;" in the legend; null until it is
    /// given one. Kept apart from <see cref="Name"/>: the CSV column's name is what the file reads back by (its <c>_RCVR&lt;n&gt;</c>),
    /// so a receiver's name is the plot's and the dialog's only, as an antenna's stream names are.</summary>
    public string? ReceiverName { get; set; }

    /// <summary>Whether the series is a phased array antenna's (US10.0): its channels are the antenna's, its three polarizations are
    /// H, V and C, and it is never exported (the third party's system writes that log).</summary>
    public bool IsPhasedArray { get; init; }

    private double[] _x = Array.Empty<double>();

    /// <summary>Seconds from the shared base; one array per stream, shared by its series, moved in place when a run or an
    /// import moves the base earlier, and replaced (<see cref="MoveTimes"/>) when Remove File moves it later.</summary>
    public required double[] X { get => _x; init => _x = value; }

    /// <summary>Gives the series <paramref name="x"/> as its times, the same samples on a moved base, and says they moved.</summary>
    internal void MoveTimes(double[] x)
    {
        _x = x;
        Version++;
    }

    public required double[] Y { get; init; }
    public double YMin { get; init; }
    public double YMax { get; init; }
    public Color Color { get; set; }

    /// <summary>Whether the line is drawn dotted: every Receiver SNR series is, so it never reads as a Frame Sync Lock curve of
    /// the same hue (see <see cref="PlotColors.Assign(System.Collections.Generic.IEnumerable{PlotSeries}, System.Collections.Generic.Dictionary{int, int})"/>).</summary>
    public bool Dotted { get; set; }

    /// <summary>Whether the line is drawn a little thicker, the strongest of a stream's polarizations: the combined one.</summary>
    public bool Strong { get; set; }

    public bool Visible { get; set; } = true;

    /// <summary>Whether the times are ordered, so the chart can walk only those in view (computed once).</summary>
    public bool SortedX { get; init; }

    /// <summary>Bumped when the samples move, so a drawing made from them is not reused.</summary>
    public int Version { get; internal set; }

    public bool IsLeftAxis => Metric is MetricType.FrameSyncLock or MetricType.AccumulatedMissedFrames;
}
