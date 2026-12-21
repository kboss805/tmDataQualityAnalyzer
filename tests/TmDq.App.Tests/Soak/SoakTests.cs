using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Streams;
using TmDq.App.Models.Templates;
using TmDq.App.Platform;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Plot;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// The side-by-side soak (plan step 5.2): every run in <c>Soak/soak.json</c> processed as the application processes
/// it, its CSV export compared byte for byte with what v2.14.2 exported for the same run (the
/// manifest's <c>qt</c> block, recorded by a throwaway harness that drove v2.14.2's own pieces). Since 3.4.0 the
/// export puts each column on the clock rounded to its sample rate, so the block holds v2.14.2's cells with their
/// times on that grid: all 34 runs were exported by the core before the change (each identical to v2.14.2's) and
/// after it, every column compared value for value (40 files), and the hashes re-recorded from the new export.
/// <para>
/// A DQM/DQE run (version 4.0) has nothing of v2.14.2's to match: its <c>expected</c> block is this application's
/// export, pinned once its values were checked another way, which the block's <c>source</c> names. A run on the DQE
/// twin of a recording (<c>twinOf</c>) is checked on every run against the run it names, made on the original
/// (<see cref="TwinAgreesWithItsOriginalAsync"/>).
/// </para>
/// <para>
/// Explicit: most runs read recordings that are not committed (the full recordings, gigabytes, and the local ones
/// under tests/data), so the tests are listed but not run unless asked for, and a missing recording fails rather than
/// skips. <c>eng\run_soak.ps1</c> runs them, one process a run. With <c>TMDQ_SOAK_OUT</c> set each run also writes
/// its CSV, a 1600 x 900 image of its plot in the light theme and <c>result.json</c> (the CSV's length and SHA-256, the
/// time the run took, the process's peak working set, the log) to a folder of its own there; <c>TMDQ_SOAK_ONLY</c>
/// (run names, comma separated) narrows the runs listed.
/// </para>
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class SoakTests
{
    public SoakTests() => NativeCore.EnsureLoaded();

    public static string ManifestPath => Path.Combine(Repo.Root, "tests", "TmDq.App.Tests", "Soak", "soak.json");

    private static JsonArray LoadRuns() => JsonNode.Parse(File.ReadAllText(ManifestPath))!["runs"]!.AsArray();

    public static IEnumerable<object[]> Runs()
    {
        string[] only = (Environment.GetEnvironmentVariable("TMDQ_SOAK_ONLY") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries);
        return LoadRuns().Select(r => (string)r!["name"]!)
                         .Where(n => only.Length == 0 || only.Contains(n))
                         .Select(n => new object[] { n });
    }

    [AvaloniaTheory(Explicit = true)]
    [MemberData(nameof(Runs))]
    public async Task EachRunExportsTheCsvV214Exported(string name)
    {
        JsonObject run = LoadRuns().Single(r => (string)r!["name"]! == name)!.AsObject();
        string? outRoot = Environment.GetEnvironmentVariable("TMDQ_SOAK_OUT");
        string dir = outRoot is { Length: > 0 } ? Path.Combine(outRoot, name) : TempFiles.NewPath("soak");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);

        using var themeScope = ThemeScope.Apply(false);
        var view = new PlotView { Width = 1600, Height = 900 };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight };
        var configurator = new SoakConfigurator(run);
        var vm = new MainWindowViewModel(new MainWindowServices
        {
            Configurator = configurator, ImageExporter = new PlotViewImageExporter(view), AppRoot = Repo.Root
        });
        view.Plot = vm.Plot;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var result = new JsonObject();
        string links = TempFiles.NewPath("soak-links");
        try
        {
            if (run.ContainsKey("template"))
            {
                ProcessingTemplate? template =
                    vm.ReadTemplate(Path.Combine(Path.GetDirectoryName(ManifestPath)!, (string)run["template"]!));
                Assert.NotNull(template);
                Directory.CreateDirectory(links);
                string[] recordings =
                    run["recordings"]!.AsArray().Select(r => BatchRecording(run, (string)r!, links)).ToArray();
                var clock = Stopwatch.StartNew();
                await vm.RunBatchAsync(template, recordings, dir, reuseAppearance: true);
                result["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3);
            }
            else
            {
                await vm.LoadAsync(Data((string)run["recording"]!));
                result["seconds"] = Math.Round(configurator.Clock!.Elapsed.TotalSeconds, 3);
                result["calibrationFailed"] = configurator.CalibrationFailed;
                string csv = Path.Combine(dir, name + ".csv");
                vm.Plot.ExportCsv(csv);
                Dispatcher.UIThread.RunJobs();
                await PlotImageExport.ExportAsync(view, Path.Combine(dir, name + ".png"));
            }
        }
        finally
        {
            window.Close();
            if (Directory.Exists(links)) Directory.Delete(links, recursive: true);
        }

        var files = new JsonObject();
        foreach (string csv in Directory.GetFiles(dir, "*.csv").OrderBy(f => f, StringComparer.Ordinal))
        {
            byte[] bytes = File.ReadAllBytes(csv);
            files[Path.GetFileName(csv)] =
                new JsonArray((long)bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
        result["files"] = files;
        result["peakWorkingSetMb"] = Math.Round(Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0, 1);
        result["log"] = new JsonArray(configurator.Log.Concat(vm.Log.Entries.Select(e => e.Level + " " + e.Text))
                                                   .Select(l => (JsonNode)l!).ToArray());
        File.WriteAllText(Path.Combine(dir, "result.json"),
                          result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // A DQM/DQE twin's run is checked against its original's, as processed here, before its bytes are.
        if (run["twinOf"] is JsonObject twinOf)
            await TwinAgreesWithItsOriginalAsync(name, dir, twinOf);

        // What v2.14.2 wrote for this run, file by file; or, for a run v2.14.2 could not make (DQM/DQE, version 4.0),
        // the export this application made once its values were checked another way (the block's source says how).
        bool fromQt = run["qt"] is not null;
        JsonObject? reference = (fromQt ? run["qt"] : run["expected"])?["files"]?.AsObject();
        Assert.True(reference is not null, $"{name}: the manifest holds no result for this run");
        Assert.True(reference!.Count > 0, $"{name}: the manifest's expected block holds no file; this run wrote " +
                                          files.ToJsonString());
        Assert.Equal(reference.Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal), files.Select(f => f.Key));
        foreach ((string file, JsonNode? expected) in reference)
        {
            JsonArray mine = files[file]!.AsArray();
            Assert.True(((long)expected![0]!, (string)expected[1]!) == ((long)mine[0]!, (string)mine[1]!),
                        $"{name}/{file}: {(long)mine[0]!} bytes, SHA-256 {(string)mine[1]!}; " +
                        (fromQt ? "the Qt application wrote " : "the manifest expects ") +
                        $"{(long)expected[0]!} bytes, {(string)expected[1]!}");
        }
        if (outRoot is not { Length: > 0 }) Directory.Delete(dir, recursive: true);
    }

    /// <summary>A BEP above this is a dip: the twin's good blocks read 1e-8, and a window holding one missed block's
    /// bits reads far above it (half its payload in errors).</summary>
    private const double TwinDipBep = 1e-6;

    /// <summary>
    /// The DQE twin (<c>eng\make_dqe_twin.ps1</c>) against the recording it was made from: the run named by
    /// <c>twinOf</c> is processed here too, and its export must be v2.14.2's (its <c>qt</c> block) before it is
    /// compared. The twin copies every other packet as recorded, so every other column must be the original's, cell
    /// for cell. Each of its DQM/DQE streams wraps a stream of the original whose blocks are good exactly where their
    /// bits were in frame sync lock, so window for window: lock % under 100 is a BEP dip; lock % at 100 is the one good
    /// BEP, or a dip spilled from a window beside it (a damaged block's bits reach a block either side of the bits out
    /// of lock); no lock % is no
    /// BEP, but for the twin's last window after a dip: the recording ends out of lock, Frame Sync gives its last
    /// partial window no value, and DQM/DQE counts the bits it holds as missed blocks (0.5).
    /// </summary>
    private static async Task TwinAgreesWithItsOriginalAsync(string name, string dir, JsonObject twinOf)
    {
        string originalName = (string)twinOf["run"]!;
        JsonObject original = LoadRuns().Single(r => (string)r!["name"]! == originalName)!.AsObject();
        string csv = Path.Combine(dir, originalName + ".original");
        var vm = new MainWindowViewModel(new MainWindowServices
        {
            Configurator = new SoakConfigurator(original),
            ImageExporter = new PlotViewImageExporter(new PlotView()),
            AppRoot = Repo.Root,
        });
        await vm.LoadAsync(Data((string)original["recording"]!));
        vm.Plot.ExportCsv(csv);
        Dispatcher.UIThread.RunJobs();
        byte[] bytes = File.ReadAllBytes(csv);
        JsonArray qt = original["qt"]!["files"]![originalName + ".csv"]!.AsArray();
        Assert.True(((long)qt[0]!, (string)qt[1]!) ==
                    (bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()),
                    $"{name}: {originalName}, the original's run, did not export what v2.14.2 exported");

        string[][] orig = ReadCells(csv);
        string[][] twin = ReadCells(Path.Combine(dir, name + ".csv"));
        Assert.Equal(orig.Length, twin.Length);
        int[] beps = Enumerable.Range(0, twin[0].Length)
                               .Where(c => twin[0][c].EndsWith(" BEP", StringComparison.Ordinal)).ToArray();
        Assert.True(beps.Length > 0 && beps[0] > 0, $"{name}: no BEP column");
        var dqeColumns = new HashSet<int>(beps.Concat(beps.Select(c => c + 1)));
        for (int r = 1; r < orig.Length; r++)
        {
            Assert.Equal(orig[r].Length, twin[r].Length);
            for (int c = 0; c < orig[r].Length; c++)
            {
                if (!dqeColumns.Contains(c))
                    Assert.True(orig[r][c] == twin[r][c],
                                $"{name}, row {r} ({orig[r][0]}), {orig[0][c]}: {twin[r][c]}, not {orig[r][c]}");
            }
        }
        foreach (int bep in beps)
            BepFollowsLock(name, orig, twin, bep);
    }

    /// <summary>One DQM/DQE stream of a twin against the Frame Sync stream it wraps, in the same place in the
    /// original's export: the rules <see cref="TwinAgreesWithItsOriginalAsync"/> gives, window for window.</summary>
    private static void BepFollowsLock(string name, string[][] orig, string[][] twin, int bep)
    {
        string label = twin[0][bep][..^" BEP".Length];
        Assert.Equal(label + " Lock (%)", orig[0][bep]);
        Assert.Equal((label + " Accumulated Estimated Bit Errors", label + " Accumulated Missed Frames"),
                     (twin[0][bep + 1], orig[0][bep + 1]));
        string good = twin.Skip(1).Select(r => r[bep]).Where(c => c.Length > 0 && Value(c) <= TwinDipBep)
                          .GroupBy(c => c, StringComparer.Ordinal).OrderByDescending(g => g.Count()).First().Key;
        int lastBep = Array.FindLastIndex(twin, r => r[bep].Length > 0);
        int dips = 0, clean = 0;
        double total = 0;
        for (int r = 1; r < orig.Length; r++)
        {
            string at = $"{name}, {label}, row {r} ({orig[r][0]})";
            string lock_ = orig[r][bep], b = twin[r][bep];
            if (lock_.Length == 0)
            {
                bool lastAfterDip = r == lastBep && orig[r - 1][bep].Length > 0 && Value(orig[r - 1][bep]) < 100.0;
                Assert.True(b.Length == 0 || (lastAfterDip && Value(b) == 0.5),
                            $"{at}: BEP {b} where the original has no lock %");
            }
            else if (Value(lock_) < 100.0)
            {
                dips++;
                Assert.True(Value(b) > TwinDipBep, $"{at}: lock {lock_}% but BEP {b}");
            }
            else
            {
                // A block is damaged when any of its bits is out of lock, so a dip reaches a block either side of
                // the bits out of lock: into the window after, or back into the one before.
                bool Dips(int row) => row >= 1 && row < orig.Length && orig[row][bep].Length > 0 &&
                                      Value(orig[row][bep]) < 100.0;
                bool spilled = Dips(r - 1) || Dips(r + 1);
                if (b == good) clean++;
                Assert.True(b == good || (spilled && Value(b) > TwinDipBep),
                            $"{at}: lock 100% but BEP {b} (the good value is {good})");
            }
            if (twin[r][bep + 1].Length > 0)
            {
                Assert.True(Value(twin[r][bep + 1]) >= total, $"{at}: the estimated bit errors went down");
                total = Value(twin[r][bep + 1]);
            }
        }
        Assert.True(dips > 0 && clean > 0,
                    $"{name}, {label}: {dips} dips and {clean} clean windows; a check needs both");
    }

    /// <summary>A CSV export's cells, row by row. No name in the twin runs needs quoting, and none is quoted.</summary>
    private static string[][] ReadCells(string csv)
    {
        string[] lines = File.ReadAllLines(csv);
        Assert.DoesNotContain(lines[0], "\"", StringComparison.Ordinal);
        return lines.Select(l => l.Split(',')).ToArray();
    }

    private static double Value(string cell) => double.Parse(cell, CultureInfo.InvariantCulture);

    /// <summary>A recording under tests/data; a missing one fails, never skips.</summary>
    private static string Data(string relative)
    {
        string path = Path.Combine(Repo.Root, "tests", "data", relative);
        Assert.True(File.Exists(path),
                    $"the soak needs {path}, which is not on this machine " +
                    "(the full and local recordings are not committed)");
        return path;
    }

    /// <summary>
    /// A batch's recording: one under tests/data, or a name the run's <c>aliases</c> gives to one. A batch exports a
    /// CSV per recording, named after it, so the runs v2.14.2 made over copies of one recording need those copies'
    /// names; the copies themselves were dropped from tests/data, and each name is made here, in
    /// <paramref name="links"/>, as a hard link to the recording it names (a copy where the two are on different
    /// volumes).
    /// </summary>
    private static string BatchRecording(JsonObject run, string name, string links)
    {
        if (run["aliases"]?[name] is not JsonNode target) return Data(name);
        string source = Data((string)target!);
        string path = Path.Combine(links, name);
        if (!CreateHardLinkW(path, source, IntPtr.Zero)) File.Copy(source, path);
        return path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    private static string Settings(string relative) => Path.Combine(Repo.Root, "settings", relative);

    /// <summary>
    /// Configure Streams as the user would leave it for a run: the real dialog's view model over the recording, each
    /// of the run's channels set up and checked as its setup dialog's OK leaves it (with Apply Calibration's
    /// calibration, extracted by the real Extract Calibration view model, where the run has one), then Process. What
    /// it hands back is what <see cref="DialogConfigurator"/> hands back.
    /// </summary>
    private sealed class SoakConfigurator : IStreamConfigurator
    {
        private readonly JsonObject _run;

        public SoakConfigurator(JsonObject run) => _run = run;

        /// <summary>Started when Process is pressed, where the v2.14.2 harness started its clock.</summary>
        public Stopwatch? Clock { get; private set; }

        public bool CalibrationFailed { get; private set; }

        public List<string> Log { get; } = new();

        public async Task<StreamsChoice?> ConfigureAsync(string path, Ch10File file)
        {
            var dialog = new ConfigureStreamsViewModel(path, file, null, null, Repo.Root)
            {
                LegacyChapter10 = !(bool)_run["swapBytes"]!
            };
            foreach (JsonNode? node in _run["streams"]!.AsArray())
            {
                JsonObject s = node!.AsObject();
                StreamRowViewModel row = dialog.Rows.Single(r => r.Setup.PcmChannelId == (int)s["channel"]!);
                if ((string)s["mode"]! == "dqe")
                {
                    row.Setup = DqeSetup(row.Setup, s);
                    continue;
                }
                StreamMode mode = (string)s["mode"]! == "snr" ? StreamMode.ReceiverChannelInfo
                                                              : StreamMode.FrameSyncLock;
                string receiverParams = (string)s["receiverParams"]!;
                StreamSetup setup = row.Setup with
                {
                    Process = true,
                    Mode = mode,
                    SettingsMode = mode,
                    Configured = true,
                    SyncPattern = (string)s["pattern"]!,
                    SyncMask = (string)s["mask"]!,
                    BitsInMinorFrame = (int)s["bits"]!,
                    Randomized = (bool)s["randomized"]!,
                    Inverted = (bool)s["inverted"]!,
                    DataRateMbps = (double)s["dataRateMbps"]!,
                    SamplePeriod = Period((string)s["period"]!),
                    PolarityIndex = (int)s["polarity"]!,
                    SlopeIndex = (int)s["slope"]!,
                    ScaleDdBPerV = (double)s["scale"]!,
                    NumReceivers = (int)s["receivers"]!,
                    ReceiverChannels = (int)s["channels"]!,
                    ReceiverParamsToml = receiverParams.Length == 0 ? string.Empty : Settings(receiverParams),
                };
                if (s["calibration"] is JsonObject cal)
                    setup = await CalibratedAsync(setup, cal, dialog.TimeChannelId, !dialog.LegacyChapter10);
                row.Setup = setup;
            }
            Assert.True(dialog.CanProcess, "Configure Streams would not process: " + dialog.WhyNotProcess);
            dialog.ProcessCommand.Execute(null);
            Assert.True(dialog.Accepted);
            Clock = Stopwatch.StartNew();
            return new StreamsChoice(dialog.ToRunRequest(), dialog.Setups, dialog.TimeChannelIndex);
        }

        /// <summary>A DQM/DQE stream (version 4.0) as its dialog's OK leaves it: the mode, the sync word, the payload
        /// size, Invert Data, the data rate and the period; the row's frame sync, and the mode it belongs to, as the
        /// recording gave them (<see cref="StreamRules.Accept"/>).</summary>
        private static StreamSetup DqeSetup(StreamSetup row, JsonObject s) =>
            row with
            {
                Process = true,
                Mode = StreamMode.DqmDqe,
                Configured = true,
                DqeSyncWord = (string)s["syncWord"]!,
                DqePayloadBits = (int)s["payloadBits"]!,
                Inverted = (bool)s["inverted"]!,
                DataRateMbps = (double)s["dataRateMbps"]!,
                SamplePeriod = Period((string)s["period"]!),
            };

        private static SamplePeriod Period(string period) => period switch
        {
            "1s" => SamplePeriod.OneSecond,
            "100ms" => SamplePeriod.HundredMilliseconds,
            _ => SamplePeriod.TenMilliseconds,
        };

        /// <summary>Apply Calibration: the Extract Calibration dialog over the setup as it stands, its clips set, the
        /// calibration recording chosen, and OK keeping what it extracted.</summary>
        private async Task<StreamSetup> CalibratedAsync(StreamSetup s, JsonObject cal, int timeChannelId,
                                                        bool swapBytes)
        {
            var calibrationBase = new CalibrationBase(timeChannelId, s.PcmChannelId,
                                                      s.SyncPattern.Trim().ToUpperInvariant(),
                                                      s.SyncMask.Trim().ToUpperInvariant(), s.BitsInMinorFrame,
                                                      s.Randomized, s.Inverted, s.DataRateMbps, swapBytes,
                                                      s.ReceiverParamsToml, s.NumReceivers, s.ReceiverChannels);
            var extract = new ExtractCalibrationViewModel(calibrationBase, Repo.Root, Settings((string)cal["steps"]!))
            {
                ClipStart = (decimal)(double)cal["clipStart"]!,
                ClipEnd = (decimal)(double)cal["clipEnd"]!,
            };
            await extract.LoadCalibrationAsync(Data((string)cal["recording"]!));
            if (extract.Extraction is { } running) await running;
            Log.Add("CAL " + extract.CalStatus);
            if (!extract.CanAccept)
            {
                CalibrationFailed = true;
                return s;
            }
            extract.OkCommand.Execute(null);
            return s with
            {
                Calibration = extract.Profiles,
                CalCh10Path = extract.CalPath,
                StepTomlPath = extract.StepPath,
                ClipStartSec = extract.ClipStartSec,
                ClipEndSec = extract.ClipEndSec,
            };
        }
    }
}
