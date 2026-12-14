using System.Threading.Tasks;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Services;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>Asks the user, through Configure Streams, what to process (US1.0).</summary>
/// <param name="appRoot">Where settings/ is: the defaults files, and the shipped receiver word map.</param>
/// <param name="calibrationFiles">Extract Calibration's file dialogs.</param>
/// <param name="preferences">Where the folders Configure Streams' file dialogs last used are kept between
/// sessions.</param>
public sealed class DialogConfigurator(IStreamDialogs dialogs, ISettingsFilePicker? files, string? appRoot,
                                       ICalibrationFilePicker? calibrationFiles = null,
                                       PreferencesStore? preferences = null) : IStreamConfigurator
{
    private readonly IStreamDialogs _dialogs = dialogs;
    private readonly ISettingsFilePicker? _files = files;
    private readonly string? _appRoot = appRoot;
    private readonly ICalibrationFilePicker? _calibrationFiles = calibrationFiles;
    private readonly PreferencesStore? _preferences = preferences;

    public async Task<StreamsChoice?> ConfigureAsync(string path, Ch10File file)
    {
        var vm = new ConfigureStreamsViewModel(path, file, _dialogs, _files, _appRoot, _calibrationFiles,
                                               _preferences is null ? null : new DialogFolders(_preferences));
        await _dialogs.ConfigureStreamsAsync(vm);
        return vm.Accepted ? new StreamsChoice(vm.ToRunRequest(), vm.Setups, vm.TimeChannelIndex) : null;
    }
}
