using System;
using System.IO;
using System.Linq;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// Strip DQM/DQE Header through the managed library (version 4.0, phase 7), on the committed synthetic DQE recording:
/// the request reaches the core whole (each channel's sync word and payload size), the reports come back, and a
/// request the core refuses is an exception before anything runs.
/// </summary>
public sealed class StripRunTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private readonly string _dir = TempFiles.NewPath("strip");

    public StripRunTests()
    {
        Env.EnsureLoaded();
        Directory.CreateDirectory(_dir);
    }

    // A file just written can be held a moment by a scanner: the delete waits for it, as every test's does.
    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);

    private static string Synthetic => Env.Recording("dqe_synthetic.ch10");

    [Fact]
    public void AStripWritesTheFileAndReportsEachChannelInTheRequestsOrder()
    {
        string output = Path.Combine(_dir, "stripped é.ch10");   // a name outside the ANSI code page's ASCII
        var collector = new Collector();
        using StripRun run = StripRun.Start(
            new StripRequest(Synthetic, output, [new StripChannel(6, "", 4096), new StripChannel(3, "fac4", 1024)]),
            collector);
        Assert.True(collector.WaitFinished(Timeout));
        run.Wait();
        Assert.False(run.IsRunning);
        Assert.True(collector.Success);

        StripResult result = run.GetResult();
        Assert.True(result.Succeeded);
        Assert.False(result.Canceled);
        Assert.Equal("", result.Error);
        Assert.Equal([6, 3], result.Channels.Select(c => c.ChannelId));

        StripChannelReport six = result.Channels[0];
        Assert.True(six.Format2);
        Assert.Equal(242, six.HeadersCut);
        Assert.Equal(5, six.BySpacing);
        StripChannelReport three = result.Channels[1];
        Assert.False(three.Format2);
        Assert.True(three.Locked);
        Assert.True(three.Swapped);
        Assert.False(three.Inverted);
        Assert.Equal(933, three.HeadersCut);
        Assert.Equal(24, three.BySpacing);
        Assert.Equal(0, three.UnlockedBits);
        Assert.Equal((uint)Math.Round(three.OldRate * 1024.0 / 1072.0, MidpointRounding.AwayFromZero), three.NewRate);
        Assert.StartsWith("Channel 3: 933 headers cut (24 by spacing alone)", three.Line, StringComparison.Ordinal);

        Assert.Contains("log:" + six.Line, collector.Events);
        Assert.Contains("log:" + three.Line, collector.Events);
        Assert.Contains("log:Wrote " + output + ".", collector.Events);
        Assert.Equal("finished:1", collector.Events[^1]);
        Assert.True(File.Exists(output));
        Assert.True(new FileInfo(output).Length < new FileInfo(Synthetic).Length);
    }

    [Fact]
    public void ARequestTheCoreRefusesThrowsBeforeAnythingRuns()
    {
        string output = Path.Combine(_dir, "a.ch10");
        var bad = Assert.Throws<TmdqException>(() => StripRun.Start(
            new StripRequest(Synthetic, output, [new StripChannel(2, "FAC", 4096)])));
        Assert.Equal(Status.BadArgument, bad.Status);
        Assert.Equal("Channel 2: the DQE sync word must be four hex digits (16 bits), not 'FAC'.", bad.Message);

        var size = Assert.Throws<TmdqException>(() => StripRun.Start(
            new StripRequest(Synthetic, output, [new StripChannel(2, "", 1000)])));
        Assert.Contains("not 1000", size.Message, StringComparison.Ordinal);

        Assert.Throws<TmdqException>(() => StripRun.Start(new StripRequest(Synthetic, output, [])));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void AFailedStripSaysWhyAndLeavesNoFile()
    {
        string notCh10 = Path.Combine(_dir, "not a recording.ch10");
        File.WriteAllText(notCh10, new string('x', 100));
        string output = Path.Combine(_dir, "b.ch10");
        var collector = new Collector();
        using StripRun run = StripRun.Start(new StripRequest(notCh10, output, [new StripChannel(2, "", 0)]), collector);
        Assert.True(collector.WaitFinished(Timeout));
        run.Wait();
        StripResult result = run.GetResult();
        Assert.False(result.Succeeded);
        Assert.False(result.Canceled);
        Assert.Contains("Chapter 10", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Channels);
        Assert.Contains(collector.Events, e => e.StartsWith("error:Strip DQM/DQE Header: ", StringComparison.Ordinal));
        Assert.Equal("finished:0", collector.Events[^1]);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void AChannelOfDqePacketsGivesItsPayloadSize()
    {
        Assert.Equal(4096, StripRun.Format2PayloadBits(Synthetic, 6));
        Assert.Equal(0, StripRun.Format2PayloadBits(Synthetic, 2));
        Assert.Throws<TmdqException>(() => StripRun.Format2PayloadBits(Path.Combine(_dir, "missing.ch10"), 6));
    }
}
