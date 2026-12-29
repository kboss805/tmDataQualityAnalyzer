using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace TmDq.Core;

/// <summary>A call into tmdq_core.dll failed. Carries the library's own status and its message.</summary>
public sealed class TmdqException(Status status, string message) : Exception(message)
{
    /// <summary>What the library returned.</summary>
    public Status Status { get; } = status;
}

/// <summary>
/// Loads tmdq_core.dll and checks that it is the version this binding was written for. Nothing else in
/// TmDq.Core works until <see cref="Load"/> has succeeded.
/// </summary>
public static unsafe class Library
{
    /// <summary>The ABI version this binding speaks (TMDQ_ABI_VERSION).</summary>
    public const int ExpectedVersion = 2;

    /// <summary>The lowest revision of that version this binding needs (TMDQ_ABI_REVISION).</summary>
    // 1: the receiver-parameters file (plan step 4.1a); 2: the chart's geometry (4.3a); 3: a series' index; 4: a phased
    // array log (US10.0) and tmdq_chart_round_ticks; 5: the DQM/DQE mode (version 4.0); 7: a DQM/DQE stream's
    // series (MetricType.Bep and AccumulatedBitErrors); 8: Strip DQM/DQE Header (StripRun); 9: DQE frames read only as
    // PCM Format 1 throughput (ChannelInfo and StripChannelReport lose what revisions 6 and 8 gave them);
    // 11: the Bit Error Rate mode (10) and its series (MetricType.BitErrorRate and CountedBitErrors); 12: a pattern
    // file says whether it carries Inverted (without it the app would never apply the key)
    public const int MinimumRevision = 12;

    private static readonly object s_lock = new();
    private static string? s_path;
    private static string? s_candidate;
    private static bool s_resolverInstalled;

    /// <summary>The full path of the DLL that is loaded, or null if none is.</summary>
    public static string? LoadedPath
    {
        get
        {
            lock (s_lock)
            {
                return s_path;
            }
        }
    }

    /// <summary>The DLL's ABI version. Loads nothing: <see cref="Load"/> must have succeeded.</summary>
    public static int AbiVersion
    {
        get
        {
            RequireLoaded();
            return Native.tmdq_abi_version();
        }
    }

    /// <summary>The DLL's ABI revision within its version.</summary>
    public static int AbiRevision
    {
        get
        {
            RequireLoaded();
            return Native.tmdq_abi_revision();
        }
    }

    /// <summary>
    /// Loads the DLL at <paramref name="dllPath"/> and verifies it: the ABI version and revision, and that
    /// every struct this binding mirrors has the size the DLL reports. A second call with the same path does
    /// nothing; with another path it throws, because P/Invoke binds to one module for the life of the process.
    /// A call that fails because the file is not a loadable library loads nothing, and leaves no path recorded, so
    /// another path may be tried. A library that loads but has no <c>tmdq_abi_version</c> is refused the same way and
    /// leaves no path recorded either, but it stays mapped into the process (nothing unloads it). One that fails
    /// because the DLL loads but does not match this binding cannot be undone (the runtime keeps the module it bound),
    /// and the process should report it and exit.
    /// </summary>
    /// <exception cref="FileNotFoundException">There is no file at the path.</exception>
    /// <exception cref="InvalidOperationException">A different DLL is already loaded, or the DLL does not match this
    /// binding.</exception>
    public static void Load(string dllPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(dllPath);
        string full = Path.GetFullPath(dllPath);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("tmdq_core.dll was not found", full);
        }

        lock (s_lock)
        {
            if (s_path is not null)
            {
                if (!string.Equals(s_path, full, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"tmdq_core.dll is already loaded from '{s_path}'; it cannot also be loaded from '{full}'");
                }
                return;
            }

            // DllImport(Native.Dll) resolves by bare name through the OS search order, which need not include the
            // folder the DLL is in. Resolving it to the full path is both the fix and the point: one module, known.
            // The runtime allows one resolver per assembly, so it is installed once and reads the candidate path.
            s_candidate = full;
            if (!s_resolverInstalled)
            {
                NativeLibrary.SetDllImportResolver(typeof(Library).Assembly,
                    (name, _, _) =>
                        name == Native.Dll && s_candidate is not null ? NativeLibrary.Load(s_candidate) : IntPtr.Zero);
                s_resolverInstalled = true;
            }

            Verify(full);
            s_path = full;
        }
    }

    private static void Verify(string full)
    {
        int version;
        int revision;
        try
        {
            version = Native.tmdq_abi_version();
            revision = Native.tmdq_abi_revision();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException($"'{full}' is not a usable tmdq_core.dll: {e.Message}", e);
        }

        CheckVersion(full, version, revision);
        CheckLayouts(Mirrored, Native.tmdq_sizeof);
    }

    /// <summary>Throws unless a DLL that reports this version and revision is one this binding can speak to.</summary>
    internal static void CheckVersion(string full, int version, int revision)
    {
        if (version != ExpectedVersion || revision < MinimumRevision)
        {
            throw new InvalidOperationException(
                $"'{full}' speaks ABI version {version}.{revision}; this binding needs version {ExpectedVersion}, " +
                $"revision {MinimumRevision} or later");
        }
    }

    /// <summary>Throws unless every mirrored struct is exactly as large as the native side says its twin is.</summary>
    internal static void CheckLayouts(IEnumerable<(StructId Id, Type Type, int Size)> mirrored,
                                      Func<int, int> nativeSize)
    {
        foreach ((StructId id, Type _, int managed) in mirrored)
        {
            int native = nativeSize((int)id);
            if (managed != native)
            {
                throw new InvalidOperationException(
                    $"struct layout mismatch for {id}: managed {managed} bytes, native {native} bytes");
            }
        }
    }

    /// <summary>A mirrored struct: its id, its type and the size it marshals to. The size is measured by the generic
    /// <c>Marshal.SizeOf&lt;T&gt;()</c>, which the release's Native AOT compiles ahead of time; the
    /// <c>SizeOf(Type)</c> overload needs marshalling data generated at run time, which a Native AOT build has not,
    /// and the release failed at its first use of the core with it.</summary>
    private static (StructId Id, Type Type, int Size) Mirror<T>(StructId id) where T : struct =>
        (id, typeof(T), Marshal.SizeOf<T>());

    /// <summary>The structs this binding mirrors, with the id the DLL knows each by and the size each marshals
    /// to.</summary>
    internal static readonly (StructId Id, Type Type, int Size)[] Mirrored =
    {
        Mirror<ChannelInfoNative>(StructId.ChannelInfo),
        Mirror<CalPointNative>(StructId.CalPoint),
        Mirror<CalProfileNative>(StructId.CalProfile),
        Mirror<StreamConfigNative>(StructId.StreamConfig),
        Mirror<RunRequestNative>(StructId.RunRequest),
        Mirror<CallbacksNative>(StructId.Callbacks),
        Mirror<StreamInfoNative>(StructId.StreamInfo),
        Mirror<ChannelSeriesNative>(StructId.ChannelSeries),
        Mirror<CalibrationRequestNative>(StructId.CalibrationRequest),
        Mirror<CalibrationInfoNative>(StructId.CalibrationInfo),
        Mirror<CalibrationChannelNative>(StructId.CalibrationChannel),
        Mirror<FrameSyncFileInfoNative>(StructId.FrameSyncFileInfo),
        Mirror<MatchInfoNative>(StructId.MatchInfo),
        Mirror<CsvInfoNative>(StructId.CsvInfo),
        Mirror<CsvSeriesInfoNative>(StructId.CsvSeriesInfo),
        Mirror<CsvColumnNative>(StructId.CsvColumn),
        Mirror<SeriesSetInfoNative>(StructId.SeriesSetInfo),
        Mirror<SeriesSpecNative>(StructId.SeriesSpec),
        Mirror<StreamKeyNative>(StructId.StreamKey),
        Mirror<TimeBaseInfoNative>(StructId.TimeBaseInfo),
        Mirror<ImportedSeriesNative>(StructId.ImportedSeries),
        Mirror<ReceiverParamsNative>(StructId.ReceiverParams),
        Mirror<ChartViewNative>(StructId.ChartView),
        Mirror<GeometryInfoNative>(StructId.GeometryInfo),
        Mirror<StripChannelNative>(StructId.StripChannel),
        Mirror<StripRequestNative>(StructId.StripRequest),
        Mirror<StripInfoNative>(StructId.StripInfo),
        Mirror<StripChannelReportNative>(StructId.StripChannelReport),
    };

    internal static void RequireLoaded()
    {
        if (LoadedPath is null)
        {
            throw new InvalidOperationException("tmdq_core.dll is not loaded: call Library.Load(path) first");
        }
    }

    /// <summary>The calling thread's last native error, or an empty string.</summary>
    internal static string LastError()
    {
        byte* p = Native.tmdq_last_error();
        return p is null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)p) ?? string.Empty;
    }

    /// <summary>A count or length the library returns, where a negative one is its way of saying the arguments were
    /// bad: throws <see cref="Status.BadArgument"/> with the library's message for a negative
    /// <paramref name="result"/>, and gives the result back otherwise.</summary>
    internal static int NonNegative(int result)
    {
        if (result < 0)
        {
            throw new TmdqException(Status.BadArgument, LastError());
        }
        return result;
    }

    /// <summary>Turns a non-OK status into a <see cref="TmdqException"/> carrying the library's message.</summary>
    internal static void Check(int status)
    {
        if (status != (int)Status.Ok)
        {
            throw new TmdqException((Status)status, LastError());
        }
    }
}
