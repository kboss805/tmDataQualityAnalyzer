using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Export;
using TmDq.App.Services;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// The Export dialog's state (plan step 4.5; US6.0 to US6.2): three rows, the plot image (ticked by
/// default), the data and the log, each a box and a path with Browse. A row's path and Browse are enabled only while
/// its box is ticked, and Export only while some box is ticked and every ticked row has a path. There is no format
/// choice: an image's suffix decides it.
/// </summary>
public sealed class ExportViewModel : DialogViewModel
{
    public const string Title = "Export";

    private readonly IDataFilePicker? _files;

    private bool _exportImage = true;
    private bool _exportData;
    private bool _exportLog;
    private string _imagePath;
    private string _dataPath;
    private string _logPath;

    /// <param name="files">The save dialogs Browse opens; null leaves Browse unavailable.</param>
    /// <param name="dataAvailable">False when the plot holds nothing Export Data writes (an antenna's log alone,
    /// US10.0): the data row's box cannot be ticked.</param>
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

    public bool ExportImage
    {
        get => _exportImage;
        set
        {
            if (!SetProperty(ref _exportImage, value)) return;
            OnPropertyChanged(nameof(CanExport));
            BrowseImageCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Whether the plot has data Export Data can write; when not, the box is disabled and stays
    /// unticked.</summary>
    public bool DataAvailable { get; }

    public bool ExportData
    {
        get => _exportData;
        set
        {
            if (value && !DataAvailable) return;
            if (!SetProperty(ref _exportData, value)) return;
            OnPropertyChanged(nameof(CanExport));
            BrowseDataCommand.NotifyCanExecuteChanged();
        }
    }

    public bool ExportLog
    {
        get => _exportLog;
        set
        {
            if (!SetProperty(ref _exportLog, value)) return;
            OnPropertyChanged(nameof(CanExport));
            BrowseLogCommand.NotifyCanExecuteChanged();
        }
    }

    public string ImagePath
    {
        get => _imagePath;
        set
        {
            if (!SetProperty(ref _imagePath, value)) return;
            OnPropertyChanged(nameof(CanExport));
        }
    }

    public string DataPath
    {
        get => _dataPath;
        set
        {
            if (!SetProperty(ref _dataPath, value)) return;
            OnPropertyChanged(nameof(CanExport));
        }
    }

    public string LogPath
    {
        get => _logPath;
        set
        {
            if (!SetProperty(ref _logPath, value)) return;
            OnPropertyChanged(nameof(CanExport));
        }
    }

    /// <summary>Some box ticked, and every ticked row with a path.</summary>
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
