using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// The chart's geometry through the binding (plan step 4.3a). The core's own suite compares it with v2.x's chart code;
/// these hold the binding to it: every field of the view reaching the core in its place, the line and every band copied
/// out whole, the transforms and the ticks. The expected values are worked out by hand, in a view whose eight fields
/// are all different, so a field passed in another's place changes an answer.
/// </summary>
public sealed class ChartGeometryTests
{
    public ChartGeometryTests() => Env.EnsureLoaded();

    /// <summary>x 0..128 over 128 px from column 0, y 0..100 over 100 px from row 0: data and pixels are the same
    /// numbers.</summary>
    private static readonly ChartView Unit = new(0, 128, 0, 100, 0, 0, 128, 100);

    private static (double[] Xs, double[] Ys) Dense(Func<int, double> y)
    {
        double[] xs = Enumerable.Range(0, 1024).Select(i => i * 0.125).ToArray();
        double[] ys = Enumerable.Range(0, 1024).Select(y).ToArray();
        return (xs, ys);
    }

    [Fact]
    public void ADenseSeriesStillReachesASingleSampleDropout()
    {
        // Eight samples a column, all at 100 but one, in column 65, at 0. The band reaches the bottom there, and the
        // line is that column's mean: (7 x 0 px + 100 px) / 8 = 12.5 px.
        (double[] xs, double[] ys) = Dense(i => i == 520 ? 0.0 : 100.0);
        SeriesGeometry g = ChartGeometry.Build(xs, ys, true, Unit);
        Assert.True(g.Decimated);
        Assert.Equal(127, g.SegmentCount);
        double[] band = Assert.Single(g.Bands);
        Assert.Equal(512, band.Length);   // 256 points
        for (int c = 0; c < 128; c++)
        {
            Assert.Equal(c, band[2 * c]);
            Assert.Equal(0.0, band[2 * c + 1]);
            Assert.Equal(c, band[2 * (255 - c)]);
            Assert.Equal(c == 65 ? 100.0 : 0.0, band[2 * (255 - c) + 1]);
        }
        for (int c = 0; c < 127; c++)
        {
            Assert.Equal(c, g.Segments[4 * c]);
            Assert.Equal(c == 65 ? 12.5 : 0.0, g.Segments[4 * c + 1]);
            Assert.Equal(c + 1, g.Segments[4 * c + 2]);
        }
    }

    [Fact]
    public void ADenseNoisySeriesShowsItsSpreadWithItsMeanThroughTheMiddle()
    {
        (double[] xs, double[] ys) = Dense(i => i % 2 == 1 ? 40.0 : 60.0);
        SeriesGeometry g = ChartGeometry.Build(xs, ys, true, Unit);
        double[] band = Assert.Single(g.Bands);
        for (int c = 0; c < 128; c++)
        {
            Assert.Equal(40.0, band[2 * c + 1]);
            Assert.Equal(60.0, band[2 * (255 - c) + 1]);
        }
        for (int s = 0; s < g.SegmentCount; s++)
        {
            Assert.Equal(50.0, g.Segments[4 * s + 1]);
            Assert.Equal(50.0, g.Segments[4 * s + 3]);
        }
    }

    [Fact]
    public void EveryFieldOfTheViewIsUsedInItsPlace()
    {
        // x 10..30 over 400 px from column 50, y -5..15 over 200 px from row 20 (bottom 220). Three samples, drawn
        // one by one: x 10, 20, 30 at columns 50, 250, 450; y -5, 5, 15 at rows 220, 120, 20.
        var view = new ChartView(10, 30, -5, 15, 50, 20, 400, 200);
        SeriesGeometry g = ChartGeometry.Build(new[] { 10.0, 20.0, 30.0 }, new[] { -5.0, 5.0, 15.0 }, true, view);
        Assert.False(g.Decimated);
        Assert.Empty(g.Bands);
        Assert.Equal(new[] { 50.0, 220.0, 250.0, 120.0, 250.0, 120.0, 450.0, 20.0 }, g.Segments);

        Assert.Equal(250.0, ChartGeometry.XToPixel(view, 20.0));
        Assert.Equal(20.0, ChartGeometry.PixelToX(view, 250.0));
        Assert.Equal(120.0, ChartGeometry.YToPixel(view, 5.0));
        Assert.Equal(5.0, ChartGeometry.PixelToY(view, 120.0));
    }

    [Fact]
    public void ALineCrossesAViewNoSampleIsInAndAGapBreaksIt()
    {
        var narrow = Unit with { XLower = 40, XUpper = 60 };
        SeriesGeometry g = ChartGeometry.Build(new[] { 0.0, 100.0 }, new[] { 50.0, 50.0 }, true, narrow);
        Assert.Equal(new[] { -256.0, 50.0, 384.0, 50.0 }, g.Segments);

        g = ChartGeometry.Build(new[] { 0.0, 1, 2, 3, 4 }, new[] { 10.0, 20, double.NaN, 40, 50 }, true, Unit);
        Assert.Equal(new[] { 0.0, 90, 1, 80, 3, 60, 4, 50 }, g.Segments);
    }

    [Fact]
    public void OnlyTheSamplesInViewAreWalkedWhenTheSeriesIsOrdered()
    {
        double[] xs = Enumerable.Range(0, 10000).Select(i => (double)i).ToArray();
        double[] ys = Enumerable.Repeat(1.0, 10000).ToArray();
        var view = Unit with { XLower = 10.5, XUpper = 20.5 };
        Assert.True(ChartGeometry.IsSortedX(xs));
        SeriesGeometry g = ChartGeometry.Build(xs, ys, true, view);
        Assert.False(g.Decimated);
        Assert.Equal(11, g.SegmentCount);   // samples 10 to 21
        Assert.True(ChartGeometry.Build(xs, ys, false, view).Decimated);   // walked whole
    }

    [Fact]
    public void OnlyThePairedSamplesCountAndNoSamplesIsNoLine()
    {
        SeriesGeometry g = ChartGeometry.Build(new[] { 0.0, 10, 20, 30 }, new[] { 1.0, 2.0 }, true, Unit);
        Assert.Equal(1, g.SegmentCount);
        g = ChartGeometry.Build(ReadOnlySpan<double>.Empty, ReadOnlySpan<double>.Empty, true, Unit);
        Assert.Empty(g.Segments);
        Assert.Empty(g.Bands);
        Assert.False(g.Decimated);
    }

    [Fact]
    public void SortednessAndUsableRangesAreTheCores()
    {
        Assert.True(ChartGeometry.IsSortedX(Array.Empty<double>()));
        Assert.True(ChartGeometry.IsSortedX(new[] { double.NaN, 1.0, 2.0 }));   // the first is not checked
        Assert.True(ChartGeometry.IsSortedX(new[] { 1.0, 1.0 }));
        Assert.False(ChartGeometry.IsSortedX(new[] { 1.0, double.NaN }));
        Assert.False(ChartGeometry.IsSortedX(new[] { 2.0, 1.0 }));

        Assert.True(ChartGeometry.UsableRange(0, 1e-300));
        Assert.False(ChartGeometry.UsableRange(1, 1));
        Assert.False(ChartGeometry.UsableRange(2, 1));
        Assert.False(ChartGeometry.UsableRange(double.NaN, 1));
        Assert.False(ChartGeometry.UsableRange(0, double.PositiveInfinity));

        var bad = new ChartView(5, 5, 0, double.NaN, 50, 20, 0, 0);
        Assert.Equal(50.0, ChartGeometry.XToPixel(bad, 7));
        Assert.Equal(20.0, ChartGeometry.YToPixel(bad, 7));   // the bottom: top + a height of 0
        Assert.Equal(5.0, ChartGeometry.PixelToX(bad, 99));
        Assert.Equal(0.0, ChartGeometry.PixelToY(bad, 99));
    }

    [Fact]
    public void TimeTicksLandOnRoundTimesOfTheClock()
    {
        Assert.Equal(new[] { 0.0, 30, 60, 90 }, ChartGeometry.TimeTicks(0, 116, 5));
        Assert.Equal(new[] { 1020.0, 1050, 1080, 1110 }, ChartGeometry.TimeTicks(1000, 1116, 5));
        Assert.Equal(new[] { 0.0, 8 * 86400, 16 * 86400, 24 * 86400 }, ChartGeometry.TimeTicks(0, 30 * 86400, 5));
        // Under a second a tick, round fractions of a second: 0.125 s wanted, 0.2 s given.
        Assert.Equal(new[] { 0.0, 0.2, 0.4 }, ChartGeometry.TimeTicks(0, 0.5, 5));

        // 10:30:17.046 as the clock of x = 0: the first tick is at 10:30:30, 12.954 s in.
        double[] onTheClock = ChartGeometry.TimeTicks(0, 116, 5, 37817.046);
        Assert.Equal(4, onTheClock.Length);
        Assert.Equal(12.954, onTheClock[0], 9);
        Assert.All(onTheClock, t => Assert.Equal(0.0, Math.IEEERemainder(t + 37817.046, 30), 6));
        Assert.Empty(ChartGeometry.TimeTicks(5, 5, 5));
    }

    [Fact]
    public void PlainTicksDivideTheRangeEvenly()
    {
        Assert.Equal(new[] { 0.0, 25, 50, 75, 100 }, ChartGeometry.Ticks(0, 100, 5));
        Assert.Equal(new[] { -1.0, 1 }, ChartGeometry.Ticks(-1, 1, 0));
        Assert.Empty(ChartGeometry.Ticks(1, 1, 5));
        Assert.Equal(26, ChartGeometry.Ticks(0, 1, 26).Length);   // more than any first guess at a buffer
    }

    /// <summary>A tick function that has <paramref name="counts"/>[k] ticks on its k'th call (the last from then on),
    /// written as the native ones write: 1, 2, 3 ... as far as the buffer holds, and the whole count
    /// returned.</summary>
    private static unsafe ChartGeometry.TickWriter Ticking(List<int> capacities, params int[] counts) =>
        (buffer, capacity) =>
        {
            int count = counts[Math.Min(capacities.Count, counts.Length - 1)];
            capacities.Add(capacity);
            if (count < 0)
            {
                return count;
            }
            for (int i = 0; i < Math.Min(count, capacity); i++)
            {
                buffer[i] = i + 1;
            }
            return count;
        };

    [Fact]
    public void TicksThatChangedBetweenTheCallsAreAskedForAgainOrCutToWhatWasWritten()
    {
        var capacities = new List<int>();
        // more: a buffer of 5
        Assert.Equal(new[] { 1.0, 2, 3, 4, 5 }, ChartGeometry.ReadTicks(Ticking(capacities, 3, 5)));
        Assert.Equal(new[] { 0, 3, 5 }, capacities);

        capacities.Clear();
        // fewer: only those
        Assert.Equal(new[] { 1.0, 2 }, ChartGeometry.ReadTicks(Ticking(capacities, 4, 2)));
        Assert.Equal(new[] { 0, 4 }, capacities);

        capacities.Clear();
        // as measured
        Assert.Equal(new[] { 1.0, 2, 3 }, ChartGeometry.ReadTicks(Ticking(capacities, 3)));
        Assert.Equal(new[] { 0, 3 }, capacities);
    }

    [Fact]
    public void AFailingSecondTickCallIsAnErrorNotAnAxisOfZeros()
    {
        TmdqException failed = Assert.Throws<TmdqException>(
            () => ChartGeometry.ReadTicks(Ticking(new List<int>(), 4, -1)));
        Assert.Equal(Status.BadArgument, failed.Status);

        var capacities = new List<int>();
        TmdqException growing = Assert.Throws<TmdqException>(
            () => ChartGeometry.ReadTicks(Ticking(capacities, 1, 2, 3, 4, 5, 6)));
        Assert.Equal(Status.Internal, growing.Status);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, capacities);    // measured once, then four buffers
    }

    [Fact]
    public void RoundTicksAreMultiplesOfARoundStepInsideTheRange()
    {
        Assert.Equal(new[] { 0.0, 20, 40, 60, 80, 100 }, ChartGeometry.RoundTicks(0, 100, 6));
        // A data maximum of 1155 gave ticks of 231, 462, 693...: now 200, 400..., with the axis's top between two of
        // them.
        Assert.Equal(new[] { 0.0, 200, 400, 600, 800, 1000 }, ChartGeometry.RoundTicks(0, 1155, 6));
        Assert.Equal(new[] { -40.0, -20, 0, 20, 40 }, ChartGeometry.RoundTicks(-50, 50, 6));
        Assert.Empty(ChartGeometry.RoundTicks(1, 1, 5));
        Assert.Empty(ChartGeometry.RoundTicks(0, double.PositiveInfinity, 5));
    }

    [Fact]
    public void ATickCountThatIsNotAnAxisIsABadArgumentForEveryKindOfTick()
    {
        // The library answers -1 above 65536 ticks, which the binding must not read as "no ticks".
        Assert.Equal(Status.BadArgument,
                     Assert.Throws<TmdqException>(() => ChartGeometry.RoundTicks(0, 1, 65537)).Status);
        Assert.Equal(Status.BadArgument, Assert.Throws<TmdqException>(() => ChartGeometry.Ticks(0, 1, 65537)).Status);
        Assert.Equal(Status.BadArgument,
                     Assert.Throws<TmdqException>(() => ChartGeometry.TimeTicks(0, 1, 65537)).Status);
        Assert.Equal(65536, ChartGeometry.Ticks(0, 1, 65536).Length);
    }

    [Fact]
    public void AGapInADenseSeriesMakesTwoBands()
    {
        (double[] xs, double[] ys) = Dense(_ => 50.0);
        xs[512] = double.NaN;
        SeriesGeometry g = ChartGeometry.Build(xs, ys, false, Unit);
        Assert.True(g.Decimated);
        Assert.Equal(2, g.Bands.Count);
        Assert.Equal(126, g.SegmentCount);
        // 64 columns, a top and a bottom point each, two values a point
        Assert.All(g.Bands, b => Assert.Equal(256, b.Length));
        Assert.Equal(64.125, g.Bands[1][0]);
    }

    // ---- a series' index (revision 3) ------------------------------------------------------------------------------

    /// <summary>The unit view squeezed to four columns: 256 samples to a column, eight whole blocks of the index
    /// each.</summary>
    private static readonly ChartView FourColumns = Unit with { Width = 4 };

    [Fact]
    public void AnIndexedGeometryIsTheWalkedOneAndADropoutStillShows()
    {
        // The dense case above, looked up: column 2 (samples 512 to 767) holds the dropout. The band and the line's x
        // are the walked geometry's exactly; the mean is the pixel of the mean value, to rounding.
        (double[] xs, double[] ys) = Dense(i => i == 520 ? 0.0 : 100.0);
        using var index = new SeriesIndex(ys);
        Assert.Equal(1024, index.Count);
        SeriesGeometry looked = ChartGeometry.Build(xs, ys, true, FourColumns, index);
        SeriesGeometry walked = ChartGeometry.Build(xs, ys, true, FourColumns);
        Assert.True(looked.Decimated);
        Assert.Equal(walked.Bands.Count, looked.Bands.Count);
        Assert.Equal(walked.Bands[0], looked.Bands[0]);
        Assert.Equal(new[] { 0.0, 0.0, 0.0, 0.0, 0.0, 100.0, 0.0, 0.0 },
                     Enumerable.Range(0, 8).Select(p => looked.Bands[0][2 * p + 1]));
        Assert.Equal(walked.SegmentCount, looked.SegmentCount);
        for (int i = 0; i < walked.Segments.Length; i++)
            Assert.Equal(walked.Segments[i], looked.Segments[i], 1e-9);
        Assert.Equal(2.0, looked.Segments[6]);                // the second segment ends at column 2...
        Assert.Equal(0.390625, looked.Segments[7], 1e-12);   // ...on its mean: 255 samples at 100 and one at 0
    }

    [Fact]
    public void TheEnvelopeComesFromTheIndexOnlyWhenItFits()
    {
        // Built over other values of the same count - zeros, where the series is at 100 - the index shows in the
        // columns it answers for: the bottom of the plot, where walking puts the top. So it is consulted, through the
        // binding.
        (double[] xs, double[] ys) = Dense(_ => 100.0);
        using var zeros = new SeriesIndex(new double[1024]);
        Assert.All(Points(ChartGeometry.Build(xs, ys, true, FourColumns, zeros)), y => Assert.Equal(100.0, y));
        Assert.All(Points(ChartGeometry.Build(xs, ys, true, FourColumns)), y => Assert.Equal(0.0, y));
        // Not with the times out of order, and not when it was built over another number of values (the binding
        // leaves it out rather than have the core refuse the call).
        Assert.All(Points(ChartGeometry.Build(xs, ys, false, FourColumns, zeros)), y => Assert.Equal(0.0, y));
        using var shorter = new SeriesIndex(new double[1023]);
        Assert.All(Points(ChartGeometry.Build(xs, ys, true, FourColumns, shorter)), y => Assert.Equal(0.0, y));
        // The paired values are what it must match: a Y one longer than X, with an index over the 1024 paired values.
        double[] longer = ys.Append(5.0).ToArray();
        Assert.All(Points(ChartGeometry.Build(xs, longer, true, FourColumns, zeros)), y => Assert.Equal(100.0, y));

        static IEnumerable<double> Points(SeriesGeometry g) =>
            Enumerable.Range(0, g.Bands[0].Length / 2).Select(p => g.Bands[0][2 * p + 1]);
    }

    [Fact]
    public void ADisposedIndexIsRefusedAndDisposingTwiceIsSafe()
    {
        (double[] xs, double[] ys) = Dense(_ => 100.0);
        var index = new SeriesIndex(ys);
        index.Dispose();
        index.Dispose();
        Assert.Throws<ObjectDisposedException>(() => ChartGeometry.Build(xs, ys, true, FourColumns, index));
        Assert.Throws<ObjectDisposedException>(() => index.Count);   // asked of the core, which no longer has it
        using var empty = new SeriesIndex(ReadOnlySpan<double>.Empty);
        Assert.Equal(0, empty.Count);
    }
}
