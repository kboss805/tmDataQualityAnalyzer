using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace TmDq.App.Models.Settings;

/// <summary>A file dialog that starts where it was last used (<see cref="FileDialogFolders"/>,
/// <see cref="DialogFolders"/>): the main window's seven, then Configure Streams' four.</summary>
public enum FileDialog
{
    /// <summary>Open: a recording (also a recording dropped, chosen from Recent Files or named on the command
    /// line).</summary>
    Open,

    /// <summary>Import CSV (also a CSV dropped or chosen from Recent Files).</summary>
    ImportCsv,

    /// <summary>Export: the image, the CSV and the log are proposed in its folder.</summary>
    Export,

    /// <summary>Save Template.</summary>
    SaveTemplate,

    /// <summary>Process Multiple Files: the template.</summary>
    BatchTemplate,

    /// <summary>Process Multiple Files: the recordings.</summary>
    BatchRecordings,

    /// <summary>Process Multiple Files: the folder each file's CSV and images are exported to.</summary>
    BatchOutput,

    /// <summary>Configure Streams' Load and Save Frame Sync Parameters.</summary>
    FrameSyncFile,

    /// <summary>Configure Streams' Load and Save Receiver Parameters.</summary>
    ReceiverParamsFile,

    /// <summary>Extract Calibration: the step file.</summary>
    StepFile,

    /// <summary>Extract Calibration: the calibration recording.</summary>
    CalibrationRecording,
}

/// <summary>The folder each file dialog was last used in, each its own: using one never moves where another starts.
/// Null for a dialog not used yet.</summary>
public sealed record FileDialogFolders
{
    public string? Open { get; init; }
    public string? ImportCsv { get; init; }
    public string? Export { get; init; }
    public string? SaveTemplate { get; init; }
    public string? BatchTemplate { get; init; }
    public string? BatchRecordings { get; init; }
    public string? BatchOutput { get; init; }
    public string? FrameSyncFile { get; init; }
    public string? ReceiverParamsFile { get; init; }
    public string? StepFile { get; init; }
    public string? CalibrationRecording { get; init; }

    /// <summary>The folder <paramref name="dialog"/> was last used in, or null.</summary>
    public string? this[FileDialog dialog] => dialog switch
    {
        FileDialog.Open => Open,
        FileDialog.ImportCsv => ImportCsv,
        FileDialog.Export => Export,
        FileDialog.SaveTemplate => SaveTemplate,
        FileDialog.BatchTemplate => BatchTemplate,
        FileDialog.BatchRecordings => BatchRecordings,
        FileDialog.BatchOutput => BatchOutput,
        FileDialog.FrameSyncFile => FrameSyncFile,
        FileDialog.ReceiverParamsFile => ReceiverParamsFile,
        FileDialog.StepFile => StepFile,
        FileDialog.CalibrationRecording => CalibrationRecording,
        _ => throw new ArgumentOutOfRangeException(nameof(dialog), dialog, null),
    };

    /// <summary>These folders with <paramref name="dialog"/>'s set to <paramref name="folder"/>.</summary>
    public FileDialogFolders With(FileDialog dialog, string? folder) => dialog switch
    {
        FileDialog.Open => this with { Open = folder },
        FileDialog.ImportCsv => this with { ImportCsv = folder },
        FileDialog.Export => this with { Export = folder },
        FileDialog.SaveTemplate => this with { SaveTemplate = folder },
        FileDialog.BatchTemplate => this with { BatchTemplate = folder },
        FileDialog.BatchRecordings => this with { BatchRecordings = folder },
        FileDialog.BatchOutput => this with { BatchOutput = folder },
        FileDialog.FrameSyncFile => this with { FrameSyncFile = folder },
        FileDialog.ReceiverParamsFile => this with { ReceiverParamsFile = folder },
        FileDialog.StepFile => this with { StepFile = folder },
        FileDialog.CalibrationRecording => this with { CalibrationRecording = folder },
        _ => throw new ArgumentOutOfRangeException(nameof(dialog), dialog, null),
    };
}

/// <summary>
/// What the application remembers between sessions (plan step 4.8): the theme, the log sidebar, the plot's legend,
/// the recent files and the folder each file dialog was last used in. (v2.x kept the same things in an INI file,
/// which v3.0.x imported on its first run; from v3.1.0 that file is not read.)
/// </summary>
public sealed record Preferences
{
    // Settable, not init-only, for the JSON a key is missing from (a file written before that preference existed):
    // the source-generated serializer (PreferencesJson; the release is Native AOT and has no other) assigns an
    // init-only property in the object's initializer, the missing ones too, so the default below became false or
    // null, and a file without "LegendVisible" hid the legend. A settable one it assigns only when the file has it.
    // Change a preference with `with`, as everywhere: nothing sets one in place.

    public const string DarkTheme = "dark";
    public const string LightTheme = "light";

    /// <summary>"dark" or "light"; dark at first, as in v2.x.</summary>
    public string Theme { get; set; } = DarkTheme;

    public bool SidebarVisible { get; set; } = true;

    public bool LegendVisible { get; set; } = true;

    /// <summary>Recordings and CSVs, the newest first, at most <see cref="RecentFiles.Limit"/>.</summary>
    public IReadOnlyList<string> RecentFiles { get; set; } = Array.Empty<string>();

    /// <summary>The one folder the main window's file dialogs shared before each kept its own (<see cref="Folders"/>):
    /// no longer written, it is where one of them not used since starts, so that nobody loses their place.</summary>
    public string? LastFolder { get; set; }

    /// <summary>The folder each file dialog was last used in.</summary>
    public FileDialogFolders Folders { get; set; } = new();

    /// <summary>Where Extract Calibration's last calibration recording came from, before it was one of
    /// <see cref="Folders"/> (<see cref="FileDialog.CalibrationRecording"/>): no longer written, it is where that
    /// dialog starts until it is used.</summary>
    public string? LastCalibrationFolder { get; set; }

    /// <summary>Anything but "light" is the dark theme, as v2.x read its setting.</summary>
    [JsonIgnore]
    public bool IsDark => Theme != LightTheme;

    // Records compare lists by reference; two preferences with the same files are the same preferences.
    public bool Equals(Preferences? other) =>
        other is not null && Theme == other.Theme && SidebarVisible == other.SidebarVisible &&
        LegendVisible == other.LegendVisible &&
        RecentFiles.SequenceEqual(other.RecentFiles) && LastFolder == other.LastFolder && Folders == other.Folders &&
        LastCalibrationFolder == other.LastCalibrationFolder;

    public override int GetHashCode() =>
        HashCode.Combine(Theme, SidebarVisible, LegendVisible, RecentFiles.Count, LastFolder, Folders,
                         LastCalibrationFolder);
}

/// <summary>The recent-files list's rules, v2.x's: how a file is added, and the pruning at start-up.</summary>
public static class RecentFiles
{
    public const int Limit = 5;

    /// <summary><paramref name="path"/> first, any earlier entry for it removed, at most <see cref="Limit"/>.
    /// Windows paths are not case-sensitive: the file opened as "C:\x.ch10" from a dialog and as "c:\X.ch10" from a
    /// drop is one entry.</summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string> files, string path) =>
        new[] { path }.Concat(files.Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
                      .Take(Limit).ToList();

    /// <summary>The files that still exist, in order, at most <see cref="Limit"/>: what the list holds at
    /// start-up.</summary>
    public static IReadOnlyList<string> Prune(IEnumerable<string> files, Func<string, bool> exists) =>
        files.Where(f => f.Length > 0 && exists(f)).Take(Limit).ToList();

    /// <summary>The suffixes a Chapter 10 recording is written with: <c>.ch10</c>, and <c>.c10</c>, which some
    /// recorders write. Every file dialog that offers recordings, and Recent Files and drag and drop, take
    /// both.</summary>
    public static IReadOnlyList<string> RecordingSuffixes { get; } = new[] { ".ch10", ".c10" };

    /// <summary>A Chapter 10 recording, by its suffix in any case.</summary>
    public static bool IsRecording(string path) =>
        RecordingSuffixes.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>A recording or an exported CSV, by its suffix in any case: what Recent Files and drag and drop
    /// open.</summary>
    public static bool IsSupported(string path) => IsRecording(path) || IsCsv(path);

    /// <summary>A CSV (an export or an antenna's log), which is imported; anything else is opened as a
    /// recording.</summary>
    public static bool IsCsv(string path) => path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
}
