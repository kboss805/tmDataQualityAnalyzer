using System;

namespace TmDq.Core;

/// <summary>
/// A run in flight: N streams of one recording processed concurrently on the library's own threads. Created
/// by <see cref="Start"/>; reports to the <see cref="IRunObserver"/> it was given. Disposing cancels a run still
/// going, waits for its threads, and releases it - so an observer can be torn down straight after.
/// </summary>
public sealed unsafe class ProcessingRun : CallbackRun
{
    private ProcessingRun((ObserverBridge, RunHandle) started)
        : base(started)
    {
    }

    /// <summary>
    /// Builds a job for every stream (checking each exactly as the application does), opens the recording, and
    /// starts processing; returns at once.
    /// </summary>
    /// <exception cref="TmdqException">
    /// <see cref="Status.BadArgument"/> for a request that is incomplete; <see cref="Status.Job"/> when a stream's
    /// settings are rejected (the message names the stream and the setting); <see cref="Status.Prepare"/> when the
    /// recording cannot be used.
    /// </exception>
    public static ProcessingRun Start(RunRequest request, IRunObserver? observer = null)
    {
        Library.RequireLoaded();
        ArgumentNullException.ThrowIfNull(request);

        using var arena = new Arena();
        RunRequestNative native = ToNative(request, arena);
        return new ProcessingRun(StartNative<RunHandle>(
            observer, (CallbacksNative* callbacks, out RunHandle handle) =>
        {
            RunRequestNative copy = native;
            return Native.tmdq_run_start(&copy, callbacks, out handle);
        }));
    }

    private static RunRequestNative ToNative(RunRequest request, Arena arena)
    {
        int count = request.Streams.Count;
        StreamConfigNative** streams = arena.AllocPointers<StreamConfigNative>(count);
        for (int i = 0; i < count; i++)
        {
            streams[i] = arena.Box(StreamToNative(request.Streams[i], arena));
        }

        return new RunRequestNative
        {
            StructSize = (uint)sizeof(RunRequestNative),
            TimeChannelId = request.TimeChannelId,
            FileNameUtf8 = arena.Utf8(request.FileName),
            AppRootUtf8 = arena.Utf8(request.AppRoot),
            Streams = count == 0 ? null : streams,
            StreamCount = count,
            SourceId = request.SourceId,
            SwapBytes = request.SwapBytes ? 1 : 0,
        };
    }

    private static StreamConfigNative StreamToNative(StreamConfig s, Arena arena)
    {
        int profileCount = s.Calibration.Count;
        CalProfileNative* profiles = profileCount == 0 ? null : arena.Alloc<CalProfileNative>(profileCount);
        for (int i = 0; i < profileCount; i++)
        {
            CalibrationProfile profile = s.Calibration[i];
            CalPointNative* points = arena.Alloc<CalPointNative>(profile.Points.Count);
            for (int p = 0; p < profile.Points.Count; p++)
            {
                points[p] = new CalPointNative { RawAvg = profile.Points[p].RawAvg, TrueDb = profile.Points[p].TrueDb };
            }
            profiles[i] = new CalProfileNative
            {
                Points = profile.Points.Count == 0 ? null : points,
                WordIndex = profile.WordIndex,
                PointCount = profile.Points.Count,
                Valid = profile.Valid ? 1 : 0,
            };
        }

        return new StreamConfigNative
        {
            StructSize = (uint)sizeof(StreamConfigNative),
            PcmChannelId = s.PcmChannelId,
            LabelUtf8 = arena.Utf8(s.Label),
            SyncPatternUtf8 = arena.Utf8(s.SyncPattern),
            SyncMaskUtf8 = arena.Utf8(s.SyncMask),
            ReceiverParamsTomlUtf8 = arena.Utf8(s.ReceiverParamsToml),
            Calibration = profiles,
            DataRateMbps = s.DataRateMbps,
            ScaleDdBPerV = s.ScaleDdBPerV,
            Mode = (int)s.Mode,
            BitsInMinorFrame = s.BitsInMinorFrame,
            Randomized = s.Randomized ? 1 : 0,
            Inverted = s.Inverted ? 1 : 0,
            SamplePeriodIndex = (int)s.SamplePeriod,
            PolarityIndex = s.PolarityIndex,
            SlopeIndex = s.SlopeIndex,
            NumReceivers = s.NumReceivers,
            ReceiverChannels = s.ReceiverChannels,
            CalibrationCount = profileCount,
            DqePayloadBits = s.DqePayloadBits,
            DqeSyncWordUtf8 = arena.Utf8(s.DqeSyncWord),
            PrnPattern = (int)s.PrnPattern,
        };
    }
}
