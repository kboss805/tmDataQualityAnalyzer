using System;
using System.Diagnostics;
using System.Linq;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// The tests that read the process's private memory before and after a loop, to see that native memory is given back.
/// They are alone here so that only they run one at a time (<see cref="ProcessMemoryCollection"/>).
/// </summary>
[Collection(ProcessMemoryCollection.Name)]
public unsafe class ProcessMemoryTests
{
    /// <summary>Loads the core: run alone, no other class has.</summary>
    public ProcessMemoryTests()
    {
        Env.EnsureLoaded();
    }

    [Fact]
    public void DisposingGivesTheMemoryBack()
    {
        // 32 arenas of 16 MiB each would be 512 MiB of private memory if they were never freed.
        long before = Process.GetCurrentProcess().PrivateMemorySize64;
        for (int i = 0; i < 32; i++)
        {
            using var arena = new Arena();
            arena.Alloc(16u * 1024 * 1024);
            arena.Alloc(16u * 1024 * 1024);
        }
        long grown = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Assert.True(grown < 256L * 1024 * 1024, $"private memory grew by {grown / (1024 * 1024)} MiB");
    }

    [Fact]
    public void ParsedCsvsGiveTheirNativeMemoryBack()
    {
        // 100,000 rows of four series is about 6 MB of native arrays per parse: thirty parses never freed would be
        // some 190 MB more than thirty that were. The process's private memory also holds the managed copies each parse
        // makes (as many bytes again, on the large object heap), which the collector keeps committed for as long as it
        // likes - 15 MB on one machine and 116 MB on the CI runner (the test failed there, with nothing leaked) - so
        // what is measured is what the private memory grew by that the managed heap's own commitment does not account
        // for.
        string path = TempFiles.NewPath("bigcsv", ".csv");
        using var temp = new TempScope(path);
        double[] x = Enumerable.Range(0, 100_000).Select(i => i * 0.01).ToArray();
        double[] y = Enumerable.Range(0, 100_000).Select(i => (double)(i % 100)).ToArray();
        CsvFile.Write(path,
                      Enumerable.Range(0, 4)
                                .Select(i => new CsvColumn(MetricType.FrameSyncLock, "S" + i, 0, x, y)).ToList(),
                      1, 0);
        Assert.Equal(4, CsvFile.Parse(path).Series.Count);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        long before = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64;
        long managedBefore = GC.GetGCMemoryInfo(GCKind.FullBlocking).TotalCommittedBytes;
        for (int i = 0; i < 30; i++)
        {
            Assert.Equal(100_000, CsvFile.Parse(path).Series[0].X.Length);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long grown = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 - before;
        long managed = Math.Max(0, GC.GetGCMemoryInfo(GCKind.FullBlocking).TotalCommittedBytes - managedBefore);
        long native = grown - managed;
        Assert.True(native < 100L * 1024 * 1024,
                    $"private memory grew by {grown / (1024 * 1024)} MiB over thirty parses, " +
                    $"{managed / (1024 * 1024)} MiB of it the managed heap's commitment, " +
                    $"leaving {native / (1024 * 1024)} MiB");
    }

    [Fact]
    public void ADisposedIndexGivesItsNativeMemoryBack()
    {
        // An index is about 1.5 bytes a value: forty over two million values is some 120 MB, if none were released.
        double[] values = Enumerable.Range(0, 2_000_000).Select(i => Math.Sin(i * 0.001)).ToArray();
        using (new SeriesIndex(values))
        {
        }

        long before = Process.GetCurrentProcess().PrivateMemorySize64;
        for (int i = 0; i < 40; i++)
        {
            using var index = new SeriesIndex(values);
            Assert.Equal(values.Length, index.Count);
        }
        long grown = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Assert.True(grown < 60L * 1024 * 1024,
                    $"private memory grew by {grown / (1024 * 1024)} MiB over forty disposed indexes");
    }

    [Fact]
    public void AnIndexNobodyDisposedIsReleasedByItsHandlesFinalizer()
    {
        double[] values = Enumerable.Range(0, 2_000_000).Select(i => Math.Sin(i * 0.001)).ToArray();
        using (new SeriesIndex(values))
        {
        }

        long before = Process.GetCurrentProcess().PrivateMemorySize64;
        for (int i = 0; i < 40; i++)
        {
            Abandon(values);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        long grown = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Assert.True(grown < 60L * 1024 * 1024,
                    $"private memory grew by {grown / (1024 * 1024)} MiB over forty abandoned indexes");
    }

    private static void Abandon(double[] values) => _ = new SeriesIndex(values).Count;

    [Fact]
    public void DisposedResultsGiveTheirNativeMemoryBack()
    {
        // A receiver stream at 10 ms is 48 series of about 6,500 doubles: some 2.5 MB of native memory per result.
        // Thirty results left undisposed would be 75 MB more than thirty that were freed.
        StreamConfig big = RunTests.StepCal(StreamMode.ReceiverChannelInfo)
            with { SamplePeriod = SamplePeriod.TenMilliseconds };
        using (StreamResult warm = RunTests.KeepOneOf(big))
        {
            Assert.True(warm.SampleCount > 6000);
        }

        long before = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64;
        for (int i = 0; i < 30; i++)
        {
            using StreamResult result = RunTests.KeepOneOf(big);
            Assert.True(result.TimesSec.Length > 6000);

            // A series set pins the stream's data until it is disposed: one never disposed would keep it alive past
            // the result.
            using (SeriesSet set = result.BuildSeries(0.0))
            {
                Assert.Equal(result.ChannelCount, set.Count);
            }
        }
        long grown = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Assert.True(grown < 40L * 1024 * 1024,
                    $"private memory grew by {grown / (1024 * 1024)} MiB over thirty disposed results");
    }
}
