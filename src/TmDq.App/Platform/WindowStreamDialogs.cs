using System.Threading.Tasks;
using Avalonia.Controls;
using TmDq.App.Services;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Dialogs;

namespace TmDq.App.Platform;

/// <summary>The dialogs as windows, each modal to the one that opened it.</summary>
public sealed class WindowStreamDialogs(Window owner) : IStreamDialogs
{
    private readonly Window _owner = owner;
    private Window? _configure, _setup;

    private Window Top => _setup ?? _configure ?? _owner;

    public async Task ConfigureStreamsAsync(ConfigureStreamsViewModel vm)
    {
        var window = new ConfigureStreamsWindow();
        _configure = window;
        try
        {
            await Modal.ShowAsync(window, vm, _owner);
        }
        finally
        {
            _configure = null;
        }
    }

    public Task EditStreamAsync(StreamSetupViewModel vm) => SetupAsync(new StreamSetupWindow(), vm);

    public Task EditBerStreamAsync(BerSetupViewModel vm) => SetupAsync(new BerSetupWindow(), vm);

    public Task EditDqeStreamAsync(DqeSetupViewModel vm) => SetupAsync(new DqeSetupWindow(), vm);

    /// <summary>A stream's setup dialog, whichever its mode has: over Configure Streams, and under what it opens
    /// itself.</summary>
    private async Task SetupAsync(Window window, DialogViewModel vm)
    {
        Window owner = Top;
        _setup = window;
        try
        {
            await Modal.ShowAsync(window, vm, owner);
        }
        finally
        {
            _setup = null;
        }
    }

    public async Task ExtractCalibrationAsync(ExtractCalibrationViewModel vm)
    {
        var window = new ExtractCalibrationWindow();
        // The extraction's progress sits over this dialog, modal to it, as in v2.x.
        vm.ProgressDialog = new WindowProcessingDialog(window);
        await Modal.ShowAsync(window, vm, Top);
        // Closed (OK, Cancel or its title bar) while a typed clip waited to be extracted: nothing may start over a
        // window that is gone.
        vm.CancelExtraction();
    }

    public Task ShowReportAsync(string title, string text) => new ReportWindow(title, text).ShowDialog(Top);
}
