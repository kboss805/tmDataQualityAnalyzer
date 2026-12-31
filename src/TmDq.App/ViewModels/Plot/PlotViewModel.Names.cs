using System;
using System.Globalization;

namespace TmDq.App.ViewModels.Plot;

// What a series, a receiver, an antenna's stream and a channel are called.
public sealed partial class PlotViewModel
{
    /// <summary>A series as the legend names it. An SNR series' name carries the whole TMATS stream title (the CSV
    /// columns need it), which crowds the legend, so its row is
    /// "CH&lt;channel&gt; &lt;L|R|C&gt;_RCVR&lt;n&gt;", made from the series' own numbers; once a template has given
    /// its stream another name (<see cref="IsSnrStreamRenamed"/>), that name in place of "CH&lt;channel&gt;". A
    /// receiver given a name (<see cref="RenameReceiver"/>) is read by the name and its channel alone, "Pod A L", as
    /// an antenna's stream given one reads "Pod A H" (its unit's name first in a log of several units).</summary>
    public static string LegendLabel(PlotSeries s)
    {
        if (s.IsPhasedArray && s.ReceiverName is { } given && SplitAntennaName(s) is { } parts)
            return parts.Lead + given + parts.Polarization;
        if (!s.IsReceiverSnr) return s.Name;   // an antenna's series are named for their stream and polarization
        if (s.ReceiverName is { } named) return named + " " + ChannelLabel(s.ChannelIndex);
        string lead = IsSnrStreamRenamed(s) ? SnrStreamName(s) : PcmChannelTag(s.StreamOrder);
        return string.Create(CultureInfo.InvariantCulture,
                             $"{lead} {ChannelLabel(s.ChannelIndex)}_{ReceiverTag(s.ReceiverIndex)}");
    }

    /// <summary>A receiver by its own name as Customize View shows it before the receiver is given one: "RCVR
    /// 1".</summary>
    public static string ReceiverLabel(int receiverIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"RCVR {receiverIndex}");

    /// <summary>The same as a legend row and the CSV columns spell it, with no space ("RCVR1", as in "CH26
    /// L_RCVR1").</summary>
    public static string ReceiverTag(int receiverIndex) =>
        ReceiverLabel(receiverIndex).Replace(" ", string.Empty, StringComparison.Ordinal);

    /// <summary>A series as the readout and the Readout menu name it: its own name, and a receiver given a name by its
    /// legend row ("Pod A L"), so the name given is the one read wherever the plot names the series.</summary>
    public static string ReadoutName(PlotSeries s) => s.ReceiverName is null ? s.Name : LegendLabel(s);

    /// <summary>
    /// The stream's name in an SNR series name, "&lt;channel id&gt; - &lt;stream name&gt; &lt;channel name&gt;": the
    /// TMATS title unless a template gave the stream another. Read as the core's CSV import reads a column
    /// (<c>SeriesColumnSchema::parseColumnHeader</c>): the channel name is what follows the last space. A file whose
    /// columns have no channel id (an older export's <c>Ch 13 L_RCVR1</c>) is read the same way, with no lead.
    /// <see cref="PlotSeries.StreamLabel"/> when the name holds no stream.
    /// </summary>
    public static string SnrStreamName(PlotSeries s) =>
        SnrStreamOf(s.Name) is { Length: > 0 } stream ? stream : s.StreamLabel;

    /// <summary>Whether <paramref name="s"/>'s stream carries another name than the one it was made with: a template
    /// that holds one put it there (it puts each series' name back). Nothing in the application renames a Receiver SNR
    /// stream; its receivers are named, one by one (<see cref="RenameReceiver"/>).</summary>
    public static bool IsSnrStreamRenamed(PlotSeries s) =>
        SnrStreamOf(s.Name) != SnrStreamOf(s.OriginalName);

    // The stream's name in "<digits> - <stream> <channel>", read as the core's import splits a column: what lies
    // between the lead "<digits> - " and the last space (all of the rest when it has no space). Without the lead (an
    // older export's "Ch 13 L_RCVR1"), what precedes the last space; a name with no space at all is only a channel,
    // and holds no stream.
    private static string SnrStreamOf(string name)
    {
        const string Separator = " - ";
        int digits = 0;
        while (digits < name.Length && char.IsAsciiDigit(name[digits])) digits++;
        if (digits == 0 || !name.AsSpan(digits).StartsWith(Separator, StringComparison.Ordinal))
        {
            int last = name.LastIndexOf(' ');
            return last > 0 ? name[..last] : string.Empty;
        }
        string rest = name[(digits + Separator.Length)..];
        int space = rest.LastIndexOf(' ');
        return space > 0 ? rest[..space] : rest;
    }

    /// <summary>A channel's letter as Customize View shows it: a receiver's L, R or C, or, for
    /// <paramref name="phasedArray"/>, a phased array antenna's polarization H, V or C (US10.0), the file's own
    /// language; else its number from 1.</summary>
    public static string ChannelLabel(int channelIndex, bool phasedArray = false)
    {
        string[] letters = phasedArray ? PolarizationPrefixes : ChannelPrefixes;
        return channelIndex >= 0 && channelIndex < letters.Length
            ? letters[channelIndex]
            : (channelIndex + 1).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A stream by its PCM channel as Customize View lists it: "CH 26".</summary>
    public static string PcmChannelLabel(int streamOrder) =>
        string.Create(CultureInfo.InvariantCulture, $"CH {streamOrder}");

    /// <summary>The same as a legend row spells it, with no space ("CH26", as in "CH26 L_RCVR1").</summary>
    public static string PcmChannelTag(int streamOrder) =>
        PcmChannelLabel(streamOrder).Replace(" ", string.Empty, StringComparison.Ordinal);

    /// <summary>The name in a Receiver SNR group's box in Customize View: the name it was given
    /// (<see cref="RenameReceiver"/>), else its own (<see cref="GroupOwnName"/>).</summary>
    public static string GroupName(PlotSeries s) => s.ReceiverName ?? GroupOwnName(s);

    /// <summary>
    /// A Receiver SNR group's own name, the one place it is worked out: what Customize View shows beside the group's
    /// box, what its name box holds until the group is given another, and what a name typed there clears it back to
    /// (<see cref="RenameReceiver"/>). A receiver's is "RCVR n" (<see cref="ReceiverLabel"/>). A phased array antenna
    /// stream's (US10.0) is the name its log's header gives it, "Pod 3" of "Pod 3 H" (of "SCU1 Pod 3 H" in a log of
    /// several units), which is "Stream n" only where the header leaves the column unnamed; the series' whole name
    /// when it has not that shape.
    /// </summary>
    public static string GroupOwnName(PlotSeries s) =>
        !s.IsPhasedArray ? ReceiverLabel(s.ReceiverIndex)
        : SplitAntennaName(s) is { } parts ? parts.Stream
        : s.Name;

    // An antenna series' name as the core's log reader makes it: the unit's name and a space when the log holds
    // several units (PlotSeries.AntennaLead, which the import sets), the stream's name, then a space and the
    // polarization letter.
    private static (string Lead, string Stream, string Polarization)? SplitAntennaName(PlotSeries s)
    {
        if (!s.IsPhasedArray) return null;
        string lead = s.AntennaLead;
        string polarization = " " + ChannelLabel(s.ChannelIndex, phasedArray: true);
        string name = s.Name;
        if (name.Length <= lead.Length + polarization.Length || !name.StartsWith(lead, StringComparison.Ordinal) ||
            !name.EndsWith(polarization, StringComparison.Ordinal)) return null;
        return (lead, name[lead.Length..^polarization.Length], polarization);
    }
}
