using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Templates;
using TmDq.App.Services;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>One file in the batch confirmation: ✓ and its name, or ✗, its name and why it does not match.</summary>
public sealed record BatchFileRow(FileCheck Check)
{
    public string Glyph => Check.Ok ? Glyphs.Ok : Glyphs.Fail;

    /// <summary>The file's name, then "  —  reason" for one that does not match.</summary>
    public string Text => Path.GetFileName(Check.FilePath) + (Check.Ok ? "" : "  —  " + Check.Reason);

    /// <summary>The whole path, as the row's tooltip.</summary>
    public string ToolTip => Check.FilePath;
}

/// <summary>
/// The batch confirmation (plan step 4.7, US1.1): how many of the chosen files match the
/// template, a row for each, and the options: a CSV and plot images per file into a folder, and the template's series
/// names and colors reused (on at first). Process needs a matching file, and a folder given in full while exporting.
/// </summary>
public sealed class BatchApplyViewModel : DialogViewModel
{
    public const string Title = "Process Multiple Files";

    /// <summary>What a batch does to the plot, and what its Cancel does: said before it starts, since it is the one
    /// action that does not stack.</summary>
    public const string ClearsThePlot =
        "The plot is cleared first: what it shows now, recordings and imports alike, is removed and " +
        "these files take its place. Cancel during processing stops the batch; the files already " +
        "processed stay.";

    /// <summary>What an export does to the files of an earlier batch, under the output folder.</summary>
    public const string ReplacesFiles = "Files already in the folder under the same names are replaced.";

    private readonly ITemplateFilePicker? _files;

    private string _outputFolder;

    /// <param name="networkFiles">The files on other machines the template names and Process would open
    /// (<see cref="TemplateBatch.NetworkFiles"/>).</param>
    public BatchApplyViewModel(IReadOnlyList<FileCheck> checks, string outputFolder, ITemplateFilePicker? files = null,
                               IReadOnlyList<string>? networkFiles = null)
    {
        NetworkNote = networkFiles is { Count: > 0 }
            ? "This template opens receiver parameters from the network: " +
              string.Join(", ", networkFiles.Select(SessionLog.PrintableLine)) +
              ". Process only if you trust where they are."
            : null;
        Rows = checks.Select(c => new BatchFileRow(c)).ToList();
        _outputFolder = outputFolder;
        _files = files;
        BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => _files is not null && ExportPerFile);
        ProcessCommand = new RelayCommand(Process, () => CanProcess);
    }

    public IReadOnlyList<BatchFileRow> Rows { get; }

    /// <summary>The files on other machines that Process would open, for the user to allow by choosing it; null when
    /// the template names none.</summary>
    public string? NetworkNote { get; }

    public bool ExportPerFile
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;
            OnPropertyChanged(nameof(CanProcess));
            BrowseCommand.NotifyCanExecuteChanged();
        }
    }

    public string OutputFolder
    {
        get => _outputFolder;
        set
        {
            if (!SetProperty(ref _outputFolder, value)) return;
            OnPropertyChanged(nameof(CanProcess));
        }
    }

    public bool ReuseAppearance { get; set => SetProperty(ref field, value); } = true;

    public int MatchCount => Rows.Count(r => r.Check.Ok);

    public string Summary => string.Create(CultureInfo.InvariantCulture,
        $"{MatchCount} of {Rows.Count} selected file(s) match the template and will be processed.");

    /// <summary>The files that will be processed, in the order chosen.</summary>
    public IReadOnlyList<string> Matched => Rows.Where(r => r.Check.Ok).Select(r => r.Check.FilePath).ToList();

    /// <summary>A matching file, and, while exporting, a folder given in full ("D:\out", never "out", which would be
    /// wherever the process happened to be started).</summary>
    public bool CanProcess => MatchCount > 0 && (!ExportPerFile || Path.IsPathFullyQualified(OutputFolder.Trim()));

    public IAsyncRelayCommand BrowseCommand { get; }

    public IRelayCommand ProcessCommand { get; }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(CanProcess)) ProcessCommand.NotifyCanExecuteChanged();
    }

    private async Task BrowseAsync()
    {
        string? folder = await _files!.PickFolderAsync(OutputFolder);
        if (!string.IsNullOrEmpty(folder)) OutputFolder = folder;
    }

    private void Process() => AcceptIf(CanProcess);
}
