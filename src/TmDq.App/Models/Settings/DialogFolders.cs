using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TmDq.App.Models.Settings;

/// <summary>
/// Where each file dialog starts, and the one rule for it: where it was last used, each its own, so that using one
/// never moves where another starts; else, for a dialog not used yet, where the one it follows was
/// (<see cref="Follows"/>); else the folder the main window's dialogs shared before
/// (<see cref="Preferences.LastFolder"/>).
/// The calibration recording's own folder from before (<see cref="Preferences.LastCalibrationFolder"/>) counts as its
/// own. A dialog's folder is told only once what was chosen in it was used: a file read or written, a batch confirmed.
/// Kept in the preferences, so between sessions too; over a store of its own (made with no store), only for
/// as long as the object lives.
/// </summary>
public sealed class DialogFolders
{
    private readonly PreferencesStore _store;

    public DialogFolders(PreferencesStore store) => _store = store;

    /// <summary>Folders kept in memory, for as long as this lives: a dialog made with no preferences (the
    /// tests').</summary>
    public DialogFolders() : this(new PreferencesStore(new Preferences())) { }

    /// <summary>The folder <paramref name="dialog"/> starts in, or null for the platform's choice.
    /// <paramref name="followedNow"/> is where the dialog it follows was chosen in this same step, not remembered yet
    /// (the batch's output folder, proposed where the recordings just picked are): it comes before what that dialog
    /// was last used in.</summary>
    public string? FolderFor(FileDialog dialog, string? followedNow = null)
    {
        FileDialogFolders folders = _store.Current.Folders;
        return folders[dialog] ?? KeptBefore(dialog) ?? followedNow ??
               Follows(dialog).Select(d => folders[d]).FirstOrDefault(f => f is not null) ?? SharedBefore(dialog);
    }

    /// <summary>The dialogs whose folder <paramref name="dialog"/> starts in until it has been used, the first used
    /// first: Export where Open was, else Import CSV; Save Template and the batch's template where the other was; the
    /// batch's recordings where its template was, its output where its recordings were; the calibration recording where
    /// the step file was.</summary>
    public static IReadOnlyList<FileDialog> Follows(FileDialog dialog) => dialog switch
    {
        FileDialog.Export => new[] { FileDialog.Open, FileDialog.ImportCsv },
        FileDialog.SaveTemplate => new[] { FileDialog.BatchTemplate },
        FileDialog.BatchTemplate => new[] { FileDialog.SaveTemplate },
        FileDialog.BatchRecordings => new[] { FileDialog.BatchTemplate },
        FileDialog.BatchOutput => new[] { FileDialog.BatchRecordings },
        FileDialog.CalibrationRecording => new[] { FileDialog.StepFile },
        _ => Array.Empty<FileDialog>(),
    };

    /// <summary><paramref name="folder"/> is where <paramref name="dialog"/> starts from now on.</summary>
    public void Remember(FileDialog dialog, string folder) =>
        _store.Update(p => p with { Folders = p.Folders.With(dialog, folder) });

    /// <summary>The folder of <paramref name="path"/> (a file) is where <paramref name="dialog"/> starts from now
    /// on.</summary>
    public void RememberFolderOf(FileDialog dialog, string path) => Remember(dialog, FolderOf(path));

    /// <summary>The folder <paramref name="path"/> (a file) is in, in full.</summary>
    public static string FolderOf(string path) => Path.GetDirectoryName(Path.GetFullPath(path))!;

    // The dialog's own folder from before it was one of Folders: Extract Calibration kept its recording's on its own.
    private string? KeptBefore(FileDialog dialog) =>
        dialog == FileDialog.CalibrationRecording ? _store.Current.LastCalibrationFolder : null;

    // The one folder the main window's dialogs shared before each kept its own. Configure Streams' dialogs never used
    // it: theirs lasted one dialog, so they have nothing from before.
    private string? SharedBefore(FileDialog dialog) => dialog switch
    {
        FileDialog.FrameSyncFile or FileDialog.ReceiverParamsFile or FileDialog.StepFile or
            FileDialog.CalibrationRecording => null,
        _ => _store.Current.LastFolder,
    };
}
