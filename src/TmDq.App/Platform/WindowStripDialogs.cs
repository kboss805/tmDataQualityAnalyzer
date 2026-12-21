using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TmDq.App.Services;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Dialogs;

namespace TmDq.App.Platform;

/// <summary>Strip DQM/DQE Header's dialogs as windows, modal to the main window.</summary>
public sealed class WindowStripDialogs(Window owner) : IStripDialogs
{
    private readonly Window _owner = owner;

    public Task ShowStripAsync(StripHeaderViewModel vm) => Modal.ShowAsync(new StripHeaderWindow(), vm, _owner);

    public async Task<string?> SaveStrippedAsAsync(string? folder, string suggestedName)
    {
        IStorageFile? file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Stripped Recording",
            FileTypeChoices = new[] { StorageDialogs.Chapter10 },
            DefaultExtension = "ch10",
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = await StorageDialogs.StartFolderAsync(_owner.StorageProvider, folder),
        });
        return file?.TryGetLocalPath();
    }

    public async Task<bool> OfferOpenAsync(string path) =>
        await new OpenStrippedWindow(path).ShowDialog<bool?>(_owner) == true;
}
