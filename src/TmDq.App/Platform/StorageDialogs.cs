using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using TmDq.App.Models.Settings;

namespace TmDq.App.Platform;

/// <summary>What the storage pickers share: the filters for recordings and settings files, the folder a dialog opens
/// at, and the path a dialog's answer is.</summary>
public static class StorageDialogs
{
    /// <summary>Chapter 10 recordings, by every suffix <see cref="RecentFiles.RecordingSuffixes"/> names: the one
    /// filter every dialog that offers recordings uses.</summary>
    public static FilePickerFileType Chapter10 { get; } = new("Chapter 10 Files")
    {
        Patterns = RecentFiles.RecordingSuffixes.Select(s => "*" + s).ToArray(),
    };

    /// <summary>The settings files.</summary>
    public static FilePickerFileType Toml { get; } = new("TOML Files") { Patterns = new[] { "*.toml" } };

    /// <summary>The folder a dialog opens at: <paramref name="folder"/> when it exists, else the platform's own
    /// choice. Looked for off the UI thread, and given up on after <see cref="FolderWait"/>: a folder on a network
    /// share that cannot be reached would hold the window for as long as Windows waits for it.</summary>
    public static async Task<IStorageFolder?> StartFolderAsync(IStorageProvider storage, string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        Task<bool> exists = Task.Run(() => Directory.Exists(folder));
        if (await Task.WhenAny(exists, Task.Delay(FolderWait)) != exists || !await exists) return null;
        return await storage.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(folder)));
    }

    private static readonly TimeSpan FolderWait = TimeSpan.FromSeconds(2);

    /// <summary>The local path of the first item chosen, or null when nothing was.</summary>
    public static string? FirstPath(IReadOnlyList<IStorageItem> chosen) =>
        chosen.Count > 0 ? chosen[0].TryGetLocalPath() : null;
}
