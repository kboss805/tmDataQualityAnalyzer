using System;
using System.Collections.Generic;

namespace TmDq.Core;

/// <summary>A channel for <see cref="StripRun"/>: its id, its DQE sync word (four hex digits; empty is the
/// standard's, FAC4) and its payload size in bits (1024 to 16,384 in steps of 32; 0 is 4096). A channel of DQE packets
/// is cut where its packets put the headers; its payload size scales its TMATS bit rate.</summary>
public sealed record StripChannel(int ChannelId, string SyncWord, int PayloadBits);

/// <summary>A recording to strip into <paramref name="Output"/> (written new; never the input).</summary>
public sealed record StripRequest(string Input, string Output, IReadOnlyList<StripChannel> Channels);

/// <summary>What a finished strip did to one channel.</summary>
/// <param name="ChannelId">The channel.</param>
/// <param name="Format2">Recorded as DQE packets (PCM Format 2), written as PCM Format 1.</param>
/// <param name="Locked">Format 1: a header was found.</param>
/// <param name="Swapped">Format 1: the headers were found with each pair of bytes swapped.</param>
/// <param name="Inverted">Format 1: the headers were found inverted.</param>
/// <param name="HeadersCut">The headers cut.</param>
/// <param name="BySpacing">Of those, cut where the spacing (or the packet) put them, no sync word there.</param>
/// <param name="Moves">Format 1: times the spacing moved to a header found off it.</param>
/// <param name="UnlockedBits">Format 1: bits copied as they were, no header found near them.</param>
/// <param name="PadBits">Format 1: zero bits that end the channel's last packet on a word.</param>
/// <param name="OldRate">The TMATS bit rate before; 0 when the TMATS gives none.</param>
/// <param name="NewRate">The TMATS bit rate after.</param>
/// <param name="Line">The log line the strip wrote for the channel.</param>
public sealed record StripChannelReport(
    int ChannelId, bool Format2, bool Locked, bool Swapped, bool Inverted, long HeadersCut, long BySpacing, long Moves,
    long UnlockedBits, long PadBits, uint OldRate, uint NewRate, string Line);

/// <summary>What a finished strip says: whether the output was written, whether it was canceled (the partial output
/// deleted), why it failed, and a report a channel in the request's order (empty unless it succeeded).</summary>
public sealed record StripResult(
    bool Succeeded, bool Canceled, string Error, IReadOnlyList<StripChannelReport> Channels);

/// <summary>
/// Strip DQM/DQE Header in flight (version 4.0): a recording written again without the 48-bit DQE headers, every
/// packet keeping its time tag. Created by <see cref="Start"/>; reports to the <see cref="IRunObserver"/> it was given
/// (a log line a channel and one naming the output, progress, an error, and <see cref="IRunObserver.OnFinished"/>
/// last; <see cref="IRunObserver.OnStreamCompleted"/> is never called). Disposing cancels one still going, waits for
/// its thread and releases it.
/// </summary>
public sealed unsafe class StripRun : IDisposable
{
    private readonly StripRunHandle _handle;
    private readonly ObserverBridge _bridge;

    private StripRun(ObserverBridge bridge, StripRunHandle handle)
    {
        _bridge = bridge;
        _handle = handle;
    }

    /// <summary>Checks the request and starts the strip; returns at once. A failure while it runs (a recording that
    /// will not read, a disk that fills) is not an exception: the observer is told <see cref="IRunObserver.OnError"/>
    /// then <see cref="IRunObserver.OnFinished"/>(false).</summary>
    /// <exception cref="TmdqException"><see cref="Status.BadArgument"/> for no input or output, no channels, a sync
    /// word that is not four hex digits or a payload size the standard does not allow.</exception>
    public static StripRun Start(StripRequest request, IRunObserver? observer = null)
    {
        Library.RequireLoaded();
        ArgumentNullException.ThrowIfNull(request);

        var bridge = new ObserverBridge(observer);
        try
        {
            using var arena = new Arena();
            int count = request.Channels.Count;
            StripChannelNative** channels = arena.AllocPointers<StripChannelNative>(Math.Max(count, 1));
            for (int i = 0; i < count; i++)
            {
                StripChannel c = request.Channels[i];
                channels[i] = arena.Box(new StripChannelNative
                {
                    StructSize = (uint)sizeof(StripChannelNative),
                    ChannelId = c.ChannelId,
                    SyncWordUtf8 = arena.Utf8(c.SyncWord),
                    PayloadBits = c.PayloadBits,
                });
            }
            var native = new StripRequestNative
            {
                StructSize = (uint)sizeof(StripRequestNative),
                ChannelCount = count,
                InputUtf8 = arena.Utf8(request.Input),
                OutputUtf8 = arena.Utf8(request.Output),
                Channels = channels,
            };

            CallbacksNative callbacks;
            CallbacksNative* callbacksPointer = bridge.Fill(&callbacks, observer is not null);

            Library.Check(Native.tmdq_strip_start(&native, callbacksPointer, out StripRunHandle handle));
            handle.Bridge = bridge;   // freed with the strip, once no native thread can call back
            return new StripRun(bridge, handle);
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>The payload size the first DQE packet (PCM Format 2) of a channel gives, read from the start of the
    /// recording: what the strip dialog fills in for such a channel. 0 when none comes early in it.</summary>
    /// <exception cref="TmdqException">The recording will not open.</exception>
    public static int Format2PayloadBits(string path, int channelId)
    {
        Library.RequireLoaded();
        ArgumentNullException.ThrowIfNull(path);
        using var arena = new Arena();
        int bits = Native.tmdq_strip_format2_payload_bits(arena.Utf8(path), channelId);
        if (bits < 0)
        {
            throw new TmdqException(Status.Prepare, Library.LastError());
        }
        return bits;
    }

    /// <summary>True from a successful start until just before the observer is told the strip has finished.</summary>
    public bool IsRunning => _handle.IsRunning;

    /// <summary>The first exception an observer method threw, or null. It was caught, not allowed to unwind the native
    /// thread.</summary>
    public Exception? ObserverException => _bridge.ObserverException;

    /// <summary>Asks the strip to stop; it ends with <see cref="IRunObserver.OnFinished"/>(false) and deletes its
    /// partial output. Safe from any thread.</summary>
    public void Cancel() => _handle.Cancel();

    /// <summary>Blocks until the strip's thread has ended. From one of the observer's own methods it returns at once.
    /// </summary>
    public void Wait() => _handle.Wait();

    /// <summary>What the strip did: a managed copy, valid after the strip is disposed. Available once it has finished.
    /// </summary>
    /// <exception cref="TmdqException"><see cref="Status.State"/> while the strip is still running.</exception>
    /// <exception cref="ObjectDisposedException">The strip has been disposed.</exception>
    public StripResult GetResult()
    {
        StripRunHandle handle = _handle;
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        using HandleLease lease = handle.Lease();

        StripInfoNative info = new() { StructSize = (uint)sizeof(StripInfoNative) };
        Library.Check(Native.tmdq_strip_result(handle, &info));
        var channels = new StripChannelReport[info.Succeeded != 0 ? info.ChannelCount : 0];
        for (int i = 0; i < channels.Length; i++)
        {
            StripChannelReportNative r = new() { StructSize = (uint)sizeof(StripChannelReportNative) };
            Library.Check(Native.tmdq_strip_channel_result(handle, i, &r));
            channels[i] = new StripChannelReport(
                r.ChannelId, r.Format2 != 0, r.Locked != 0, r.Swapped != 0, r.Inverted != 0, r.HeadersCut,
                r.BySpacing, r.Moves, r.UnlockedBits, r.PadBits, r.OldRate, r.NewRate, Text.Read(r.LineUtf8));
        }
        return new StripResult(info.Succeeded != 0, info.Canceled != 0, Text.Read(info.ErrorUtf8), channels);
    }

    /// <summary>Cancels a strip still in flight, waits for it, and releases it. Safe to call twice.</summary>
    public void Dispose()
    {
        Cancel();
        _handle.Dispose();
    }
}
