using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TmDq.App.Models.Help;
using TmDq.App.Services;
using TmDq.App.Views.Dialogs;

namespace TmDq.App.Platform;

/// <summary>The manual opened in the browser, About in a box over its owner.</summary>
public sealed class WindowHelpActions(Window owner) : IHelpActions
{
    public const string AboutTitle = "About", ManualTitle = "User Manual";
    public const string ManualNotWritten = "Could not open the user manual.";

    private readonly Window _owner = owner;

    public static string AboutText =>
        "TM Data Quality Analyzer\n\nVersion " + AppInfo.Version + "\n\n" +
        "Analyzes Frame Sync Lock rate, bit error rate, DQM/DQE bit error probability and Receiver SNR from " +
        "IRIG 106 Chapter 10 PCM recordings, and plots them over time.";

    public async Task OpenManualAsync()
    {
        string? path = HelpManual.PathToOpen(AppContext.BaseDirectory, Path.GetTempPath());
        if (path is null || !await _owner.Launcher.LaunchFileInfoAsync(new FileInfo(path)))
            await new ReportWindow(ManualTitle, ManualNotWritten).ShowDialog(_owner);
    }

    public Task ShowAboutAsync() => new ReportWindow(AboutTitle, AboutText).ShowDialog(_owner);
}
