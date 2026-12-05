using System;
using Avalonia.Media;
using TmDq.Core;

namespace TmDq.App.ViewModels.Plot;

/// <summary>One plotted series: its identity, its samples on the shared elapsed axis, and how it is shown.</summary>
public sealed class PlotSeries
{
    private string _name = string.Empty;
    private string? _originalName;

    /// <summary>
    /// A series as a run (<see cref="PlotViewModel.AddStream"/>) or an import (<see cref="PlotCsv.Series"/>) makes one: the one
    /// place a new field is given its value, so that a series from either is made alike. What the two differ in is what they pass:
    /// a run's series are never a phased array's and have a stream sequence, an import's have none and share a time array only
    /// when the file does (<paramref name="sortedX"/> is worked out once for the array the caller shares).
    /// </summary>
    internal static PlotSeries Create(int id, string name, string streamLabel, MetricType metric, int receiverIndex, int channelIndex,
                                      int streamOrder, int streamSequence, int sourceId, bool phasedArray, double[] x, double[] y,
                                      double yMin, double yMax, bool sortedX, bool visible, string antennaLead = "") => new()
    {
        AntennaLead = antennaLead,
        Id = id,
        Name = name,
        StreamLabel = streamLabel,
        Metric = metric,
        ReceiverIndex = receiverIndex,
        ChannelIndex = channelIndex,
        StreamOrder = streamOrder,
        StreamSequence = streamSequence,
        SourceId = sourceId,
        IsPhasedArray = phasedArray,
        X = x,
        Y = y,
        YMin = yMin,
        YMax = yMax,
        SortedX = sortedX,
        Visible = visible,
    };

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

    /// <summary>The stream a series belongs to on the plot: its recording and its PCM channel, so that two recordings' CH 1 are two
    /// streams.</summary>
    internal (int Source, int Stream) StreamId => (SourceId, StreamOrder);

    /// <summary>The receiver (or an antenna's channel) a series belongs to: its stream and its receiver index, the group Customize View
    /// names and colors as one.</summary>
    internal (int Source, int Stream, int Receiver) ReceiverId => (SourceId, StreamOrder, ReceiverIndex);

    /// <summary>Whether the series is a Receiver SNR receiver's, as a recording or an SNR CSV has them: SNR, and not a phased array
    /// antenna's (whose series are named for their stream and polarization).</summary>
    internal bool IsReceiverSnr => Metric == MetricType.Snr && !IsPhasedArray;

    /// <summary>The name the series' group was given in Customize View (<see cref="PlotViewModel.RenameReceiver"/>): a receiver's, in
    /// place of "RCVR&lt;n&gt;" in the legend, or a phased array antenna stream's, in place of its log's "Stream n"; null until it is
    /// given one. Kept apart from <see cref="Name"/> for both: a receiver's CSV column name is what the file reads back by (its
    /// <c>_RCVR&lt;n&gt;</c>), so the name given is the plot's and the dialog's only.</summary>
    public string? ReceiverName { get; set; }

    /// <summary>Whether the series is a phased array antenna's (US10.0): its channels are the antenna's, its three polarizations are
    /// H, V and C, and it is never exported (the third party's system writes that log).</summary>
    public bool IsPhasedArray { get; init; }

    /// <summary>What leads a phased array antenna series' name before its stream's: the unit's name and a space in a log of several
    /// units ("SCU1 " of "SCU1 Stream 3 H"), else nothing. The import knows the log's units and sets it; a legend row with a stream
    /// given a name keeps it.</summary>
    internal string AntennaLead { get; init; } = string.Empty;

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
