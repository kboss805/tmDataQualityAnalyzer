using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Export;
using TmDq.App.Services;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// The Export dialog's state (plan step 4.5; US6.0 to US6.2): three rows, the plot image (checked by
/// default), the data and the log, each a box and a path with Browse. A row's path and Browse are enabled only while
/// its box is checked, and Export only while some box is checked and every checked row has a path. There is no format
/// choice: an image's suffix decides it.
/// </summary>
public sealed class ExportViewModel : DialogViewModel
{
    public const string Title = "Export";

    private readonly IDataFilePicker? _files;

    private string _imagePath;
    private string _dataPath;
    private string _logPath;

    /// <param name="files">The save dialogs Browse opens; null leaves Browse unavailable.</param>
    /// <param name="dataAvailable">False when the plot holds nothing Export Data writes (an antenna's log alone,
    /// US10.0): the data row's box cannot be checked.</param>
    public ExportViewModel(string imagePath, string dataPath, string logPath, IDataFilePicker? files = null,
                           bool dataAvailable = true)
    {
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
        ExportCommand = new RelayCommand(() => AcceptIf(CanExport), () => CanExport);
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

    /// <summary>Some box checked, and every checked row with a path.</summary>
    public bool CanExport =>
        (ExportImage || ExportData || ExportLog) &&
        (!ExportImage || ImagePath.Length > 0) && (!ExportData || DataPath.Length > 0) &&
        (!ExportLog || LogPath.Length > 0);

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
        OnPropertyChanged(nameof(CanExport));
        browse?.NotifyCanExecuteChanged();
    }

    /// <summary>A save dialog starting at the row's path; a name chosen without a suffix gets the row's own.</summary>
    private async Task BrowseAsync(ExportKind kind)
    {
        string current = kind switch { ExportKind.Image => ImagePath, ExportKind.Data => DataPath, _ => LogPath };
        string? chosen = await _files!.SaveExportAsync(kind, current);
        if (string.IsNullOrEmpty(chosen)) return;
        if (Path.GetExtension(chosen).Length == 0)
            chosen += kind switch { ExportKind.Image => ".png", ExportKind.Data => ".csv", _ => ".txt" };
        switch (kind)
        {
            case ExportKind.Image: ImagePath = chosen; break;
            case ExportKind.Data: DataPath = chosen; break;
            default: LogPath = chosen; break;
        }
    }
}
