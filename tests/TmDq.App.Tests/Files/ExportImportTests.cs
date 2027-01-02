using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;
using TmDq.App.Models.Export;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Platform;
using TmDq.App.Services;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.ViewModels.Plot;
using TmDq.App.Views.Dialogs;
using TmDq.App.Views.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// Export and import (plan step 4.5): the plot as CSV, as an image and the log as text, the Export dialog, and an
/// exported CSV read back, with v2.14.2's rejections and messages. The CSV oracle is v2.14.2
/// itself: each committed recording was processed by its pipeline into its plot and exported by it, once, and
/// the app must write the very same bytes.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class ExportImportTests
{
    public ExportImportTests() => NativeCore.EnsureLoaded();

    // ---- the oracle: v2.14.2's export of every committed recording ----------------------------------------------

    /// <summary>
    /// What each scenario exports (its size and SHA-256): the core's job builder over these very settings, a
    /// processing run, each stream handed to its plot's view model as it finished, then its CSV export. One stream
    /// mode a run, as Configure Streams allows one row a channel. v2.14.2 wrote these scenarios with every sample on
    /// a millisecond of its own; the figures are re-recorded for the export that puts each column on the clock rounded
    /// to its sample rate (3.4.0), after checking against v2.14.2's own export that every cell is the same and in the
    /// same column, only its time moved to the grid (five of the seven have a single stream, so their rows stay one
    /// a second; the two-channel PRN's merged from 225 to 116). "prn" and "safran" are no longer v2.14.2's numbers:
    /// they are this application's since the frame processor results changes of 2026-12-28 (the sync after a missed one
    /// locks at once, a gap's missed frames carry their fractions, the last window is kept), approved as such.
    /// </summary>
    public static IEnumerable<object[]> ExportsAsV214WroteThem() => new[]
    {
        new object[] { "prn", 7081, "0eb1582a03f2fde635a34bd96be40dfdd2e779748f2df31b925163a328e6775a" },
        new object[] { "step_cal", 32537, "11f13b7ce2aa424c7c06741a0c8a4c07c12f051a903f223731c6df00be2433ba" },
        new object[] { "step_cal_lock", 2617, "361cae751804d29dc0ed197bc7bb29551113ae71a255f441880eab9d4b63ef13" },
        new object[] { "trc", 92308, "bc0ec38c224bd31559d2f65addf878a2cf0f3c88e79d0a043992dd4abcf9f471" },
        new object[] { "trc_lock", 7691, "b71ee5e751480f399c989be1879f842fd493989e8358460102881188b84ea649" },
        new object[] { "rasa", 43697, "75485dfffb681a9137116ccfd00b55bca7b22586bf17b252cad21dc72babd006" },
        new object[] { "safran", 6225, "462d3639a812de24e4d0bb8e26a3b2a61b7363a5309f2781a348149afd8ef760" },
    };

    private static StreamConfig Lock(int channel, string label, string pattern, int bits,
                                     bool randomized = false) => new()
    {
        PcmChannelId = channel, Label = label, SyncPattern = pattern, BitsInMinorFrame = bits, Randomized = randomized,
    };

    private static StreamConfig Receivers(int channel, string label, int bits, bool randomized = false) => new()
    {
        PcmChannelId = channel, Label = label, Mode = StreamMode.ReceiverChannelInfo, SyncPattern = "FE6B2840",
        BitsInMinorFrame = bits, Randomized = randomized,
    };

    /// <summary>The settings each recording was exported with, as v2.14.2's case stated them.</summary>
    private static (string File, bool SwapBytes, StreamConfig[] Streams) Scenario(string name) => name switch
    {
        "prn" => ("prn_testfile, sample.ch10", true, new[]
        {
            Lock(13, "CH-01 PRN 15 5M", "334AABBF", 32767),
            Lock(15, "CH-03 PRN 11 1M", "A345CA5C", 2047),
        }),
        "step_cal" => ("step_cal, example.ch10", true, new[] { Receivers(26, "CH-16 AGC STEP CALS 800K", 800) }),
        "step_cal_lock" => ("step_cal, example.ch10", true,
                            new[] { Lock(26, "CH-16 AGC STEP CALS 800K", "FE6B2840", 800) }),
        "trc" => ("agc_rnrz-l_trc_testfile.ch10", true,
                  new[] { Receivers(13, "CH-01 2250.5MHZ AGC 800Kbps RNRZ-L", 8000, true) }),
        "trc_lock" => ("agc_rnrz-l_trc_testfile.ch10", true,
                       new[] { Lock(13, "CH-01 2250.5MHZ AGC 800Kbps RNRZ-L", "FE6B2840", 8000, true) }),
        "rasa" => ("agc_nzl_rasa_testfile.ch10", true, new[]
        {
            Receivers(26, "CH-01", 800) with
            {
                ReceiverParamsToml = Repo.RasaToml,
                PolarityIndex = 1, SlopeIndex = 2, ScaleDdBPerV = 10.0, NumReceivers = 12, ReceiverChannels = 3,
            },
        }),
        // Safran's channel 13 is PRN-15 recorded in the other byte order (Legacy Chapter 10 on).
        "safran" => ("safran_testfile, sample.ch10", false, new[] { Lock(13, "PCM03", "334AABBF", 32767) }),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static PlotViewModel Processed(string name)
    {
        (string file, bool swap, StreamConfig[] streams) = Scenario(name);
        using RunOutcome outcome = StreamsRun.Run(
            new RunRequest(Repo.Recording(file), 1, streams) { AppRoot = Repo.Root, SwapBytes = swap }, null);
        Assert.Equal(streams.Length, outcome.Results.Count);
        var plot = new PlotViewModel();
        foreach (StreamResult result in outcome.Results) plot.AddStream(result);
        return plot;
    }

    private static string TempPath(string suffix) => TempFiles.NewPath("export", suffix);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Theory]
    [MemberData(nameof(ExportsAsV214WroteThem))]
    public void EveryRecordingExportsTheCsvV214ExportedByteForByte(string scenario, int length, string sha256)
    {
        PlotViewModel plot = Processed(scenario);
        string path = TempPath(".csv");
        using var temp = new TempScope(path);
        Assert.True(plot.ExportCsv(path));
        byte[] bytes = TempFiles.ReadAllBytes(path);
        Assert.Equal(length, bytes.Length);
        Assert.Equal(sha256, Sha256(bytes));
    }

    // ---- the plot as an image ---------------------------------------------------------------------------------------

    private static readonly Color LineColor = Color.FromRgb(0, 150, 0);

    /// <summary>A plot whose one series is a flat line low on the chart, in a color nothing else is drawn in, so its
    /// color anywhere else is the legend's swatch.</summary>
    private static PlotViewModel LowLine()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[] { PlotFixtures.Snr(0, "line", 40, 0, 1, 0, new[] { 0.0, 2.0 }, new[] { 10.0, 10.0 }) });
        plot.RecolorSeries(0, LineColor);
        plot.SetRightMinOverride(0);
        plot.SetRightMaxOverride(100);
        return plot;
    }

    private static (PlotView View, Window Window) Show(PlotViewModel plot)
    {
        var view = new PlotView { Width = 600, Height = 400, Plot = plot };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight };
        Frames.Shown(window);
        return (view, window);
    }

    /// <summary>Pixels of <paramref name="color"/> in <paramref name="area"/>, as <see cref="Frames.Near"/> counts
    /// them: an antialiased line is its color blended with white, so it is the direction away from white that is
    /// compared.</summary>
    private static int Near(SKBitmap image, Rect area, Color color)
    {
        double cr = 255 - color.R, cg = 255 - color.G, cb = 255 - color.B;
        double cn = Math.Sqrt(cr * cr + cg * cg + cb * cb);
        int count = 0;
        for (int y = Math.Max(0, (int)area.Top); y < Math.Min(image.Height, (int)area.Bottom); y++)
            for (int x = Math.Max(0, (int)area.Left); x < Math.Min(image.Width, (int)area.Right); x++)
            {
                SKColor p = image.GetPixel(x, y);
                double r = 255 - p.Red, g = 255 - p.Green, b = 255 - p.Blue;
                double n = Math.Sqrt(r * r + g * g + b * b);
                if (p.Alpha > 200 && n > 40 && (r * cr + g * cg + b * cb) / (n * cn) > 0.995) count++;
            }
        return count;
    }

    private static Rect LegendBox(PlotLegend legend) => new(legend.Position, legend.Bounds.Size);

    private static async Task<SKBitmap> PngOf(PlotView view)
    {
        string path = TempPath(".png");
        using var temp = new TempScope(path);
        Assert.Equal((path, ImageFormat.Png, WriteResult.Written), await PlotImageExport.ExportAsync(view, path));
        return SKBitmap.Decode(path);
    }

    [AvaloniaFact]
    public async Task APngIsTheChartAtItsSizeWithTheLegendWhereItIs()
    {
        PlotViewModel plot = LowLine();
        (PlotView view, Window window) = Show(plot);
        using var closing = new Closing(window);
        using SKBitmap first = await PngOf(view);
        Assert.Equal((600, 400), (first.Width, first.Height));
        Rect topRight = LegendBox(view.SnrLegend);
        Assert.True(Near(first, topRight, LineColor) > 20, "no swatch where the legend is");
        Assert.True(Near(first, new Rect(0, view.Chart.RightToPixel(10) - 3, 600, 6), LineColor) > 200, "no line");

        // Dragged, it is drawn where it was put, and nowhere else.
        Point grab = Frames.InWindow(view.SnrLegend, window).Center;
        window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(grab + new Point(-300, 120), RawInputModifiers.LeftMouseButton);
        window.MouseUp(grab + new Point(-300, 120), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        using SKBitmap moved = await PngOf(view);
        Assert.True(Near(moved, LegendBox(view.SnrLegend), LineColor) > 20, "no swatch where the legend was dragged");
        Assert.Equal(0, Near(moved, topRight, LineColor));

        // Hidden, it is not drawn.
        plot.LegendVisible = false;
        Dispatcher.UIThread.RunJobs();
        using SKBitmap hidden = await PngOf(view);
        Assert.Equal(0, Near(hidden, LegendBox(view.SnrLegend), LineColor));
    }

    [AvaloniaFact]
    public async Task APngHoldsBothLegendsEachAtItsOwnCorner()
    {
        Color blue = Color.FromRgb(30, 90, 220);
        PlotViewModel plot = LowLine();
        plot.SetSeries(plot.Series
                           .Concat(new[]
                           {
                               PlotFixtures.Lock(1, "lock", 5, 1, new[] { 0.0, 2.0 }, new[] { 20.0, 20.0 })
                           })
                           .ToArray());
        plot.RecolorSeries(0, LineColor);
        plot.RecolorSeries(1, blue);
        (PlotView view, Window window) = Show(plot);
        using var closing = new Closing(window);
        using SKBitmap image = await PngOf(view);
        Rect framesync = LegendBox(view.FrameSyncLegend), snr = LegendBox(view.SnrLegend);
        Assert.True(framesync.Right < snr.Left, "the legends meet");
        Assert.True(Near(image, framesync, blue) > 20, "no Framesync swatch where its legend is");
        Assert.True(Near(image, snr, LineColor) > 20, "no SNR swatch where its legend is");
        // Each legend holds only its own metric's swatch.
        Assert.Equal(0, Near(image, framesync, LineColor));
        Assert.Equal(0, Near(image, snr, blue));
    }

    [AvaloniaFact]
    public async Task AnImageShowsOnlyWhatTheChartShows()
    {
        // A step from 10 to 90 halfway along, in green, and a flat red series at 50, hidden.
        Color red = Color.FromRgb(200, 0, 0);
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Snr(0, "step", 40, 0, 1, 0, new[] { 0.0, 0.99, 1.01, 2.0 }, new[] { 10.0, 10.0, 90.0, 90.0 }),
            PlotFixtures.Snr(1, "hidden", 40, 0, 2, 0, new[] { 0.0, 2.0 }, new[] { 50.0, 50.0 }),
        });
        plot.RecolorSeries(0, LineColor);
        plot.RecolorSeries(1, red);
        plot.SetRightMinOverride(0);
        plot.SetRightMaxOverride(100);
        plot.SetSeriesVisibleQuiet(1, false); plot.CommitAppearance();
        plot.LegendVisible = false;
        (PlotView view, Window window) = Show(plot);
        using var closing = new Closing(window);
        Rect Row(double value) => new(0, view.Chart.RightToPixel(value) - 3, 600, 6);

        using SKBitmap whole = await PngOf(view);
        Assert.True(Near(whole, Row(10), LineColor) > 100);
        Assert.True(Near(whole, Row(90), LineColor) > 100);
        Assert.Equal(0, Near(whole, new Rect(0, 0, 600, 400), red));   // hidden, so not in the image

        // Zoomed to the first half, the image is that half: the step's top is off the chart, as on screen.
        plot.SetXViewByUser(0.0, 0.9);
        Dispatcher.UIThread.RunJobs();
        using SKBitmap zoomed = await PngOf(view);
        Assert.True(Near(zoomed, Row(10), LineColor) > 100);
        Assert.Equal(0, Near(zoomed, Row(90), LineColor));

        // Shown again, the hidden series is drawn.
        plot.ResetXRange();
        plot.SetSeriesVisibleQuiet(1, true); plot.CommitAppearance();
        Dispatcher.UIThread.RunJobs();
        using SKBitmap both = await PngOf(view);
        Assert.True(Near(both, Row(50), red) > 100);
    }

    [AvaloniaFact]
    public async Task AnImageExportedJustAfterTheViewChangedIsLaidOutForTheNewView()
    {
        // A batch's export switches the recording shown and exports at once: the legend is already the new view's,
        // one row rather than three.
        double[] xs = { 0.0, 2.0 }, ys = { 10.0, 20.0 };
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Make(0, "a", MetricType.Snr, 40, 0, xs, ys, receiver: 1, channel: 0, source: 0),
            PlotFixtures.Make(1, "b", MetricType.Snr, 40, 0, xs, ys, receiver: 1, channel: 1, source: 0),
            PlotFixtures.Make(2, "c", MetricType.Snr, 40, 0, xs, ys, receiver: 1, channel: 2, source: 0),
            PlotFixtures.Make(3, "d", MetricType.Snr, 40, 0, xs, ys, receiver: 1, channel: 0, source: 1),
        });
        (PlotView view, Window window) = Show(plot);
        using var closing = new Closing(window);
        plot.SetVisibleSource(1);
        using SKBitmap atOnce = await PngOf(view);
        Dispatcher.UIThread.RunJobs();
        using SKBitmap settled = await PngOf(view);
        Assert.Equal(settled.Bytes, atOnce.Bytes);
    }

    [AvaloniaFact]
    public async Task TheCursorsCrosshairIsNotExported()
    {
        (PlotView view, Window window) = Show(LowLine());
        using var closing = new Closing(window);
        using SKBitmap before = await PngOf(view);
        window.MouseMove(Frames.InWindow(view, window).TopLeft + new Point(200, 150), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.Chart.CrosshairVisible);
        using SKBitmap during = await PngOf(view);
        Assert.Equal(before.Bytes, during.Bytes);
    }

    [AvaloniaFact]
    public async Task AnSvgAndAPdfAreTheChartsSizeAndAnyOtherNameIsAPdf()
    {
        PlotViewModel plot = LowLine();
        plot.Title = "Pass 3";
        (PlotView view, Window window) = Show(plot);
        string svg = TempPath(".svg"), pdf = TempPath(".PDF"), other = TempPath(".bogus");
        using var closing = new Closing(window);
        using var temp = new TempScope(svg, pdf, other + ".pdf");
        Assert.Equal((svg, ImageFormat.Svg, WriteResult.Written), await PlotImageExport.ExportAsync(view, svg));
        XElement root = XDocument.Load(svg).Root!;
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal(("600", "400"), ((string?)root.Attribute("width"), (string?)root.Attribute("height")));

        Assert.Equal((pdf, ImageFormat.Pdf, WriteResult.Written), await PlotImageExport.ExportAsync(view, pdf));
        string text = Encoding.Latin1.GetString(TempFiles.ReadAllBytes(pdf));
        Assert.StartsWith("%PDF-", text);
        Assert.Contains("/MediaBox [0 0 600 400]", text);   // the chart's size, in points
        Assert.Contains("/Title (Pass 3)", text);            // the plot's title, as the document's
        Assert.Contains("/Creator (tmDataQualityAnalyzer)", text);

        Assert.Equal((other + ".pdf", ImageFormat.Pdf, WriteResult.Written),
                     await PlotImageExport.ExportAsync(view, other));
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(TempFiles.ReadAllBytes(other + ".pdf")));
        Assert.False(File.Exists(other));
    }

    [AvaloniaFact]
    public async Task AnImageThatCannotBeWrittenIsAFailureWithItsReasonAndLeavesTheFileThereAsItWas()
    {
        (PlotView view, Window window) = Show(LowLine());
        using var closing = new Closing(window);
        string missing = Path.Combine(TempPath(""), "no-such-folder", "plot.png");
        (string file, ImageFormat format, WriteResult written) = await PlotImageExport.ExportAsync(view, missing);
        Assert.Equal((missing, ImageFormat.Png, false), (file, format, written.Ok));
        Assert.Contains("no-such-folder", written.Error);   // the system's own words, which name what is not there

        // A file another program holds is not written, says why, and keeps what it held: the image is drawn in memory
        // first, so nothing is opened (and emptied) until there is an image to put in it.
        string held = TempPath(".png");
        using var temp = new TempScope(held);
        File.WriteAllText(held, "the image that was there");
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            written = (await PlotImageExport.ExportAsync(view, held)).Written;
            Assert.False(written.Ok);
            Assert.False(string.IsNullOrWhiteSpace(written.Error));
        }
        Assert.Equal("the image that was there", File.ReadAllText(held));
    }

    [Theory]
    [InlineData("a.png", "a.png", ImageFormat.Png)]        [InlineData("a.PNG", "a.PNG", ImageFormat.Png)]
    [InlineData("a.Svg", "a.Svg", ImageFormat.Svg)]
    [InlineData("a.pdf", "a.pdf", ImageFormat.Pdf)]
    [InlineData("a.Pdf", "a.Pdf", ImageFormat.Pdf)]
    [InlineData("a.bogus", "a.bogus.pdf", ImageFormat.Pdf)]
    [InlineData("a", "a.pdf", ImageFormat.Pdf)]
    [InlineData("a.png.txt", "a.png.txt.pdf", ImageFormat.Pdf)]
    public void AnImagesNameDecidesItsFormat(string path, string file, ImageFormat format) =>
        Assert.Equal((file, format), ImageFiles.Resolve(path));

    // ---- the plot's CSV, both ways ----------------------------------------------------------------------------------

    private static string WriteCsv(string text) => TempFiles.WriteText("export", ".csv", text);

    private static string HeaderOf(string path) => TempFiles.ReadAllText(path).Split('\n')[0].TrimEnd('\r');

    [Fact]
    public void AnExportHoldsEverySeriesShownOrNotAndNothingToWriteWritesNoFile()
    {
        var plot = new PlotViewModel();
        PlotSeries missed = PlotFixtures.Missed(1, "Ch32", 32, 0, X2, new[] { 0.0, 1.0 });
        missed.Visible = false;
        plot.SetSeries(new[] { PlotFixtures.Lock(0, "Ch32", 32, 0, X2, new[] { 90.0, 95.0 }), missed });
        string path = TempPath(".csv"), none = TempPath(".csv");
        using var temp = new TempScope(path);
        Assert.True(plot.ExportCsv(path));
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),Ch32 Lock (%),Ch32 Accumulated Missed Frames", HeaderOf(path));
        byte[] everything = TempFiles.ReadAllBytes(path);

        // The CSV is the data, not the view (US6.1): the other metric in view, every series hidden, zoomed in,
        // it is the same file.
        plot.SetLockAxisView(LockAxisView.MissedFrames);
        plot.SetSeriesVisibleQuiet(0, false); plot.CommitAppearance();
        plot.SetSeriesVisibleQuiet(1, false); plot.CommitAppearance();
        plot.SetXViewByUser(0.2, 0.4);
        Assert.True(plot.ExportCsv(path));
        Assert.Equal(everything, TempFiles.ReadAllBytes(path));

        Assert.False(new PlotViewModel().ExportCsv(none));
        Assert.False(File.Exists(none));
        Assert.False(plot.ExportCsv(Path.Combine(TempPath(""), "no-such-folder", "x.csv")));
    }

    private static readonly double[] X2 = { 0.0, 1.0 };

    [Fact]
    public void ALaterSourcesColumnsAreQualifiedAndASourceCanBeExportedAlone()
    {
        var plot = new PlotViewModel();
        plot.SetSeries(new[]
        {
            PlotFixtures.Make(0, "Ch5", MetricType.FrameSyncLock, 5, 0, X2, X2),
            PlotFixtures.Make(1, "Ch5", MetricType.FrameSyncLock, 5, 1, X2, X2, source: 2),
        });
        string all = TempPath(".csv"), one = TempPath(".csv"), missing = TempPath(".csv");
        using var temp = new TempScope(all, one);
        Assert.True(plot.ExportCsv(all));
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),Ch5 Lock (%),S2| Ch5 Lock (%)", HeaderOf(all));
        Assert.True(plot.ExportCsv(one, 2));
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),S2| Ch5 Lock (%)", HeaderOf(one));
        Assert.False(plot.ExportCsv(missing, 7));
        Assert.False(File.Exists(missing));
        Assert.True(plot.ExportCsv(one, 0));   // the first source is a source like any other
        Assert.Equal("Time (DOY:HH:MM:SS.mmm),Ch5 Lock (%)", HeaderOf(one));

        // Read back, each series keeps its source, so it is written qualified again.
        var imported = new PlotViewModel();
        Assert.True(imported.LoadCsv(all));
        Assert.Equal(new[] { 0, 2 }, imported.Series.Select(s => s.SourceId));
        Assert.True(imported.ExportCsv(one));
        Assert.Equal(TempFiles.ReadAllBytes(all), TempFiles.ReadAllBytes(one));
    }

    [Theory]
    [MemberData(nameof(ExportsAsV214WroteThem))]
    public void EveryExportReadsBackAsItsSeriesAndExportsAgainByteForByte(string scenario, int length, string sha256)
    {
        _ = length;
        _ = sha256;
        PlotViewModel processed = Processed(scenario);
        string first = TempPath(".csv"), second = TempPath(".csv");
        using var temp = new TempScope(first, second);
        Assert.True(processed.ExportCsv(first));
        var imported = new PlotViewModel();
        Assert.True(imported.LoadCsv(first));
        Assert.Equal(processed.Series.Select(s => (s.Metric, s.Name, s.Visible, s.X.Length)),
                     imported.Series.Select(s => (s.Metric, s.Name, s.Visible, s.X.Length)));
        // The file holds each sample on the grid of its rate (every scenario is once a second), so the plot read
        // back starts on the whole second nearest the run's first sample, and ends within that second of the
        // run's end.
        Assert.InRange(imported.XMax, processed.XMax - 1.0, processed.XMax + 1.0);
        Assert.Equal(processed.FormatTime(0.5), imported.FormatTime(0));
        Assert.True(imported.ExportCsv(second));
        Assert.Equal(TempFiles.ReadAllBytes(first), TempFiles.ReadAllBytes(second));
    }

    private const string TwoStreams =
        "Time (DOY:HH:MM:SS.mmm),A Lock (%),A Accumulated Missed Frames,B Lock (%),40 - X L_RCVR1,40 - X R_RCVR1\r\n" +
        "001:23:59:59.000,90.000000,0.000000,80.000000,10.000000,20.000000\r\n" +
        "002:00:00:01.000,95.000000,1.000000,85.000000,11.000000,21.000000\r\n";

    [Fact]
    public void AnImportedPlotIsShownAsARunsWouldBe()
    {
        string path = WriteCsv(TwoStreams);
        using var temp = new TempScope(path);
        var plot = new PlotViewModel();
        plot.SetSeries(new[] { PlotFixtures.Lock(0, "earlier", 1, 0, X2, X2) });
        plot.ApplyBandZoom(0.2, 0.4);
        plot.ReadoutSeriesId = 0;
        int seriesChanged = 0, hasData = 0;
        plot.SeriesChanged += (_, _) => seriesChanged++;
        plot.PropertyChanged += (_, e) => hasData += e.PropertyName == nameof(PlotViewModel.HasData) ? 1 : 0;
        Assert.True(plot.LoadCsv(path));
        Assert.Equal(new[] { "A", "A", "B", "40 - X L_RCVR1", "40 - X R_RCVR1" }, plot.Series.Select(s => s.Name));
        // Shown at once: the chart, the legend and Export are told; the pin to a series now gone is dropped.
        Assert.Equal((1, 1), (seriesChanged, hasData));
        Assert.Null(plot.ReadoutSeriesId);
        Assert.All(plot.Series, s => Assert.True(s.SortedX));
        Assert.Equal((10.0, 25.0), (plot.RightMin, plot.RightMax));   // the SNR shown, to 5 dB
        // The clock is the file's: the second row is two seconds on, across midnight.
        Assert.Equal(new[] { 0.0, 2.0 }, plot.Series[0].X);
        Assert.Equal("001:23:59:59", plot.FormatTime(0));
        Assert.Equal("002:00:00:01", plot.FormatTime(2));
        Assert.Equal((0.0, 2.0), (plot.XViewMin, plot.XViewMax));
        Assert.False(plot.CanZoomBack);
        // Each Frame Sync Lock stream has its own order, shared by its two metrics, so its own color.
        Assert.Equal(plot.Series[0].StreamOrder, plot.Series[1].StreamOrder);
        Assert.NotEqual(plot.Series[0].StreamOrder, plot.Series[2].StreamOrder);
        Assert.Equal(plot.Series[0].Color, plot.Series[1].Color);
        Assert.NotEqual(plot.Series[0].Color, plot.Series[2].Color);
        Assert.Equal(40, plot.Series[3].StreamOrder);
        Assert.Equal((1, 0), (plot.Series[3].ReceiverIndex, plot.Series[3].ChannelIndex));
        Assert.Equal((1, 1), (plot.Series[4].ReceiverIndex, plot.Series[4].ChannelIndex));
        // The metric of the view in use is shown, the other hidden; SNR always.
        Assert.Equal(new[] { true, false, true, true, true }, plot.Series.Select(s => s.Visible));
        Assert.True(plot.CanSwitchViewMode);
        Assert.Equal(10.0, plot.Series[3].YMin);

        plot.SetLockAxisView(LockAxisView.MissedFrames);
        Assert.True(plot.LoadCsv(path));
        Assert.Equal(new[] { false, true, false, true, true }, plot.Series.Select(s => s.Visible));
    }

    [Theory]
    [InlineData("sample.ch10", "sample")]
    [InlineData("prn_testfile, sample.ch10", "prn_testfile, sample")]
    [InlineData("a.b.c", "a")]
    [InlineData("noextension", "noextension")]
    [InlineData(".hidden", "")]
    public void APlotTitleTakesTheFileNameUpToItsFirstDot(string fileName, string expected) =>
        Assert.Equal(expected, MainWindowViewModel.BaseName(fileName));

    public static IEnumerable<object[]> NotExports() => new[]
    {
        new object[] { "Day,Time,A Lock (%)\r\n001,00:00:00.000,90\r\n" },   // the legacy layout
        new object[] { "" },
        new object[] { "Time (DOY:HH:MM:SS.mmm),A Lock (%)\r\n" },           // a header and no data
        new object[] { "Time (DOY:HH:MM:SS.mmm),A Lock (%)\r\nnot a time,90\r\n" },
    };

    [Theory]
    [MemberData(nameof(NotExports))]
    public void AFileThatIsNotAnExportedCsvChangesNothing(string text)
    {
        string path = WriteCsv(text);
        try
        {
            var plot = new PlotViewModel();
            plot.SetSeries(new[] { PlotFixtures.Lock(0, "kept", 1, 0, X2, X2) });
            Assert.False(plot.LoadCsv(path));
            Assert.Equal("kept", Assert.Single(plot.Series).Name);
        }
        finally
        {
            TempFiles.Delete(path);
        }
        Assert.False(new PlotViewModel().LoadCsv(TempPath(".csv")));   // a missing file
    }

    [Fact]
    public void MalformedRowsAreSkippedWithAWarningThatCountsThem()
    {
        string path = WriteCsv("Time (DOY:HH:MM:SS.mmm),A Lock (%),B Lock (%)\r\n" +
                               "001:00:00:00.000,1,2\r\n001:00:00:01.000\r\n001:00:00:02.000,3,4\r\nbad,5,6\r\n" +
                               "001:00:00:03.000,7,8\r\n");
        using var temp = new TempScope(path);
        var plot = new PlotViewModel();
        var warnings = new List<string>();
        plot.Warning += (_, w) => warnings.Add(w);
        Assert.True(plot.LoadCsv(path));
        Assert.Equal(new[] { "Skipped 2 malformed row(s) while loading the CSV." }, warnings);
        Assert.Equal(3, plot.Series[0].X.Length);

        warnings.Clear();
        File.WriteAllText(path, TwoStreams);
        Assert.True(plot.LoadCsv(path));
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task ACsvIsReadOffTheUiThreadWithLoadingShownAndASecondRequestDropped()
    {
        string good = WriteCsv(TwoStreams), bad = WriteCsv("Day,Time\r\n");
        using var temp = new TempScope(good, bad);
        var plot = new PlotViewModel();
        var loading = new List<bool>();
        plot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlotViewModel.IsLoading)) loading.Add(plot.IsLoading);
        };
        Task<CsvLoad> first = plot.LoadCsvAsync(good);
        Assert.True(plot.IsLoading);
        Assert.Equal(CsvLoad.Dropped, await plot.LoadCsvAsync(good));
        Assert.Equal(CsvLoad.Loaded, await first);
        Assert.False(plot.IsLoading);
        Assert.Equal(new[] { true, false }, loading);
        Assert.Equal(5, plot.Series.Count);

        Assert.Equal(CsvLoad.Failed, await plot.LoadCsvAsync(bad));
        Assert.False(plot.IsLoading);
        Assert.Equal(5, plot.Series.Count);
    }

    // ---- the Export dialog's state ----------------------------------------------------------------------------------

    private sealed class FakeFiles : IDataFilePicker
    {
        public readonly List<(ExportKind Kind, string Current)> Saves = new();
        public string? Folder;
        public string? Answer;

        public Task<string?> OpenCsvAsync(string? folder)
        {
            Folder = folder;
            return Task.FromResult(Answer);
        }

        public Task<string?> SaveExportAsync(ExportKind kind, string current)
        {
            Saves.Add((kind, current));
            return Task.FromResult(Answer);
        }
    }

    [Fact]
    public void TheDialogStartsWithTheImageTickedAndEachRowFollowsItsBox()
    {
        var files = new FakeFiles();
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", files);
        Assert.Equal("Export", ExportViewModel.Title);
        Assert.Equal((true, false, false), (vm.ExportImage, vm.ExportData, vm.ExportLog));
        Assert.Equal((@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt"), (vm.ImagePath, vm.DataPath, vm.LogPath));
        Assert.Equal((true, false, false), (vm.BrowseImageCommand.CanExecute(null),
                                            vm.BrowseDataCommand.CanExecute(null),
                                            vm.BrowseLogCommand.CanExecute(null)));
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.ExportImage = false;
        vm.ExportLog = true;
        Assert.Equal((false, false, true), (vm.BrowseImageCommand.CanExecute(null),
                                            vm.BrowseDataCommand.CanExecute(null),
                                            vm.BrowseLogCommand.CanExecute(null)));
        vm.ExportData = true;
        Assert.True(vm.BrowseDataCommand.CanExecute(null));
        Assert.False(new ExportViewModel("a", "b", "c").BrowseImageCommand.CanExecute(null));   // no file dialogs
    }

    [Fact]
    public void EachRowsBoxAndPathSayTheyChangedSoExportAndBrowseAreAskedAgain()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles());
        var said = new List<string?>();
        vm.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        int[] asked = new int[4];   // Export, then Browse for the image, the data and the log
        vm.ExportCommand.CanExecuteChanged += (_, _) => asked[0]++;
        vm.BrowseImageCommand.CanExecuteChanged += (_, _) => asked[1]++;
        vm.BrowseDataCommand.CanExecuteChanged += (_, _) => asked[2]++;
        vm.BrowseLogCommand.CanExecuteChanged += (_, _) => asked[3]++;

        // browse: the Browse that follows the box, 0 for a path
        void Check(string property, Action change, int browse)
        {
            said.Clear();
            Array.Clear(asked);
            change();
            Assert.Contains(property, said);
            Assert.Contains(nameof(ExportViewModel.CanExport), said);
            Assert.True(asked[0] > 0, property + ": Export");
            if (browse > 0) Assert.True(asked[browse] > 0, property + ": Browse");
        }

        Check(nameof(ExportViewModel.ExportImage), () => vm.ExportImage = false, 1);
        Check(nameof(ExportViewModel.ExportData), () => vm.ExportData = true, 2);
        Check(nameof(ExportViewModel.ExportLog), () => vm.ExportLog = true, 3);
        Check(nameof(ExportViewModel.ImagePath), () => vm.ImagePath = "b.png", 0);
        Check(nameof(ExportViewModel.DataPath), () => vm.DataPath = "b.csv", 0);
        Check(nameof(ExportViewModel.LogPath), () => vm.LogPath = "b.txt", 0);
    }

    [Fact]
    public void ExportWaitsForATickedRowAndAPathForEach()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt");
        int changes = 0;
        vm.ExportCommand.CanExecuteChanged += (_, _) => changes++;
        vm.ImagePath = "";
        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.True(changes > 0);
        vm.ExportImage = false;
        Assert.False(vm.CanExport);   // nothing checked
        vm.ExportData = true;
        Assert.True(vm.CanExport);   // the data alone
        vm.DataPath = "";
        Assert.False(vm.CanExport);
        vm.ExportData = false;
        vm.ExportLog = true;
        Assert.True(vm.CanExport);   // the log alone
        vm.LogPath = "";
        Assert.False(vm.CanExport);
        vm.LogPath = @"C:\f\x.txt";
        vm.ExportImage = true;
        Assert.False(vm.CanExport);  // the image checked with no path
    }

    [Fact]
    public void ExportWaitsForAFullPathAndSaysSoAndSpacesAroundOneAreNotPartOfIt()
    {
        const string Note = "Each file needs a full path (a drive or share, a folder and a name).";
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", exists: _ => false);
        var said = new List<string?>();
        vm.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        Assert.Null(vm.PathNote);
        // A bare name would be written to whatever folder the process is in.
        foreach (string path in new[] { "a.png", @"f\a.png", @"\f\a.png", "C:a.png", "  ", "" })
        {
            vm.ImagePath = path;
            Assert.Equal((Note, false), (vm.PathNote, vm.CanExport));
        }
        Assert.Contains(nameof(ExportViewModel.PathNote), said);
        vm.ImagePath = @"  C:\f\b.png ";
        Assert.Equal((null, true), (vm.PathNote, vm.CanExport));
        // Only a checked row's path is asked for.
        vm.DataPath = "a.csv";
        vm.LogPath = "a.txt";
        Assert.Null(vm.PathNote);
        vm.ExportData = true;
        Assert.Equal(Note, vm.PathNote);
        vm.DataPath = @" C:\f\b.csv";
        vm.ExportLog = true;
        Assert.Equal(Note, vm.PathNote);
        vm.LogPath = @"C:\f\b.txt ";
        vm.ExportCommand.Execute(null);
        Assert.True(vm.Accepted);
        Assert.Equal((@"C:\f\b.png", @"C:\f\b.csv", @"C:\f\b.txt"), (vm.ImagePath, vm.DataPath, vm.LogPath));
    }

    [Fact]
    public async Task BrowseStartsAtTheRowsPathAndANameWithoutASuffixGetsTheRowsOwn()
    {
        var files = new FakeFiles();
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", files)
        {
            ExportData = true, ExportLog = true
        };
        files.Answer = @"C:\g\picture";
        await vm.BrowseImageCommand.ExecuteAsync(null);
        files.Answer = @"C:\g\numbers";
        await vm.BrowseDataCommand.ExecuteAsync(null);
        files.Answer = @"C:\g\words";
        await vm.BrowseLogCommand.ExecuteAsync(null);
        Assert.Equal(new[] { (ExportKind.Image, @"C:\f\a.png"), (ExportKind.Data, @"C:\f\a.csv"),
                             (ExportKind.Log, @"C:\f\a_log.txt") }, files.Saves);
        Assert.Equal((@"C:\g\picture.png", @"C:\g\numbers.csv", @"C:\g\words.txt"),
                     (vm.ImagePath, vm.DataPath, vm.LogPath));

        files.Answer = @"C:\g\plot.svg";
        await vm.BrowseImageCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\g\plot.svg", vm.ImagePath);   // a suffix chosen is kept
        files.Answer = null;
        await vm.BrowseImageCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\g\plot.svg", vm.ImagePath);   // canceled
    }

    [Fact]
    public void TheDefaultsAreThePlotsTitleInTheFolderGivenWithItsUnsafeCharactersReplaced()
    {
        Assert.Equal((Path.Combine("f", "Frame Sync_SNR Plot.png"), Path.Combine("f", "Frame Sync_SNR Plot.csv"),
                      Path.Combine("f", "Frame Sync_SNR Plot_log.txt")),
                     ExportViewModel.DefaultPaths("f", PlotViewModel.DefaultTitle));
        Assert.Equal(Path.Combine("f", "a_b_c_d_e_f_g_h_i_j.png"),
                     ExportViewModel.DefaultPaths("f", "a\\b/c:d*e?f\"g<h>i|j").Image);
        Assert.Equal(Path.Combine("f", "plot_log.txt"), ExportViewModel.DefaultPaths("f", "").Log);
    }

    [Fact]
    public void ExportAcceptsAndCancelDoesNot()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt");
        int closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        vm.CancelCommand.Execute(null);
        Assert.Equal((1, false), (closed, vm.Accepted));
        vm.ExportCommand.Execute(null);
        Assert.Equal((2, true), (closed, vm.Accepted));
    }

    [Fact]
    public async Task ExportSaysWhichFilesAreThereAndReplacesThemOnlyWhenAskedAgain()
    {
        var files = new FakeFiles();
        var there = new HashSet<string> { @"C:\f\a.png", @"C:\f\b.bmp.pdf", @"C:\f\a.csv", @"C:\g\chosen.png",
                                          @"C:\g\bare.png" };
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", files, exists: there.Contains);
        int closed = 0;
        var said = new List<string?>();
        vm.CloseRequested += (_, _) => closed++;
        vm.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        Assert.Equal((null, "Export"), (vm.ReplaceNote, vm.ExportText));

        vm.ExportCommand.Execute(null);
        Assert.Equal((0, false), (closed, vm.Accepted));
        Assert.Equal(("Already there: a.png. Choose Replace to write over it.", "Replace"),
                     (vm.ReplaceNote, vm.ExportText));
        Assert.Contains(nameof(ExportViewModel.ExportText), said);

        // A change to a row is another export, asked about again: the data's file is there too, the log's is not.
        vm.ExportData = true;
        Assert.Equal((null, "Export"), (vm.ReplaceNote, vm.ExportText));
        vm.ExportLog = true;
        vm.ExportCommand.Execute(null);
        Assert.Equal("Already there: a.png, a.csv. Choose Replace to write over them.", vm.ReplaceNote);

        // The image as it will be written: a suffix that is no image's gets ".pdf".
        vm.ExportData = false;
        vm.ImagePath = @"C:\f\b.bmp";
        vm.ExportCommand.Execute(null);
        Assert.Equal("Already there: b.bmp.pdf. Choose Replace to write over it.", vm.ReplaceNote);

        // A name chosen without a suffix gets one after the save dialog asked, so it is asked about here...
        files.Answer = @"C:\g\bare";
        await vm.BrowseImageCommand.ExecuteAsync(null);
        vm.ExportCommand.Execute(null);
        Assert.Equal("Already there: bare.png. Choose Replace to write over it.", vm.ReplaceNote);
        vm.ExportCommand.Execute(null);
        Assert.Equal((1, true), (closed, vm.Accepted));

        // ...and a whole name was asked about there.
        var browsed = new ExportViewModel(@"C:\f\a.png", "", "", files, exists: there.Contains);
        files.Answer = @"C:\g\chosen.png";
        await browsed.BrowseImageCommand.ExecuteAsync(null);
        browsed.ExportCommand.Execute(null);
        Assert.True(browsed.Accepted);
    }

    [AvaloniaFact]
    public void TheExportWindowShowsWhatItWouldReplaceAndNamesItsButtonForIt()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles(),
                                     exists: _ => true);
        var window = new ExportWindow { DataContext = vm };
        using var closing = new Closing(window);
        Frames.Shown(window);
        TextBlock note = window.FindControl<TextBlock>("ReplaceNote")!;
        Button export = window.FindControl<Button>("ExportButton")!;
        double before = window.Bounds.Height;
        Assert.Equal((false, "Export"), (note.IsVisible, (string?)export.Content));
        vm.ExportCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, vm.ReplaceNote, "Replace"), (note.IsVisible, note.Text, (string?)export.Content));
        Assert.True(note.Bounds.Height > 0 && window.Bounds.Height > before, "the window did not make room for it");
    }

    [Fact]
    public void ExportRunWhileUnavailableNeitherAcceptsNorCloses()
    {
        // The button is disabled, but a key or a test can still run the command: it checks its guard again.
        var vm = new ExportViewModel("", @"C:\f\a.csv", @"C:\f\a_log.txt");
        int closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        Assert.False(vm.ExportCommand.CanExecute(null));
        vm.ExportCommand.Execute(null);
        Assert.Equal((0, false), (closed, vm.Accepted));
    }

    // ---- the main window: Import CSV and Export ---------------------------------------------------------------------

    private sealed class FakeImages : IPlotImageExporter
    {
        public readonly List<string> Asked = new();
        public bool Fail;

        public Task<(string Path, ImageFormat Format, WriteResult Written)> ExportAsync(string path)
        {
            Asked.Add(path);
            (string file, ImageFormat format) = ImageFiles.Resolve(path);
            if (Fail) return Task.FromResult((file, format, new WriteResult("The disk is full.")));
            File.WriteAllText(file, "image");
            return Task.FromResult((file, format, WriteResult.Written));
        }
    }

    private static string[] LinesOf(MainWindowViewModel vm, int skip) =>
        vm.Log.Entries.Skip(skip).Select(e => e.Level + " " + e.Text).ToArray();

    [Fact]
    public async Task ImportCsvShowsTheFileTitledByItsNameAndSaysSo()
    {
        string path = WriteCsv(TwoStreams);
        using var temp = new TempScope(path);
        var vm = new MainWindowViewModel();
        int before = vm.Log.Entries.Count;
        await vm.ImportCsvAsync(path);
        string name = Path.GetFileName(path);
        Assert.Equal(new[] { "Info Importing CSV: " + name, "Success Imported CSV: " + name }, LinesOf(vm, before));
        Assert.Equal(5, vm.Plot.Series.Count);
        Assert.Equal(MainWindowViewModel.BaseName(name), vm.Plot.Title);
        Assert.Equal(("Imported " + name + ".", LogLevel.Success), (vm.Status, vm.StatusLevel));
        Assert.Equal(Path.GetDirectoryName(path), vm.FolderFor(FileDialog.ImportCsv));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ACsvThatIsNotAnExportIsAnErrorAndLeavesThePlotAsItWas()
    {
        string path = WriteCsv("Day,Time,A Lock (%)\r\n001,00:00:00.000,90\r\n");
        using var temp = new TempScope(path);
        var vm = new MainWindowViewModel();
        vm.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "earlier", 1, 0, X2, X2) });
        vm.Plot.Title = "earlier";
        int before = vm.Log.Entries.Count;
        await vm.ImportCsvAsync(path);
        string name = Path.GetFileName(path);
        string error = "ERROR: '" + name + "' is not a recognized CSV: neither an export of this application " +
                       "(a 'Time (DOY:HH:MM:SS.mmm)' column) nor an " +
                       "AV Phased Array Antenna log (the header 'Time, Name, Polarity, Stream 1, ...'), " +
                       "with data rows. Nothing was imported.";
        Assert.Equal(new[] { "Info Importing CSV: " + name, "Error " + error }, LinesOf(vm, before));
        Assert.Equal(error, vm.Status);
        Assert.True(vm.Plot.HasData);   // an import adds to the plot, so a file that is refused takes nothing away
        Assert.Equal("earlier", vm.Plot.Title);
    }

    [Fact]
    public async Task TwoExportedCsvsStackEachNamedForItsFileAndTheFirstIsNotReplaced()
    {
        string a = WriteCsv("Time (DOY:HH:MM:SS.mmm),Ch5 Lock (%)\r\n120:00:00:00.000,5\r\n120:00:00:01.000,6\r\n");
        string b = WriteCsv("Time (DOY:HH:MM:SS.mmm),Ch7 Lock (%)\r\n120:00:00:00.000,7\r\n120:00:00:01.000,8\r\n");
        using var temp = new TempScope(a, b);
        var vm = new MainWindowViewModel();
        await vm.ImportCsvAsync(a);
        string title = vm.Plot.Title;
        Assert.Equal(Path.GetFileNameWithoutExtension(a), title);   // the first, into an empty plot, titles it
        await vm.ImportCsvAsync(b);

        Assert.Equal(new[] { "Ch5", "Ch7" }, vm.Plot.Series.Select(s => s.Name.Replace(" Lock (%)", "")));
        Assert.Equal(title, vm.Plot.Title);
        Assert.Equal(new[] { Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b) },
                     vm.Plot.SourceList().Select(s => s.Label));
        // The same file again is not mistaken for the one already there: the second is named apart.
        await vm.ImportCsvAsync(a);
        Assert.Equal(3, vm.Plot.SourceList().Count);
        Assert.Equal(3, vm.Plot.SourceList().Select(s => s.Label).Distinct().Count());
    }

    [Fact]
    public void AnExportOfSeveralRecordingsIsNamedForItsFileAndEachOnesNumberWhetherItIsAddedOrStartsThePlot()
    {
        string path = WriteCsv("Time (DOY:HH:MM:SS.mmm),S3| Ch5 Lock (%),S5| Ch5 Lock (%)\r\n" +
                               "120:00:00:00.000,1,2\r\n120:00:00:01.000,3,4\r\n");
        string one =WriteCsv("Time (DOY:HH:MM:SS.mmm),Ch5 Lock (%)\r\n120:00:00:00.000,1\r\n120:00:00:01.000,3\r\n");
        using var temp = new TempScope(path, one);
        // Into an empty plot the recordings keep the file's own numbers, and are named as they are named when
        // added beside others.
        var plot = new PlotViewModel();
        Assert.True(plot.LoadCsv(path, sourceLabel: "batch"));
        Assert.Equal(new[] { (3, "batch, Source 3"), (5, "batch, Source 5") },
                     plot.SourceList().Select(s => (s.Id, s.Label)));

        // A file of one recording is named for the file alone, as it always was.
        var single = new PlotViewModel();
        Assert.True(single.LoadCsv(one, sourceLabel: "flight"));
        Assert.Equal(new[] { "flight" }, single.SourceList().Select(s => s.Label));
    }

    [Fact]
    public void AnExportOfSeveralRecordingsAddedToAPlotTakesTheNextFreeSourcesAndKeepsWhatWasThere()
    {
        // A batch's export: two recordings in one file, their columns qualified S3| and S5| (numbers the plot does not
        // hand out).
        string path = WriteCsv("Time (DOY:HH:MM:SS.mmm),S3| Ch5 Lock (%),S5| Ch5 Lock (%)\r\n" +
                               "120:00:00:00.000,1,2\r\n120:00:00:01.000,3,4\r\n");
        using var temp = new TempScope(path);
        var plot = new PlotViewModel();
        plot.SetSeries(new[] { PlotFixtures.Lock(0, "kept", 1, 0, X2, X2) });   // source 0
        Assert.True(plot.LoadCsv(path, sourceLabel: "batch", add: true));

        PlotSeries kept = Assert.Single(plot.Series, s => s.Name == "kept");
        Assert.Equal(0, kept.SourceId);
        Assert.Equal(new[] { 1, 2 },
                     plot.Series.Where(s => s.Name != "kept").Select(s => s.SourceId).OrderBy(i => i));
        Assert.Equal(new[] { (0, "Source 0"), (1, "batch, Source 3"), (2, "batch, Source 5") },
                     plot.SourceList().Select(s => (s.Id, s.Label)));
    }

    [Fact]
    public async Task ImportCsvAsksInTheLastFolderAndAnImportOfSkippedRowsWarnsBeforeItSucceeds()
    {
        string path = WriteCsv("Time (DOY:HH:MM:SS.mmm),A Lock (%)\r\n001:00:00:00.000,1\r\nbad\r\n" +
                               "001:00:00:01.000,2\r\n");
        using var temp = new TempScope(path);
        var files = new FakeFiles { Answer = path };
        var vm = new MainWindowViewModel(new MainWindowServices { Files = files });
        Assert.True(vm.ImportCsvCommand.CanExecute(null));
        Assert.False(new MainWindowViewModel().ImportCsvCommand.CanExecute(null));   // no file dialog
        int before = vm.Log.Entries.Count;
        await vm.ImportCsvCommand.ExecuteAsync(null);
        Assert.Null(files.Folder);   // nothing opened yet
        Assert.Equal(new[]
        {
            "Info Importing CSV: " + Path.GetFileName(path),
            "Warning Skipped 1 malformed row(s) while loading the CSV.",
            "Success Imported CSV: " + Path.GetFileName(path),
        }, LinesOf(vm, before));
        files.Answer = null;
        await vm.ImportCsvCommand.ExecuteAsync(null);
        Assert.Equal(Path.GetDirectoryName(path), files.Folder);
    }

    [Fact]
    public async Task WhileBusyNeitherImportNorExportStartsAndBothAreToldWhenItEnds()
    {
        string csv = WriteCsv(TwoStreams);
        using var temp = new TempScope(csv);
        // Configure Streams up over a plot that has data: Export must wait too, though there is data to export.
        var answer = new TaskCompletionSource<StreamsChoice?>();
        // Configure Streams is up: the run is parked there until answered
        var reached = new TaskCompletionSource();
        var vm = new MainWindowViewModel(new MainWindowServices
        {
            Configurator = FakeConfigurator.Waiting(answer.Task, () => reached.TrySetResult()),
            Files = new FakeFiles(), ExportDialog = new FakeExportDialog()
        });
        vm.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "earlier", 1, 0, X2, X2) });
        int import = 0, export = 0;
        vm.ImportCsvCommand.CanExecuteChanged += (_, _) => import++;
        vm.ExportCommand.CanExecuteChanged += (_, _) => export++;
        string recording = Repo.Prn;
        Task open = vm.LoadAsync(recording);
        // The run is parked at Configure Streams: its recording is read and the dialog is the one thing it waits
        // for. Waited for as that, not polled for a log line in a run that might have finished first (audit Q3).
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.True(vm.IsBusy);
        Assert.Equal(Path.GetDirectoryName(recording), vm.FolderFor(FileDialog.Open));   // where Open will start
        Assert.False(vm.ImportCsvCommand.CanExecute(null));
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.True((import, export) is ( > 0, > 0), $"told {import} and {export} times");
        int lines = vm.Log.Entries.Count;
        await vm.ImportCsvAsync(csv);   // ignored while busy
        Assert.Equal(lines, vm.Log.Entries.Count);

        answer.SetResult(null);
        await open;
        Assert.True(vm.ImportCsvCommand.CanExecute(null));
        Assert.True(vm.ExportCommand.CanExecute(null));
        Assert.True((import, export) is ( > 1, > 1), $"told {import} and {export} times");

        // A CSV being read keeps both waiting too.
        Task reading = vm.ImportCsvAsync(csv);
        Assert.True(vm.IsBusy);
        Assert.False(vm.ImportCsvCommand.CanExecute(null));
        await reading;
        Assert.True(vm.ImportCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExportIsOfferedWithDataAndProposesThePlotsTitleInTheLastFolder()
    {
        string csv = WriteCsv(TwoStreams);
        using var temp = new TempScope(csv);
        var dialog = new FakeExportDialog();
        var vm = new MainWindowViewModel(
            new MainWindowServices { ExportDialog = dialog, ImageExporter = new FakeImages() });
        Assert.False(vm.ExportCommand.CanExecute(null));
        int changes = 0;
        vm.ExportCommand.CanExecuteChanged += (_, _) => changes++;
        await vm.ImportCsvAsync(csv);
        Assert.True(vm.ExportCommand.CanExecute(null));
        Assert.True(changes > 0);
        Assert.False(new MainWindowViewModel().ExportCommand.CanExecute(null));
        var noDialog = new MainWindowViewModel();
        noDialog.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, X2, X2) });
        Assert.False(noDialog.ExportCommand.CanExecute(null));   // data, but no dialog to ask with

        int before = vm.Log.Entries.Count;
        await vm.ExportCommand.ExecuteAsync(null);   // canceled
        (string image, string data, string log) =
            ExportViewModel.DefaultPaths(Path.GetDirectoryName(csv)!, vm.Plot.Title);
        Assert.Equal((image, data, log), (dialog.Shown!.ImagePath, dialog.Shown.DataPath, dialog.Shown.LogPath));
        Assert.Equal(before, vm.Log.Entries.Count);

        var fresh = new MainWindowViewModel(new MainWindowServices { ExportDialog = dialog });
        fresh.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, X2, X2) });
        await fresh.ExportCommand.ExecuteAsync(null);
        Assert.Equal(ExportViewModel.DefaultPaths(AppContext.BaseDirectory, PlotViewModel.DefaultTitle).Image,
                     dialog.Shown!.ImagePath);

        // The root the application was handed is the folder it falls back to, not the process's own (audit S17).
        string root = Path.Combine(Path.GetTempPath(), "tmdq-approot");
        var rooted = new MainWindowViewModel(new MainWindowServices { ExportDialog = dialog, AppRoot = root });
        rooted.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, X2, X2) });
        await rooted.ExportCommand.ExecuteAsync(null);
        Assert.Equal(ExportViewModel.DefaultPaths(root, PlotViewModel.DefaultTitle).Image, dialog.Shown!.ImagePath);
    }

    [Fact]
    public async Task ExportProposesTheFolderItLastWroteToInThisSessionAndTheNext()
    {
        string csv = WriteCsv(TwoStreams), folder = TempPath(""), other = TempPath("");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(other);
        try
        {
            var dialog = new FakeExportDialog();
            var store = new PreferencesStore(new Preferences());
            var vm = new MainWindowViewModel(new MainWindowServices
            {
                ExportDialog = dialog, ImageExporter = new FakeImages(), Preferences = store
            });
            await vm.ImportCsvAsync(csv);
            Assert.Null(store.Current.Folders.Export);   // an import is not an export

            // The log alone, written into another folder than the CSV's: the next Export starts there, not in the
            // CSV's folder.
            (string image, string data, string log) = ExportViewModel.DefaultPaths(folder, vm.Plot.Title);
            await vm.ExportAsync(new ExportViewModel(image, data, log) { ExportImage = false, ExportLog = true });
            Assert.Equal(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar),
                         vm.FolderFor(FileDialog.Export));
            // Export's own folder, which Open's (where Export starts until it has written) does not stand in for;
            // Open's not moved.
            Assert.Equal((Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), (string?)null),
                         (store.Current.Folders.Export, store.Current.Folders.Open));
            await vm.ExportCommand.ExecuteAsync(null);   // canceled
            Assert.Equal((image, data, log), (dialog.Shown!.ImagePath, dialog.Shown.DataPath, dialog.Shown.LogPath));

            // The first file written names the folder: here the data, in another folder than the log.
            (_, string otherData, _) = ExportViewModel.DefaultPaths(other, vm.Plot.Title);
            await vm.ExportAsync(new ExportViewModel(image, otherData, log)
            {
                ExportImage = false, ExportData = true, ExportLog = true
            });
            Assert.Equal(Path.GetFullPath(other).TrimEnd(Path.DirectorySeparatorChar), vm.FolderFor(FileDialog.Export));

            // An export that wrote nothing leaves it where it was.
            string missing = Path.Combine(TempPath(""), "no-such-folder", "x.csv");
            await vm.ExportAsync(new ExportViewModel(image, missing, log) { ExportImage = false, ExportData = true });
            Assert.Equal(Path.GetFullPath(other).TrimEnd(Path.DirectorySeparatorChar), vm.FolderFor(FileDialog.Export));

            // Importing again moves Import CSV's folder, not Export's; and another session starts where Export last
            // wrote.
            await vm.ImportCsvAsync(csv);
            var next = new MainWindowViewModel(new MainWindowServices { ExportDialog = dialog, Preferences = store });
            next.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, X2, X2) });
            await next.ExportCommand.ExecuteAsync(null);
            Assert.Equal(ExportViewModel.DefaultPaths(other, next.Plot.Title).Image, dialog.Shown!.ImagePath);
        }
        finally
        {
            TempFiles.Delete(csv);
            foreach (string dir in new[] { folder, other })
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private const string ThreeSnrStreams =
        "Time (DOY:HH:MM:SS.mmm),A Lock (%),40 - X L_RCVR1,40 - X R_RCVR1,41 - Y L_RCVR2,42 - Z L_RCVR1\r\n" +
        "001:00:00:00.000,90.000000,10.000000,20.000000,30.000000,40.000000\r\n" +
        "001:00:00:01.000,95.000000,11.000000,21.000000,31.000000,41.000000\r\n";

    // The same file with its streams under other names, as a template that renames streams leaves them (and as v3.6's
    // Stream name box did): names that sort the other way round, one with the " - " the header's own id ends with and
    // digits.
    private const string ThreeNamedSnrStreams =
        "Time (DOY:HH:MM:SS.mmm),A Lock (%),40 - Zulu L_RCVR1,40 - Zulu R_RCVR1,41 - Pod 2 - left L_RCVR2," +
        "42 - Alpha L_RCVR1\r\n" +
        "001:00:00:00.000,90.000000,10.000000,20.000000,30.000000,40.000000\r\n" +
        "001:00:00:01.000,95.000000,11.000000,21.000000,31.000000,41.000000\r\n";

    [Fact]
    public void SnrStreamsOfAnyNameAreReadAsSnrOfTheirReceiversAndExportedInTheirPlaces()
    {
        string path = WriteCsv(ThreeSnrStreams), renamed = WriteCsv(ThreeNamedSnrStreams), again = TempPath(".csv");
        using var temp = new TempScope(path, renamed, again);
        var plot = new PlotViewModel();
        Assert.True(plot.LoadCsv(path));
        var before = plot.Series
                         .Select(s => (s.Metric, s.StreamOrder, s.ReceiverIndex, s.ChannelIndex,
                                       Y: string.Join(",", s.Y)))
                         .ToList();

        // Each column is SNR, of its stream and receiver, in its place, with its samples, whatever its stream is
        // called; and it exports under the names it came with, in the file's order.
        var imported = new PlotViewModel();
        Assert.True(imported.LoadCsv(renamed));
        Assert.Equal(new[] { "A", "40 - Zulu L_RCVR1", "40 - Zulu R_RCVR1", "41 - Pod 2 - left L_RCVR2",
                             "42 - Alpha L_RCVR1" },
                     imported.Series.Select(s => s.Name));
        Assert.Equal(before, imported.Series.Select(s => (s.Metric, s.StreamOrder, s.ReceiverIndex, s.ChannelIndex,
                                                          Y: string.Join(",", s.Y))));
        Assert.Equal("Pod 2 - left", PlotViewModel.SnrStreamName(imported.Series[3]));
        Assert.True(imported.ExportCsv(again));
        Assert.Equal(HeaderOf(renamed), HeaderOf(again));
    }

    [Fact]
    public async Task ExportWritesTheDataThenTheImageThenTheLogAndTheLogSaysWhere()
    {
        string csv = WriteCsv(TwoStreams), folder = TempPath("");
        Directory.CreateDirectory(folder);
        using var temp = new TempScope(csv, folder);
        var images = new FakeImages();
        var dialog = new FakeExportDialog
        {
            Answer = vm =>
            {
                vm.ExportData = true;
                vm.ExportLog = true;
                vm.ExportCommand.Execute(null);
            },
        };
        var vm = new MainWindowViewModel(new MainWindowServices { ExportDialog = dialog, ImageExporter = images });
        await vm.ImportCsvAsync(csv);
        (string image, string data, string log) = ExportViewModel.DefaultPaths(folder, vm.Plot.Title);
        var choice = new ExportViewModel(image, data, log) { ExportData = true, ExportLog = true };
        int before = vm.Log.Entries.Count;
        await vm.ExportAsync(choice);
        Assert.Equal(new[]
        {
            "Success Data exported to " + data,
            "Success Plot exported as PNG to " + image,
            "Success Log exported to " + log,
        }, LinesOf(vm, before));
        Assert.Equal(new[] { image }, images.Asked);
        Assert.Equal(("Exported data, plot image and log file.", LogLevel.Success), (vm.Status, vm.StatusLevel));

        // The data is the plot's own export.
        string again = TempPath(".csv");
        Assert.True(vm.Plot.ExportCsv(again));
        Assert.Equal(TempFiles.ReadAllBytes(again), TempFiles.ReadAllBytes(data));
        TempFiles.Delete(again);

        // The log is the sidebar's lines, CR LF, UTF-8 with no byte-order mark, a line end last; it says where the
        // data and the image went, since it is written after them.
        byte[] bytes = TempFiles.ReadAllBytes(log);
        Assert.NotEqual(0xEF, bytes[0]);
        string text = Encoding.UTF8.GetString(bytes);
        string[] lines = vm.Log.Entries.Take(vm.Log.Entries.Count - 1).Select(e => e.Line).ToArray();
        Assert.Equal(string.Join("\r\n", lines) + "\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.Contains("Plot exported as PNG to " + image, text);
    }

    /// <summary>A plot with one long series, so that writing it takes a good fraction of a second: ten million
    /// milliseconds' worth of rows would be needed to be sure, a million is enough to see the write has not finished
    /// by the time the call returns.</summary>
    private static PlotViewModel LongPlot()
    {
        const int points = 1_000_000;
        double[] x = new double[points], y = new double[points];
        for (int i = 0; i < points; i++)
        {
            x[i] = i * 0.001;
            y[i] = i % 100;
        }
        var plot = new PlotViewModel();
        plot.SetSeries(new[] { PlotFixtures.Lock(0, "long", 1, 0, x, y) });
        return plot;
    }

    /// <summary>The bytes of a file just written. A 20 MB file opened the moment its writer closed it has been refused
    /// with "being used by another process" (a scanner holds a new file for a moment, and held it longer on a loaded
    /// machine), which says nothing about what the export wrote: so try again for a few seconds, and let anything
    /// but a sharing refusal, or a refusal that lasts, fail.</summary>
    private static byte[] ReadWhenReleased(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (IOException) when (attempt < 50)
            {
                System.Threading.Thread.Sleep(100);
            }
        }
    }

    [Fact]
    public async Task TheDataIsWrittenOffTheCallingThreadFromWhatThePlotHeldWhenAsked()
    {
        string sync = TempPath(".csv"), viaTask = TempPath(".csv");
        using var temp = new TempScope(sync, viaTask);
        PlotViewModel plot = LongPlot();
        Assert.True(plot.ExportCsv(sync));

        // A plot is replaced once before the one that counts: the first replacement in a process is slow enough for the
        // pool thread to take the columns before it, and a late snapshot would then pass.
        PlotSeries[] other = { PlotFixtures.Lock(0, "other", 1, 0, new[] { 0.0 }, new[] { 1.0 }) };
        LongPlot().SetSeries(other);

        // Not written when the call returns (it would be, on the calling thread), and what is written is what
        // the plot held when it was asked, not what is left of it after: the plot is replaced before the await.
        Task<WriteResult> writing = plot.ExportCsvAsync(viaTask);
        Assert.False(writing.IsCompleted);
        plot.SetSeries(other);
        Assert.Equal(WriteResult.Written, await writing);
        Assert.Equal(ReadWhenReleased(sync), ReadWhenReleased(viaTask));

        // A refusal is the same one: no columns, no file, not written; and each comes with the core's reason, so
        // that a folder that is not there does not read as a full disk.
        string none = TempPath(".csv");
        Assert.Equal(new WriteResult("no columns to write"), await new PlotViewModel().ExportCsvAsync(none));
        Assert.False(File.Exists(none));
        WriteResult nowhere = await plot.ExportCsvAsync(Path.Combine(TempPath(""), "no-such-folder", "x.csv"));
        Assert.Equal("the file could not be created: no such file or directory", nowhere.Error);
        Assert.Equal(" (the file could not be created: no such file or directory)", nowhere.Suffix);
        Assert.Equal("", WriteResult.Written.Suffix);
        Assert.Equal(" (The disk is full)", new WriteResult("The disk is full. ").Suffix);
    }

    [Fact]
    public async Task TheWindowIsBusyWhileTheDataIsBeingWrittenAndTakesNoSecondExport()
    {
        string folder = TempPath("");
        Directory.CreateDirectory(folder);
        using var temp = new TempScope(folder);
        var vm = new MainWindowViewModel(
            new MainWindowServices { ExportDialog = new FakeExportDialog(), ImageExporter = new FakeImages() });
        vm.Plot.SetSeries(new[] { LongPlot().Series[0] });
        (string image, string data, string log) = ExportViewModel.DefaultPaths(folder, "long");
        var choice = new ExportViewModel(image, data, log)
        {
            ExportData = true, ExportImage = false, ExportLog = false
        };

        Task writing = vm.ExportAsync(choice);
        Assert.True(vm.IsBusy);
        Assert.Equal("Exporting data...", vm.Status);
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.False(vm.OpenCommand.CanExecute(null));
        await vm.ExportAsync(choice);          // ignored: it would write the same file at the same time
        Assert.True(vm.IsBusy);
        await writing;

        Assert.False(vm.IsBusy);
        Assert.True(vm.ExportCommand.CanExecute(null));
        Assert.Equal(("Exported data.", LogLevel.Success), (vm.Status, vm.StatusLevel));
        Assert.Equal(1, vm.Log.Entries.Count(e => e.Line.Contains("Data exported to", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AFailedExportSaysSoAndTheRestStillRun()
    {
        string csv = WriteCsv(TwoStreams), folder = TempPath("");
        Directory.CreateDirectory(folder);
        using var temp = new TempScope(csv, folder);
        var vm = new MainWindowViewModel(new MainWindowServices { ImageExporter = new FakeImages { Fail = true } });
        await vm.ImportCsvAsync(csv);
        string nowhere = Path.Combine(folder, "missing", "x");
        var choice = new ExportViewModel(nowhere + ".bogus", nowhere + ".csv", Path.Combine(folder, "log.txt"))
        {
            ExportData = true, ExportLog = true
        };
        int before = vm.Log.Entries.Count;
        await vm.ExportAsync(choice);
        Assert.Equal(new[]
        {
            // Each with its reason after the path: the core's for the data, the image writer's for the plot.
            "Error Error: Failed to export data to " + nowhere + ".csv" +
                " (the file could not be created: no such file or directory)",
            "Error Error: Failed to export plot to " + nowhere + ".bogus.pdf (The disk is full)",
            "Success Log exported to " + Path.Combine(folder, "log.txt"),
        }, LinesOf(vm, before));
        // One sentence for the bar: what was written, what was not, and where the reasons are.
        Assert.Equal(("Exported log file. Could not export data and plot image. See the log.", LogLevel.Warning),
                     (vm.Status, vm.StatusLevel));

        choice = new ExportViewModel("a.png", "a.csv", nowhere + ".txt") { ExportImage = false, ExportLog = true };
        before = vm.Log.Entries.Count;
        await vm.ExportAsync(choice);
        string logLine = Assert.Single(LinesOf(vm, before));
        Assert.StartsWith("Error Error: Failed to export log to " + nowhere + ".txt (", logLine);
        Assert.Contains("Could not find a part of the path", logLine);   // the system's reason, after the path
        Assert.Equal(("Could not export log file. See the log.", LogLevel.Error), (vm.Status, vm.StatusLevel));

        // With nothing to draw the image, it is a failure, not a success.
        var noImages = new MainWindowViewModel();
        await noImages.ImportCsvAsync(csv);
        before = noImages.Log.Entries.Count;
        await noImages.ExportAsync(new ExportViewModel(Path.Combine(folder, "n.png"), "n.csv", "n.txt"));
        Assert.Equal(new[] { "Error Error: Failed to export plot to " + Path.Combine(folder, "n.png") },
                     LinesOf(noImages, before));
        Assert.Equal("Could not export plot image. See the log.", noImages.Status);

        // Without data, nothing is written.
        var empty = new MainWindowViewModel(new MainWindowServices { ImageExporter = new FakeImages() });
        before = empty.Log.Entries.Count;
        await empty.ExportAsync(new ExportViewModel(Path.Combine(folder, "e.png"), "e.csv", "e.txt"));
        Assert.Equal(before, empty.Log.Entries.Count);
        // nothing said, nothing written
        Assert.Equal(("Open a Chapter 10 recording.", LogLevel.Info), (empty.Status, empty.StatusLevel));
        Assert.False(File.Exists(Path.Combine(folder, "e.png")));
    }

    [Fact]
    public async Task TheExportDialogsAnswerIsCarriedOut()
    {
        string csv = WriteCsv(TwoStreams);
        using var temp = new TempScope(csv);
        var images = new FakeImages();
        var dialog = new FakeExportDialog { Answer = vm => vm.ExportCommand.Execute(null) };
        var vm = new MainWindowViewModel(new MainWindowServices { ExportDialog = dialog, ImageExporter = images });
        await vm.ImportCsvAsync(csv);
        File.SetLastWriteTimeUtc(csv, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        int before = vm.Log.Entries.Count;
        await vm.ExportCommand.ExecuteAsync(null);
        // The dialog as it opens: the image alone. Only the image is written (the data's default name is the
        // imported file's own, which is left as it was).
        Assert.Equal(new[] { dialog.Shown!.ImagePath }, images.Asked);
        Assert.Equal(new[] { "Success Plot exported as PNG to " + dialog.Shown.ImagePath }, LinesOf(vm, before));
        Assert.Equal(csv, dialog.Shown.DataPath);
        Assert.Equal(2020, File.GetLastWriteTimeUtc(csv).Year);
        Assert.False(File.Exists(dialog.Shown.LogPath));
        TempFiles.Delete(ImageFiles.Resolve(dialog.Shown.ImagePath).Path);
    }

    // ---- the windows ------------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void TheExportWindowHasItsThreeRowsAndEachFollowsItsBox()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles());
        var window = new ExportWindow { DataContext = vm };
        using var closing = new Closing(window);
        Frames.Shown(window);
        Assert.Equal("Export", window.Title);
        Assert.Equal((560.0, false), (window.Width, window.CanResize));
        Assert.Equal(new[] { "Export Plot Image", "Export Data (CSV)", "Export Log (Text)" },
                     window.GetLogicalDescendants().OfType<HeaderedContentControl>().Select(h => (string)h.Header!));
        Assert.Equal(new[] { "Export Image", "Export Data", "Export Log" },
                     window.GetLogicalDescendants().OfType<CheckBox>().Select(c => (string)c.Content!));
        TextBox image = window.FindControl<TextBox>("ImagePathBox")!,
                data = window.FindControl<TextBox>("DataPathBox")!,
                log = window.FindControl<TextBox>("LogPathBox")!;
        Button export = window.FindControl<Button>("ExportButton")!;
        Assert.Equal((@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt"), (image.Text, data.Text, log.Text));
        Assert.Equal((true, false, false), (image.IsEnabled, data.IsEnabled, log.IsEnabled));
        Assert.Equal((true, false, false), (window.FindControl<Button>("ImageBrowse")!.IsEffectivelyEnabled,
                                            window.FindControl<Button>("DataBrowse")!.IsEffectivelyEnabled,
                                            window.FindControl<Button>("LogBrowse")!.IsEffectivelyEnabled));
        Assert.True(export.IsDefault);
        Assert.True(window.FindControl<Button>("CancelButton")!.IsCancel);
        Assert.True(export.IsEffectivelyEnabled);

        window.FindControl<CheckBox>("DataBox")!.IsChecked = true;
        window.FindControl<CheckBox>("ImageBox")!.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, true), (vm.ExportImage, vm.ExportData));
        Assert.Equal((false, true), (image.IsEnabled, data.IsEnabled));
        // Each Browse is its row's, and follows its box.
        Button imageBrowse = window.FindControl<Button>("ImageBrowse")!,
               dataBrowse = window.FindControl<Button>("DataBrowse")!;
        Assert.Equal((vm.BrowseImageCommand, vm.BrowseDataCommand, vm.BrowseLogCommand),
                     (imageBrowse.Command, dataBrowse.Command, window.FindControl<Button>("LogBrowse")!.Command));
        Assert.Equal((false, true), (imageBrowse.IsEffectivelyEnabled, dataBrowse.IsEffectivelyEnabled));
        data.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", vm.DataPath);
        Assert.False(export.IsEffectivelyEnabled);
        TextBlock pathNote = window.FindControl<TextBlock>("PathNote")!;
        Assert.Equal((true, vm.PathNote), (pathNote.IsVisible, pathNote.Text));
    }

    [Fact]
    public void TheDataRowCannotBeTickedWhenThePlotHoldsNothingToWrite()
    {
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles(),
                                     dataAvailable: false);
        Assert.False(vm.DataAvailable);
        vm.ExportData = true;
        Assert.False(vm.ExportData);
        Assert.False(vm.BrowseDataCommand.CanExecute(null));
        Assert.True(vm.CanExport);   // the image, checked at first, still exports

        vm.ExportLog = true;   // the other rows are not affected
        Assert.True(vm.ExportLog);
        Assert.True(new ExportViewModel("a", "b", "c").DataAvailable);
    }

    [AvaloniaFact]
    public void TheExportWindowDisablesTheDataBoxAndSaysWhyWhenThereIsNothingToWrite()
    {
        var window = new ExportWindow
        {
            DataContext = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles(),
                                              dataAvailable: false)
        };
        Frames.Shown(window);
        Assert.False(window.FindControl<CheckBox>("DataBox")!.IsEnabled);
        Assert.True(window.FindControl<TextBlock>("DataUnavailableNote")!.IsVisible);
        window.Close();

        var normal = new ExportWindow
        {
            DataContext = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt", new FakeFiles())
        };
        using var closing = new Closing(normal);
        Frames.Shown(normal);
        Assert.True(normal.FindControl<CheckBox>("DataBox")!.IsEnabled);
        Assert.False(normal.FindControl<TextBlock>("DataUnavailableNote")!.IsVisible);
    }

    [AvaloniaFact]
    public void TheExportDialogClosesOnExportAndOnCancel()
    {
        var owner = new Window { Width = 400, Height = 300 };
        using var closing = new Closing(owner);
        owner.Show();
        var dialog = new WindowExportDialog(owner);
        var vm = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt");
        Task shown = dialog.ShowAsync(vm);
        Dispatcher.UIThread.RunJobs();
        var window = Assert.IsType<ExportWindow>(Assert.Single(owner.OwnedWindows));
        Assert.True(window.IsDialog);
        Assert.Same(vm, window.DataContext);   // the host gives the window its view model (Modal)
        vm.ExportCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.IsCompleted, "the Export dialog is still open.");
        Assert.True(vm.Accepted);

        var canceled = new ExportViewModel(@"C:\f\a.png", @"C:\f\a.csv", @"C:\f\a_log.txt");
        shown = dialog.ShowAsync(canceled);
        Dispatcher.UIThread.RunJobs();
        canceled.CancelCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.IsCompleted, "the Export dialog is still open after Cancel.");
        Assert.False(canceled.Accepted);
    }

    [AvaloniaFact]
    public async Task LoadingIsShownOverTheChartWhileACsvIsRead()
    {
        string path = WriteCsv(TwoStreams);
        using var temp = new TempScope(path);
        var plot = new PlotViewModel();
        (PlotView view, Window window) = Show(plot);
        using var closing = new Closing(window);
        Assert.False(view.LoadingLabel.IsVisible);
        // Shown as the read starts; the read's end cannot reach the UI thread until its jobs run.
        Task<CsvLoad> load = plot.LoadCsvAsync(path);
        Assert.True(view.LoadingLabel.IsVisible);
        view.UpdateLayout();
        Assert.Equal("Loading...", ((TextBlock)view.LoadingLabel.Child!).Text);
        Assert.False(view.LoadingLabel.IsHitTestVisible);
        Rect label = Frames.InWindow(view.LoadingLabel, window), chart = Frames.InWindow(view, window);
        Assert.Equal(chart.Center.X, label.Center.X, 0);
        Assert.Equal(chart.Center.Y, label.Center.Y, 0);
        Assert.Equal(CsvLoad.Loaded, await load);
        Dispatcher.UIThread.RunJobs();
        Assert.False(view.LoadingLabel.IsVisible);
    }
}
