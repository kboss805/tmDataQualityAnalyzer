# The file dialogs' folders: the rest of #446

**Status:** scoped, not started. Found by the code-cleanup sweep after v3.7.2. Nothing here is committed to a version.

v3.7.2 (#446) gave each of the main window's seven file dialogs its own folder, kept between sessions in
`Preferences.Folders` (`FileDialogFolders`, keyed by `FileDialog`). Two things were left as they were, and the sweep
found that they behave differently from what #446 built. Both are behavior changes: the choices marked **(decide)**
are the user's.

## 1. Configure Streams keeps its folders a second, older way

### What it does now

- **The calibration recording's folder** is a preference of its own, `Preferences.LastCalibrationFolder`
  (`src/TmDq.App/Models/Settings/Preferences.cs`). It is read and written by `DialogConfigurator`, and handed by hand
  through `ConfigureStreamsViewModel` (`_lastCalFolder`) and `StreamSetupViewModel` (`LastCalFolder`) to
  `ExtractCalibrationViewModel` (`CalFolder`). Held by `PreferencesTests.TheLastCalibrationFolderIsKeptBetweenSessions`.
- **Every other dialog of Configure Streams shares one folder:** Load Frame Sync, Load Receiver Params, both Saves and
  Extract Calibration's step-file browse share `_lastFolder` (`ConfigureStreamsViewModel`, `StreamSetupViewModel`). It
  is never saved and starts empty each time Configure Streams opens. That is the shared-folder model #446 took out of
  the main window.
- **When each is taken back differs:**
  - `_lastCalFolder` is taken back from a setup dialog whether it was accepted or canceled
    (`ConfigureStreamsViewModel.cs`, around line 115); `_lastFolder` only when it was accepted.
  - A canceled Extract Calibration still moves the setup's `_lastFolder` to its step folder
    (`StreamSetupViewModel.cs`: `_lastFolder = extract.StepFolder ?? _lastFolder`).
- **Load starts in the shipped folder:** Load starts in `settings\<subfolder>` beside the exe whenever that folder
  exists (`StreamFiles.LoadFolder`), so the remembered folder only reaches Save.

### Proposal

- Add Configure Streams' dialogs to `FileDialog` / `FileDialogFolders`. Then hand the dialogs `ShellPreferences`
  (`FolderFor` / `Remember`), or a narrow interface over it, instead of folder strings passed through three view models.
- Move `LastCalibrationFolder` into the new slot the way `LastFolder` was moved: read as the slot's fallback, never
  written again.
- **(decide)** Which dialogs get a slot of their own: the calibration recording, the step file, frame-sync files and
  receiver-parameter files are the natural four; Load and Save of one kind of file could share one.
- **(decide)** Whether Load keeps starting in the shipped `settings\` folder, or starts where that Load was last used
  once it has been.
- **(decide)** Whether a canceled dialog moves a folder. #446's main-window dialogs answer this inconsistently too
  (section 2), so answer it once for both.

### Checks it needs

- A mutant list of its own (or an extension of `eng/mutants/file-dialog-folders.json`), each slot's read, write and
  fallback mutated, as FD1 to FD21 did for #446.
- The manual's "Settings between sessions" item (`assets/usermanual.html`) and the Preferences paragraph of
  `docs/guide.md` (Architecture), which both describe today's split.

## 2. The main window's dialogs disagree on when a folder is remembered

### What it does now (`src/TmDq.App/ViewModels/MainWindowViewModel.cs`)

| Dialog | Remembered | So a failure afterwards |
| --- | --- | --- |
| Open (also a drop, Recent Files, the command line) | when the recording is chosen, before it is read | still moves it (a recording that fails to open, or whose Configure Streams is canceled) |
| Import CSV | when the file is chosen | still moves it (an unreadable or unrecognized file) |
| Process Multiple Files' recordings | when they are chosen (the first one's folder) | still moves it (a batch canceled at the confirmation) |
| Export | after the first file is written | does not move it |
| Save Template | after the template is written | does not move it |
| Process Multiple Files' template | after the template is read | does not move it |
| Process Multiple Files' output folder | when the batch is confirmed, before anything is written | still moves it |

- **The output folder is stored as typed:** it goes through `Path.GetFullPath` rather than `RememberFolderOf`. A
  relative or mistyped folder is resolved against the process's current folder and remembered.
- **The fallbacks (`FolderFor`):** Export follows Open, then Import CSV; the batch's recordings follow its template; its
  output folder follows its recordings. The batch's template does not follow Save Template, so a template just saved
  is not where Process Multiple Files looks for one.

### Proposal

- **(decide)** One rule for all seven: remembered on success (nothing failed or was canceled after the choice), or
  remembered on choice. On success is the stricter and matches three of the seven already.
- **(decide)** Whether the batch's template follows Save Template (and the reverse).
- Refuse, or resolve against something stable, an output folder that is not fully qualified
  (`Path.IsPathFullyQualified`) before it is remembered or used.

### Checks it needs

- Extend `eng/mutants/file-dialog-folders.json`: for each dialog moved to the new rule, a mutant that remembers before
  the failure, caught by a test that fails the step after the choice.
- `docs/guide.md` US1.1's folder criterion and the manual's "Settings between sessions" item, if the rule is stated
  there.
