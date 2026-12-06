using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TmDq.App.Services;

namespace TmDq.App.Platform;

/// <summary>The platform's open-file dialog, owned by a window.</summary>
public sealed class StorageRecordingPicker : IRecordingPicker
{
    private static readonly FilePickerFileType Ch10 = new("Chapter 10 recordings") { Patterns = new[] { "*.ch10" } };

    private readonly TopLevel _owner;

    public StorageRecordingPicker(TopLevel owner) => _owner = owner;

    /// <summary>What Open offers: Chapter 10 recordings and nothing else, as v2.x's did (US6.3: a CSV is imported,
    /// never opened), starting at <paramref name="start"/>: Open's own folder, given to the dialog so that it is not the
    /// platform's memory, which any file dialog of the application's last moved.</summary>
    public static FilePickerOpenOptions Options(IStorageFolder? start) => new()
    {
        Title = "Open a Chapter 10 recording",
        AllowMultiple = false,
        FileTypeFilter = new[] { Ch10 },
        SuggestedStartLocation = start,
    };

    public async Task<string?> PickRecordingAsync(string? folder)
    {
        IStorageFolder? start = await StorageDialogs.StartFolderAsync(_owner.StorageProvider, folder);
        var files = await _owner.StorageProvider.OpenFilePickerAsync(Options(start));
        return StorageDialogs.FirstPath(files);
    }
}
