using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Dialogs;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// What is remembered between sessions (plan step 4.8): the preferences file, the recent-files rules, and the main
/// window's view model keeping each preference.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class PreferencesTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("prefs");

    public PreferencesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);


    // ---- the recent files ----------------------------------------------------------------------------------------

    [Fact]
    public void ARecentFileGoesFirstOnceAndTheListKeepsFive()
    {
        IReadOnlyList<string> files = Array.Empty<string>();
        foreach (string f in new[] { "a", "b", "c", "d", "e", "f" }) files = RecentFiles.Add(files, f);
        Assert.Equal(new[] { "f", "e", "d", "c", "b" }, files);
        Assert.Equal(new[] { "c", "f", "e", "d", "b" }, RecentFiles.Add(files, "c"));
        // Windows paths are not case-sensitive: "C" is the entry "c", moved first in its new spelling (v2.x kept
        // both).
        Assert.Equal(new[] { "C", "f", "e", "d", "b" }, RecentFiles.Add(files, "C"));
        Assert.Equal(new[] { @"c:\X.ch10", @"C:\y.ch10" },
                     RecentFiles.Add(new[] { @"C:\x.ch10", @"C:\y.ch10" }, @"c:\X.ch10"));
        Assert.Equal(new[] { "b", "d" }, RecentFiles.Prune(new[] { "", "b", "x", "d" }, f => f != "x"));
        Assert.Equal(5, RecentFiles.Prune(new[] { "1", "2", "3", "4", "5", "6" }, _ => true).Count);
    }

    [Theory]
    [InlineData("flight.ch10", true, false)]
    [InlineData("FLIGHT.CH10", true, false)]
    [InlineData("flight.c10", true, false)]
    [InlineData("FLIGHT.C10", true, false)]
    [InlineData("flight.10", false, false)]
    [InlineData("export.csv", true, true)]
    [InlineData("EXPORT.CSV", true, true)]
    [InlineData("notes.txt", false, false)]
    [InlineData("archive.csv.zip", false, false)]
    [InlineData("", false, false)]
    public void ARecordingOrAnExportedCsvIsOpenedByItsSuffix(string path, bool supported, bool csv)
    {
        Assert.Equal(supported, RecentFiles.IsSupported(path));
        Assert.Equal(csv, RecentFiles.IsCsv(path));
    }

    // ---- the preferences file ------------------------------------------------------------------------------------

    private string Folder(string name)
    {
        string folder = Path.Combine(_dir, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void TheV2SettingsFileIsLeftAloneAndTheFirstRunStartsFromTheDefaults()
    {
        // v3.0.x imported v2.x's INI file on the first run; from v3.1.0 it is not read, and not touched.
        string folder = Folder("first");
        string ini = Path.Combine(folder, "tmDataQualityAnalyzer.ini");
        const string v2 = "[General]\r\nTheme=light\r\nSidebarVisible=false\r\nLegendVisible=false\r\n";
        File.WriteAllText(ini, v2);
        PreferencesStore store = PreferencesStore.Load(folder);
        Assert.Equal(new Preferences(), store.Current);
        Assert.True(File.Exists(Path.Combine(folder, PreferencesStore.FileName)), "the defaults were not written");
        Assert.Equal(v2, File.ReadAllText(ini));
    }

    [Fact]
    public void WithNothingToReadThePreferencesAreTheDefaultsAndWritten()
    {
        string folder = Path.Combine(_dir, "fresh");   // not even the folder exists
        PreferencesStore store = PreferencesStore.Load(folder);
        Assert.Equal(new Preferences(), store.Current);
        Assert.Equal(("dark", true, true, true),
                     (store.Current.Theme, store.Current.IsDark, store.Current.SidebarVisible,
                      store.Current.LegendVisible));
        Assert.True(File.Exists(Path.Combine(folder, PreferencesStore.FileName)));

        // A file that cannot be read is the defaults; so are keys it lacks, and a null where a value belongs.
        string bad = Folder("bad");
        File.WriteAllText(Path.Combine(bad, PreferencesStore.FileName), "{ not json");
        Assert.Equal(new Preferences(), PreferencesStore.Load(bad).Current);
        string partial = Folder("partial");
        File.WriteAllText(Path.Combine(partial, PreferencesStore.FileName),
                          "{\"SidebarVisible\": false, \"Theme\": null, \"RecentFiles\": null, \"Folders\": null}");
        Assert.Equal(new Preferences { SidebarVisible = false }, PreferencesStore.Load(partial).Current);
        Assert.NotNull(PreferencesStore.Load(partial).Current.Folders);
        // A file with no keys at all (one written before each preference existed) is every default, the two that
        // default to true included: the source-generated serializer once read a missing key as false.
        string empty = Folder("empty");
        File.WriteAllText(Path.Combine(empty, PreferencesStore.FileName), "{}");
        Assert.Equal((true, true), (PreferencesStore.Load(empty).Current.SidebarVisible,
                                    PreferencesStore.Load(empty).Current.LegendVisible));
        Assert.Equal(new Preferences(), PreferencesStore.Load(empty).Current);
        string holes = Folder("holes");
        File.WriteAllText(Path.Combine(holes, PreferencesStore.FileName),
                          "{\"RecentFiles\": [null, \"C:\\\\a.ch10\"]}");
        // an entry that is null skipped
        Assert.Equal(new[] { @"C:\a.ch10" }, PreferencesStore.Load(holes, _ => true).Current.RecentFiles);
        string nulls = Folder("nulls");
        File.WriteAllText(Path.Combine(nulls, PreferencesStore.FileName), "null");
        Assert.Equal(new Preferences(), PreferencesStore.Load(nulls).Current);
    }

    [Fact]
    public void ARecentFileOnAnotherMachineIsKeptWithoutBeingLookedFor()
    {
        // Asking a machine that is not there took the start of the application with it.
        string folder = Folder("remote"), here = Path.Combine(folder, "here.ch10");
        File.WriteAllText(here, "");
        string share = @"\\tmdq-no-such-machine.invalid\share\flight.ch10";
        string gone = Path.Combine(folder, "gone.ch10");
        string json = System.Text.Json.JsonSerializer.Serialize(new[] { share, gone, here });
        File.WriteAllText(Path.Combine(folder, PreferencesStore.FileName), "{\"RecentFiles\": " + json + "}");
        Assert.Equal(new[] { share, here }, PreferencesStore.Load(folder).Current.RecentFiles);
    }

    [Fact]
    public void APreferencesFilePastTheSizeLimitIsTheDefaults()
    {
        string folder = Folder("large"), file = Path.Combine(folder, PreferencesStore.FileName);
        const string light = "{\"Theme\": \"light\"}";
        File.WriteAllText(file, light.PadRight(PreferencesStore.MaxBytes));
        Assert.False(PreferencesStore.Load(folder).Current.IsDark);
        File.WriteAllText(file, light.PadRight(PreferencesStore.MaxBytes + 1));
        Assert.Equal(new Preferences(), PreferencesStore.Load(folder).Current);
    }

    [Fact]
    public void EveryChangeIsWrittenAtOnceAndOnlyAChange()
    {
        string folder = Folder("writes");
        PreferencesStore store = PreferencesStore.Load(folder, _ => true);
        string file = Path.Combine(folder, PreferencesStore.FileName);
        var folders = new FileDialogFolders
        {
            Open = @"D:\open", ImportCsv = @"D:\import", Export = @"D:\export", SaveTemplate = @"D:\save",
            BatchTemplate = @"D:\template", BatchRecordings = @"D:\recordings", BatchOutput = @"D:\output",
        };
        store.Update(p => p with
        {
            RecentFiles = new[] { @"C:\a.ch10" }, LastCalibrationFolder = @"D:\cal", Folders = folders
        });
        Preferences reread = PreferencesStore.Load(folder, _ => true).Current;
        Assert.Equal(new[] { @"C:\a.ch10" }, reread.RecentFiles);
        Assert.Equal(@"D:\cal", reread.LastCalibrationFolder);
        Assert.Equal(folders, reread.Folders);   // each dialog's own, by name

        // The same preferences again are not written (a copy of the list is the same list).
        File.SetLastWriteTimeUtc(file, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        store.Update(p => p with { RecentFiles = p.RecentFiles.ToList() });
        Assert.Equal(new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(file));

        // A folder that cannot be written keeps the change for the session.
        string blocker = Path.Combine(_dir, "a file");
        File.WriteAllText(blocker, "");
        var unwritable = new PreferencesStore(new Preferences(), Path.Combine(blocker, PreferencesStore.FileName));
        unwritable.Update(p => p with { Theme = Preferences.LightTheme });
        Assert.Equal("light", unwritable.Current.Theme);
        var memory = new PreferencesStore(new Preferences());
        memory.Update(p => p with { SidebarVisible = false });
        Assert.False(memory.Current.SidebarVisible);
    }

    [Fact]
    public void TheFileAndTheMarkerAreNamedAsEveryUsersFolderAlreadyHasThem()
    {
        // Compared with the constants elsewhere, so a rename would pass: these are what exists on disk already. A
        // different file name starts every user from the defaults, and a different marker turns every portable copy
        // into an installed one.
        Assert.Equal(("preferences.json", "portable"), (PreferencesStore.FileName, PreferencesStore.PortableMarker));
        string app = Folder("named-app"), appData = Folder("named-appdata");
        Assert.Equal(Path.Combine(appData, "tmDataQualityAnalyzer"), PreferencesStore.FolderFor(app, appData));
    }

    [Fact]
    public void APortableCopyKeepsItsPreferencesBesideItself()
    {
        string app = Folder("app"), appData = Folder("appdata");
        Assert.Equal(Path.Combine(appData, "tmDataQualityAnalyzer"), PreferencesStore.FolderFor(app, appData));
        File.WriteAllText(Path.Combine(app, PreferencesStore.PortableMarker), "");
        Assert.Equal(Path.Combine(app, "tmDataQualityAnalyzer"), PreferencesStore.FolderFor(app, appData));
    }

    [Fact]
    public void PreferencesAreEqualByWhatTheyHold()
    {
        var a = new Preferences { RecentFiles = new[] { "x" } };
        Assert.Equal(a, a with { RecentFiles = new List<string> { "x" } });
        Assert.Equal(a.GetHashCode(), (a with { RecentFiles = new List<string> { "x" } }).GetHashCode());
        Assert.NotEqual(a, a with { RecentFiles = new[] { "y" } });
        Assert.NotEqual(a, a with { Theme = "light" });
        Assert.NotEqual(a, a with { SidebarVisible = false });
        Assert.NotEqual(a, a with { LegendVisible = false });
        Assert.NotEqual(a, a with { LastFolder = "f" });
        Assert.NotEqual(a, a with { LastCalibrationFolder = "f" });
        Assert.NotEqual(a, a with { Folders = new FileDialogFolders { Export = "f" } });
        Assert.Equal(a, a with { Folders = new FileDialogFolders() });
        Assert.False(a.Equals(null));
        Assert.False(new Preferences { Theme = "light" }.IsDark);
        Assert.True(new Preferences { Theme = "anything" }.IsDark);   // all but "light" is dark, as v2.x read it
    }

    [Fact]
    public void EachDialogsFolderIsReadAndSetByItsOwnName()
    {
        var folders = new FileDialogFolders();
        FileDialog[] all = Enum.GetValues<FileDialog>();
        foreach (FileDialog d in all) folders = folders.With(d, d.ToString());
        Assert.Equal(all.Select(d => d.ToString()), all.Select(d => folders[d]));
        Assert.Equal(new FileDialogFolders
        {
            Open = "Open", ImportCsv = "ImportCsv", Export = "Export", SaveTemplate = "SaveTemplate",
            BatchTemplate = "BatchTemplate", BatchRecordings = "BatchRecordings", BatchOutput = "BatchOutput",
            FrameSyncFile = "FrameSyncFile", ReceiverParamsFile = "ReceiverParamsFile", StepFile = "StepFile",
            CalibrationRecording = "CalibrationRecording",
        }, folders);
        Assert.Throws<ArgumentOutOfRangeException>(() => folders[(FileDialog)99]);
        Assert.Throws<ArgumentOutOfRangeException>(() => folders.With((FileDialog)99, "x"));
    }

    [Fact]
    public void ADialogNotUsedYetStartsWhereTheOneItFollowsWasElseInTheFolderItHadBefore()
    {
        var store = new PreferencesStore(
            new Preferences { LastFolder = @"C:\shared", LastCalibrationFolder = @"C:\cal" });
        var folders = new DialogFolders(store);
        // Nothing used yet: the main window's seven in the folder they shared, the calibration recording in the one it
        // kept, Configure Streams' others the platform's choice (theirs lasted one dialog).
        string shared = @"C:\shared";
        Assert.Equal(new[] { shared, shared, shared, shared, shared, shared, shared, null, null, null, @"C:\cal" },
                     Enum.GetValues<FileDialog>().Select(d => folders.FolderFor(d)));

        // Save Template and the batch's template each start where the other was, until used themselves.
        folders.Remember(FileDialog.SaveTemplate, @"C:\saved");
        Assert.Equal((@"C:\saved", @"C:\saved"),
                     (folders.FolderFor(FileDialog.SaveTemplate), folders.FolderFor(FileDialog.BatchTemplate)));
        folders.Remember(FileDialog.BatchTemplate, @"C:\batch");
        Assert.Equal((@"C:\saved", @"C:\batch", @"C:\batch"),
                     (folders.FolderFor(FileDialog.SaveTemplate), folders.FolderFor(FileDialog.BatchTemplate),
                      folders.FolderFor(FileDialog.BatchRecordings)));
        var fresh = new DialogFolders();
        fresh.Remember(FileDialog.BatchTemplate, @"C:\batch");
        Assert.Equal(@"C:\batch", fresh.FolderFor(FileDialog.SaveTemplate));

        // The calibration recording's own folder from before comes before the step file's; with neither, the step
        // file's.
        folders.Remember(FileDialog.StepFile, @"C:\steps");
        Assert.Equal(@"C:\cal", folders.FolderFor(FileDialog.CalibrationRecording));
        fresh.Remember(FileDialog.StepFile, @"C:\steps");
        Assert.Equal(@"C:\steps", fresh.FolderFor(FileDialog.CalibrationRecording));
        folders.RememberFolderOf(FileDialog.CalibrationRecording, @"C:\recordings\cal.ch10");
        Assert.Equal(@"C:\recordings", folders.FolderFor(FileDialog.CalibrationRecording));
        Assert.Equal(new[] { FileDialog.StepFile }, DialogFolders.Follows(FileDialog.CalibrationRecording));
        Assert.Empty(DialogFolders.Follows(FileDialog.FrameSyncFile));

        // Where the dialog it follows was chosen in this same step, not remembered yet: before what that dialog was
        // last used in and the folder shared before, after the dialog's own.
        folders.Remember(FileDialog.BatchRecordings, @"C:\last recordings");
        Assert.Equal(@"C:\picked", folders.FolderFor(FileDialog.BatchOutput, followedNow: @"C:\picked"));
        Assert.Equal(@"C:\last recordings", folders.FolderFor(FileDialog.BatchOutput));
        Assert.Equal(@"C:\picked", new DialogFolders(store).FolderFor(FileDialog.Export, followedNow: @"C:\picked"));
        folders.Remember(FileDialog.BatchOutput, @"C:\out");
        Assert.Equal(@"C:\out", folders.FolderFor(FileDialog.BatchOutput, followedNow: @"C:\picked"));
        var keptCal = new DialogFolders(new PreferencesStore(new Preferences { LastCalibrationFolder = @"C:\cal" }));
        Assert.Equal(@"C:\cal", keptCal.FolderFor(FileDialog.CalibrationRecording, followedNow: @"C:\picked"));
        Assert.Equal(@"C:\recordings", DialogFolders.FolderOf(@"C:\recordings\cal.ch10"));
        Assert.Equal(Path.Combine(Environment.CurrentDirectory, "recordings"),
                     DialogFolders.FolderOf(Path.Combine("recordings", "cal.ch10")));

        // Neither folder from before is written again.
        Assert.Equal((@"C:\shared", @"C:\cal"), (store.Current.LastFolder, store.Current.LastCalibrationFolder));
    }

    // ---- the main window keeps each preference --------------------------------------------------------------------

    private static readonly FileDialog[] MainWindowDialogs =
    {
        FileDialog.Open, FileDialog.ImportCsv, FileDialog.Export, FileDialog.SaveTemplate, FileDialog.BatchTemplate,
        FileDialog.BatchRecordings, FileDialog.BatchOutput,
    };

    [Fact]
    public async Task EachFileDialogStartsWhereItWasLastUsedAndUsingOneNeverMovesAnother()
    {
        // From the one folder every dialog shared before each kept its own: each starts there until it is used.
        string legacy = Folder("legacy");
        var store = new PreferencesStore(new Preferences { LastFolder = legacy });
        var picker = new FakeRecordingPicker(Repo.Prn);
        var vm = new MainWindowViewModel(new MainWindowServices
        {
            Configurator = FakeConfigurator.Canceled(), Preferences = store, Picker = picker
        });
        Assert.All(MainWindowDialogs, d => Assert.Equal(legacy, vm.FolderFor(d)));

        // A recording that cannot be read, and a CSV that is not one the application reads, move nothing.
        string elsewhere = Folder("elsewhere"), bad = Path.Combine(elsewhere, "bad.ch10");
        string junk = Path.Combine(elsewhere, "junk.csv");
        File.WriteAllText(bad, "not a recording");
        File.WriteAllText(junk, "not,a\nrecognized,file\n");
        await vm.LoadAsync(bad);
        await vm.ImportCsvAsync(junk);
        Assert.Equal((legacy, legacy), (vm.FolderFor(FileDialog.Open), vm.FolderFor(FileDialog.ImportCsv)));
        Assert.Equal(new FileDialogFolders(), store.Current.Folders);

        // Open asks in its folder, and its recording's folder is Open's from then on, once it was read (Configure
        // Streams canceled after it does not take it back): Export follows it until it has written.
        await vm.OpenCommand.ExecuteAsync(null);
        string recordings = Path.GetDirectoryName(Repo.Prn)!;
        Assert.Equal(new[] { legacy }, picker.Folders);
        Assert.Equal((recordings, legacy, recordings),
                     (vm.FolderFor(FileDialog.Open), vm.FolderFor(FileDialog.ImportCsv),
                      vm.FolderFor(FileDialog.Export)));
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(new[] { legacy, recordings }, picker.Folders);

        // An import moves Import CSV's, and not Open's.
        string csvs = Folder("csvs"), csv = Path.Combine(csvs, "export.csv");
        vm.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, new[] { 0.0, 1.0 }, new[] { 50.0, 60.0 }) });
        Assert.True(vm.Plot.ExportCsv(csv));
        await vm.ImportCsvAsync(csv);
        Assert.Equal((recordings, csvs), (vm.FolderFor(FileDialog.Open), vm.FolderFor(FileDialog.ImportCsv)));
        Assert.Equal(recordings, vm.FolderFor(FileDialog.Export));   // Open's before Import CSV's
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(recordings, picker.Folders[^1]);   // Open starts where it was, not where the CSV came from

        // Kept between sessions, each its own; the shared folder is no longer written.
        var next = new MainWindowViewModel(new MainWindowServices { Preferences = store });
        Assert.Equal((recordings, csvs, legacy),
                     (next.FolderFor(FileDialog.Open), next.FolderFor(FileDialog.ImportCsv),
                      store.Current.LastFolder));
        Assert.Equal(new FileDialogFolders { Open = recordings, ImportCsv = csvs }, store.Current.Folders);

        // Export follows Import CSV when Open was never used; with nothing used and nothing shared, each is the
        // platform's choice.
        var importOnly = new MainWindowViewModel(
            new MainWindowServices { Preferences = new PreferencesStore(new Preferences()) });
        Assert.All(MainWindowDialogs, d => Assert.Null(importOnly.FolderFor(d)));
        await importOnly.ImportCsvAsync(csv);
        Assert.Equal((csvs, (string?)null),
                     (importOnly.FolderFor(FileDialog.Export), importOnly.FolderFor(FileDialog.Open)));
    }

    [Fact]
    public async Task TheMainWindowRemembersItsFoldersItsRecentFilesAndItsChoices()
    {
        var store = new PreferencesStore(new Preferences
        {
            LastFolder = @"C:\before", LegendVisible = false, Theme = "light", SidebarVisible = false
        });
        var vm = new MainWindowViewModel(
            new MainWindowServices { Configurator = FakeConfigurator.Canceled(), Preferences = store });
        Assert.Equal((@"C:\before", false, false, false),
                     (vm.FolderFor(FileDialog.Open), vm.Plot.LegendVisible, vm.IsDarkTheme, vm.SidebarVisible));

        // A recording joins Recent Files once its channels are read, even when Configure Streams is then canceled, by
        // its full path however it was named.
        await vm.LoadAsync(Path.Combine(Path.GetDirectoryName(Repo.Prn)!, ".", Path.GetFileName(Repo.Prn)));
        Assert.Equal(new[] { Repo.Prn }, vm.RecentFiles);
        Assert.Equal(Path.GetDirectoryName(Repo.Prn), store.Current.Folders.Open);
        Assert.Equal(new[] { Repo.Prn }, store.Current.RecentFiles);

        // A file that is not a recording does not.
        string notRecording = Path.Combine(_dir, "not.ch10");
        File.WriteAllText(notRecording, "no");
        await vm.LoadAsync(notRecording);
        Assert.Equal(new[] { Repo.Prn }, vm.RecentFiles);

        // An imported CSV does, once it is read; a CSV that is not an export does not.
        vm.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, new[] { 0.0, 1.0 }, new[] { 50.0, 60.0 }) });
        string csv = Path.Combine(_dir, "export.csv"), bad = Path.Combine(_dir, "bad.csv");
        Assert.True(vm.Plot.ExportCsv(csv));
        File.WriteAllText(bad, "Day,Time\n1,2\n");
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        await vm.ImportCsvAsync(bad);
        Assert.Equal(new[] { Repo.Prn }, vm.RecentFiles);
        await vm.ImportCsvAsync(csv);
        Assert.Equal(new[] { csv, Repo.Prn }, vm.RecentFiles);
        Assert.Contains(nameof(MainWindowViewModel.RecentFiles), told);
        vm.ClearRecentFilesCommand.Execute(null);
        Assert.Empty(vm.RecentFiles);
        Assert.Empty(store.Current.RecentFiles);

        // The legend, the theme and the sidebar are kept as they change, and said so.
        told.Clear();
        vm.Plot.LegendVisible = true;
        vm.UseDarkThemeCommand.Execute(null);
        vm.ToggleSidebarCommand.Execute(null);
        Assert.Equal((true, "dark", true),
                     (store.Current.LegendVisible, store.Current.Theme, store.Current.SidebarVisible));
        Assert.Equal((true, false, true), (vm.IsDarkTheme, vm.IsLightTheme, vm.SidebarVisible));
        // Each change tells its half too: the Settings menu's two entries each follow the one in use.
        Assert.Equal(new[]
                     {
                         nameof(MainWindowViewModel.IsDarkTheme), nameof(MainWindowViewModel.IsLightTheme),
                         nameof(MainWindowViewModel.SidebarVisible)
                     },
                     told.Where(n => n is nameof(MainWindowViewModel.IsDarkTheme)
                                         or nameof(MainWindowViewModel.IsLightTheme)
                                         or nameof(MainWindowViewModel.SidebarVisible)));
        vm.UseLightThemeCommand.Execute(null);
        Assert.Equal(("light", true, false), (store.Current.Theme, vm.IsLightTheme, vm.IsDarkTheme));
        told.Clear();
        vm.IsDarkTheme = false;   // no change, no notice
        vm.SidebarVisible = true;
        Assert.Empty(told);

        // Without a store the defaults hold, in memory.
        var plain = new MainWindowViewModel();
        Assert.Equal(((string?)null, true, true, true, 0),
                     (plain.FolderFor(FileDialog.Open), plain.IsDarkTheme, plain.SidebarVisible,
                      plain.Plot.LegendVisible, plain.RecentFiles.Count));
    }

    [Fact]
    public async Task ARecentFileOpensByItsSuffixAndNotWhileBusy()
    {
        var vm = new MainWindowViewModel(new MainWindowServices { Configurator = FakeConfigurator.Canceled() });
        Assert.False(vm.OpenRecentCommand.CanExecute(null));
        Assert.True(vm.OpenRecentCommand.CanExecute(Repo.Prn));
        await vm.OpenRecentCommand.ExecuteAsync(Repo.Prn);
        Assert.Equal("Canceled. prn_testfile, sample.ch10 was not processed.", vm.Status);

        vm.Plot.SetSeries(new[] { PlotFixtures.Lock(0, "a", 1, 0, new[] { 0.0, 1.0 }, new[] { 50.0, 60.0 }) });
        string csv = Path.Combine(_dir, "Upper.CSV");
        Assert.True(vm.Plot.ExportCsv(csv));
        await vm.OpenPathAsync(csv);
        Assert.Equal("Imported Upper.CSV.", vm.Status);

        // Busy, it is unavailable, and a path given anyway does nothing; it is told when that ends.
        var gate = new TaskCompletionSource<StreamsChoice?>();
        var slow = new MainWindowViewModel(
            new MainWindowServices { Configurator = FakeConfigurator.Waiting(gate.Task) });
        var available = new List<bool>();
        slow.OpenRecentCommand.CanExecuteChanged +=
            (_, _) => available.Add(slow.OpenRecentCommand.CanExecute(Repo.Prn));
        Task first = slow.OpenPathAsync(Repo.Prn);
        Assert.True(slow.IsBusy);
        Task second = slow.OpenPathAsync(csv);
        Assert.True(second.IsCompleted);
        gate.SetResult(null);
        await first;
        Assert.Equal(new[] { false, true }, available);
        Assert.DoesNotContain(slow.Log.Entries, e => e.Text.Contains("Upper.CSV", StringComparison.Ordinal));
    }

    private sealed class CalFiles : TmDq.App.Services.ICalibrationFilePicker
    {
        public Task<string?> OpenStepFileAsync(string? folder) => Task.FromResult<string?>(null);
        public Task<string?> OpenCalibrationRecordingAsync(string? folder) =>
            Task.FromResult<string?>(Repo.StepCal);
    }

    [Fact]
    public async Task ConfigureStreamsKeepsEachOfItsDialogsFoldersBetweenSessions()
    {
        var store = new PreferencesStore(new Preferences { LastCalibrationFolder = @"D:\cal" });
        DialogFolders? seen = null;
        var dialogs = new FakeStreamDialogs
        {
            OnConfigure = c => { seen = c.Folders; return Task.CompletedTask; }
        };
        Ch10File file = StreamsRun.Open(Repo.Prn);
        Assert.Null(await new DialogConfigurator(dialogs, null, Repo.Root, null, store).ConfigureAsync(Repo.Prn, file));
        // The folder Extract Calibration kept on its own before is where its recording's Browse starts.
        Assert.Equal(@"D:\cal", seen!.FolderFor(FileDialog.CalibrationRecording));

        // A pattern file read is kept, though the setup dialog and Configure Streams were canceled after it.
        string prn11 = Repo.Prn11Toml;
        var loading = new FakeStreamDialogs();
        loading.OnConfigure = async c =>
        {
            c.Rows[0].Process = true;
            await c.Rows[0].ConfigureCommand.ExecuteAsync(null);
        };
        loading.OnEdit = async setup =>
        {
            await setup.LoadFrameSyncCommand.ExecuteAsync(null);
            setup.CancelCommand.Execute(null);
        };
        await new DialogConfigurator(loading, new FakeFilePicker(prn11), Repo.Root, null, store)
            .ConfigureAsync(Repo.Prn, file);
        Assert.Equal(Path.GetDirectoryName(prn11), store.Current.Folders.FrameSyncFile);

        // So is the folder of a calibration recording read, though Extract Calibration was canceled after it.
        var extracting = new FakeStreamDialogs();
        extracting.OnConfigure = async c =>
        {
            StreamRowViewModel row = c.Rows[0];
            row.Process = true;
            row.ModeIndex = 3;   // Receiver SNR
            await row.ConfigureCommand.ExecuteAsync(null);
        };
        extracting.OnEdit = async setup =>
        {
            await setup.ApplyCalCommand.ExecuteAsync(null);
            setup.CancelCommand.Execute(null);
        };
        extracting.OnExtract = async e =>
        {
            await e.BrowseCalCommand.ExecuteAsync(null);
            e.CancelCommand.Execute(null);
        };
        await new DialogConfigurator(extracting, null, Repo.Root, new CalFiles(), store).ConfigureAsync(Repo.Prn, file);
        Assert.Equal(Path.GetDirectoryName(Repo.StepCal),
                     store.Current.Folders.CalibrationRecording);
        Assert.Equal(@"D:\cal", store.Current.LastCalibrationFolder);   // no longer written
        var nextSession = new DialogFolders(store);
        Assert.Equal((Path.GetDirectoryName(prn11), Path.GetDirectoryName(Repo.StepCal)),
                     (nextSession.FolderFor(FileDialog.FrameSyncFile),
                      nextSession.FolderFor(FileDialog.CalibrationRecording)));

        // Without a store the folders last as long as the dialog: nothing from before.
        await new DialogConfigurator(dialogs, null, Repo.Root).ConfigureAsync(Repo.Prn, file);
        Assert.Null(seen!.FolderFor(FileDialog.CalibrationRecording));
    }
}
