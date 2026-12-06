using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TmDq.App.Models.Settings;

namespace TmDq.App.ViewModels;

/// <summary>
/// What the shell remembers between sessions (plan step 4.8), each change written at once: Recent Files, the theme
/// (US9.0), the log sidebar, each file dialog's folder and the legend's visibility. The main window reaches it through
/// its own members, which pass its notices on.
/// </summary>
internal sealed class ShellPreferences : ObservableObject
{
    private readonly PreferencesStore _store;

    public ShellPreferences(PreferencesStore store)
    {
        _store = store;
        ClearRecentFilesCommand = new RelayCommand(() => SetRecentFiles(Array.Empty<string>()));
        UseLightThemeCommand = new RelayCommand(() => IsDarkTheme = false);
        UseDarkThemeCommand = new RelayCommand(() => IsDarkTheme = true);
        ToggleSidebarCommand = new RelayCommand(() => SidebarVisible = !SidebarVisible);
    }

    /// <summary>The recordings and CSVs opened last, the newest first (the menu's Recent Files).</summary>
    public IReadOnlyList<string> RecentFiles => _store.Current.RecentFiles;

    public IRelayCommand ClearRecentFilesCommand { get; }

    public void SetRecentFiles(IReadOnlyList<string> files)
    {
        _store.Update(p => p with { RecentFiles = files });
        OnPropertyChanged(nameof(RecentFiles));
    }

    /// <summary><paramref name="path"/>, in full, at the top of Recent Files.</summary>
    public void AddRecentFile(string path) =>
        SetRecentFiles(Models.Settings.RecentFiles.Add(RecentFiles, Path.GetFullPath(path)));

    /// <summary>The dark theme (v2.x's default too) or the light one.</summary>
    public bool IsDarkTheme
    {
        get => _store.Current.IsDark;
        set
        {
            if (value == IsDarkTheme) return;
            _store.Update(p => p with { Theme = value ? Preferences.DarkTheme : Preferences.LightTheme });
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLightTheme));
        }
    }

    /// <summary>The light theme: the other half of <see cref="IsDarkTheme"/>, for the Settings menu's two entries, one
    /// of which is checked.</summary>
    public bool IsLightTheme => !IsDarkTheme;

    public IRelayCommand UseLightThemeCommand { get; }

    public IRelayCommand UseDarkThemeCommand { get; }

    /// <summary>The log sidebar shown (the title bar's toggle, Ctrl+B).</summary>
    public bool SidebarVisible
    {
        get => _store.Current.SidebarVisible;
        set
        {
            if (value == SidebarVisible) return;
            _store.Update(p => p with { SidebarVisible = value });
            OnPropertyChanged();
        }
    }

    public IRelayCommand ToggleSidebarCommand { get; }

    /// <summary>The folder <paramref name="dialog"/> starts in: where it was last used; else, for a dialog not used
    /// yet, where the first of <paramref name="before"/> that has been used was (the dialogs it follows); else the one
    /// folder the dialogs shared before each kept its own. Nothing is told of a change: it is read when a dialog
    /// opens.</summary>
    public string? FolderFor(FileDialog dialog, params FileDialog[] before)
    {
        FileDialogFolders folders = _store.Current.Folders;
        return folders[dialog] ?? before.Select(b => folders[b]).FirstOrDefault(f => f is not null)
               ?? _store.Current.LastFolder;
    }

    /// <summary><paramref name="folder"/> is where <paramref name="dialog"/> starts from now on, in this session and
    /// the next.</summary>
    public void Remember(FileDialog dialog, string folder) =>
        _store.Update(p => p with { Folders = p.Folders.With(dialog, folder) });

    /// <summary>Whether the legend is wanted (US4.0, US4.1).</summary>
    public bool LegendVisible
    {
        get => _store.Current.LegendVisible;
        set => _store.Update(p => p with { LegendVisible = value });
    }
}
