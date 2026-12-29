using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Platform;
using TmDq.App.ViewModels;
using TmDq.App.Views;
using TmDq.App.Views.Plot;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// <see cref="App.Compose"/>, where the application is put together: the platform's side of every service the main
/// window's view model is given, the preferences it remembers, the theme they ask for and the theme's switch. Every
/// other test builds its view model with fakes, so nothing else notices a service left out (a menu entry that does
/// nothing) or a theme toggle that changes no window.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public class CompositionRootTests : IDisposable
{
    private const string Csv =
        "Time (DOY:HH:MM:SS.mmm),A Lock (%),A Accumulated Missed Frames\r\n" +
        "001:23:59:59.000,90.000000,0.000000\r\n" +
        "002:00:00:01.000,95.000000,1.000000\r\n";

    private readonly App _app = (App)Application.Current!;
    private readonly ThemeScope _theme = ThemeScope.Keep();
    private readonly string _root = TempFiles.NewPath("compose-root");
    private readonly string _appData = TempFiles.NewPath("compose-appdata");

    public CompositionRootTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_appData);
        NativeCore.EnsureLoaded();
    }

    public void Dispose()
    {
        _theme.Dispose();
        TempFiles.TryDeleteDirectory(_root);
        TempFiles.TryDeleteDirectory(_appData);
        GC.SuppressFinalize(this);
    }

    private string PreferencesFolder => PreferencesStore.FolderFor(_root, _appData);

    [AvaloniaFact]
    public async Task EveryServiceTheMenuNeedsIsWired()
    {
        var window = new MainWindow();
        MainWindowViewModel vm = _app.Compose(window, null, _root, _appData);

        // Each entry is unavailable without the service behind it (the view model's own tests hold that), so one that
        // is available has its service. Export also needs data, and a CSV import is the way to have it with no
        // recording.
        Assert.Equal((true, true, true, true, true),
                     (vm.OpenCommand.CanExecute(null), vm.ImportCsvCommand.CanExecute(null),
                      vm.ApplyTemplateCommand.CanExecute(null), vm.OpenManualCommand.CanExecute(null),
                      vm.ShowAboutCommand.CanExecute(null)));
        Assert.False(vm.ExportCommand.CanExecute(null));
        string csv = TempFiles.NewPath("compose", ".csv");
        File.WriteAllText(csv, Csv, new UTF8Encoding(false));
        using var temp = new TempScope(csv);
        // An import asks nothing (the file says what it is, US10.0): no window opens over the main one.
        window.Show();
        await vm.ImportCsvAsync(csv);
        Assert.Empty(window.OwnedWindows);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void TheServicesNoMenuEntryShowsAreWiredToo()
    {
        // The progress dialog, the image exporter and the batch's settings folder change no command's availability,
        // and reaching them through the app would take a shown plot and a dialog's answer: they are read where the
        // view model keeps them.
        MainWindowViewModel vm = _app.Compose(new MainWindow(), null, _root, _appData);

        Assert.IsType<WindowProcessingDialog>(Kept(vm, "_processingDialog"));
        Assert.IsType<PlotViewImageExporter>(Kept(Kept(vm, "_export")!, "_images"));
        Assert.Equal(_root, Kept(vm, "_appRoot"));
    }

    private static object? Kept(object owner, string field)
    {
        FieldInfo? found = owner.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(found);
        return found.GetValue(owner);
    }

    [AvaloniaFact]
    public void TheSessionLogIsGivenToTheCrashReport()
    {
        string folder = TempFiles.NewPath("compose-crash");
        try
        {
            var crash = new CrashHandling(new CrashReporter(folder, "1.2.3"), null);
            MainWindowViewModel vm = _app.Compose(new MainWindow(), null, _root, _appData, crash);
            vm.Log.Add("opened the recording");

            crash.Raised("the test", new InvalidOperationException("boom"));

            Assert.Contains("opened the recording", File.ReadAllText(Assert.Single(Directory.GetFiles(folder))));
        }
        finally
        {
            TempFiles.TryDeleteDirectory(folder);
        }
    }

    [AvaloniaFact]
    public void TheWindowHasTheViewModelAndItsPlotHasItsPrompts()
    {
        var window = new MainWindow();
        MainWindowViewModel vm = _app.Compose(window, null, _root, _appData);
        Assert.Same(vm, window.DataContext);
        Assert.IsType<WindowPlotPrompts>(window.FindControl<PlotView>("PlotView")!.Prompts);
    }

    [AvaloniaTheory]
    [InlineData(Preferences.LightTheme, false)]
    [InlineData(Preferences.DarkTheme, true)]
    public void ThePreferencesAreReadFromTheirFolderAndTheThemeFollowsThem(string theme, bool dark)
    {
        Directory.CreateDirectory(PreferencesFolder);
        File.WriteAllText(Path.Combine(PreferencesFolder, PreferencesStore.FileName),
                          "{ \"Theme\": \"" + theme + "\", \"SidebarVisible\": false }");
        // The other way first, so that a theme the file's value does not set shows.
        _app.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;

        MainWindowViewModel vm = _app.Compose(new MainWindow(), null, _root, _appData);

        Assert.Equal((dark, false), (vm.IsDarkTheme, vm.SidebarVisible));
        Assert.Equal(dark ? ThemeVariant.Dark : ThemeVariant.Light, _app.RequestedThemeVariant);
    }

    [AvaloniaFact]
    public void ThePreferencesAreWrittenBesideTheExecutableForAPortableCopyAndInAppDataOtherwise()
    {
        _app.Compose(new MainWindow(), null, _root, _appData);
        Assert.True(File.Exists(Path.Combine(_appData, "tmDataQualityAnalyzer", PreferencesStore.FileName)));

        string portableRoot = TempFiles.NewPath("compose-portable"),
               otherData = TempFiles.NewPath("compose-appdata-2");
        Directory.CreateDirectory(portableRoot);
        File.WriteAllText(Path.Combine(portableRoot, PreferencesStore.PortableMarker), "");
        try
        {
            _app.Compose(new MainWindow(), null, portableRoot, otherData);
            Assert.True(File.Exists(Path.Combine(portableRoot, "tmDataQualityAnalyzer", PreferencesStore.FileName)));
            Assert.False(Directory.Exists(otherData));
        }
        finally
        {
            TempFiles.TryDeleteDirectory(portableRoot);
        }
    }

    [AvaloniaFact]
    public void TheThemeMenuChangesTheThemeOfEveryWindowAndIsRemembered()
    {
        MainWindowViewModel vm = _app.Compose(new MainWindow(), null, _root, _appData);
        string file = Path.Combine(PreferencesFolder, PreferencesStore.FileName);

        vm.UseLightThemeCommand.Execute(null);
        Assert.Equal(ThemeVariant.Light, _app.RequestedThemeVariant);
        Assert.False(PreferencesStore.Load(PreferencesFolder).Current.IsDark);

        vm.UseDarkThemeCommand.Execute(null);
        Assert.Equal(ThemeVariant.Dark, _app.RequestedThemeVariant);
        Assert.True(PreferencesStore.Load(PreferencesFolder).Current.IsDark);
        Assert.True(File.Exists(file));
    }

    [AvaloniaFact]
    public async Task TheSmokeTestKeepsNothingAndRunsTheDefaultsWithNoOneToAsk()
    {
        string report = TempFiles.NewPath("compose-smoke", ".txt");
        var window = new MainWindow();
        MainWindowViewModel vm = _app.Compose(window, report, _root, _appData);
        using var temp = new TempScope(report);
        // Nothing is read from, or written to, the preferences' folder: the smoke test must not leave its recording
        // in anyone's Recent Files, nor create a settings folder on the machine it checks.
        Assert.False(Directory.Exists(PreferencesFolder));

        // And a recording is processed with no Configure Streams to answer (a dialog would never be answered).
        window.Show();
        Assert.Equal(Startup.ExitProcessed,
                     await Startup.RunSmokeAsync(vm, Repo.Prn, report));
        Assert.StartsWith("ok samples=116 ", File.ReadAllText(report));
        Assert.False(Directory.Exists(PreferencesFolder));   // the recording was remembered in memory only
    }
}
