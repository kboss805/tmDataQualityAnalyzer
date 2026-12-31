using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Export;
using TmDq.App.Services;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// The Export dialog's state (plan step 4.5; US6.0 to US6.2): three rows, the plot image (checked by
/// default), the data and the log, each a box and a path with Browse. A row's path and Browse are enabled only while
/// its box is checked, and Export only while some box is checked and every checked row has a full path. There is no
/// format choice: an image's suffix decides it. A file already there is not replaced unasked: the first Export says
/// which are, and the button becomes Replace; a file chosen in Browse's save dialog was asked about there.
/// </summary>
public sealed class ExportViewModel : DialogViewModel
{
    public const string Title = "Export";

    private readonly IDataFilePicker? _files;
    private readonly Func<string, bool> _exists;

    /// <summary>The paths the save dialog gave, which asked before giving one that is there.</summary>
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);

    private string _imagePath;
    private string _dataPath;
    private string _logPath;

    /// <param name="files">The save dialogs Browse opens; null leaves Browse unavailable.</param>
    /// <param name="dataAvailable">False when the plot holds nothing Export Data writes (an antenna's log alone,
    /// US10.0): the data row's box cannot be checked.</param>
    /// <param name="exists">Whether a file is there; the disk's answer when null.</param>
    public ExportViewModel(string imagePath, string dataPath, string logPath, IDataFilePicker? files = null,
                           bool dataAvailable = true, Func<string, bool>? exists = null)
    {
        _exists = exists ?? File.Exists;
        DataAvailable = dataAvailable;
        _imagePath = imagePath;
        _dataPath = dataPath;
        _logPath = logPath;
        _files = files;
        BrowseImageCommand = new AsyncRelayCommand(() => BrowseAsync(ExportKind.Image),
                                                   () => _files is not null && ExportImage);
        BrowseDataCommand = new AsyncRelayCommand(() => BrowseAsync(ExportKind.Data),
                                                  () => _files is not null && ExportData);
        BrowseLogCommand = new AsyncRelayCommand(() => BrowseAsync(ExportKind.Log),
                                                 () => _files is not null && ExportLog);
        ExportCommand = new RelayCommand(Export, () => CanExport);
    }

    /// <summary>
    /// The three default paths, as v2.x made them: the plot's title (or "plot") with the
    /// characters a file name cannot hold replaced by "_", as "&lt;title&gt;.png", "&lt;title&gt;.csv" and
    /// "&lt;title&gt;_log.txt" in <paramref name="folder"/>.
    /// </summary>
    public static (string Image, string Data, string Log) DefaultPaths(string folder, string plotTitle)
    {
        string name = string.IsNullOrEmpty(plotTitle) ? "plot" : plotTitle;
        foreach (char c in "\\/:*?\"<>|") name = name.Replace(c, '_');
        return (Path.Combine(folder, name + ".png"), Path.Combine(folder, name + ".csv"),
                Path.Combine(folder, name + "_log.txt"));
    }

    public bool ExportImage { get; set => SetRow(ref field, value, BrowseImageCommand); } = true;

    /// <summary>Whether the plot has data Export Data can write; when not, the box is disabled and stays
    /// unchecked.</summary>
    public bool DataAvailable { get; }

    public bool ExportData
    {
        get;
        set
        {
            if (value && !DataAvailable) return;
            SetRow(ref field, value, BrowseDataCommand);
        }
    }

    public bool ExportLog { get; set => SetRow(ref field, value, BrowseLogCommand); }

    public string ImagePath { get => _imagePath; set => SetRow(ref _imagePath, value); }

    public string DataPath { get => _dataPath; set => SetRow(ref _dataPath, value); }

    public string LogPath { get => _logPath; set => SetRow(ref _logPath, value); }

    /// <summary>Some box checked, and every checked row with a full path.</summary>
    public bool CanExport => (ExportImage || ExportData || ExportLog) && PathNote is null;

    /// <summary>Said while a checked row's path is not a full one, null otherwise: a bare name would be written to the
    /// process's current folder, which is not one the user chose.</summary>
    public string? PathNote =>
        (!ExportImage || IsFull(ImagePath)) && (!ExportData || IsFull(DataPath)) && (!ExportLog || IsFull(LogPath))
            ? null
            : "Each file needs a full path (a drive or share, a folder and a name).";

    private static bool IsFull(string path) => Path.IsPathFullyQualified(path.Trim());

    /// <summary>Which files are already there, once Export was asked for and before it is asked for again; null
    /// otherwise. Any change to a row takes it back.</summary>
    public string? ReplaceNote
    {
        get;
        private set
        {
            if (SetProperty(ref field, value)) OnPropertyChanged(nameof(ExportText));
        }
    }

    /// <summary>The button: Replace while <see cref="ReplaceNote"/> says what it would replace.</summary>
    public string ExportText => ReplaceNote is null ? "Export" : "Replace";

    public IAsyncRelayCommand BrowseImageCommand { get; }

    public IAsyncRelayCommand BrowseDataCommand { get; }

    public IAsyncRelayCommand BrowseLogCommand { get; }

    public IRelayCommand ExportCommand { get; }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(CanExport)) ExportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Sets one of a row's values: when it changes, whether Export can run is asked again, and so (for a box)
    /// is whether the row's Browse can.</summary>
    private void SetRow<T>(ref T field, T value, IAsyncRelayCommand? browse = null,
                           [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name)) return;
        ReplaceNote = null;
        OnPropertyChanged(nameof(PathNote));
        OnPropertyChanged(nameof(CanExport));
        browse?.NotifyCanExecuteChanged();
    }

    private void Export()
    {
        // Spaces around a path are not part of it.
        ImagePath = ImagePath.Trim();
        DataPath = DataPath.Trim();
        LogPath = LogPath.Trim();
        if (CanExport && ReplaceNote is null)
        {
            // The files as they will be written: an image's suffix may be added to.
            var files = new List<string>();
            if (ExportImage) files.Add(ImageFiles.Resolve(ImagePath).Path);
            if (ExportData) files.Add(DataPath);
            if (ExportLog) files.Add(LogPath);
            var there = files.Where(f => !_asked.Contains(f) && _exists(f)).Select(Path.GetFileName).ToList();
            if (there.Count > 0)
            {
                ReplaceNote = "Already there: " + string.Join(", ", there) + ". Choose Replace to write over " +
                              (there.Count == 1 ? "it." : "them.");
                return;
            }
        }
        AcceptIf(CanExport);
    }

    /// <summary>A save dialog starting at the row's path; a name chosen without a suffix gets the row's own.</summary>
    private async Task BrowseAsync(ExportKind kind)
    {
        string current = kind switch { ExportKind.Image => ImagePath, ExportKind.Data => DataPath, _ => LogPath };
        string? chosen = await _files!.SaveExportAsync(kind, current);
        if (string.IsNullOrEmpty(chosen)) return;
        if (Path.GetExtension(chosen).Length > 0) _asked.Add(chosen);
        else   // a name the save dialog did not ask about
            chosen += kind switch { ExportKind.Image => ".png", ExportKind.Data => ".csv", _ => ".txt" };
        switch (kind)
        {
            case ExportKind.Image: ImagePath = chosen; break;
            case ExportKind.Data: DataPath = chosen; break;
            default: LogPath = chosen; break;
        }
    }
}
