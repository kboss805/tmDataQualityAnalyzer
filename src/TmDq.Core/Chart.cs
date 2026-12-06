using System;
using System.Collections.Generic;

namespace TmDq.Core;

/// <summary>
/// What a series is drawn against: the X range shown, the range of the Y axis the series is measured on, and the plot
/// area in pixels (screen Y grows downward; the area's bottom is <see cref="Top"/> + <see cref="Height"/>).
/// </summary>
public readonly record struct ChartView(double XLower, double XUpper, double YLower, double YUpper,
                                        double Left, double Top, double Width, double Height);

/// <summary>
/// A series' values summarized once by the core (a pyramid of each block's minimum, maximum and sum), so that its
/// per-pixel-column envelope is looked up rather than walked (<see cref="ChartGeometry.Build(ReadOnlySpan{double},
/// ReadOnlySpan{double}, bool, ChartView, SeriesIndex?)"/>). It holds no samples, about 1.5 bytes per value, and
/// depends on the values alone: a series whose times shift keeps its index, and its values are handed over again with
/// each geometry. Dispose it when the series goes; the finalizer frees one that was not.
/// </summary>
public sealed unsafe class SeriesIndex : IDisposable
{
    private readonly SeriesIndexHandle _handle;

    /// <summary>Builds the index of <paramref name="ys"/>.</summary>
    public SeriesIndex(ReadOnlySpan<double> ys)
    {
        Library.RequireLoaded();
        fixed (double* p = ys)
        {
            Library.Check(Native.tmdq_series_index_build(p, ys.Length, out SeriesIndexHandle handle));
            _handle = handle;
        }
    }

    /// <summary>How many values it was built over, as the core holds it.</summary>
    /// <exception cref="ObjectDisposedException">The index was disposed.</exception>
    public int Count => Native.tmdq_series_index_count(Handle);

    internal SeriesIndexHandle Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return _handle;
        }
    }

    /// <summary>Releases the index. Safe to call twice.</summary>
    public void Dispose() => _handle.Dispose();
}

/// <summary>A series' line and band, in pixels.</summary>
/// <param name="Segments">The line, four values a segment (x0, y0, x1, y1); a gap has no segment across it.</param>
/// <param name="Bands">Closed outlines, one per unbroken run of pixel columns, as (x, y) pairs: the columns' minima
/// left to right, then their maxima right to left. Empty unless <paramref name="Decimated"/>.</param>
/// <param name="Decimated">True when the series was drawn from its per-column envelope: above two samples a pixel
/// column, each column's mean is the line and its minimum to maximum the band.</param>
public sealed record SeriesGeometry(double[] Segments, IReadOnlyList<double[]> Bands, bool Decimated)
{
    public int SegmentCount => Segments.Length / 4;
}

/// <summary>
/// The plot's geometry, built by the core (plan decision D1) so every host of the core draws the same pixels:
/// the transforms between data and pixels, a series' line and band, and the X ticks.
/// </summary>
public static unsafe class ChartGeometry
{
    /// <summary>The line and band of the series (<paramref name="xs"/>, <paramref name="ys"/>; only their paired prefix
    /// counts) drawn in <paramref name="view"/>. With <paramref name="sortedX"/> (see <see cref="IsSortedX"/>) only the
    /// samples in view, and one each side, are walked.</summary>
    public static SeriesGeometry Build(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, bool sortedX,
                                       ChartView view) =>
        // tmdq_chart_geometry is the indexed export with no index, in the ABI itself
        Build(xs, ys, sortedX, view, null);

    /// <summary><see cref="Build(ReadOnlySpan{double}, ReadOnlySpan{double}, bool, ChartView)"/> with the series'
    /// <paramref name="index"/>: drawn from its envelope, the series is looked up in the index rather than walked, so a
    /// zoomed-out view costs time in proportion to the plot's width, not to the samples in view. The same columns and
    /// band, and the mean line to rounding. The index is used only with <paramref name="sortedX"/> and when it was
    /// built over the paired values (<see cref="SeriesIndex.Count"/>); otherwise the series is walked.</summary>
    public static SeriesGeometry Build(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, bool sortedX, ChartView view,
                                       SeriesIndex? index)
    {
        Library.RequireLoaded();
        int count = Math.Min(xs.Length, ys.Length);
        ChartViewNative v = ToNative(view);
        IntPtr geometry;
        // An index built over another number of values than the series now has is left out and the series walked:
        // the same picture, only slower, and a stale index (a series that grew or shrank) must never stop a frame
        // being drawn. So the core's TMDQ_ERR_BADARG for a count mismatch is not reached from here, on purpose; the
        // ABI keeps it for a host that hands an index over without this check.
        SeriesIndexHandle handle = index is not null && index.Count == count ? index.Handle : SeriesIndexHandle.None;
        fixed (double* px = xs)
        fixed (double* py = ys)
        {
            Library.Check(Native.tmdq_chart_geometry_indexed(px, py, count, sortedX ? 1 : 0, handle, &v, out geometry));
        }
        try
        {
            GeometryInfoNative info = default;
            info.StructSize = (uint)sizeof(GeometryInfoNative);
            Library.Check(Native.tmdq_geometry_info_get(geometry, &info));
            double[] segments = new ReadOnlySpan<double>(info.Segments, info.SegmentCount * 4).ToArray();
            var bands = new double[info.BandCount][];
            for (int b = 0; b < bands.Length; b++)
            {
                Library.Check(Native.tmdq_geometry_band(geometry, b, out double* points, out int pointCount));
                bands[b] = new ReadOnlySpan<double>(points, pointCount * 2).ToArray();
            }
            return new SeriesGeometry(segments, bands, info.Decimated != 0);
        }
        finally
        {
            Native.tmdq_geometry_free(geometry);
        }
    }

    /// <summary>True when every time after the first is finite and none is smaller than the one before.</summary>
    public static bool IsSortedX(ReadOnlySpan<double> xs)
    {
        Library.RequireLoaded();
        fixed (double* px = xs)
        {
            return Native.tmdq_chart_sorted_x(px, xs.Length) == 1;
        }
    }

    /// <summary>
    /// True when [<paramref name="lower"/>, <paramref name="upper"/>] is a finite span of positive width.
    /// </summary>
    public static bool UsableRange(double lower, double upper)
    {
        Library.RequireLoaded();
        return Native.tmdq_chart_usable_range(lower, upper) == 1;
    }

    /// <summary>An X value as a pixel column; the area's left edge for an X range that is not usable.</summary>
    public static double XToPixel(ChartView view, double x) => Transform(view, TransformKind.XToPixel, x);

    /// <summary>A pixel column as an X value; the X range's lower end for an area with no width.</summary>
    public static double PixelToX(ChartView view, double px) => Transform(view, TransformKind.PixelToX, px);

    /// <summary>
    /// A Y value as a pixel row, larger values higher; the area's bottom for a Y range that is not usable.
    /// </summary>
    public static double YToPixel(ChartView view, double y) => Transform(view, TransformKind.YToPixel, y);

    /// <summary>A pixel row as a Y value; the Y range's lower end for an area with no height.</summary>
    public static double PixelToY(ChartView view, double py) => Transform(view, TransformKind.PixelToY, py);

    /// <summary><paramref name="count"/> (at least 2) evenly spaced values from <paramref name="lower"/> to
    /// <paramref name="upper"/>, both ends included; none for a range that is not usable.</summary>
    public static double[] Ticks(double lower, double upper, int count) =>
        ReadTicks((buffer, capacity) => Native.tmdq_chart_ticks(lower, upper, count, buffer, capacity));

    /// <summary>Round ticks for a value axis: the multiples, inside the range, of the 1, 2 or 5 times a power of ten
    /// nearest the span divided evenly into <paramref name="count"/>, so about that many and none on an arbitrary
    /// value; the axis's own ends are ticks only when they are such multiples. None for a range that is not
    /// usable.</summary>
    public static double[] RoundTicks(double lower, double upper, int count) =>
        ReadTicks((buffer, capacity) => Native.tmdq_chart_round_ticks(lower, upper, count, buffer, capacity));

    /// <summary>Ticks for a time axis read as DDD:HH:MM:SS: a round step on the round clock times inside the range,
    /// <paramref name="origin"/> being the clock time of x = 0.</summary>
    public static double[] TimeTicks(double lower, double upper, int count, double origin = 0.0) =>
        ReadTicks((buffer, capacity) => Native.tmdq_chart_time_ticks(lower, upper, count, origin, buffer, capacity));

    internal delegate int TickWriter(double* buffer, int capacity);

    /// <summary>
    /// Ticks a function writes into a buffer the caller provides: asked once with no buffer for the count, then with a
    /// buffer of that many. The second answer is checked as the first is, and a count larger than the buffer (the
    /// function wrote what fitted) is asked again with a buffer of that size, up to <see cref="Text.BufferAttempts"/>
    /// buffers.
    /// </summary>
    /// <exception cref="TmdqException"><see cref="Status.BadArgument"/> for a negative answer;
    /// <see cref="Status.Internal"/> for ticks that still did not fit the last buffer.</exception>
    internal static double[] ReadTicks(TickWriter write)
    {
        Library.RequireLoaded();
        int needed = Library.NonNegative(write(null, 0));
        for (int attempt = 0; attempt < Text.BufferAttempts; attempt++)
        {
            var ticks = new double[needed];
            fixed (double* p = ticks)
            {
                int written = Library.NonNegative(write(p, ticks.Length));
                if (written <= ticks.Length)
                {
                    return written == ticks.Length ? ticks : ticks[..written];
                }
                needed = written;
            }
        }
        throw new TmdqException(Status.Internal,
            $"the tick count kept growing between the calls: {Text.BufferAttempts} buffers were too small for it");
    }

    /// <summary>tmdq_chart_transform_kind: which way tmdq_chart_transform converts.</summary>
    private enum TransformKind
    {
        XToPixel = 0,
        PixelToX = 1,
        YToPixel = 2,
        PixelToY = 3,
    }

    private static double Transform(ChartView view, TransformKind kind, double value)
    {
        Library.RequireLoaded();
        ChartViewNative v = ToNative(view);
        Library.Check(Native.tmdq_chart_transform(&v, (int)kind, value, out double result));
        return result;
    }

    private static ChartViewNative ToNative(ChartView view) => new()
    {
        StructSize = (uint)sizeof(ChartViewNative),
        XLower = view.XLower,
        XUpper = view.XUpper,
        YLower = view.YLower,
        YUpper = view.YUpper,
        Left = view.Left,
        Top = view.Top,
        Width = view.Width,
        Height = view.Height,
    };
}
