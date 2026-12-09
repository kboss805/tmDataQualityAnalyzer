using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using TmDq.App.Models.Settings;

namespace TmDq.App.Platform;

/// <summary>What the storage pickers share: the filter for recordings, the folder a dialog opens at, and the path a
/// dialog's answer is.</summary>
public static class StorageDialogs
{
    /// <summary>Chapter 10 recordings, by every suffix <see cref="RecentFiles.RecordingSuffixes"/> names: the one
    /// filter every dialog that offers recordings uses.</summary>
    public static FilePickerFileType Chapter10 { get; } = new("Chapter 10 Files")
    {
        Patterns = RecentFiles.RecordingSuffixes.Select(s => "*" + s).ToArray(),
    };

    /// <summary>The folder a dialog opens at: <paramref name="folder"/> when it exists, else the platform's own
    /// choice.</summary>
    public static async Task<IStorageFolder?> StartFolderAsync(IStorageProvider storage, string? folder) =>
        string.IsNullOrEmpty(folder) || !Directory.Exists(folder)
            ? null
            : await storage.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(folder)));

    /// <summary>The local path of the first item chosen, or null when nothing was.</summary>
    public static string? FirstPath(IReadOnlyList<IStorageItem> chosen) =>
        chosen.Count > 0 ? chosen[0].TryGetLocalPath() : null;
}
