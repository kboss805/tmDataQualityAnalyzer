# tmDataQualityAnalyzer — AI Assistant Guide

This file provides context and guidelines for AI assistants working on the tmDataQualityAnalyzer project.

## Version Information

- **.NET**: .NET 10 SDK; the application is Avalonia 12 (`src/TmDq.App`).
- **Compiler**: MSVC 2022 (Visual Studio 2022 C++ Build Tools, MSVC 14.44 / v143, pinned by `eng\env.ps1`) for
  the native core. This is the only supported toolchain; CI builds with it too (`windows-2022`, checked by the job).
- **C++ Standard**: C++20 (`std::format`, `std::span`, `inline constexpr` throughout `constants.h`).
- **Shipping application** (from v3.0.0): the Avalonia 12 application on .NET 10 (`src/TmDq.App`) over the native
  core (`tmdq_core.dll`), packaged by `deploy/build_package.ps1`. v3.0.0 replaced the v2.x application;
  `docs/changelog.md` records the move.
- **Project Version**: 3.8.1 — defined once in the `AppVersion` struct in `src/core/include/constants.h`; `eng/AppVersion.props` reads it for every assembly, and the package script and the manual build read it too, so no other file carries a duplicate version literal

## User Stories

The stories below follow the workflow a first-time user takes through the application: open a file and choose what to process (US1), define the per-stream parameters (US2), view the resulting data-quality metrics (US3), customize the plot (US4), manage configuration files and calibration (US5), export and re-import results (US6), and the cross-cutting concerns of input validation (US7), installation (US8), and theming (US9); US10 imports another application's CSV.

**Status: US1.0 to US10.0 are Complete** — implemented, tested and shipped. Every acceptance criterion of those is delivered functionality (`[x]`), each held by a test or a recorded manual check (`docs/records/parity.md` maps those of v3.0.0; the criteria added since have no row in it), and each of those stories carries a **Complete** marker in its heading. New work is tracked as new stories appended after US10.0 (the third-party CSV import, completed after v3.2.0), its criteria open (`[ ]`) until it is built and tested.

### US1.0: Open a Ch10 file and configure which streams to process — Complete

**As a** telemetry engineer or data analyst
**I want to** select streams to process and configure their parameters in a single configuration/processing dialog window upon opening a Ch10 file
**So that** I can apply the specific parameters defined in US2.0 and US2.1 to each individual telemetry stream before starting the decommutation process.

**Acceptance Criteria:**

- [x] A dialog window is presented when the user opens a new ch10 file.
- [x] The dialog window lists all streams identified in the ch10 file.
- [x] The dialog window allows the user to select the streams to process for SNR data and/or framesync lock statistics.
- [x] Each stream row shows a Ready indicator (checkmark or X) reflecting whether that stream is configured and valid to process.
- [x] An "All" toggle checks or unchecks every stream's Process flag in one action.
- [x] The dialog window allows the user to specify the framesync pattern, frame length, framesync mask, and bitrate parameters for each telemetry stream.
- [x] The dialog window allows the user to recall/restore previous frame parameters for each stream using configuration files.
  - **Scope:** Frame-sync Load/Save round-trips the frame sync pattern, sync mask, words/frame (bits per frame), and the two stream-format flags — **Invert Data** and **Derandomize**. Those two describe how the recording's bits are encoded (US2.0 calls NRZ-L / RNRZ-L a PCM code format), so a saved pattern file is only usable if it carries them: loading PRN-15 into a randomized stream and having to check Derandomize by hand every time is the bug this fixes. **Data Rate** and **Sample Rate** stay out — the first is usually TMATS-derived and the second is an output resolution the operator chooses per session, so neither belongs to the pattern. Keep the core's `FrameSyncFile` read and write symmetric (the app's `StreamFiles.LoadFrameSync` / `SaveFrameSync` call them).
  - **Compatibility:** a file with no `Randomized` key (every pattern file written before this, including the shipped PRN ones) leaves the operator's current choice alone rather than clearing it.
- [x] The dialog window allows the user to specify the SNR signal data parameters to be used for SNR signal data streams.
- [x] The dialog window allows the user to recall/restore previous SNR signal data parameters using configuration files.
- [x] Load and Save of frame-sync files share one folder, and of receiver-parameter files another, each where that kind of file was last loaded or saved, in this session and the next; until one has been, Load starts in the shipped `settings` subfolder. Extract Calibration's step file and calibration recording each keep theirs too, the recording starting where the step file was until a recording has been read. A folder is remembered once its file was read or written, though the dialog is canceled after (`StreamSetupViewModelTests.LoadStartsInTheShippedFolderUntilEachKindHasItsOwnAndSaveInItsOwn`, `CalibrationDialogTests.BrowseStartsInTheShippedStepFilesThenWhereItLastReadOne`, `PreferencesTests.ConfigureStreamsKeepsEachOfItsDialogsFoldersBetweenSessions`).
- [x] The dialog window closes when the user clicks the "Process" button.
- [x] The dialog window closes when the user clicks the "Cancel" button.
- [x] Once the user selects "Process", the dialog window closes and the main window is updated with the processed data.
- [x] Opening a recording stacks: with something on the plot (an earlier recording, an import), the recording is processed and added beside it as a recording of its own, named for its file in the Plot File selector and in Remove Files (a second file of the same name, compared as Windows compares file names, ignoring case, is told apart: "name (2)"), with the plot's title and everything shown, colors included, left as they were; the first recording opened into an empty plot titles it. Nothing the user opens, imports or drops on the window replaces what the plot shows, and a recording that fails or is canceled changes nothing. To start again the user removes a file (**Remove Files...**) or clears the plot (**Clear Plot...**).
- [x] Progress is shown in a modal dialog, separate from the main window, while streams are processing.
- [x] Once processing has started, the user can cancel it via a Cancel action that stops every stream currently being decommutated.

### US1.1: Batch-process multiple Ch10 files that share the same channel layout — Complete

**As a** telemetry engineer or data analyst
**I want to** select several Chapter 10 files that share the same PCM channel IDs, configure the per-stream processing once, and process them all in a single action
**So that** I don't have to open and re-configure every file individually when running the same analysis across many recordings.

**Acceptance Criteria:**

- [x] The user can batch-process multiple `.ch10` files in one action by applying a saved template (the hamburger menu's **File > Process Multiple Files...**): pick a template, then multi-select the files.
- [x] The per-stream processing is configured **once** when the template is created (**File > Open** a file → configure in the Configure Streams dialog → **File > Save Template...**); that configuration is applied to every selected file.
- [x] Files are matched to the template by PCM channel ID; a file whose channel-ID set differs is skipped and the user is told which channels are missing/extra.
- [x] All processed files are retained in memory; the user can optionally also export a CSV + Frame Sync Lock and Missed Frames images per file to a chosen folder, auto-named from each source file (up to its first dot; a file whose name another file of the batch already has is named apart, "2024 (2)", so no file's export overwrites another's).
- [x] Progress is shown while the batch runs, and a summary reports how many files were processed vs. skipped.
- [x] Each of the main window's file dialogs starts where it was last used, in this session and the next, and using one never moves where another starts: Open, Import from CSV, Export, Save Template, and Process Multiple Files' template, recordings and output folder each keep their own. A dialog not used yet starts where the one it follows was (Save Template and the batch's template where the other was; the batch's recordings where its template was, its output folder where its recordings are; Export as US6.0 says), else in the one folder the dialogs shared before. A folder is remembered only once what was chosen was used: a recording whose channels were read, a CSV imported, a file written, a template read, a batch confirmed; a file that could not be opened or a batch canceled at its confirmation leaves it where it was. The batch's output folder must be given in full: Process is unavailable for a relative one (`PreferencesTests.EachFileDialogStartsWhereItWasLastUsedAndUsingOneNeverMovesAnother`, `PreferencesTests.ADialogNotUsedYetStartsWhereTheOneItFollowsWasElseInTheFolderItHadBefore`, `TemplateBatchTests.ApplyTemplateReadsTheTemplateChecksTheFilesAndRunsTheOnesThatMatchOnceConfirmed`).
- [x] A saved template round-trips the same per-stream settings the Configure Streams dialog captures (frame-sync, SNR, calibration references), and — optionally — per-series names/colors.
  - **Scope:** Matching is **exact channel-ID set** (a file must have the same PCM channel IDs as the template, no more/fewer). This story is orthogonal to US2.2 (apply-to-all *within* one file). Templates carry **no file paths** — settings only, applied to whatever files the user picks. The only batch entry point is **File > Process Multiple Files...** (the template batch; there is no direct multi-file open, and no Add/Remove Source); templates are the sole way to configure a batch.
  - **Config application:** each file's run feeds the template's `StreamConfig`s through unchanged (`TemplateBatch.ToRunRequest`); the reader dispatches each stream by `pcmChannelId`, which is safe precisely because of the exact-set match. **Non-linear calibration:** a template stores only the calibration *input references* (not the extracted profile), so **all batch files process with the linear slope/offset fallback**. Non-linear step calibration is available for single-file processing only; re-extraction on template apply is a possible future add.
  - **Custom names/colors:** captured only when **saving a template** from an already-processed, customized plot (`PlotTemplates.Build`), and reapplied per file after each run (`PlotTemplates.ApplyAppearance`, matched by channel id + metric/receiver/channel), a receiver's name with them (a look's `receiverName`, left out of the file where there is none, so a template without names is written as it always was); a later file's run colors only its own series, so every file keeps the template's colors. Every file's copy of a channel intentionally shares the same name/color (they are the same channel across recordings); use the **Plot File** selector to view one file at a time when per-file distinction matters.
  - **Retain-all + file selector:** a batch always keeps every processed file in memory; the plot's right-click **Plot File** submenu chooses which file to view; a batch leaves the plot on the first file (`BatchRunner`), and "All files (overlaid)" is there for comparison; the right-click **Remove Files...** asks which recordings, batch files and imported CSVs to drop, in a checklist, and `PlotViewModel.RemoveSources` removes every series of them in one redraw (the plot, Customize View, the readout and the next CSV export no longer have them, its name goes from Plot File, elapsed zero moves up to the earliest sample left when it held the earliest, every sample keeping its clock time, and the view is fitted again only when what is drawn changed; the only recording left empties the plot as a new one starts), `PlotCommands.RemoveFileAsync` asking through `IPlotPrompts.ChooseManyAsync` (`ChecklistWindow`: a box for each file, Select All with a count, OK reading "Remove 3 Files" and held while none is checked, the list scrolling past about ten files in a window that keeps its size). The filter is a `PlotViewModel` source gate (`SetVisibleSource`) orthogonal to per-series visibility and the **View Mode** (lock %/accumulation) selector. Optional per-file export runs as a post-pass (`BatchRunner` shows each source alone, then writes its CSV, and a `_framesync_lock.png` and `_missed_frames.png`, through `SessionExport`), each named with the file's name in Plot File: its base name, made different from the batch's others (`MainWindowViewModel.UniqueName`, compared as Windows compares file names).
  - **Status: implemented** (Save/Apply Template, one `BatchRunner` batch loop, retain-all + Plot File selector), every part tested in `TemplateTests` and `TemplateBatchTests`, the batch over copies of the committed PRN sample. See `docs/design/processing-template-design.md`.

### US2.0: Define the key parameters required to process the framesync lock statistics and frame sync error accumulation — Complete

**As a** telemetry engineer or data analyst
**I want to** define the rules and key parameters (frame sync pattern, frame length, framesync mask, PCM code format, etc.) required to properly decommutate and calculate frame lock statistics and frame sync error accumulation for telemetry streams
**So that** these parameters can be applied per-stream in the processing dialog window (defined in US1.0) and saved/loaded from configuration files (defined in US5.0).

**Acceptance Criteria:**

- [x] The user can define the frame sync pattern and frame length for each telemetry stream of interest.
- [x] The application accepts frame sync pattern sizes up to 64 bits in length.
- [x] The application accepts frame sync masks up to 64 bits in length.
- [x] The application accepts frame lengths up to 65,536 bits in length.
- [x] The user can select from one of the following PCM code formats: NRZ-L, RNRZ-L.
- [x] The user can calculate frame sync lock statistics for the telemetry streams present in the .ch10 file (one or more PCM channels; no fixed stream-count cap is enforced).

### US2.1: Define the key parameters required to process the receiver AGC sample data — Complete

**As a** telemetry engineer or data analyst
**I want to** define the rules and key parameters (frame sync pattern, frame length, framesync mask, PCM code format, etc.) required to decommutate and process telemetry streams containing receiver AGC sample data
**So that** these parameters can be applied per-stream in the processing dialog window (defined in US1.0) and saved/loaded from configuration files (defined in US5.1).

**Acceptance Criteria:**

- [x] The user can define the frame sync pattern and frame length for the telemetry stream of interest.
- [x] The application accepts frame sync pattern sizes up to 64 bits in length.
- [x] The application accepts frame sync masks up to 64 bits in length.
- [x] The application accepts frame lengths up to 65,536 bits in length.
- [x] The user can select from one of the following PCM code formats: NRZ-L, RNRZ-L.
- [x] The user can define the number of receivers and the number of channels per receiver in the telemetry stream of interest.
- [x] The user can define the scale of the receiver AGC sample data in dB/V.
- [x] The user can define the voltage range of the receiver AGC sample from one of the following values: 0-5V, 0-10V, +/-5V, +/-10V.
- [x] The user can define the polarity of the receiver AGC sample data: positive or negative.

### US2.2: Apply one stream's configuration to all matching streams — Complete

**As a** telemetry engineer or data analyst
**I want to** configure one telemetry stream in the per-stream setup dialog and apply those settings to every other selected stream of the same mode in a single action
**So that** I don't have to re-enter identical parameters across many streams when a file contains several streams with the same format.

**Acceptance Criteria:**

- [x] The Frame Sync Lock and Receiver SNR setup dialogs each provide an "Apply to all `<mode>` streams" toggle next to the OK/Cancel buttons.
- [x] When enabled and the user clicks OK, the entered settings are copied to every stream that is selected for processing and shares the same mode.
- [x] Streams of a different mode are left unchanged.
- [x] Each affected stream is marked configured/ready and its readiness indicator updates.
  - **Scope:** Orthogonal to US3.1 (frame sync error accumulation); split out as its own story. Fan-out copies the same fields the setup dialog writes (`StreamRules.ApplyToAll`, called by `ConfigureStreamsViewModel`); it does not widen the Frame Sync Load/Save TOML boundary defined in US1.0.

### US3.0: View the framesync lock statistics for IRIG 106 formatted PCM telemetry streams contained in .ch10 files — Complete

**As a** telemetry engineer or data analyst
**I want to** view the framesync lock statistics (percentage of time the telemetry stream is in sync) for PCM data streams in IRIG 106 formatted .ch10 files
**So that** I can view the framesync lock statistics for one or more telemetry streams versus time.

**Acceptance Criteria:**

- [x] The user can view the framesync lock statistics (left hand y-axis) versus time (x-axis) in a plot window.
- [x] The user can select which telemetry stream(s) framesync lock statistics to view in the plot window.
- [x] The user can select the time window to view the framesync lock statistics in the plot window.
- [x] The user can select framesync lock statistics for the following sample windows: 10ms, 100ms, and 1s.
- [x] A progress bar updates as the application is processing the framesync lock statistics.

### US3.1: View Accumulated Missed Frames Over Time — Complete

**As a** telemetry data analyst
**I want to** quantify and plot the accumulated missed frames over time for my PCM streams
**So that** I can quantitatively evaluate how frame sync errors are accumulating over time.

**Acceptance Criteria:**

- [x] The user can view the accumulated missed frames (left hand y-axis) versus time (x-axis) in a plot window.
- [x] The user can switch the left-axis view between framesync lock (%) and accumulated missed frames modes (context menu > View Mode).
- [x] The user can select which telemetry stream's accumulated missed frames to view in the plot window.
- [x] Missed frames are accumulated per telemetry stream against that stream's own frame parameters.
  - **Scope:** A "missed frame" is a discrete loss-of-lock event — while in lock, the stream ran past the expected minor-frame boundary (`bits_in_frame`) without a sync match. The metric is a cumulative count of these events per stream, counted over the whole recording, and only ever increases. It is NOT a bit-level (Hamming/BER) error count. The user-facing label is "Accumulated Missed Frames" (`PlotViewModel.MissedFramesAxisLabel`); this is the canonical term across the UI, release notes, and code.

### US3.2: View SNR signal data from IRIG 106 formatted PCM telemetry streams contained in .ch10 files — Complete

**As a** telemetry engineer or data analyst
**I want to** view SNR signal data (in dB) derived from telemetry receiver AGC samples (raw integer energy values from 0 to 65,535) included in PCM data streams within IRIG 106 formatted .ch10 files
**So that** I can view the SNR signal data for one or more receiver channels versus time.

**Acceptance Criteria:**

- [x] The user can view the SNR signal data (right hand y-axis) versus time (x-axis) in a plot window.
- [x] The user can select which receiver/channels SNR signal data to view in the plot window.
- [x] The user can select the time window to view the SNR signal data in the plot window.
- [x] The user can select one of the following time periods to average SNR signal data over: 1 s, 100 ms, 10 ms (the setup dialog's Average Period).
- [x] Samples are converted from raw integer energy values to Volts (V) using the voltage range and polarity.
- [x] Volts are then converted to decimal dB values using the scale (dB/V).
- [x] A progress bar updates as the application is processing the SNR signal data.

### US4.0: Configure plot window navigation and information — Complete

**As a** telemetry engineer or data analyst
**I want to** configure how the processed framesync lock statistics and SNR sample data is displayed in a plot window
**So that** I can quickly analyze data in the plot window.

**Acceptance Criteria:**

- [x] The plot fills the central area of the main application window (the log occupies a toggleable left sidebar).
- [x] Before anything is plotted the chart shows its empty grid, as v2.x's did: the left axis's values (0.0 to 100.0) and the time axis's tick marks, with no time labels until there is a time.
- [x] The main window opens at 1920 x 1080, centered, as v2.x's did (no larger than the screen's working area), with a status bar under the log and the chart (below).
- [x] The chart occupies the entire plot area: there are no external control rows. Every plot control is reached from a **right-click context menu** on the chart, whose items are disabled until data is loaded.
- [x] The context menu provides: **Set Plot Title...**, **Plot File** (which processed file to view), **Remove Files...** (drops every series of the recordings, batch files and imported CSVs checked, keeping the others; the file shown alone starts checked, or else the first; a long list scrolls), **Clear Plot...** (drops all of them, after asking, with the title and the view), **View Mode** (Lock % / Missed Frames), **Customize View** (Manual Override... / Auto Color / Reset Colors...), **Show Legend** (checkable), **Readout** (which series the crosshair reads), **X Axis** (Set Time Window... / Zoom Back / Reset Span), **Y Axes** (Set Left Min... / Set Left Max... / Set Right Min... / Set Right Max... / Reset), and **Reset View**. Export is deliberately not here — it writes a CSV, an image and the log, which is a file operation on the session rather than a plot control, so it lives only in the main menu beside Import CSV.
- [x] The user can specify a custom title for the plot (context menu > Set Plot Title...).
- [x] The left Y axis is labeled with its unit of measure, average framesync lock percent.
- [x] The right Y axis is labeled with its unit of measure, SNR in decibels.
- [x] The bottom X axis is labeled with elapsed file time (DDD:HH:MM:SS), not raw seconds.
- [x] The Y axis automatically scales to the data's min/max values.
- [x] The X axis automatically scales to the full time span of the loaded data.
- [x] The user can set a time window to zoom and pan the X axis to just that range (context menu > X Axis > Set Time Window..., entered as DDD:HH:MM:SS; values outside the file range are clamped with a warning in the log). **X Axis > Reset Span** restores the full span.
- [x] The user can manually override either end of either Y axis (context menu > Y Axes > Set Left/Right Min... and Set Left/Right Max...). A limit left alone still scales automatically; a minimum is taken as given and the maximum yields to it, never closer than `PlotViewModel.MinAxisSpan`, so no entry can invert or collapse an axis. **Y Axes > Reset** clears all four overrides.
- [x] The mouse wheel zooms the X axis.
- [x] A mouse click and hold pans the X axis.
- [x] A large plot stays responsive while the wheel, a drag or a held pan or zoom key (the arrows, `+` and `-`) moves it: a dense series is drawn from each pixel column's minimum, maximum and mean, looked up in an index the core builds once per long series rather than walked sample by sample, and while a gesture moves a plot that takes longer than 30 ms to paint, each band is drawn as its outline and each line one pixel wide, the full picture coming back when the drag or the key is released or 150 ms after the last wheel notch. Keys that jump once (`Home`, `Backspace`, `R`) are not gestures and are never drafted. The draft is still each column's minimum to maximum, so a one-sample dropout shows in it; the series, the readout, the CSV and an exported image never change with it (`PlotDraftTests`, `test_chartgeometry`).
- [x] The user can show or hide individual Frame Sync Lock and Receiver SNR series.
- [x] Two movable legend overlays float inside the chart instead of sitting in a separate panel below it, each under its own title: **Framesync Series** shows a line-swatch and label for each visible Frame Sync Lock (or missed frames) series, and **SNR Series** the same for each visible Receiver SNR series, so which entry is which metric is never a guess. A legend with nothing to list is not drawn.
- [x] The user can click-drag either legend anywhere inside the plot area to keep it clear of data of interest.
- [x] The legends default to the top corners of the plot area, level with each other, and reset there each new session: **Framesync Series** at the top left and **SNR Series** at the top right. The SNR legend's right edge stops a margin short of the right axis's labels, and the Framesync legend starts a margin inside the left axis's, instead of covering them; both start below the View Mode and Reset View chips.
- [x] The user can show or hide the legends, both together, from the context menu's **Show Legend** item (or `L`). The choice persists across sessions, and hidden legends are excluded from exported images.
- [x] Each legend's background is translucent so plot data behind it stays visible.
- [x] Each legend's height is capped with a vertical scrollbar for dense plots, such as a Receiver SNR file with 48+ channels; its title stays in place while the rows scroll.
- [x] Receiver SNR legend rows show a short label (channel id, or the stream's name where a template carries another for it, plus receiver/channel code) instead of the full TMATS-derived stream title, though the full name remains available via tooltip and in CSV export headers.
- [x] Each receiver of a Receiver SNR stream is named in Customize View, in the box beside its color (its L, R and C then read `Pod A L`, `Pod A R` and `Pod A C` in the legend, the readout and the Readout menu, as an antenna's stream reads `Pod A H`: `PlotViewModel.LegendLabel`, `ReadoutName`). This holds for every SNR file, a processed recording or an imported CSV, and a phased array antenna's streams (US10.0) are named in the same box by the same code: one group (`ReceiverGroup`), one rename (`PlotViewModel.RenameReceiver`), and one place the name is kept, `PlotSeries.ReceiverName`: the plot's and the dialog's only, every series keeping its own name (a receiver's are the CSV columns, what a file reads back by). Giving a group its own name takes the name away: a receiver's "RCVR n", an antenna stream's name in its log. An antenna's legend row keeps its unit's name first in a log of several units (`PlotSeries.AntennaLead`, which the import sets), and a named group's legend row, a receiver's or an antenna's, shows its series' own name when the pointer rests on it. The stream keeps its name: nothing in the application renames one (v3.6.0's Stream name box was removed, since a receiver's name does what it was used for). A stream name that a template carries is still put back and shown (the legend's lead, the stream list), and a column name without a channel id (an older export's `Ch 13 L_RCVR1`) is read as the core's import reads one (`CustomizeViewStateTests`, `ChartPromptWindowTests`, `PhasedArrayImportTests`, `ExportImportTests`).
- [x] The legends are composited into exported PNG, SVG and PDF plot images at their placed positions.
- [x] The user can rename or recolor a Frame Sync Lock stream from the Customize View dialog (its lock and missed-frames series together); the name is trimmed, and an empty one renames nothing (`CustomizeViewStateTests`). A stream is its recording, its channel and its label, the plot's one rule for it (`PlotSeries.Stream`): a stream run again replaces its own series, a rename or a color reaches the stream's other metric, and Auto Color, the switch between lock and missed frames and Customize View's rows each take it as one, so a channel one run processes twice under two labels is two streams and two rows (`CustomizeViewStateTests`, `AutoColorTests`, `PlotTests`).
- [x] The user can recolor a Receiver SNR receiver from the Customize View dialog: its swatch sets the combined channel's (C) color, and its other channels take the lighter shades of it that a receiver is first drawn with (`PlotColors.ChannelColor`); a channel has no color of its own to set (`CustomizeViewStateTests`, `ChartPromptWindowTests`).
- [x] Frame Sync Lock curves (and a stream's missed frames, in the same color) are drawn as solid lines, one of 15 hues per stream, assigned automatically in stream order; the 16th stream takes the first hue again.
- [x] Receiver SNR curves are drawn as dotted lines in the same 15 hues, one per stream (a receiver of a processed recording, or a channel of a phased array antenna, US10.0), taken from the last hue back to the first, where Frame Sync Lock takes them from the first, so stream 1 of the two is two colors, and a lock curve and an SNR curve of the same hue are told apart by their line; the 16th stream takes the hue of the 1st again.
- [x] Within a stream the combined channel (C) is the strongest: the stream's full hue and a little thicker; its other two channels (L and R, or H and V) are two lighter tints of that hue, so the three read as one stream. The legend's swatch is dotted and as thick as its line.
- [x] When a plot opens, only the combined channel (C) of each Receiver SNR stream is shown, so a recording of many receivers stays readable; the other channels are one click away in Customize View. A receiver with no combined channel (set up with fewer than three) shows all of its channels. Frame Sync Lock curves are not affected.
- [x] A Receiver SNR receiver's channels beyond its first three (L, R and C) are each one shade lighter again, so related series stay visually grouped; Frame Sync Lock streams are never shaded.
- [x] The context menu's **Customize View > Auto Color** recolors the units of color that have a series drawn now (a recording's Frame Sync Lock stream with both its metrics, or a Receiver SNR receiver or antenna channel with its tints), in plot order, from the 15 hues less the gold, each next unit taking the hue farthest (in OKLab) from those already given, so a plot of few streams gets the most different hues; the 15th unit takes the first hue again. Every hue it gives is at least 2.0 to 1 against both themes' plot backgrounds; the gold is not on white, so it is left out. Solid and dotted lines, the tints and the combined channel's weight stay as they are; a unit with nothing drawn (hidden, or of a recording Plot File does not show) keeps its colors; two recordings' streams of one number are two units. It asks nothing, is available while a series is drawn, and refreshes once (`AutoColorTests`).
- [x] The context menu's **Customize View > Reset Colors...** asks (one entry, chosen), and on OK gives every series, shown or not, the color a plot of those series is first given, replacing colors set in Customize View, by a template or by Auto Color; Cancel changes nothing (`AutoColorTests`).

### US4.1: Distraction-free plot window — controls on the plot, not around it — Complete

**As a** telemetry engineer or data analyst
**I want to** see nothing but the plot itself, with every control reached by right-clicking the plot or from a small overlay on it
**So that** the maximum amount of screen space shows data, and the interface stays uncluttered while I analyze.

**Acceptance Criteria:**

- [x] The plot window has no external control rows: the chart fills the entire plot area.
- [x] Every plot control is reached from a right-click context menu on the chart, or from a control overlaid on the chart itself.
- [x] The context menu leads with **Set Plot Title...**, then **Plot File**, **Remove Files...**, **Clear Plot...**, **View Mode**, **Customize View** (a submenu: **Manual Override...**, the Customize View dialog; **Auto Color**; **Reset Colors...**), **Show Legend**, **Readout**, **X Axis**, **Y Axes** and **Reset View**; entries are disabled until data is loaded. Every entry is a plot control — the menu holds nothing that acts on files.
- [x] The legends can be shown or hidden from the context menu (or `L`), and the choice persists across sessions.
- [x] The persistent on-chart controls are gathered into a single chip bar at the chart's top-left (View Mode chip, Reset View chip) rather than scattered around the plot; each chip hides itself when it would be meaningless, and with neither showing the bar collapses to nothing - so it costs no chart space at rest.
- [x] Frequent actions have chrome-free gestures: Ctrl+drag / middle-drag rubber-bands a time range to zoom, double-click restores the full span, and a crosshair follows the cursor for reading several series at one instant.
- [x] Mouse-wheel zoom and click-drag pan of the X axis are retained as the primary navigation.
- [x] Adding data (a recording opened, a CSV or an antenna's log imported beside what is shown) does not take a zoom away: a window narrower than the whole span stays on the clock times it showed, moving with them when what is added starts earlier than everything shown; only a plot showing its whole span grows to the new one (`OpenStacksTests`, `PhasedArrayImportTests`).
- [x] The log/console occupies a left sidebar that the user can toggle on and off, and which is open by default. It sits flush beside the chart, divided from it by a one-pixel line that thickens and takes the accent under the pointer, and that can be grabbed a few pixels either side of it, to drag the sidebar wider or narrower (no narrower than 200 px); its text wraps to the width it is given.
- [x] Each on-chart chip is labeled and carries a tooltip naming the action it performs, so no control on the chart is an unexplained glyph.
- [x] The crosshair readout can be pinned to a chosen series (context menu > **Readout**) instead of always following whichever curve is nearest the cursor.
- [x] The most-used view actions have single-key shortcuts while the chart has focus - the Left and Right arrows step the time window, `+`/`-` zoom, `Home` restores the full span, `Backspace` steps back through the zoom history, `R` resets both axes, `V` switches metric, `L` toggles the legend - and the context menu advertises the keys it has an item for (`V`, `L`, `R`, `Home`, `Backspace`) so they are discoverable rather than hidden; the arrows and `+`/`-` have no menu item.
  - **The keys are the chart's, not the window's:** they are key bindings on `PlotView`'s root, around the chart. A
    bare-letter window shortcut would be handled ahead of the focused control, so it would
    swallow that character everywhere the user types (the plot-title prompt, the time-window
    fields, any setup dialog). A click on the chart focuses it, which is what makes them
    reachable (`TheKeysAreTheChartsAndNotTheWindows`, `AClickOnTheChartGivesItTheKeys`). A key acts only bare (`+`
    with Shift too, which is how most keyboards type it), and only when its command can run: without data, or with no
    zoom to step back from, it goes on to the window.
  - **Any further plot control** goes to the context menu or an on-chart overlay, never to a
    control around the chart: that is the standing rule this story sets, and
    `ThePlotViewIsTheChartWithItsControlsOverItAndNothingAround` holds it.
  - **The menu advertises the keys it has an item for** as the item's gesture, `V` on the View Mode items
    (`TheMenuAdvertisesEveryKeyOfThePlot`).
  - **Scope:** This story governs the *placement* of plot controls, not what they do — the underlying behaviors are specified by US4.0 (navigation/appearance), US3.1 (view mode), and US1.1 (Plot File selector). It is deliberately additive to those stories: US4.0's criteria were reworded for the new location, not replaced.

### US5.0: Recall/store framesync pattern and frame length parameters from/to configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** recall/store the parameters used to process framesync pattern and frame length in a configuration file
**So that** I don't have to re-enter the parameters every time I open the application.

**Acceptance Criteria:**

- [x] Configuration files include the framesync pattern and frame length.
- [x] User is able to save the framesync pattern and frame length to a configuration file.
- [x] User is able to recall the framesync pattern and frame length from a configuration file.
- [x] The configuration file is stored in a user specified location.
- [x] The configuration file is stored in TOML format.

### US5.1: Recall/store the default SNR signal data parameters from/to configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** recall/store the parameters used to process SNR data in a configuration file
**So that** I don't have to re-enter the parameters every time I open the application.

**Acceptance Criteria:**

- [x] Configuration files include the default parameters used to process SNR data.
- [x] User is able to save default parameters to a configuration file.
- [x] User is able to recall default parameters from a configuration file.
- [x] The configuration file is stored in a user specified location.
- [x] The configuration file is stored in TOML format.

### US5.2: Edit default SNR signal data parameters in configuration files via a dialog window — Complete

**As a** telemetry engineer or data analyst
**I want to** edit the default key parameters used to process SNR signal data streams via a dialog window
**So that** I can update the default key parameters to meet the requirements of different telemetry streams formats.

**Acceptance Criteria:**

- [x] The dialog window includes the following default parameters used to process SNR signal data streams:
  - number of receivers
  - number of channels per receiver
  - scale
  - slope (the dialog's Slope box, which holds the voltage ranges)
  - polarity
- [x] The dialog window includes a "Save" button to save the key parameters to the configuration file.
- [x] The dialog window includes a "Cancel" button to cancel the operation.

### US5.3: Non-Linear Receiver SNR Step Calibration — Complete

**As a** telemetry engineer or data analyst
**I want to** apply a non-linear step calibration to Receiver SNR streams using a Calibration CH10 file and a TOML step configuration
**So that** I can accurately groom out receiver non-linearities and plot true SNR values instead of relying on a simple linear slope/offset.

**Acceptance Criteria:**

- [x] The user can enable non-linear step calibration for a specific Receiver SNR stream in the per-stream setup dialog (via the "Apply Calibration" button, which opens the Extract Calibration dialog).
- [x] The user can load a TOML file defining the expected step values (in dB).
- [x] The user can load a Calibration CH10 file containing the recorded step data.
- [x] The user can choose which PCM and time channel of the calibration recording the step cals are read from; the dialog lists the recording's channels once it is chosen and starts on the stream's own where the recording has them.
- [x] The Extract Calibration dialog (opened by Apply Calibration) provides optional Clip Start and Clip End controls to trim leading or trailing seconds from the calibration recording before step detection.
- [x] The application automatically extracts "ideal" steps from the CAL file.
- [x] The application evaluates step extraction success independently for each receiver channel (the default is 48: 16 receivers of 3 channels).
- [x] Channels that successfully map the expected number of steps are assigned a non-linear calibration profile for the session.
- [x] Channels that fail step extraction (e.g., due to noise or no data) fall back to the standard linear (slope/offset) calibration.
- [x] A summary message box informs the user which channels succeeded and which fell back.
- [x] The summary flags a result that looks successful but may not be: a receiver whose sweep held more levels than the step file lists, and a receiver with one channel swept and another flat (the signature of a word map that does not match the recording).
- [x] Clip values that exceed the recording are reported rather than silently ignored.
- [x] The step-config TOML is preloaded when the dialog opens — the file this stream last used, else the shipped default — and the status says it was loaded automatically.
- [x] During main data processing, the application applies the non-linear calibration profile using piece-wise linear interpolation between steps.
- [x] Raw values outside the calibrated range clamp to the nearest end-step dB instead of extrapolating, so a receiver driven past the calibrated range reads the ceiling or floor value.
  - **A saturated receiver keeps its calibration:** a receiver driven past its converter's range mid-sweep is calibrated over the steps that stayed in scale, with readings clamped at the top measured step, rather than losing the whole channel to the linear fallback.
  - **The summary names what happened:** the message box names the calibrated receivers ("Calibrated: receivers 1, 3, 5, 6.") and lists each receiver that fell back with its channels and the reason.
  - **How the steps are found:** step selection is polarity-agnostic and robust to real recordings: it takes the first maximal monotonic plateau run and keeps its last `expected` plateaus, which excludes a signal-generator turn-on transient (leading) and the optional operator down-ramp (trailing) for both normal and inverted-polarity receivers. The extraction sample period is frame-rate-adaptive (100 ms floor) for fast frames, and the Extract Calibration dialog has optional **Clip Start / Clip End** controls so operators can trim leading/trailing seconds before detection. Out-of-range raw values clamp (not extrapolate) to the nearest end-step dB.

### US6.0: Export the plot as an image file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the current plot to an image file (e.g. png, pdf, etc.)
**So that** I can drop it into third-party applications such as PowerPoint to build reports and presentations without re-processing the source data.

**Acceptance Criteria:**

- [x] The current plot is exported as a single image of exactly what the chart shows: the series shown, the left axis's metric in view, the time window and axis limits as they are set, and the legends where they sit (or none when hidden).
  - **Scope:** the image is the view, not the data (the CSV is the data, US6.1), so a chart is made by setting up the screen. The interactive overlays are not part of the chart and are left out: the cursor's crosshair, a zoom band being dragged, the on-chart chips and "Loading...".
- [x] The user selects the image format from one of the following: svg, png, pdf.
- [x] The user specifies the image filename and location via the export dialog.
- [x] The movable legends are rendered into the exported image at their on-plot positions.
- [x] A single export dialog lets the user select any combination of image, data, and log exports and run them in one action.
- [x] The export dialog proposes the folder Export last wrote a file to (the first file an export writes names it), in this session and the next; until an export has written one, the folder of the last recording opened, else of the last CSV imported, else the one folder the file dialogs shared before each kept its own (v3.7.1 and earlier); and failing that, the application's own folder (`ExportImportTests.ExportProposesTheFolderItLastWroteToInThisSessionAndTheNext`).

### US6.1: Export the plotted data to a CSV file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the plotted data (framesync lock statistics, accumulated missed frames, and SNR signal data) to a CSV file
**So that** I can import the file into third-party applications such as Excel and MATLAB for further analysis.

**Acceptance Criteria:**

- [x] The current plot data is exported to a single CSV file covering every Frame Sync Lock, Accumulated Missed Frames, and Receiver SNR series, every time: shown or hidden, whichever metric the view is on.
  - **Scope:** the CSV is the data, not the view. Hiding a series, switching the left axis's metric or zooming changes what is drawn, never what is exported; only the batch run's per-file export narrows it, to one source.
- [x] The CSV file includes a timestamp column and one data column per series.
- [x] A row is one time on the clock, not one sample: each column's times are rounded to the nearest multiple of its own sample rate (the median gap between its samples, as 1, 2, 5, 10, 20, 50 ... ms, up to 100 s), so channels of one recording whose windows end a few milliseconds apart share a row (one row a second for 1 Hz data, one a tenth for 100 ms data) with every column filled. A column with no steady rate keeps its times to the millisecond.
- [x] Each column header identifies its stream and receiver/channel so the exported data is self-describing.
- [x] The user specifies the CSV filename and location via the export dialog.

### US6.2: Export the log window contents to a text file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the contents of the log window to a text file
**So that** I can keep a record of processing messages, warnings, and calibration results for later review.

**Acceptance Criteria:**

- [x] The current log window contents are exported to a plain-text file.
- [x] The user specifies the log filename and location via the export dialog.

### US6.3: Import a previously exported CSV file to visualize historical data — Complete

**As a** telemetry engineer or data analyst
**I want to** open a CSV file that this application exported in the past (US6.1) and load it directly into the plot window
**So that** I can review and visualize old data sets without re-processing the original .ch10 file.

**Acceptance Criteria:**

- [x] The user can open a previously exported CSV file via the menu's **Import/Export > Import from CSV...** entry, drag-and-drop of a `.csv` file, or the Recent Files list.
- [x] Import from CSV... opens a CSV-only file dialog and is disabled while processing.
- [x] **Open...** remains Chapter-10-only; Import from CSV... is the dedicated CSV entry point.
- [x] Importing a CSV bypasses the Configure Streams dialog and processing pipeline, parsing the file straight into the plot.
- [x] Imports stack. Imported while the plot shows anything (a processed recording, an earlier import, or an antenna's log, US10.0), the file is added as a recording of its own, named for its file in the Plot File selector and in Remove Files (a second file of the same name, compared as Windows compares file names, ignoring case, is told apart: "name (2)"), and placed by its clock time against what is shown; the plot's title, its colors and the recordings already shown stay. A file that holds several recordings (an export of a batch) is added as several, none taking the number of one already there, each named for the file and its own number ("batch, Source 3"), whether it is added or is what the plot starts with. Imported into an empty plot, the file is what the plot then shows and titles it. A file that is refused takes nothing away: the plot is as it was.
- [x] The importer accepts the application's own export format: a `Time (DOY:HH:MM:SS.mmm)` first column followed by one column per series.
- [x] Frame Sync Lock (`Lock (%)` suffix), Accumulated Missed Frames (`Accumulated Missed Frames` suffix), and Receiver SNR (`_RCVR<N>`) series are recognized by their column headers and routed to the correct axis, metric type, and color.
- [x] Imported series populate the plot, the on-plot legends, and the Customize View dialog the same way processed data does (axis auto-ranging, time window, visibility toggles all apply).
- [x] Imported data can be re-exported (CSV/image) and the recent-files list records the imported CSV.
- [x] A CSV that is not in the application's export format (e.g. the legacy `Day,Time,…` layout, a wrong/missing header, or a file with no parseable data rows) is rejected with a clear error in the log rather than producing garbage series.
- [x] Malformed or short data rows are skipped, and the user is informed how many rows were skipped.
  - **Scope:** The import is the core's CSV parser (`CsvSeriesParser`, through `PlotCsv.Parse`) behind `PlotViewModel.LoadCsv` / `LoadCsvAsync`, the matched partner of the export (`PlotViewModel.ExportCsv` / `ExportCsvAsync`, the core's `CsvSeriesWriter`; the app writes it off the UI thread, with the window busy and the columns taken before the first await); the app adds the entry points (the menu, drag and drop, Recent Files) and the error reporting. It does not add a CSV import dialog with column mapping, and it does not attempt to import arbitrary third-party CSVs — only files this application produced (US10.0 adds one third-party layout).

### US7.0: Error Checking — Complete

**As a** telemetry engineer or data analyst
**I want to** ensure the values I enter into the application are valid
**So that** I can avoid errors and ensure the data I export is accurate.

**Acceptance Criteria:**

- [x] Ensure all input fields are validated.
- [x] Error messages are displayed to the user when invalid values are entered.
- [x] Application ensures frame sync pattern only contains hexadecimal values.
- [x] Application ensures frame sync pattern is no larger than the user specified frame length.

### US8.0: Application Installer — Complete

**As a** developer
**I want to** create an application installer
**So that** I can quickly deploy the software/updates to users with all the necessary folders and settings files.

**Acceptance Criteria:**

- [x] The installer produces a code-signed application executable, and the installer itself (an MSI) is signed.
- [x] The installer is a Windows Installer package (MSI) that an administrator can deploy silently (Group Policy, SCCM, Intune); a silent install run elevated installs for all users.
- [x] The installer asks whether to install **for all users**, into Program Files (needs administrator rights), or **only for me**, into a folder of the user's choosing (by default `%LocalAppData%\Programs\tmDataQualityAnalyzer`), which needs no administrator rights.
- [x] The installer shows progress while installing.
- [x] The installer refuses to install beside an install made by the old setup program (Inno Setup, v3.4.0 and earlier), and says to uninstall that first.
- [x] The installer never overwrites an existing user TOML settings file, on upgrade or reinstall. A settings file is written only when it is absent (`NeverOverwrite`), and is left behind by uninstall (`Permanent`).
- [x] A settings file written by any earlier version stays usable: every reader supplies its own default for a key the file does not carry, so an older file degrades to "missing keys fall back to defaults" rather than to a wrong result.
- [x] New fields added to a shipped default therefore reach a **fresh install**, not an existing one. An upgraded install keeps the operator's file exactly as it stands.
  - **There is no merge of a shipped default into an existing settings file.** The installer's source (`deploy/tmDataQualityAnalyzer.wxs`) is declarative, with no custom action, and there is no `new_x`, migration, schema-version or merge logic in the core, `deploy/` or `eng/`. Confirmed on a clean machine by `deploy/sandbox/` - a first run wrote nothing under `settings\` and no registry key.
  - **The guarantee above is weaker but true, and the defensive readers are what make it safe** - `FrameSetup::readReceiverParams()` accepts both the current `[Receivers]` keys and the older `[Parameters]` spelling, an absent `Randomized` leaves the operator's choice alone rather than clearing it, and the template reader (`TemplateFile`) keeps each key's default for anything omitted (a new row's value, read from a default `StreamSetup`, which `StreamFilesTests` holds to the core's `ReceiverParamsFile.Defaults()`). A change that removed that tolerance would look harmless and would not be: it is load-bearing for this criterion, not incidental.
  - **When a merge would become necessary:** a shipped default gaining a field whose absence an old file cannot express - where "missing" and a deliberate choice are indistinguishable. `Randomized` is exactly that shape and was only safe because the reader was written to notice. Building the merge as a custom action in the MSI was scoped and deliberately not taken: it would move the installer from no custom code to scripted code, which is what keeps it cheap to maintain, and no one has asked for it (the v2.14.2 entry "US8.0 now describes the installer that exists" in `docs/changelog.md`). Rebuild the sketch from this criterion if that day comes.

### US9.0: Switch between light and dark theme — Complete

**As a** telemetry engineer or data analyst
**I want to** switch the application's visual theme between light and dark
**So that** I can use the application comfortably in different lighting conditions or to match my system preference.

**Acceptance Criteria:**

- [x] The user can toggle between light and dark theme via a menu action.
- [x] The selected theme persists across application restarts.
- [x] All windows, dialogs, and the plot update to match the selected theme immediately.
- [x] The hamburger menu opens four submenus, as a conventional application's menu does: **File** (Open..., Recent Files, then Process Multiple Files... and Save Template...), **Import/Export** (Import from CSV..., Export...), **Settings** (the theme) and **Help** (User Manual, then About). There is no Exit: the window's close button is it.
- [x] The theme is two entries of their own under Settings, **Light Theme** and **Dark Theme**, the one in use checked (a radio mark); choosing one switches every window at once and is remembered, and choosing the one in use changes nothing. Dark is the default.
- [x] The main menu has no icons: its entries are text under section headings, as VS Code's are (the icons came from the toolbar the menu replaced, and four of nine entries had one). The title bar's own buttons are font glyphs that take the theme's colors.
- [x] The menus (the main menu and the plot's) are drawn as VS Code's are: a row is 28 px high with 12 px of text padding at the sides and sits inset 4 px from the menu's edges; the row under the pointer, or reached by the keys, or whose submenu is open, is the accent (`AccentFillColorDefault`) with its text, its shortcut and its chevron white (`TextOnAccentFillColorPrimary`); the shortcut is the secondary text until then. They are the `MenuFlyoutItem*` brushes as aliases of the tokens, the paddings as resources, and a margin on every `MenuItem`.
- [x] The application is themed as VS Code's Dark Modern and Light Modern: the main window's chrome (under its title bar, and the log sidebar) is #181818 / #F8F8F8, not black, and the content (the chart, and every dialog) a shade lighter than it, #1F1F1F / white; the title bar, the log and the chart are flush, with no gaps, borders or rounded corners, divided by one-pixel lines (#2B2B2B / #E5E5E5, one under the title bar and one between the log and the chart). Text is #CCCCCC / #3B3B3B, the accent #0078D4 / #005FB8, and the controls Fluent draws (inputs, dropdowns, secondary buttons, checkboxes, menus, tooltips) take VS Code's fills and borders.
- [x] The theme is written in Fluent's vocabulary, so it can be extended the way Fluent is: the colors are Fluent's semantic tokens (`SolidBackgroundFillColorBase`, `LayerFillColorDefault`, `ControlFillColorDefault`, the strokes, the text and accent ones) as a Color and a Brush each, and every brush Fluent's controls are looked up under is an alias of the token for its job, never a color of its own. The font is Segoe UI Variable, the type scale Fluent's with VS Code's body size (caption 12, body 13: the size every control Fluent draws takes its text at, `ControlContentThemeFontSize`, and our own body text, held equal), and the corners Fluent's (4 px for a control, 8 for an overlay), each a resource that the application's own text and shapes use.
- [x] Every dialog has Fluent's ContentDialog anatomy: its content in 24 px of padding (`ContentDialogPadding`) above one footer band (`DialogFooter`: the base color under a divider) with its buttons at the right, in equal widths of at least 96 px (`ContentDialogButtonMinWidth`), 8 px apart; the default button (Enter) is the accent and Escape cancels (the progress dialog alone has no cancel key, since a run must not be stopped by one). What belongs to the choice and not to the answer ("Apply to all", "All") is at the footer's left. The dialogs built in code (`ChoiceWindow`, the prompts, `ReportWindow`) use the same footer through `DialogFooter.Compose`, so no dialog lays its own buttons out.
- [x] A setting that is on or off (Derandomize, Invert Data, Legacy Chapter 10) is Fluent's toggle switch; a choice among several (a stream to process, "Apply to all", "All", what to export) is a check box.
- [x] A status bar sits under the log and the chart, in the chrome's color under a hairline, and says in one short sentence the last thing that happened, so there is an answer with the log hidden: what is under way ("Processing x.ch10..."), what finished ("Finished processing x.ch10: 3 streams.", "Imported x.csv.", "Saved template t.json.", "Exported data, plot image and log file.", "Batch complete: 2 processed, 1 skipped."), what was canceled, or what went wrong. A success, a warning (finished with something left out) or an error is marked (a check mark, a warning sign, a cross) in Fluent's status color; what is under way, and the first prompt, is not. The sentence is the bar's alone: every path, stream and reason is in the log, and where an action failed the bar says so and points there ("Could not read the template. See the log."). The version is the log's first line and in Help > About, not in the bar. A sentence longer than the bar is cut with an ellipsis and whole in its tooltip.
- [x] A status is painted by what it means, in Fluent's status colors for the theme: success, caution (a warning), critical, or neutral (pending). The log's lines, Configure Streams' ready marks, the setup dialog's problems and calibration label, the batch confirmation's glyphs and Extract Calibration's two status lines all take them (`SystemFillColorSuccess`, `Caution`, `Critical`, `Neutral`), and follow a change of theme; none has a color of its own.
- [x] A series that is too pale to read on the light theme's white is drawn darker there, and only there: a color whose contrast against the chart's background is below 2.0 (WCAG's ratio) is drawn with its channels scaled down by the least that reaches 2.0 (`ChartPalette.SeriesColor`), in the plot's line and band and in the legend's swatch, so the Receiver SNR gold (one of the 15 stream hues) and the lighter tints of a receiver's channels are legible and the other hues are unchanged. The dark theme draws every series in its own color. The color a series is given, saves in a template and shows in Customize View is always its own.

### US10.0: Import a CSV file written by a third-party application — Complete

**As a** telemetry engineer or data analyst
**I want to** open a CSV log written by AV Inc. Phased Array Antenna Systems: one row per measurement, with an ISO 8601 time, the name of the system control unit (SCU) that logged it, a polarization (Horizontal, Vertical or Combined) and one value for each of the Phased Array Antenna's receive channels
**So that** I can plot another system's data with the same tools as the data this application measures, and compare the two, without converting the file by hand.

**Acceptance Criteria:**

- [x] The user opens the file through the entry points US6.3 has: **Import/Export > Import from CSV...**, drag-and-drop of a `.csv` file, and the Recent Files list. The application tells a log of this story's layout from a CSV it exported (US6.3) by the file itself, without asking: the two differ from their first line (`Time, Name, Polarity, …` against `Time (DOY:HH:MM:SS.mmm),…`). There is no column-mapping dialog, and an export is read exactly as US6.3 reads it.
- [x] The header is `Time`, `Name`, `Polarity`, then one column per stream (what the array calls a receive channel), `Stream 1` to `Stream N` (the sample has 30). The header names each stream: a column named otherwise is read by its name, and one left unnamed is `Stream n` for its place. The spaces after the commas are part of the format and are accepted.
- [x] The time is ISO 8601, UTC, to the millisecond (`2026-11-13T19:15:35.513Z`), and is placed on the plot's time axis the way the application's own `Time (DOY:HH:MM:SS.mmm)` column is, so an imported log and a processed recording line up by clock time.
- [x] A sample is three rows with the same time, one for each polarization (`HPol`, `VPol` and `Comb` in the file: Horizontal, Vertical and Combined, shown as H, V and C in the application), in any order; each row holds one value for every stream. The order the three rows come in does not change what is plotted.
- [x] Each column after the polarization is a stream of its own, as each receiver is in a processed recording (the file calls them `Stream 1` to `Stream 30`), and each polarization of it is one series: 30 streams of three give 90 series. The polarizations are shown as **H** (Horizontal), **V** (Vertical) and **C** (Combined), not the application's L, R and C names for a receiver's channels. Each series is named so that its stream and its polarization are plain in the legend and in Customize View; the SCU's name (`SCU1`) is part of the name when a file holds more than one.
- [x] Each stream can be renamed in Customize View, in a name box beside its color on the Receiver SNR Streams tab: its three polarizations take the name, each keeping its letter (`Stream 1 H` becomes `Pod A H`), and in a file of several SCUs, each keeping its SCU's name; the SCU itself keeps its name. The name is trimmed, an empty one renames nothing, and as nothing of the log is exported, the name is the legend's and the dialog's only; a recording's receivers are named in the same box (`PhasedArrayImportTests`, `ChartPromptWindowTests`). Beside the box is the stream's own name, the log's, and that name typed in the box takes the given one away (`PlotViewModel.GroupOwnName`, as a receiver's `RCVR n` does).
- [x] Imported series populate the plot, the on-plot SNR legend and Customize View as processed data does (axis auto-ranging, time window, visibility toggles, colors), and the file is recorded in the Recent Files list. The values are SNR in dB, drawn on the Receiver SNR axis with those of a processed recording.
- [x] Only the combined (C) series of each stream shows at first (30 of the sample's 90); the rest are a click away in Customize View. The colors are US4.0's: one hue for each stream, every series dotted as all Receiver SNR is, and the combined series the strongest of a stream's three.
- [x] A log joins the plot instead of replacing it. Imported while the plot shows anything, it is added as a recording of its own (named for its file in the Plot File selector) and placed by its clock time against what is shown, so a processed recording and the log can be compared; the plot's title and the recording stay. A log that does not overlap what is shown in time is said so in the log, and added anyway. Every import is added the same way (US6.3). Opening a recording adds it beside what is shown, as an import is (US1.0), so the comparison can be made with the log imported before the recording or after it.
- [x] A phased array log is never exported as data: the third party's system writes it, so there is nothing for this application to hand back. Export Data (CSV) does not include its series, even with them on the plot beside series of a telemetry receiver, which US6.1 still exports in full, and on a plot of an antenna's log alone the Export dialog's **Export Data** box is disabled, with a line saying why. The plot image export (US6.0) applies to a plot of these series as to any other.
- [x] A file that is neither layout, or one with this layout's header that cannot be read (a time that is not ISO 8601, no parseable data rows), is rejected with a clear error in the log that names the two layouts it was read as, not turned into garbage series, and the plot is left as it was.
- [x] A malformed or short row, or one whose polarization is none of the three, is skipped, and the user is told how many were.
  - **Scope:** like US6.3's import it is the core's CSV parser behind `PlotViewModel.LoadCsv` / `LoadCsvAsync`; it adds one recognized layout, not a general CSV importer. It replaces US6.3's rule that only files this application produced are imported, for this one layout, and leaves US6.3's flow as it was: nothing is asked, and a telemetry CSV is read exactly as before.
  - **Where the file comes from:** an AV Inc. phased array antenna, which has many receive channels (the file's streams), each measured in H, V and combined. The application's own receivers are the other shape: one receiver for each channel, with its own L, R and C. So the 30 columns are the array's streams, and an imported log is not turned into receivers.
  - **The sample** is `tests/data/av_snr_log.csv` (1.3 MB, CR LF): 7,437 data rows in 2,479 samples of three, from 19:15:35.513Z to 19:56:53.474Z on 2026-11-13 (about 41 minutes, a sample a second), one SCU (`SCU1`), 30 streams, values from -1.9 to 19.0 with one decimal, every cell filled, times never going backwards. It is the reference the tests read.

## Tech Stack

- **The application**: C# on .NET 10, Avalonia 12 (MIT) with CommunityToolkit.Mvvm - `src/TmDq.App`.
- **The native core**: C++20, built by MSBuild into `tmdq_core.dll` (`src/core`), with a C ABI (`tmdq_abi.h`)
  that `src/TmDq.Core` binds.
- **Platform**: Windows x64.
- **External libraries**: irig106utils (a vendored C library, compiled into the core) and doctest (the native tests'
  single header, `third_party/doctest`). Charting is first-party: the core builds the geometry (`chartgeometry`), the app draws
  it (`PlotChart`) with Skia. Every .NET package the app ships is open source and on the license allow-list
  (`eng/check_package_licenses.ps1`); no licensed tooling is used, and the project stays GPL-3.0.
- **History**: v2.x (up to v2.14.2) was a different user interface over the same core; v3.0.0 is the first
  release of this one. `docs/changelog.md` records every release and every step of the move.

## ⚠️ CRITICAL: Protected Files — DO NOT MODIFY

The following files are third-party library code and **MUST NOT be modified** under any circumstances:

### Protected Source Files

- `third_party/irig106/src/irig106*.c` - All IRIG 106 C source files
- `third_party/irig106/src/i106_*.c` - All i106 prefixed C source files

### Protected Header Files

- `third_party/irig106/include/irig106*.h` - All IRIG 106 header files
- `third_party/irig106/include/i106_*.h` - All i106 prefixed header files
- `third_party/irig106/include/config.h` - IRIG 106 configuration

**File Patterns to Exclude**: Any file containing `i106` or `irig106` in its name

**Reason**: These files are from an external library ([irig106utils](https://github.com/atac/irig106utils)) and are maintained separately. Modifications would:

- Break compatibility with the upstream library
- Make future updates difficult
- Potentially introduce bugs in tested code

**If changes are needed**: They should be made by wrapping/adapting the library in the core (e.g., `chapter10reader.cpp`, `ch10packetreader.cpp`, `frameprocessor.cpp`), NOT by modifying the library files directly.

## Architecture

Three layers, each tested on its own:

1. **The native core** (`src/core/include/`, `src/core/src/`): reading Chapter 10 recordings, decommutation, calibration, the file
   formats (TOML settings, the CSV export, the frame-sync pattern file) and the plot's series and geometry. Plain
   C++20 with no UI. The processing pipeline is a **single-reader / parallel-worker** one: a run reads the file exactly
   once while each selected stream is processed on its own worker thread, and the results stay in memory.
2. **The C ABI and the C# library**: `src/core` builds the core into `tmdq_core.dll` behind `tmdq_abi.h`
   (opaque handles, plain structs, a version and revision, every error as a code and a message); `src/TmDq.Core` is
   its C# binding, and nothing above it touches a pointer.
3. **The application** (`src/TmDq.App`, MVVM): Avalonia views over CommunityToolkit.Mvvm view models. The
   presentation state (what is shown, the axes, the legend, the dialogs' rules, preferences, the template JSON) is C#;
   the data and every file format the core reads or writes are the core's. Views hold no rules: code-behind does only
   what a control must (focus, pointer gestures, popups), and view models reach no control. A view model reports
  state (a color, a match, a status) and the view paints it (`StatusPaint`, in Fluent's status colors); `LayerTests` holds the layers apart.

**Multi-source plots:** the plot can hold several recordings' series at once: Open and Import from CSV add beside what is
shown, and Process Multiple Files puts a batch's there. Every recording is a source with its own id, so two recordings that reuse a PCM channel id never mix, and
all share one elapsed-seconds X axis based at the earliest sample of any of them (the core's `seriesbuilder`). There is
one processing run at a time: a batch is N runs into one accumulating plot. The plot's **Plot File** selector shows one
recording or all (`PlotViewModel.SetVisibleSource`), orthogonal to per-series visibility and the View Mode.

**Processing templates** (US1.1, `docs/design/processing-template-design.md`): **File > Save Template...** captures one processed
recording's rows of Configure Streams, its time channel's place and byte order, and each series' name and color
(`TemplateFile`, the same JSON v2.x wrote); **File > Process Multiple Files...** checks each chosen file's PCM channel ids
against the template's (the core's `TemplateMatcher`, exact-set match), then runs every match in turn (`BatchRunner`),
optionally exporting a CSV and the plot images per file. It is the one action that clears the plot first, and the
confirmation says so (`BatchApplyViewModel.ClearsThePlot`); Cancel in the progress dialog stops the batch, the files after it
skipped and the ones processed kept, and a file the core or the disk cannot finish is skipped like one that fails, with nothing of it left on the plot (its streams already drawn are removed, as a failed open's are). A template stores only a calibration's inputs, never its
profile, so a batch processes with the linear calibration.

### Core Components

#### The application (`src/TmDq.App`)

- **`MainWindow` / `MainWindowViewModel`** (`ViewModels`, `Views`): the shell - its own title bar (snap layouts on the
  maximize button), the hamburger menu (four submenus: File, Import/Export, Settings, Help; no Exit), Recent Files, drag and drop, the
  log sidebar (Ctrl+B), the themes, and the commands behind them: Open, Import from CSV, Export, Save Template, Process
  Multiple Files. Three jobs are types of their own: `ShellPreferences` (Recent Files, the theme, the sidebar, each file
  dialog's folder, the legend's choice), `SessionExport` (the data, the image and the log written out, proposed in Export's
  own folder) and `BatchRunner` (Apply
  Template's batch and each file's export). Opening a recording (`LoadAsync`) stacks: with something on the plot it removes
  nothing, appends to `Sources`, numbers the run `Plot.NextSourceId` so it never shares a source id with an import, names the recording apart from the plot's others
  (`UniqueSourceLabel`, through `UniqueName`: "name (2)"), colors its series without recoloring what is shown, and leaves the plot's title; failing or canceling it changes nothing.
  With an empty plot it is where a recording starts (`ClearRun`, then the title). An import never clears the plot either (it is added to what is shown, US6.3), and
  neither does a drop or a Recent Files entry, which go through the same two methods. **Clear Plot...** (`PlotCommands.ClearPlotAsync`, in the plot's right-click menu beside
  Remove Files...) is how a plot is emptied: it asks once, with nothing chosen for the operator to press Enter on, then `Plot.RemoveSources` takes every
  recording, whose `SourceRemoved` notices empty `Sources`. A batch (Apply Template) still clears everything first. Its dialogs, pickers, configurator, clock and preferences are handed in as
  one `MainWindowServices`; each service left out has the effect its property states. The hamburger menu is declared
  in `MainWindow.axaml` and bound to it, every entry a command, Help's two too (through `IHelpActions`).
- **Menus filled from the data** (Recent Files, Plot File, Readout): a list of `MenuChoice` (a header, a command and
  its parameter, whether it is chosen), shown through the `MenuChoice` and `RadioChoice` item themes in `App.axaml`. A
  choice whose header is `-` is drawn as the menu's separator. A list is made again only when its entries change, so
  an open menu's item is never replaced under the pointer.
- **Configure Streams** (`ConfigureStreamsViewModel` and its window) and the setup dialog (`StreamSetupViewModel`, in
  Frame Sync Lock or Receiver SNR mode), over the rules in `Models/Streams` (`StreamRules`, `StreamDefaults`, `StreamFiles`):
  one row per PCM channel, each problem shown as it arises, OK and Process held until every checked row is ready,
  Apply to all (US2.2), the pattern and receiver-parameter files' Load and Save. The limits of the setup dialog's
  fields (bits per frame, data rate, scale, receivers, channels, hex digits) are `StreamRules`' constants and nothing
  else: its messages are built from them. Neither setup dialog has an up/down incrementer: its five number fields
  (Bits Per Frame, Data Rate, and for Receiver SNR Scale, Num Rcvrs, Num Channels) are plain text boxes bound to
  `StreamSetupViewModel`'s `*Text` strings, which are what the dialog holds. Text that is not an integer (Bits Per Frame,
  Num Rcvrs, Num Channels: digits with an optional sign) or not a finite number (Data Rate, Scale: a point for the decimal
  separator, an exponent allowed, always the invariant culture) is a problem as it is typed, named in the problem list
  and holding OK just as an out-of-range value is (`... must be a whole number.`, `... must be a number.`, `... is empty.`),
  and the row keeps the value the dialog opened with until the text is valid; a range is `StreamRules`' alone. An integer
  past `int` is clamped, so the range message names it. A number is shown to three decimals (`5.000`), or with the digits
  it needs when three would change it.
  The settings folders' names (`StreamFiles.SettingsFolder` and the three folders in it) are written once, there; `StreamFilesTests`
  holds them to `constants.h`' (`kSettingsDirName`, `kReceiverParamsDirName`, `kRcvrCalsDirName`) and to the shipped tree.
- **No incrementers anywhere:** the application has no `NumericUpDown` or other up/down control (the user's decision of
  2026-11-21; `NoSpinnersTests` fails on one in any source file or window). A number is a plain `TextBox` read with
  `NumberText` (`ViewModels/NumberText.cs`: invariant culture, `ParseInteger`/`ParseNumber`/`ParseDecimal` give null for
  text that is no number, and the `Format*` give it back without losing a digit). Extract Calibration (`ExtractCalibrationViewModel`)
  behind Apply Calibration (US5.3) holds its two clips as `ClipStartText`/`ClipEndText`: text that is a number from 0 to
  `ClipMaximum` becomes the clip and extracts again once the typing stops (`ClipSettle`: `ClipSettleTime` after the last
  keystroke, which each keystroke restarts; setting `ClipStart`/`ClipEnd` extracts at once); anything else shows `Clip Start must be a number.`, `... is empty.` or
  `... must be from 0 to 100000 s.` under the fields, holds OK and leaves the clip as it was (`ClipStart`/`ClipEnd` are the
  parsed values, and setting one types it). The plot's number prompt (`NumberPromptWindow`, Set Y-Axis Minimum and
  Maximum) is a text box too: text that is not a number (a whole one when the prompt has no decimals) is said so and
  holds OK, and a number is kept inside the prompt's range and rounded to its decimals (`PlotCommands.SpinValue`) as before.
  Extract Calibration also lets the operator choose the channels of the calibration recording, which is often not the
  recording the stream was set up on: `LoadCalibrationAsync` first lists its PCM and time channels (`ReadChannels`, the
  core's `RecordingChannels.Read`, off the UI thread; a file that will not open is a cross and clears the lists), selects the
  stream's own channels where the recording has them, else its first PCM channel and its default time channel (`ChannelNote`
  says so), and `CalPcmIndex`/`CalTimeIndex` extract again; `ToRequest` carries `PcmChannelId`/`TimeChannelId`, the selected
  ones. The choice is the dialog's alone (session-only, like the calibration profiles): it is not kept in the stream's
  setup or a template. **One extraction at a time, the latest:** an extraction asked for (a clip, a channel, a step file, a
  recording) cancels the one waiting or running and drops its result (`_extractVersion`), and starts once that one has
  stopped, so there is never a second run nor a second progress dialog; the host calls `CancelExtraction` once the window has
  closed, so a clip still waiting is never extracted over a window that is gone; and a failure no one planned for is a cross
  in the recording's status line ("The calibration could not be extracted: ..."), never a "Processing..." that does not end.
- **The run** (`Models/Processing`: `StreamsRun`, `NativeCore`; `ViewModels/Dialogs/ProcessingViewModel` and its window;
  `Models/Logging/SessionLog` and `Views/Controls/LogView`): the core's run on its own threads, the modal progress dialog whose
  Cancel stops every stream, and the log. A run's outcome (`RunOutcome`) holds the core's own result of each stream that
  completed, which the plot builds its series from, and a `StreamSummary` of each (job index, label, sample and channel
  counts: what the log line and the status line say). The plot copies each series' samples into arrays of its own when it adds
  a stream (`PlotViewModel.AddStream`, a few milliseconds for millions of samples), and the result is converted no further
  (`ToProcessed` is the binding's, for tests, and `LayerTests` fails if the app calls it).
- **Startup and the smoke report** (`Startup`, `Models/Processing/FirstChannelRun`): a recording path on the command
  line opens that recording, as a file association does, and an exported CSV is imported (`Startup.OpenAsync`, through
  `OpenPathAsync` as Recent Files and a drop). With `TMDQ_SMOKE_REPORT=<file>` set as well, the application skips
  Configure Streams, runs the recording's first PCM channel with the Frame Sync Lock defaults (`FirstChannelRun`), writes
  one result line to the file and exits (0 when the stream was processed, 1 when not, 2 when the report could not be
  written: `Startup.RunSmokeAsync`, which `OpenToChartTests` runs): the installer's clean-machine test
  proves the whole path, native core included, with it.
- **A title bar follows the theme** (`Platform/TitleBarTheme`, installed by `App`): Avalonia asks Windows for a dark title bar only on Windows 11
  (build 22000+), so on Windows 10 this makes the same DWM request for every window with the system's title bar, as it opens and when the theme changes.
- **A crash leaves a report** (`CrashHandling`, `Models/Logging/CrashReporter`, `Platform/NativeMessageBox`): `Program.Main`
  installs the handling before anything else can fail, and nothing else does (the tests call what the hooks call).
  An exception left unhandled on any thread (`AppDomain.UnhandledException`) or on the UI thread (the dispatcher's own
  `UnhandledException`, hooked in `AfterSetup` so the tests' `BuildAvaloniaApp` has none) writes a text report to
  `crash-reports\` beside the preferences (`%APPDATA%\tmDataQualityAnalyzer\`, beside the exe for a portable copy) and the
  user is told once, in the operating system's own message box, where it is: the process is ending and Avalonia may be what
  failed. The report holds the version, the time, where it was raised, Windows and .NET, the exception with its inner ones, each
  frame's place in the code (the release has no symbols, so the trace has no line numbers: the release's symbols ZIP turns
  the place into one) and the last 200 lines of the session's log (`App.Compose` hands it over). The newest ten are
  kept; the same exception reaching both hooks is one report; writing never throws. The message says the report holds the
  full paths of the files and folders used (which can name the user) and to read it before sending it; what is collected is
  not cut. The place is `CrashReporter.Where`: run from IL (a build, the tests) an IL offset, `IL_002a`; in the release,
  which is compiled with Native AOT and has no IL, an offset in the exe, `tmDataQualityAnalyzer.exe+0x53c661`, which
  `eng\symbolize_frames.ps1 -Exe <exe> -Symbols <folder> -Report <report>` turns into a function and a source line with the
  release's symbols (through Windows' own `dbghelp.dll`: no debugger needed). The method's name comes from
  `DiagnosticMethodInfo`, which Native AOT keeps, not `StackFrame.GetMethod()`, which it cannot. The package script holds the
  release to that form: its smoke run reports where a crash report would place its own frame (the report's second line,
  `Startup.SmokeFrame`), which must be an offset in the exe, and the symbols ZIP must read it back to `Startup.cs`. The
  installer's smoke run installs it
  with no message box (it has no one to dismiss one). An exception no task observes does not end the process in .NET, so it is
  not a crash and is not reported.
- **Windows:** every window with a view model is XAML (`MainWindow`, `ConfigureStreamsWindow`, `StreamSetupWindow`,
  `ExtractCalibrationWindow`, `ProcessingWindow`, `ExportWindow`, `BatchApplyWindow`, `CustomizeViewWindow`), each
  loading itself through the generated `InitializeComponent()` (which fills its named controls; `AvaloniaXamlLoader.Load`
  alone leaves them null); every window without one is built in code on `DialogWindow` (`ChoiceWindow`,
  `ChecklistWindow` and the plot's prompts, which are `PromptWindow<T>`s, in `PromptWindows`, and `ReportWindow`).
  The five dialogs with an accepting command (Configure Streams, the setup dialog, Extract Calibration, Export, the
  batch confirmation) have `DialogViewModel` as their base: `CloseRequested`, `Accepted`, Cancel and `Accept()`;
  `Platform/Modal` shows such a dialog the way every host does, the view model reaching no window.
- **The plot** (`ViewModels/Plot`): `PlotViewModel` (the series built by the core, the axes and overrides, the view mode, the
  readout's pin), with its jobs in types of their own, the folder's other eight files: `PlotSources` (the recordings it holds:
  each one's name for Plot File and Remove Files, the one shown alone, their list, the id a new one takes, and what removing
  some does to the names, the one shown and the title; it reads the plot's series and never changes them, and the plot's
  members that name a recording, `SourceList`, `SetSourceLabel`, `VisibleSource`, `NextSourceId`, are it),
  `PlotTimeWindow` (the span, the window and its zoom history, the gestures and keys that move it), `PlotReadout` (what
  the readout says: the nearest sample, found by binary search in a series whose times are sorted and by looking at every sample in one whose
  times are not, as an imported CSV's can be: `PlotSeries.SortedX` says which), `PlotCsv` (the series to and from the core's CSV), `PlotColors` (the colors: a run's stream or an import's series are colored as they arrive, the plot keeping the Frame Sync Lock color each stream order was given until it starts again, so the series already shown keep theirs, the user's or a template's), `PlotCommands` (below),
  `PlotTemplates` (under Templates) and `CustomizeViewModel`
  (Customize View's state, edited as a copy of the plot and applied only on OK; its rows and groups are each of one
  recording's stream, named for the recording when the plot holds more than one: a Frame Sync Lock row is a
  `PlotSeries.Stream`, the plot's one rule for "the same stream" (recording, stream order and label, a `PlotStream`), and a
  Receiver SNR group a `PlotSeries.StreamId` (recording and stream order, a `StreamId`, as its receivers are named); a
  group's label and starting name are `PlotViewModel.GroupOwnName` and `GroupName`). `PlotChart` draws it (from the core's
  geometry, each long series' envelope looked up in its `SeriesIndex`, a cached data layer in one bitmap painted again in
  place until the chart's size in pixels changes, the layout's text measured once until the font, the theme or the scaling changes, a draft while a gesture
  moves a plot that is slow to paint, the gestures), and `PlotView` holds what is over it (the two legends, `PlotLegend` twice, the chip bar, the
  right-click menu, the keys, Customize View). The menu, the chips and the keys are declared in `PlotView.axaml` and
  bound to `PlotCommands`, which the view makes for its plot with its prompts: a command for each item, chip and key
  (none runs without data, which disables the item and lets the key go on), what the chips and the menu show, and the
  entries of Plot File and Readout.
  Two rules the plot keeps in one place each: the **zoom** (`PlotTimeWindow.ZoomedAbout`, reached as
  `PlotViewModel.WindowZoomedAbout`, with the `KeyZoomFactor` and `WheelZoomFactor` steps) is the keys' about the window's
  center and the wheel's about the pointer's time, refused below `MinZoomSpanSeconds` for both, the chart keeping only the
  pixel maths and the direction; and **each view listens to what it depends on**: the legends to `SeriesChanged` (the
  series, their names, colors and visibility, and the lock axis's view) and `LegendVisible`, the chart to `SeriesChanged`
  (it drops what it built for series no longer shown), `RangesChanged` (it paints its data layer again) and the title,
  so a pan step rebuilds no legend row and the legend's switch repaints no line.
- **Export and import** (`ExportViewModel`, `PlotImageExport`; `Models/Export`: `ImageFiles`, an image export's format
  from its file name, and `ExportKind`): the CSV through the core's writer (every series), the
  image through one Skia renderer for PNG, SVG and PDF (exactly what the chart shows), the log as text; Import CSV
  through the core's parser. An import is read as what the file is, with no question (`PlotCsv.Parse`: this application's export first, then
  an AV phased array antenna's log, each reader refusing the other's at the first line; `CsvKind` in `Models/Export`, US10.0); a `PlotSeries` read from an antenna log is `IsPhasedArray`, which
  Customize View reads by its log's stream name with H, V and C and which `PlotCsv.Columns` never exports.
- **Templates** (`Models/Templates`): `TemplateFile` (the JSON), `TemplateBatch` (matching, a file's run), and
  beside the plot `PlotTemplates` (`ViewModels/Plot`: building a template from a recording's series, putting its looks
  back); the batch confirmation (`BatchApplyViewModel` and its window).
- **Preferences** (`Models/Settings`: `Preferences`, `PreferencesStore`): `preferences.json` in
  `%APPDATA%\tmDataQualityAnalyzer` (beside the exe for a portable copy), the defaults on a first run, and each default for
  a key the file lacks (written and read by `PreferencesJson`, a source-generated `JsonSerializerContext`: the release is
  Native AOT). v3.0.x imported
  v2.x's INI file there on its first run; the import went in v3.1.0, and an INI file left there is not read. **Each file
  dialog keeps its own folder** (`FileDialogFolders`, keyed by `FileDialog`: Open, Import CSV, Export, Save Template, and
  Process Multiple Files' template, recordings and output folder; Configure Streams' frame-sync files and receiver-parameter
  files, Load and Save of each kind sharing one; Extract Calibration's step file and calibration recording), so that using
  one never moves where another starts; Open hands its folder to the platform's dialog, whose own memory any dialog of the
  application moves. `DialogFolders` holds the rule, over the store: where a dialog was last used; else, not used yet,
  where the dialog it follows was (`DialogFolders.Follows`: Export after Open, then Import CSV; Save Template and the batch's
  template after each other; the batch's recordings after its template, its output after its recordings; the calibration
  recording after the step file), or, when the dialog it follows was chosen in the same step and is not remembered yet,
  there (`FolderFor`'s `followedNow`: the batch proposes its output folder where the recordings just picked are); else `LastFolder`, the one folder the main window's dialogs shared before, and for the
  calibration recording, before anything it follows, `LastCalibrationFolder`, the one it kept on its own: neither is written
  any more. A folder is told only once what was chosen in its dialog was used (a file read or written, a batch confirmed).
  The main window reaches it through `ShellPreferences.Folders`; Configure Streams gets one from `DialogConfigurator` and
  hands it to each setup dialog and its Extract Calibration (one of its own, in memory, when made with no preferences). A
  Load starts in the shipped `settings` subfolder until its kind has a folder (`StreamFiles.LoadFolder`).
- **Help** (`Models/Help/HelpManual`, `Platform/WindowHelpActions`): the manual compiled in (`assets/usermanual.html`),
  or the full one beside the exe; About in a box over the main window.

#### The C# library (`src/TmDq.Core`)

The binding of every ABI function: `Ch10File` (a recording's channels), `ProcessingRun` and `StreamResult` (a run and
what it produced, with progress, log and cancel), `CalibrationRun` and `StepFile`, the file formats (`FrameSyncFile`,
`ReceiverParamsFile`, `CsvFile`, `TemplateMatcher`, `ClockTime`), series construction (`SeriesSet`, `TimeBase`,
`ImportedStreams`) and `ChartGeometry` with `SeriesIndex` (a series' envelope index, revision 3; `CsvFile.ParsePhasedArrayLog`, revision 4;
`StreamMode.DqmDqe` with `StreamResult.Bep` and `BitErrors`, revision 5; `ChannelInfo.DataTypeFormat` and
`HoldsDqePackets`, a channel's TMATS data type format, revision 6). The public types are in
the folder's root and the file formats in `Formats/` (a type to a file); what touches the DLL is in `Interop/`: `Native`
(the C ABI's P/Invoke declarations) and `NativeStructs` (its structs and the struct ids), `Arena` the native memory for one
call's arguments (strings, refused with a `TmdqException` when UTF-8 cannot carry them as they are: a lone surrogate or a NUL; a copy of a list, or an array pinned for the library to read in place, `Pin`, which the CSV export's samples are; an array of pointers; a boxed struct; sizes in checked pointer-sized arithmetic), `Text` the strings that cross, `ObserverBridge` the callbacks a native run calls back into (an exception
never unwinds a native thread), and `Handles`: a `SafeHandle` for each kind of native handle (run, calibration run, stream
result, series set, series index, time base), so one kind cannot be passed for another, a handle is released exactly once,
when it is disposed and the last hold on it has gone, and a call on a released one throws
`ObjectDisposedException` rather than passing a freed pointer. The marshaller holds a handle only for the length of the call, so a call whose
answer points into the native object (a label, a calibration's points) is made with its copy under a `Lease` (`HandleLease`,
`DangerousAddRef`/`DangerousRelease` in a `using`), which carries a Dispose from another thread out after the copy; the spans
`StreamResult` and `SeriesSet` hand out are views, no copy, valid only until the Dispose. A run's handle owns its `ObserverBridge`, freed with it, after the native free has waited for every thread that calls back: a release
asked for from one of the observer's own callbacks (`OnFinished` disposing its run), which the library refuses on that thread, is
queued to the thread pool and done once the callback has returned (`ObserverBridge.IsDelivering` knows the thread).
`Library` loads `tmdq_core.dll` (the app passes the one beside it, or
`TMDQ_CORE_DLL`: `NativeCore`) and refuses one whose ABI version or revision it does not know.

#### The native core (`src/core/include/`, `src/core/src/`)

1. **Chapter10Reader** (`chapter10reader`) - reads a recording's **metadata** up front: scans TMATS to catalog its
   time and PCM channels (`ChannelData` values in a map by id, names, data rates and the TMATS data type format,
   R-x\PDTF-n: 2 for DQE packets, `getTmatsDataTypeFormat`), with a failed load's reason in `lastError()`. Wraps the
   irig106utils C library.
   Both readers start a recording through **`ch10setup`** (open - a file irig106 only warns about opens -, time sync,
   done by the core rather than by `enI106_SyncTime`, so that each time packet is vetted before irig106 decodes it -,
   first packet required to be TMATS, read within a 100 MB cap, decoded; and the read of one packet's data, which refuses
   a header whose data length is past the bytes that follow it or under its type's channel-specific word, since the
   decoders and the PCM copy trust that length) and walk
   a decoded TMATS tree through **`tmatswalk.h`** (the R records' data sources, and the one rule for the channel a data
   source names), so the two cannot differ about a file again. **No Time Format 1 packet reaches irig106's decoder
   unvetted:** the decoder looks a day-format message's day of year up in a 366-entry table (367 in a leap year) with
   no check, so `ch10setup::timeF1Decodable()` is asked first, and refuses a tens or units digit over 9 or a day past
   the year's last. The time sync skips such a packet and takes the next (none usable is `TimeSync`); the run skips it, keeps the
   last good reference, and logs how many it skipped. Anything new that decodes a time packet asks it too.
2. **Ch10PacketReader** (`ch10packetreader`) - the single-pass reader: `prepare()` opens the file, parses TMATS,
   resolves each stream's PCM attributes and routes channel ids to `PacketQueue`s; `run()`, on its own thread, reads
   the file once, tracks IRIG time, dispatches each PCM packet's payload to its queues, and ends each with a sentinel.
   A DQE packet (PCM Format 2, data type `0x0A`; version 4.0, phase 3) goes to them too, taken apart first
   (`dqe::unpackFormat2`): its frames laid end to end with the 32-bit alignment mode's padding out, marked
   `dqeFrames` with its channel-specific word's payload size.
   `prepare()` refuses a stream whose bit period it cannot form (no P-x\D2 bit rate in the TMATS, or no P record at all,
   and no Data Rate from the operator), naming the channel; the word length is the 16 bits it hands irig106, never read
   back (a source with no P record leaves the library's at 0).
   It owns the per-channel `ChannelInfo` table (by track number; the decoder's PCM attributes are owned, and given back with their buffers).
   irig106's `Set_Attributes_PcmF1` reads a P record's parity type (`P-x\F3`) whenever its parity transfer order
   (`P-x\F4`) is there, unchecked, and a null type ends the process in the CRT: `assembleAttributesFromTMATS` hides F4
   from that call when F3 is missing, and puts it back for the tree to free.
3. **PacketQueue** (`packetqueue.h`) - the bounded, thread-safe hand-off from the reader to one worker.
4. **FrameProcessor** (`frameprocessor`) - the per-stream worker: drains its queue, runs the bit-serial frame-sync
   scanner (acquire and lock, off-phase rejection, bit-span lock %), and accumulates lock %, missed frames and (Receiver
   SNR) calibrated channel values, or (DQM/DQE) each window's BEP and the running total of estimated bit errors, into a
   `ProcessedStreamData`; derandomizes (a byte at a time) and inverts as told,
   stores a frame's words only when a parameter reads them, and applies the linear
   slope and offset or a non-linear `CalibrationProfile` per channel. It reads its word map through a `const FrameSetup*`
   and never changes it: the window's running sums of raw counts are the scan's own (`ScanState::channel_sums`).
   A packet is scanned in runs of bits that cannot close a window (`firstBitPastWindow` finds each run's end once per window);
   `scanBits` keeps the state machine's registers in locals for a run and writes them back at its end, and in lock takes a
   frame's bits between boundaries in one step (`countSyncMatches` still counts every sync match in them).
   **DQM/DQE** (version 4.0; `docs/future_plans/v4-dqm-dqe.md`, phase 2): the job builder makes the DQE block a frame
   (sync word, default `FAC4`, mask `FFFF`, payload + 48 bits, Derandomize off); in lock the scan reads the header
   where its DQM ends (frame position 32) and gives each later bit of the frame the block's BEP, weighted
   N / (N + 16), and each bit out of lock BEP 0.5, weighted N / (N + 48) (`closeDqeWindow`), so a window of whole
   blocks reads their mean of BEP. Only in this mode a header found by search waits for the next before it locks
   (`kDqeMinSyncs`), and the block grid is held through a missed header or a false sync (`dqe_grid_offset`), so a
   missed header costs its own block alone. A DQE packet (Format 2, phase 3) is cut by position: `startDqeFrame` sets
   the scan to a frame's start at the packet's first bit, so its sync word is checked where the packet puts it and no
   search runs; the first packet's payload size is the stream's whatever was set (`takeDqePacket`, said in the log),
   and a later packet of another size, or of one the standard does not allow, is left out and counted. A stream of
   another mode leaves DQE packets out and says so.
5. **PipelineRunner** (`pipelinerunner`) - owns a run's lifecycle: the queues, the reader and one worker thread per
   stream, joined before it reports the end. Its input is a `StreamJob` per stream: the validated `ProcessingParams` and
   the shared `FrameSetup`. No exception leaves one of its threads (it would end the host): each body runs inside
   `containExceptions` (`exceptionboundary.h`), so a stream that throws is reported and its queue closed (the others
   deliver), a reader that throws closes every queue and drops every result not yet delivered, and either way the run
   ends with `processingFinished(false)`. `CalibrationExtractor` holds its reader and driver threads the same way. A
   `start()` of either that throws on the caller's thread gives back what it built and its claim, and fails as any
   early failure does, so the object starts again.
6. **ProcessingEvents / EventReporter** (`processingevents.h`) - how the reader, the workers and the extractor report
   log lines, errors, progress and completion; the ABI relays them to the host. **IntervalGate** (`intervalgate.h`) is
   the clock-injected gate that throttles the reader's progress reports.
7. **FrameSetup** (`framesetup`) - the frame's word map (its parameters, loaded from and written to TOML) and its
   linear calibration and step-calibration profiles, built per job. Two modules came out of it: **`receiverparamsfile`**
   (the receiver-parameters file as a whole - the five scalar settings beside the word map, read, written and saved -
   beside `framesyncfile`; its `resolveReceiverWordMap` is the one resolution of a Receiver SNR stream's word map (the
   named file, else the shipped default, else the sequential map; an unusable default is passed over with a warning),
   called by both the job builder and the calibration extractor, whose profiles are matched to the run's words), and
   **`receivernames`** (the naming rules: `<channel>_RCVR<N>` written, and the number and the channel part read back;
   the default word map, the calibration summary, the series builder and the CSV column schema all go through it).
8. **framesync** (`framesync.h`) - the shared decode of a pattern and mask, and `applyAcquisition`, which builds every
   raw-affecting field of a run's parameters (the main run and the calibration extractor both go through it).
9. **Stream job builder** (`streamjobbuilder`, the function `buildStreamJob`) - turns one stream's settings into a processing job: validates the pattern,
   mask and frame length, builds the word map (through `resolveReceiverWordMap`), applies the linear calibration and attaches step-calibration profiles, or says why it refuses.
10. **StepDetector** (`stepdetector`) - *US5.3*: finds the step plateaus in a raw series, building a per-channel
    `CalibrationProfile`. Its parts: **`stepplateaus`** (the derivative and its noise, the stable samples, the confirmed
    plateaus and their levels, and `forEachMonotonicRun`, the one walk over a run of levels that moves one way, which the
    full-sweep selection uses to take the first run long enough and the saturated-top fallback the longest) and
    **`stepsaturated`** (the fallback: a partial profile over the steps that stayed in range of a sweep whose top railed);
    **`stepconfigfile`** reads the `[[Step]]` step file it pairs them with, and finds the one the Extract Calibration dialog
    opens with (beside `framesyncfile` and `receiverparamsfile`).
11. **CalibrationExtractor** (`calibrationextractor`, with `calibrationrequest`) - *US5.3*: a raw extraction over a
    calibration recording through the same reader and worker, then the step detector per channel; **`calibrationreport`**
    is the operator-facing report of the results (`calibrationReport`, pure: results in, text out).
12. **TomlDocument** (`tomldocument`, with `textfile`, which also names a file's byte-order mark, `byteOrderMark`, for the
    CSV reader that streams a file as well as for `decodeText`) - the TOML subset every settings file uses, sections in file
    order, arrays of tables (`[[Name]]`) read only; `FrameSyncFile` (`framesyncfile`) is the pattern file over it.
13. **CsvSeriesParser / CsvSeriesWriter** (`csvseriesparser`, `csvserieswriter`, `clocktime`) - the two directions of
    the application's CSV, matched inverses, with the `DDD:HH:MM:SS.mmm` stamp (the writer puts each column on the
    clock rounded to its own sample rate, `samplePeriodMs`, so a time is where a sample sits after its first export and
    a second export of a file read back is byte for byte the same; `clocktime::appendMilliseconds` writes the stamp in
    integers). The writer merges the columns as it reads them, one cursor a column, when every column's slots run in
    order, and sorts the whole export's samples when any column's slots step back or a time is not a number; **SeriesColumnSchema**
    (`seriescolumnschema`) is the single source of the column headers both use. **PhasedArrayLogParser**
    (`phasedarraylogparser`, US10.0) reads a third party's phased array antenna SNR log (ISO 8601 UTC time, a unit name, HPol / VPol /
    Comb, one column a stream) into the same `CsvParseResult`, each stream three series H, V and C; both parsers read a
    file through `csvlines::LineSource` (`linesource`: UTF-8 or UTF-16 with a mark, any line end) and reach a host through one set of accessors
    (`tmdq_csv_*`; `tmdq_phased_array_parse`, ABI revision 4).
14. **SeriesBuilder** (`seriesbuilder`, `seriesrange.h`) - a processed stream's plot series, the shared time base
    across sources, imported streams' order, and stream identity; **ChartGeometry** (`chartgeometry`) - the plot's
    envelope, culling, min-max band, transforms and time ticks; and `SeriesIndex`, a pyramid of each 32-sample block's
    minimum, maximum and sum, so a zoomed-out envelope is looked up (the same columns and band as walked, the mean to
    rounding) at a cost that follows the plot's width rather than the samples in view.
15. **TemplateMatcher** (`templatematcher`) - a file's PCM channel ids against a template's, exact-set.
16. **IRIG 106 Library** (`third_party/irig106/`) - the third-party C library for the Chapter 10 format (see Protected Files).
    Its setup is serialized (`irig106lock.h`).
17. **DQE and the packet writer** (`dqe`, `ch10packetwriter`; version 4.0, `docs/future_plans/v4-dqm-dqe.md`) - the
    IRIG 106 Data Quality Encapsulation header (Chapter 2, Appendix 2-G: the sync word `FAC4`, the reserved and version
    fields, the DQM) encoded and decoded, the DQM's conversion to and from a bit error probability, the payload sizes
    the standard allows and PCM Format 2's data type (`0x0A`, which irig106 lacks), its channel-specific word and its
    frames laid end to end (`unpackFormat2`); and Chapter 10 packets written
    byte for byte (the header and its checksum, zero filler, the data checksum the flags name; no secondary header),
    with `parseHeader` to read one back. The DQE test-data generator (`tests/tools/dqegen`) writes with them, the
    DQM/DQE analysis reads with `dqe`, and the Strip DQM/DQE Header command will write with both.

### Data Flow

```text
User opens .ch10 ─► MainWindowViewModel ─► Ch10File (TmDq.Core) ─► Chapter10Reader (metadata)
                                │
                   Configure Streams (per-stream settings)
                                │
                StreamRules.ToRunRequest builds a RunRequest, StreamsRun starts it ─► ProcessingRun (TmDq.Core, through the C ABI)
                                                        │
                                       PipelineRunner (the core, its own threads)
                                  ┌─────────────────────┴───────────┐
                          Ch10PacketReader (one pass)               │
                                  │  routes packets                 │
                             PacketQueue ─► FrameProcessor (one worker per stream, parallel)
                                                        │
                                  ProcessedStreamData (in memory, carries its source id)
                                                        │
                       StreamResult ─► the core's series builder ─► PlotViewModel ─► PlotChart
                                      [one shared elapsed axis, based at the earliest
                                       sample across every loaded source]
```

## Coding Conventions

### File Organization

- **The core** (`src/core/`, its project `tmdq_core.vcxproj`): headers in `include/`, all in the one folder (`constants.h`; the helpers `containerutil.h` for signed indexing, `exceptionboundary.h` for the top of a thread,
  `textformat.h` for fixed-point text that rounds a tie away from zero and `textparse.h` for the forgiving number rules the
  settings files are read with; and a header to each class, struct or enum of the core, none of them in a subfolder, so a
  header is included by its bare name),
  sources in `src/`, the ABI in `abi/`; the doctest suite in `tests/core/`. A new core or ABI source goes in
  `tmdq_native.props`, which both native projects import with the compiler switches they share (so the native tests
  compile the very sources the DLL is made of); `NativeProjectTests` fails until it is listed. Headers are not listed:
  MSBuild needs only the sources (it tracks what each includes), and clangd reads `compile_flags.txt`.
- **.NET**: `src/TmDq.Core` (the binding) and `src/TmDq.App`, each with a `.Tests` project of the same name
  under `tests/`; `eng/` holds the props and targets that `Directory.Build.props` and `Directory.Build.targets`, at
  the root, import into every .NET project. The application is in folders by MVVM layer, each its own namespace:
  - `Models/` (`Streams`, `Processing`, `Settings`, `Templates`, `Logging`, `Export`, `Help`): the rules, the files and
    the core's runs, no UI. A seam a model implements is a model's too: `IStreamConfigurator`, `IRunLog` and
    `ICalibrationRunner` (with the product's `CoreCalibrationRunner`) are in `Models/Processing`. A type used
    widely has a file named for it (`PreferencesStore`, `PlotSeries`, `RunLogOrder`, one file to a `Services`
    interface); a small one stays beside its owner. A run's observer that throws is caught at the core's boundary and
    kept as the run's `ObserverException`; both runs' callers read it after `Wait()` and say so.
  - `ViewModels/`: the main window's view model and its parts (`MainWindowServices`, `ShellPreferences`,
    `SessionExport`, `BatchRunner`, with `IRunHost` beside it) and `MenuChoice`, which both menus use; the dialogs'
    in `ViewModels/Dialogs/` (with `DialogViewModel`, their base, and `DialogConfigurator`, which builds Configure
    Streams' view model), the plot's in `ViewModels/Plot/` (with `NoPlotPrompts`, what a `PlotView` asks through until
    the application hands it the windows).
  - `Views/`: `MainWindow`; the dialogs' windows, XAML and built in code, in `Views/Dialogs/`; the plot's view, chart,
    legend, image export, palette and Customize View in `Views/Plot/`; the controls the windows share (`LogView`,
    `DialogFooter`) in `Views/Controls/`; and what turns a view model's state into paint (`StatusPaint`, every
    status color; `SeriesBrushes`, a series' own) in `Views/Converters/`. Each folder of `Views/` mirrors the one of
    `ViewModels/` it shows.
  - `Services/`: the interfaces a view model asks the user through (file dialogs, dialogs, prompts, Help) and nothing
    else; `LayerTests` holds it to interfaces.
  - `Platform/`: their Avalonia implementations, which the application hands in (`App.Compose` in `App.axaml.cs`, to the view models and
    to `PlotView`; `CompositionRootTests` holds the wiring) and a test replaces; `Modal` and `StorageDialogs` are what the hosts and the pickers share
    (`StorageDialogs.Chapter10` is every dialog's filter for recordings, `*.ch10` and `*.c10`, built from
    `RecentFiles.RecordingSuffixes`, which Recent Files and drag and drop read too).
- **Assets**: `assets/` (the base manual, the icon, the UTF-8 manifest); the full manual, `UserManual.html`, at the
  root (Windows cannot hold it beside `usermanual.html`, whose name differs only in case), **generated and untracked**
  (`eng\build_manual.ps1` writes it from the base manual and `docs/manual/walkthroughs.html`; `deploy\build_package.ps1`
  makes it itself and stops if that changes the base, which is tracked and compiled in); shipped settings in
  `settings/`; build and test scripts, and the props and targets every .NET project imports, in `eng/`; the vendored
  libraries in `third_party/`; build output in the ignored `out/`.

### Naming Conventions

- **C++ (the core)**:
  - Types, enums, type aliases and namespaces are PascalCase (`Chapter10Reader`, `FrameProcessor`, `PCMConstants`), except
    the small lower-case namespaces of free functions, each named for its file, that `.clang-tidy` lists (`textfile`,
    `clocktime`, `csvlines`, `tmatswalk`, ...): a new one goes in that list;
    constants are `kPascalCase` in a namespace (`PCMConstants::kCommonWordLen`); functions and methods are camelCase;
    private and protected members are `m_` with snake_case (`m_frame_setup`); value types (`ProcessingParams`,
    `StreamJob`, `ProcessedStreamData`, `CalibrationProfile`) have camelCase fields.
  - **Parameters and local variables are camelCase in new code.** The code that was there first has snake_case ones
    (`total_bits`, `in_bit`), and they stay until the function is changed for another reason: there is no bulk rename,
    and the frame processor's private scan state keeps its snake_case fields.
  - The C ABI (`tmdq_*` functions and structs, `TMDQ_*` constants) is C style on purpose, and the few lower-case
    namespaces that were there first (`tmdq`, `textformat`, `textparse`, `textfile`, `chart`, `clocktime`) are left.
  - `.clang-tidy` (readability-identifier-naming) checks all of this except the parameters and locals, which is why
    those are a rule for new code and not a finding.
- **C#**: the .NET conventions - PascalCase types, members and properties, `_camelCase` private fields; tests named
  for what they hold, as sentences (`ABatchRunsEachFileInTurnKeepsEachAndExportsEachAsV214Did`). One namespace a
  file, file-scoped (`namespace X;`): `.editorconfig` makes a block one a build error. A view model writes its
  properties (`SetProperty`, and the `OnPropertyChanged` for what depends on them) and its commands
  (`new RelayCommand`) by hand; CommunityToolkit.Mvvm's source generators are not used, so nothing is `partial` but a
  window beside its XAML.
  - A constructor that only stores its arguments is a **primary constructor**, each argument kept in a `readonly`
    field set from it (`private readonly SessionLog _log = log;`), never read as the captured parameter: the field
    says it cannot change. A constructor that checks or computes stays a constructor.
  - A backing field that only its own property touches is the property's **`field`** (`get; set => SetProperty(ref
    field, value);`). One that other members read stays a named `_camelCase` field (`MainWindowViewModel._statusLevel`,
    which `HasStatusMark` reads).
- **Comments say what the code does and why**, on their own: a rule is stated, not explained by another library's
  behavior. A test whose expected answer was recorded from v2.14.2 says so once ("as v2.14").

### Working Method

The rules the move to Avalonia ran on, and how every change is made now. The plan's rules 2 to 5, which code comments still
cite, are items 1 to 4 below: a comment citing "plan rule 5" means item 4, one implementation of every format.

1. **Tests first, on the code as it is.** Before changing or reimplementing anything, pin what it does today, run the
   pins against the unchanged code, and only then change it. For a reimplementation, keep the old implementation in
   the test as an oracle and compare the two over generated input.
2. **Mutation-check every change** (`eng\mutate.ps1`). A test that cannot fail proves nothing: single-defect
   mutants per rule, and a survivor is a missing test or a line that does nothing, not a shrug.
3. **A clean build before believing a result**, zero warnings, and the Release throughput gate
   (`eng\run_throughput_bench.ps1`) for anything on the decode path.
4. **One implementation of every file format.** The CSV, the TOML settings files and the pattern file are the core's;
   the template JSON and the preferences are the app's. Never two hand-written copies of one format.
5. **A refactor that needs a test changed has changed behavior**: say so, or do not do it.
6. **One PR per change, with its changelog entry** (`docs/changelog.md`, under Unreleased).

### Include Ordering (the core, Google C++ Style)

Order includes in each `.cpp` / `.h` file as follows, with a blank line between groups:

1. Related header (e.g., `#include "frameprocessor.h"` in `frameprocessor.cpp`; in the ABI's sources, `tmdq_abi.h`)
2. C system headers (e.g., `<time.h>`) — alphabetized
3. C++ standard library headers (e.g., `<fstream>`, `<string>`) — alphabetized
4. irig106 library headers — keep in dependency order, not alphabetized
5. Project headers (e.g., `"channeldata.h"`, `"constants.h"`) — alphabetized

The tests follow it too, with no related header: `"doctest.h"` is one of the project headers, in its alphabetical place.
A file with a conditional or a macro among its includes (`test_frameprocessor.cpp`'s `NOMINMAX` before `<windows.h>`)
keeps them in groups of their own. Every source and header opens with its `@file` and `@brief` comment, and
a function carries no "Static method" or "End of file" comment.

## Build System

Everything builds from `tmdq.sln`, which VS Code opens by default; `.claude/CLAUDE.md` gives each script's switches:

- **`tmdq_core.dll`**: `eng\build_core_dll.ps1 [-Configuration Debug|Release]` (MSBuild over
  `src/core/tmdq_core.vcxproj`, into `out/<config>/`), then fails on any compiler warning or on an import
  outside a short allow-list. Both native projects compile at warning level 4 with every warning an error
  (`TreatWarningAsError`), so a build from an IDE is gated as the script is; the vendored irig106 headers are external
  (`ExternalIncludePath`, no warnings from them) and its `.c` files compile with warnings off.
- **The .NET projects**: built by the test scripts; `Directory.Build.props` and `Directory.Build.targets` at the root import
  `eng/AppVersion.props` (the version, read from `AppVersion`) and `eng/PackageLicenses.targets` (the
  license allow-list) into every .NET project, so none imports them itself. `Directory.Packages.props` holds every
  package version once (central package management; Avalonia's share `AvaloniaVersion`), and `global.json` names the
  SDK (10.0.100 or a newer one, no prerelease). **Every package is also pinned by the hash of its contents**: each
  project has a committed `packages.lock.json` (`RestorePackagesWithLockFile`, in `Directory.Build.props`) naming
  every package it restores, transitive ones and the win-x64 native assets included, with its version and SHA-512.
  A restore whose package does not hash to that value fails (NU1403) on any machine; CI restores in **locked mode**
  (`CI=true`, which GitHub's runners set), which also refuses any change to the graph (NU1004). After a version
  change in `Directory.Packages.props`, `dotnet restore tmdq.sln` rewrites the lock files: commit them with the
  change, and read the diff, which shows every transitive package that moved. The release publish cannot restore in
  locked mode (a Native AOT publish makes the SDK add the AOT compiler, `Microsoft.DotNet.ILCompiler` and its win-x64
  package, and the analyzers, `Microsoft.NET.ILLink.Tasks`, at its own version), so the package script has it write its
  lock files into `deploy\staging\publish-lock` (`-p:TmDqPublishLockDir`) and `eng\check_publish_lock.ps1` then requires
  every package the publish restored to be in the committed lock file, version and hash, those SDK packages excepted
  (`PackageLockTests`); `eng\check_aot.ps1` restores the same way. Not covered: the SDK itself, the runtime pack and those
  SDK packages, which NuGet fetches for a publish outside any lock file (Microsoft-signed), and the
  WiX tool (`dotnet-tools.json` pins its version only). The root `.editorconfig` holds the editor settings (charset, final
  newline, indentation; line ends are `.gitattributes`') and the analyzers: `AnalysisLevel` is `latest-recommended`
  (`Directory.Build.props`), plus the rules the file names (CA2000, CA1031, CA1307, CA5392) and minus the ones it
  switches off with a reason; with warnings as errors, every one of them breaks the build. An unused `using` (IDE0005)
  is a build error too, which the compiler reports only when it also checks the doc comments, so the projects generate
  the documentation file (not published) and a malformed doc comment is a warning. A suppression carries its reason
  (`SuppressMessage` with `Justification`).
- **The manuals**: `eng\build_manual.ps1` renders the figures from the app (`ManualFiguresTests`) and embeds them.
  `ManualFiguresTests` writes `docs\manual_images\rendered-version.txt` (the rendering application's version) beside the
  figures, because the log in four of them names the version, and `eng\check_release_consistency.ps1` fails when it is not
  `AppVersion`: a version bump needs a full render, never `-NoCapture`. A change to what a manual says or shows updates its
  prose and re-renders its figures in the same PR; `cut-release`'s Step 0 then reads every figure beside its caption and
  traces each user-visible change into the manual before a release, because a caption cannot say everything a picture shows.
- **The release**: `deploy\build_package.ps1` (Native AOT publish, signing, the portable ZIP, the
  MSI and the symbols ZIP); `.claude/skills/cut-release` is the procedure. The symbols ZIP
  (`tmDataQualityAnalyzer-vX.Y.Z_symbols.zip`: `tmDataQualityAnalyzer.pdb`, the exe's, for all of its code, and `tmdq_core.pdb`;
  `eng\symbolize_frames.ps1` reads a crash report's frames with them) is not shipped to
  users; it is kept with the release and **attached to its GitHub release**, because it is the only thing that turns a crash
  report's frames, or a crash dump, of that version into source lines. A symbol file matches its binary by an id the build wrote
  into both, so signing afterwards does not unmatch it; keep the ones of the build that shipped, since a rebuild is another
  binary with another id.
- **The SBOM**: `tmDataQualityAnalyzer-vX.Y.Z_sbom.cdx.json`, the release's software bill of materials in CycloneDX 1.6,
  written by `eng\gen_sbom.ps1` after signing and **attached to the GitHub release** beside the packages (not shipped in
  them), so a user's scanner can match an advisory against what this release is made of. It lists every package and the
  .NET runtime pack from the publish's deps file (the list `THIRD-PARTY-NOTICES.txt` is made from: `Get-ShippedPackage` in
  `eng\common.ps1`), each with its package URL, NuGet's SHA-512 and its declared license; the Native AOT runtime the link
  puts into the exe (from the publish's lock file); irig106 at the version its `config.h` names; the VC++ runtime DLLs
  beside the core; and every file of the staged application with its SHA-256, the bytes the ZIP and the MSI carry (the
  ZIP adds its README, the full manual and the `portable` marker, which are not listed).
- **A recording that finds no sync**: `py eng\ch10_triage.py <file.ch10>` walks the packets with no build and no
  irig106, checks the reader's TMATS gates, tries the sixteen combinations of the four bit transforms, and finds the
  sync word and frame length that actually recur. Its transforms mirror `FrameProcessor`'s; keep them in step.
- **Markdown lint**: `.pymarkdown` (pymarkdown auto-discovers that name, not `.pymarkdown.json`) configures `python -m pymarkdown
  scan <files>` for this project's docs (front matter, pipe tables, long lines and bold lead-ins allowed). Nothing runs it
  automatically, on purpose: the rules that are objectively right are held in CI by `RepoFilesTests` (links that go nowhere, open
  fences, tabs, skipped heading levels), which needs no second toolchain (audit T11), and this lint's other findings sit in
  `docs/changelog.md` and `docs/records/` (125 of 132 on 2026-11-24: lists with no blank line, inline `<file>`), which are kept as written.
  Every other `.md` is clean of it today; run it over what you touch.

### clangd / IntelliSense (`compile_flags.txt`)

clangd and clang-tidy read a single project-root `compile_flags.txt` — one flag per
line, applied to every translation unit. It is **generated, not committed** (its paths
are machine-specific and absolute), and it is **gitignored**, so a fresh clone has
no IntelliSense until you run:

```powershell
py eng/gen_compile_flags.py
```

It targets MSVC (`--target=x86_64-pc-windows-msvc`, `-fms-compatibility`), and clangd
then locates the MSVC and Windows SDK system headers itself — those paths are
deliberately **not** in the file. Verify with:

```powershell
clangd --check=src/core/src/frameprocessor.cpp
```

which should report no diagnostics. (clangd 22 can still end in `1 errors` on a file where one of its own
refactoring self-tests, a "tweak", fails: that line is not a problem in the code.)

**`.clang-format` and `.clang-tidy`** at the root (with `tests/core/` overriding both, and `third_party/` left
unformatted) are tuned to the code as it is, not the other way round.

- `.clang-format` holds the code's structure (Allman braces, 4 spaces, 120 columns, the pointer with the type, the
  operator that breaks a line at the head of the next, no sorting of includes: the irig106 ones are in dependency
  order). The code was written by hand, so what it does not hold exactly is the alignment of declarations and
  trailing comments: formatting a whole existing file changes between a quarter and a third of its lines. Nothing is
  formatted in bulk and no build checks it; format what you touch (`git clang-format`, or Format Selection). clangd's
  `--fallback-style=none` in `.vscode/settings.json` applies only to a file with no `.clang-format`. The 120 columns
  themselves are held, for every language, by `RepoFilesTests` (see the C# library's tests below).
- `.clang-tidy` is the check list the core and its tests pass today: the product has every family on but the checks
  that are style the code does not follow or idioms of its own (each is listed in the file with its reason), the tests
  only `bugprone-*`, and a finding the code holds on purpose carries a `NOLINT` with its reason beside it. It is analysis
  only (`WarningsAsErrors` is empty); clangd shows it while you edit. To run it by hand, use the `clang-tidy` of Visual
  Studio 2026's LLVM (20 or newer: the MSVC STL static-asserts on an older clang, which Visual Studio 2022's is):
  `clang-tidy src/core/src/frameprocessor.cpp`, after `py eng/gen_compile_flags.py`. The generated flags define
  `TMDQ_ABI_BUILD`; without it clang reports every ABI definition as redeclared without `dllimport`.

The workspace recommends the C/C++ extension only for its Windows debugger (`cppvsdbg` in `launch.json`) and turns its
IntelliSense engine off, so clangd is the only one; there is no `c_cpp_properties.json`.

**Worktree trap.** The paths in `compile_flags.txt` are absolute into the checkout that
generated it, and `.claude/worktrees/<name>/` sits *inside* the main checkout — so
clangd walking up from a worktree source file finds the **main** tree's
`compile_flags.txt` and resolves every project header from the **main** tree. It still
reports `0 errors`, so nothing looks wrong while go-to-definition, diagnostics, and
completion all describe code you are not editing. **Run the generator inside each
worktree** (it writes relative to its own repo root), same as the `tests/data` junction
that worktrees also need.

### Deployment & Packaging

- **Build automation**: `deploy/build_package.ps1` — the consistency check, a signing pre-flight,
  the core in Release, a Native AOT publish (every managed assembly, the .NET runtime's included, compiled to machine code
  in the exe, failing on any AOT warning: measured against the single-file ReadyToRun publish before it, the window is up in
  439 ms instead of 742, the process holds 111 MB instead of 158, the exe is 24 MB instead of 129 and the ZIP 21 MB instead of
  63; the linker is found through vswhere, whose folder the script puts on PATH), staging (settings, the VC++ runtime the core imports, the
  license, `THIRD-PARTY-NOTICES.txt`), signing our two binaries only, a smoke run on the PRN sample (with the crash
  reporter's AOT form, above), the ZIP, the symbols ZIP (read back through the smoke run's frame), the SBOM and the MSI.
- **Native AOT and the tests**: the suites run from IL, under the JIT, so code the AOT exe cannot run passes them. Three
  such were found by the first AOT build and fixed: the C# binding's struct sizes (`Library.Mirror<T>`, the generic
  `Marshal.SizeOf<T>()`; the `SizeOf(Type)` overload threw at the first use of the core), the preferences
  (`PreferencesJson`, a source-generated `JsonSerializerContext`; the reflection-based serializer threw on the first save)
  and the crash reporter's frames (above). **`eng\check_aot.ps1`**, a CI step after the app's tests, builds the app and
  the library with the AOT analyzers (`IsAotCompatible`, into `out\aot`) and fails on a finding (IL2026, IL3050). Two
  traps it cannot see: the generated JSON reader gives an init-only property `default(T)` when its key is missing, not
  its initializer (so `Preferences`' properties are settable: an older file without `LegendVisible` hid the legend), and
  `ApplicationManifest` (the AOT exe takes the assembly's resources, `TmDq.App.csproj`), which the package script reads back.
- **MSI**: `deploy/tmDataQualityAnalyzer.wxs`, built by `deploy/build_msi.ps1` with WiX 6.0.2, a repo-local dotnet tool
  (`dotnet-tools.json`; its UI extension is fetched into the gitignored `.wix\` cache on first use). It replaced the Inno
  Setup installer, which every release before it used. **Per-user or per-machine** (a dual-purpose package, `ALLUSERS=2`):
  sites that deploy by Group Policy, SCCM or Intune install elevated, as SYSTEM, and get a per-machine install (Program
  Files, HKLM, the all-users Start menu); a user **without admin rights** gets a per-user one with no elevation, in
  `%LOCALAPPDATA%\Programs\tmDataQualityAnalyzer` with `settings\` beside it, HKCU, their own Start menu and Installed apps;
  the wizard (`WixUI_Advanced`) asks "for all users, or just for me" and lets them choose the folder. From the command line:
  nothing = elevated per-machine, not elevated per-user; `ALLUSERS=1` per-machine; `MSIINSTALLPERUSER=1` per-user even from
  an elevated prompt. Every registry write is `HKMU`; WiX writes `MSIINSTALLPERUSER=1` into such a package (which would make an
  elevated silent install per-user, into SYSTEM's profile), so `build_msi.ps1` deletes it and checks that it is gone; and the
  dialog set's per-machine folder is built from the 32-bit `Program Files`, so two `SetProperty` rows point it at the 64-bit one
  (held by `RepoFilesTests` and mutants D7-D9). The Finish page's "Launch tmDataQualityAnalyzer" check box is WiX's,
  220 x 40 dialog units, and Windows Installer fills a check box's whole rectangle with the button-face gray, so
  `build_msi.ps1` also cuts it down to the box (its text kept, for a screen reader) and adds a transparent text control
  beside it for the words, refusing a dialog whose check box is not where WiX 6.0.2 put it (held by `RepoFilesTests`
  and mutants D13-D16). The optional pieces are features
  (`FileAssoc`, `Manual`, `DesktopShortcut`, the last off by default), and an administrator's switches are public
  properties: `ASSOCIATE_CH10=0`, `FULLMANUAL=0`, `DESKTOPSHORTCUT=1`, `APPLICATIONFOLDER=...`. **`FileAssoc` offers the
  application for `.ch10` and `.c10` and never takes the association:** it registers the ProgID and lists it under
  `.ch10\OpenWithProgids` and `.c10\OpenWithProgids`, and does not write either one's default value (a ProgId with an Extension would, and Windows
  Installer's uninstall deletes every value a package wrote, whoever's it has become: found by the Sandbox test, and held by
  `RepoFilesTests` and a mutant). Windows therefore asks once which application to use on a machine with no association; an
  administrator who wants this the default sets it with a default-associations file (`DISM /Import-DefaultAppAssociations`).
  `settings\` is generated into a
  fragment, one component a file, never overwritten (`NeverOverwrite`) and never removed (`Permanent`). A major-upgrade rule
  replaces an older MSI and refuses a downgrade. **It does not upgrade an Inno Setup install**: a launch condition refuses
  to install beside one (its uninstall key `{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}_is1`) and says to uninstall it first.
  Windows Installer reports a package that does not claim newer Windows as Windows 8.1, so the Windows-version condition
  reads the real build from the registry. **US8.0 and the MSI:** the story describes the MSI (reworded by the user for v3.5.0). The Sandbox
  test installs, upgrades and uninstalls per-user with `MSIINSTALLPERUSER=1` under a restricted token, so with no elevation, but
  its account is an administrator and it drives `msiexec` silently: the "for all users or only for me" criterion was met by hand
  for v3.5.0, the user clicking through the wizard and installing per-user from a standard account with no switch.
- **Portable ZIP**: the same files flat, with a `portable` marker (preferences in a `tmDataQualityAnalyzer` folder beside
  the exe), `UserManual.html`, `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt` and `README.txt`.
- **Release notes**: `deploy/RELEASENOTES.txt` — installed beside the application (with a Start menu entry) and the GitHub
  release's text. The developer's record is `docs/changelog.md`.
- **Portable README**: `deploy/README_portable.txt` — copied as `README.txt` into the ZIP.
- **Clean-machine test**: `deploy/sandbox/run_sandbox_test.ps1` with `verify_install.ps1`, in Windows Sandbox: Smart App
  Control on, an unsigned control blocked, the MSI refused beside v2.14.2's Inno install, then installed, upgraded (the
  runner builds a newer, unsigned MSI for that), refused on a downgrade, run, switched and uninstalled silently, and the
  portable ZIP run. It takes 15 to 20 minutes (every install of the 50 MB MSI waits about two minutes in the Sandbox).
- **Code signing**: the certificate's SHA-1 in `SIGN_CERT_SHA1` (falls back to the Certum OSS certificate), token-backed
  (SimplySign): unlock it first.

## Important Implementation Notes

### Chapter 10 File Handling

- Uses irig106utils library (C code, not C++)
- Be careful with C/C++ interop (no exceptions in C code)
- File handles managed through `m_file_handle`
- Buffer management for reading packets
- irig106 setup and close are serialized (`lockIrig106Setup()`), the decoded TMATS is freed with the reader, and the path
  is passed in the process code page, which the UTF-8
  manifest makes UTF-8 (`.claude/CLAUDE.md`, Domain invariants)

### Time Handling

- Uses IRIG time format and standard time structures
- Time runs one way: a packet's relative counter becomes IRIG time in the reader (`enI106_RelInt2IrigTime`), and the
  worker turns that into `double` seconds, interpolated per bit from the packet's anchor
- No time zone is set or applied anywhere in the core: times are the recording's own IRIG time (`DDD:HH:MM:SS` on screen)

### AGC / Stream Processing

- Central processing function: `FrameProcessor::process()`, driven per stream from its `ProcessingParams` + `FrameSetup`
- Drains the stream's `PacketQueue` (fed by the single `Ch10PacketReader`) rather than opening the file itself
- Accumulates results into an in-memory `ProcessedStreamData` (lock %, accumulated missed frames, and SNR channel series; for a DQM/DQE stream its BEP and estimated bit errors instead) — there is no CSV-on-disk intermediate
- **DQM/DQE averages BEP, not DQM**: a window's value is the mean of its blocks' bit error probability (a missed block 0.5), the window's true error rate. This is the opposite of SNR's rule (raw counts averaged first, calibrated once): a mean of DQM would be a geometric mean of BEP and hide the bad blocks
- One `FrameProcessor` per stream runs on its own `std::thread` (no event loop); `PipelineRunner` owns the lifecycle - the queues, the reader and the threads - and joins them all before it reports the end
- Reports log, error, and completion through `ProcessingEvents`; the ABI's run relays them to the host's observer, and the app posts them to the UI thread, in order (`SessionLog`)

### Framesync Lock Statistics Calculation

- **What the code measures** (`.claude/CLAUDE.md`, Domain invariants; `docs/framesync_logic.md` §6): lock % is
  `valid_bits_in_window / total_bits_in_window × 100`, a **bit-span** quantity (the bits scanned while in lock over the
  bits scanned in the window; it cannot exceed 100, so nothing clamps it), not `time × bitrate`; off-phase syncs are rejected while
  locked; missed frames are extrapolated across a gap only when a window has no bits at all; a clock that leaps more than
  `PCMConstants::kMaxWindowsPerTimeJump` windows ahead in one step stops the stream with an error instead of writing a row for each.

## Common Development Tasks

### Adding a Control or a Dialog

1. Put the rule in a view model (`src/TmDq.App/ViewModels`), where a plain `[Fact]` can test it without a window.
2. Bind it from the view's XAML; keep the code-behind to what only a control can do (focus, pointer gestures, popups).
3. Test the window on the headless platform (`[AvaloniaFact]`), never a control in a plain `[Fact]`, and never await a
   modal dialog in a test. The `verify-ui-change` skill covers measuring and rendering.

### Changing What the Core Does

1. Pin the current behavior with a doctest case first, then change it.
2. A new function a host needs goes through the ABI (`src/core/abi/tmdq_abi.h`, a new revision) and its binding in
   `src/TmDq.Core`, with a native case in the `test_abi_*.cpp` file of its ABI source and a managed test.
3. Mutation-check the change (`eng\mutate.ps1`), and after a change to processing, the plot's series or the CSV
   writer, run the soak (`eng\run_soak.ps1`).

### Adding a New Per-Stream Setting

The `add-stream-setting` skill is the checklist. In short:

1. Add the field to the app's stream setup (`Models/Streams/StreamSetup`, its defaults and rules) and to `StreamConfig`
   (`src/TmDq.Core/RunTypes.cs`), and to the core's job input it travels in, through the ABI.
2. Surface it in the setup dialog's view model, and in the template file. Accepting the dialog and Apply to all
   copy a row's settings through two lists in `StreamRules`, `WithFrameSync` (both modes) and
   `WithReceiverSettings` (Receiver SNR): put it in the one it belongs to, and set it in `StreamRulesTests`'
   `SnrSource`, whose guard test fails until every setting there differs from a default row's.
3. If it must round-trip to a TOML file, add it to the core's format (`framesyncfile` or the receiver-parameters file,
   through `TomlDocument`), respecting the TOML boundary in `.claude/CLAUDE.md`.
4. Carry it into `ProcessingParams` (and `FrameSetup` if it affects the word map) in `buildStreamJob` (`streamjobbuilder.cpp`), and through
   `applyAcquisition` if it affects raw values (the calibration extractor must see it too).
5. Consume it in `FrameProcessor::process()`.

## Debugging

### Common Issues

1. **A build tool is not found** (`msbuild`, `dumpbin`): the native scripts dot-source `eng\env.ps1` when `msbuild` is
   missing (or the shell names no Visual Studio), which imports the Visual Studio 2022 environment; run them from PowerShell,
   not a bare `cmd`. They refuse a shell whose `VisualStudioVersion` is outside the pin (a Visual Studio 2026 developer
   prompt: `Assert-PinnedVisualStudio` in `eng\common.ps1`; `TMDQ_VS_RANGE` moves the pin on purpose). (The .NET
   scripts need no such environment: the projects find `mt.exe` themselves.)
2. **`Platform=x64` in the shell**: `vcvars` sets it. A .NET build is not troubled by it (`Directory.Build.props` sets
   `AppendPlatformToOutputPath=false` for every project, which a test holds), and the native builds pass `/p:Platform=x64` themselves, so
   nothing clears it.
3. **A test sees an old `tmdq_core.dll`**: the managed and app tests load `out\<config>\tmdq_core.dll` (or
   `TMDQ_CORE_DLL`), so rebuild the core after changing it.
4. **A deleted or renamed header still "builds"**: an incremental build relinks stale objects; only `-Rebuild`
   verifies it.

### Build Warnings

- Every build is warning-free: the core's (`build_core_dll.ps1` and `test_native.ps1` fail on one) and the .NET
  projects' (warnings are errors). Fix a new one before committing.

## Testing

Three suites, each run by its own script; the baselines are in `.claude/CLAUDE.md`, and the `build-and-test` and
`write-test` skills say how to run and extend them:

- **The native core** (doctest, `tests/core`): `eng\test_native.ps1`, filtered with
  `-tc="<name>*"` while iterating. With `-Sanitize` it is built and run under **AddressSanitizer** (MSVC's
  `/fsanitize=address`, switched on by `TmdqSanitize=address` in `src/core/tmdq_native.props`): every source is
  instrumented, irig106 included, and an out-of-bounds access, a use after free or a double free stops the run with a
  report naming the line and where the memory was allocated and freed. It builds into `out\<cfg>-asan` (objects apart
  from the plain build's), copies the sanitizer's runtime DLL beside the exe and admits that one import beyond the
  allow-list. The suite takes about 1.7 times as long. One case skips under it (`__SANITIZE_ADDRESS__`): "a reader gives
  its decoded TMATS back" measures private memory, which ASan's quarantine of freed blocks grows with nothing leaked.
  Its first run found a test reading freed memory (a range-for over a temporary's member, in `test_chartgeometry.cpp`).
- **The DQE test data** (version 4.0, phase 1): `tests/tools/dqegen` (`dqegen.vcxproj`, outside `tmdq.sln` like the fuzzer, built from the
  DLL's own sources; its sources but `main.cpp` are compiled into the native tests too) makes two recordings for the
  DQM/DQE analysis before any recording made with DQE exists. `dqegen synth` writes the committed
  `tests/data/dqe_synthetic.ch10` (634 KB) and its side file `dqe_synthetic.blocks.csv` (a row a block: channel, time,
  payload size, state, header fields): five DQE channels, payloads 1024, 4096 and 16,384, one inverted and one of DQE
  packets (PCM Format 2, its byte order provisional), with a spread of DQM values, corrupted and dropped headers, a
  stretch with no headers and a window with no packets; the native tests build it again and compare it byte for byte,
  so a change to the generator commits the recording it makes. `eng\make_dqe_twin.ps1 [-DataDir <dir>]` builds the
  tool and writes the twin of the local `prn_agc_testfile, full.ch10` beside it (`prn_agc_testfile, dqe twin.ch10`,
  about 4.7 GB, never committed, with `... dqe twin.blocks.csv`): channel 11 wrapped in 4096-bit DQE blocks, each
  header DQM 43690 (BEP 1e-8) where the app's own Frame Sync scan saw every bit of the block in lock on the original
  (`FrameProcessor::scanBits`, reached through the friend `DqeGenScanAccess`) and damaged where it did not, the TMATS
  rate raised by 4144 / 4096, every other packet copied and every time tag kept. It reads the recording twice (a few
  minutes). The native test that checks it against its side file skips while it is absent.
- **The readers, fuzzed** (libFuzzer, `tests/fuzz`): `eng\fuzz.ps1 [-Target ...] [-Seconds 300]`. `fuzz_targets.cpp`
  holds one target for each reader of a file the user hands the application: `toml` (`TomlDocument` and every settings
  reader over it: frame sync, receiver parameters, the word map, step configuration), `csv` (the CSV import),
  `phasedarray` (the phased-array log import), `ch10` (`Chapter10Reader::loadChannels`: irig106's packet reading and
  TMATS decoding, and the channel walk; then, when that loads, `Ch10PacketReader::prepare` and `run` with one Frame Sync
  stream on the first PCM channel and the first time channel, as the app reads a recording once its streams are
  configured: the time packets the run decodes and the PCM packets it hands the stream's queue, which is deep enough
  that no worker has to drain it), `calibration` (a calibration recording through `CalibrationExtractor`, as Extract
  Calibration runs it: the reader and a worker on the extractor's threads, then step detection over the 48 channels' raw
  series; the steps, the shipped default's eleven, and the sequential 16 x 3 word map are fixed, since the toml target
  has the files they come from, and the acquisition is step_cal's), `stepdetect` (`StepDetector::detect` over a series
  the input describes: byte 0 the sample period, 100 to 200 ms, byte 1 the step count, byte 2 their direction, then
  16-bit raw counts; the one target that is not a file, because nearly every mutated calibration recording loses frame
  sync before a series that moves reaches detection; and it holds a valid profile to what `interpolateCalibration`
  relies on and promises - points sorted by raw average, a value clamped to the profile's range, never extrapolated -
  aborting on a breach), `dqeheader` (the DQE header and its DQM, `dqe.h`: the first six bytes a header, which must
  decode and encode back to themselves, the rest BEPs as doubles of any bit pattern for `dqmFromBep`, which must never
  give a lower BEP a lower DQM and must bracket each BEP as `floor` promises, `bepFromDqm(d)` at or above it and
  `bepFromDqm(d + 1)` below it, to a part in a billion; every DQM's own round trip is a unit test), `tmats` (a
  recording's TMATS text: the harness frames it as a TMATS packet with step_cal's channel-specific word and adds one
  Time Format 1 packet, so no input is spent on a header, a checksum or a length, then reads the recording through the
  `ch10` target's steps - the decoder, the metadata reader's channel walk (`tmatswalk.h`), and the run's setup, which
  walks the tree again and builds each PCM source's attributes) and `dqe` (a DQE packet, PCM Format 2: its
  channel-specific word and frames taken apart by `dqe::unpackFormat2` and read twice by a DQM/DQE worker, so the scan
  is set to a packet's start in and out of lock). One executable holds them, the target named by `TMDQ_FUZZ_TARGET`;
  each input is written to a file of the process's own, since the readers take a path. `tmdq_fuzz.vcxproj` sets
  `TmdqSanitize=fuzzer` (`tmdq_native.props`: `/fsanitize=address /fsanitize=fuzzer`, every source, into
  `out\<cfg>-fuzz`), so libFuzzer steers its inputs toward branches none has reached and ASan stops at the first bad
  access. Each target starts from its committed seeds (`tests/fuzz/seeds/<target>`: the settings files, the CSV
  fixtures, the head of the antenna log, the first 32 KiB of three recordings, `timef1_day_439.ch10`, the input that
  found irig106's unchecked day-of-year lookup on 2026-12-19, `step_cal_time_day_999.ch10`, step_cal's TMATS, a time
  packet, a PCM packet and a second time packet with day 999, which reaches the run's own time-packet check, and
  `tmats_parity_order_alone.ch10`, whose P record with F4 and no F3 ended a run inside irig106; for `calibration`, the
  first 64 KiB of step_cal, half a second that reaches step detection; for `stepdetect`, four staircases - eleven rising
  steps, eight falling, eleven after a lead-in level, and eight that rail at 65535 - each a valid profile, the railed
  one saturated; for `dqeheader`, the standard's anchor BEPs, the special values (0, negatives, 0.5 and above,
  infinities, NaN, the smallest double) and BEPs that are exactly `bepFromDqm(d)`; for `tmats`, the TMATS texts of
  step_cal, the RASA and Safran recordings and the DQE synthetic recording, each of which loads and sets up; for `dqe`,
  three DQE packets of the synthetic recording's channel 6: as written, in the 32-bit alignment mode and cut short) and
  the corpus earlier runs grew (`out\fuzz\corpus`, kept between runs); an input that broke one is kept in
  `out\fuzz\crashes\<target>` and the script fails, naming it and the command that replays it. `NativeProjectTests`
  holds the project to its targets, the DLL's sources and the instrumentation. CI runs it for 30 s a target (the job
  `fuzz`), which holds the build and the seeds but searches little; after a change to a reader, run it here for minutes.
- **The C# library** (xunit v3, `tests/TmDq.Core.Tests`): `eng\test_dotnet.ps1` (`-RepoFilesOnly` runs `RepoFilesTests`
  alone, with no core: CI's `docs` job).
- **The application** (xunit v3 on `Avalonia.Headless.XUnit`, `tests/TmDq.App.Tests`): `eng\test_app.ps1`
  (`-BuildOnly` builds the app and its tests without running them: `eng\run_soak.ps1` builds with it).
- **All of CI, here** (`eng\ci_local.ps1`): the release consistency check, the script analyzer, the core in Debug and Release,
  the three suites and the Native AOT analysis in the order `.github/workflows/ci.yml` lists them, each step's time at the end; it stops at the first failure
  (`-KeepGoing` runs them all, `-SkipDebugCore` leaves out the Debug core build and `-SkipDebugTests` the native tests in Debug, `-SkipSanitize` those under AddressSanitizer and the fuzzing). Run it before a push: on this
  machine's cores it finds what the hosted run would, sooner. It is **not** the required check (`main` requires the
  Actions run's `ci`, which nothing local can post, and a self-hosted runner is out while the repository is public:
  `docs/records/ci_runner.md`). `TheLocalCiRunsTheStepsTheWorkflowRunsInTheSameOrder` (`RepoFilesTests`) fails when a step is
  added to `ci.yml` and not to the script, or the other way round.

The suites read the committed recordings under `tests/data` and the fixtures under `tests/fixtures`. Two
more checks run by hand:

- **The side-by-side soak** (`eng\run_soak.ps1`, `SoakTests`): 32 runs over every recording on the development
  machine, each CSV held byte for byte to the manifest's `qt` blocks (`Soak/soak.json`): v2.14.2's exported values,
  with their times moved onto each column's sample grid since the export rounds to it (PR #380). Most recordings are not committed,
  so CI never runs it. `docs/records/soak.md` is the record of how it was set up. Two batch runs read copies of one
  recording under other names (v2.14.2 exported a CSV per file, named after it): the copies are not kept, and the
  run's `aliases` name the recording each stands for, which `SoakTests` hard-links under that name in a scratch
  folder for the run. A missing recording fails a run;
  `-SkipMissing` lists such runs as MISSING and leaves them out instead (and `eng\run_throughput_bench.ps1 -SkipMissing`
  skips the benchmark when the full PRN recording is absent), for a machine without some of the recordings: most
  of them were lost on the development machine on 2026-12-09, and all but the full Safran one found again.
- **Mutation checks** (`eng\mutate.ps1`, in a worktree): every behavior change is checked against single-defect
  mutants, and a surviving mutant is a test to write or a line to remove. The lists kept in `eng/mutants` are
  regression checks: `RepoFilesTests` fails when a change moves the text one of their mutants names, and the list is
  re-anchored in that change. `eng\mutants_reanchor.ps1` (`-Apply` to write) re-anchors each mutant whose text was only
  re-indented (the same text, once in its file, the same line breaks, only spaces and tabs changed), carrying its edit onto
  the text as it is now, and names every other one with its reason; it never guesses at rewritten or moved text
  (`MutantReanchorTests`).

A new native test file goes in `tests/core/tmdq_core_tests.vcxproj` (`NativeProjectTests` fails until it
is); a new .NET test needs nothing but its class. A native test file named `test_*.cpp` uses the project's **precompiled
header** (`tests/core/test_pch.h`: doctest and the standard headers most test files include, forced in as the first
include; `main.cpp`, the core's sources and irig106's C files do not use it), which cut a full rebuild of the test project
by about 12 % on four cores. Such a file must still include everything it uses, because clangd does not see the forced
include; and the project compiles with `/Z7`, since parallel compiles sharing one `.pdb` failed intermittently with
`C1041` once the header was in (the header's own comment has the measurements).

In the library tests the test classes (`*Tests.cs`) are at the project's root; in the application tests they are in
folders by area (`Plot/`, `Streams/`, `Files/`, `Shell/`, `Build/`, `Soak/`; see the catalog below). In both, what they share is in `Support/`: the
library tests' `Env`, `RepoPaths` (the recordings most tests read, named once: `Prn`, `StepCal`, `Trc`, `AntennaLog`),
`Scripts` (runs a script in eng\ as the build does), `TempFiles` (with `TempScope`, which deletes a test's temp files when its scope ends), `Collector` and the digests the recordings' expected numbers are in
(`CalibrationDigest`, `FormatsDigest`, `SeriesDigest`), the collections (`ProcessMemoryCollection`) and the observer fakes;
the application tests' `Fixtures` (`FakeConfigurator`, `FakeRecordingPicker`, `Recordings`, `StreamsChoices`), `MainWindowFakes` (`FakeExportDialog`, `FakeProgressDialog`), `ShortRecordings` (a short PRN recording made once per class), `PlotFixtures`, `StreamFakes`, `Menus`, `Frames` (with `Closing`, which closes a test's window when its scope ends), `ShownChart` (a chart in a window of its own, for the chart tests), `AroundTheChartSupport` (the classes around the chart), `ThemeScope` (a theme switched for a test and put back),
`SeriesRefusal` (the core's refusal of a stream's series, stood in for), `Repo`, `PeResources`,
`TestAppBuilder` and `NativeCoreCollection`. The app tests link `TempFiles`, `RepoPaths` and `Scripts` from the library tests. A
Support file keeps its project's namespace, so a test uses it by its bare name; the test data (`Soak/`, `Templates/`)
stays in folders of its own.

### Continuous Integration

`.github/workflows/ci.yml` runs on every push to `main` and every PR, its building jobs on GitHub-hosted `windows-2022`
(Visual Studio 2022, as releases are built). What `main` requires is in three jobs that run side by side, each on a
runner of its own: `native-release` (the release consistency check, the script analyzer, `eng\check_scripts.ps1` with
PSScriptAnalyzer pinned to one version, and the native suite in Release), `managed` (the core built in Debug and Release,
the Debug one to see that it compiles warning-free and for `ReleaseCoreGuardTests`' Debug case, then the managed suite)
and `app` (the Release core again, the app suite and the Native AOT analysis, `eng\check_aot.ps1`, above). The job `ci`
(the required check, a few seconds on `ubuntu-24.04`) waits for the three and passes only when each succeeded; it runs
`if: always()`, because a job skipped after a failure would count as a passed check, and
`TheRequiredCheckWaitsForEveryRequiredJobAndRunsWhenOneFailed` (`RepoFilesTests`) holds it to that. They were one job
until 2026-12-18: its steps ran one after another for a median 8.1 minutes, and the wait was the longest part of a
merge. **A pull request that changes documentation only skips them.** The job `changes` (`ubuntu-24.04`, no checkout)
lists the pull request's files from the API, and when every one is a Markdown file at the root or under `docs` or
`.claude`, every building job is skipped and the job `docs` runs in their place: the release consistency check and
`RepoFilesTests` alone (`eng\test_dotnet.ps1 -RepoFilesOnly`, which needs no core), about a minute and a half. `ci`
then requires `docs` instead of the three. The manual is not documentation here (`assets/usermanual.html` is compiled
into the app; its figures and `docs/manual/` are rendered by `ManualFiguresTests`), nor is Markdown anywhere else, and
a push to `main` or a run by hand always gets the full run, so every merged commit is still built and tested.
`OnlyMarkdownAtTheRootOrUnderDocsOrClaudeIsDocumentationToTheWorkflow` runs the workflow's pattern against paths on
both sides. The job `native-debug` runs beside them and runs the native suite in Debug (a Debug-only
failure, such as an evaluation order the compiler chose differently, was found by hand once, in PR #369). The job `native-asan` runs the native suite in Release under AddressSanitizer
(`test_native.ps1 -Sanitize`, above), and the job `fuzz`, on its own runner since the two in turn made the longest job,
fuzzes the readers for 30 s each (`eng\fuzz.ps1`), uploading any input that broke one with its logs. None of the three
is a required check yet. Only GitHub's own actions are used, each pinned to a commit with its version in a comment beside it
(`uses: actions/checkout@<40 hex> # v7.0.1`): a tag such as `v7` can be moved to other code, a commit cannot, and
`RepoFilesTests` refuses a workflow that names a tag. `.github/dependabot.yml` has Dependabot open a pull request, weekly,
when an action has a release at least a week old; read what changed in the action before merging it. MSVC is set up by the scripts themselves (`eng\env.ps1`), which
refuse a Visual Studio outside the pin (`Initialize-MsvcEnvironment` in `eng\common.ps1`), as on a developer's machine. A push to
a PR cancels that PR's older run; a push to `main` never cancels one, and the checkout keeps no token for the later steps. A failed
job uploads the MSBuild logs in `out/` as an artifact (`build-logs-native`, `build-logs-managed`, `build-logs-app`,
`build-logs-debug`, `build-logs-asan`, `build-logs-fuzz`; seven days). It runs with a read-only token (`permissions: contents:
read`) and stops after 45 minutes. The workflow's own constraints (ASCII-only, Windows PowerShell 5.1) are in its
header comment, and `RepoFilesTests` holds the scripts, the installer script and the workflow to ASCII. The self-hosted runner CI used until plan
step 6.4 was removed from the machine; [`docs/records/ci_runner.md`](records/ci_runner.md) records how, and why it must not come back.

**The published releases are watched.** `eng/release-hashes.txt` lists every release: the commit its tag names and the
SHA-256 of each file on its release page. `.github/workflows/release-hashes.yml` runs `eng\check_release_hashes.ps1
-Download` every Monday (and on a change to the list, the script or the workflow): it downloads and hashes every file
and fails when one was replaced, added or removed, a tag names another commit, or a release was deleted or published
without being recorded. GitHub mails a failed scheduled run. The list is on `main`, which is protected, so a release
page cannot be rewritten without either a failed run or a pull request that changes an entry: refuse such a change
unless you know why. After a release is published, `-Record vX.Y.Z -LocalDir deploy` adds it (each downloaded file
must be byte for byte the one the package script left in `deploy\`), in a pull request of its own; until it merges the
check fails, by design, since an unrecorded release is what an intruder's would be. The repository also has GitHub's
**immutable releases** on (2026-12-17): a release published since cannot have its files or its tag changed at all, so
a release is created with its files in one `gh release create` (which publishes only after the uploads), never
published first and added to. The 32 releases before that date are not immutable; the weekly check is what holds
them. `ReleaseHashesTests` runs the script on each tampering.

### Test Suites

**The native core** (`tests/core`, one `test_<suite>.cpp` each):

- **Chapter10Reader and ChannelData** (`test_chapter10reader`) - the five committed recordings' channel ids, names and
  TMATS data rates; every way a load fails, with its message; and edited copies of `step_cal` for what the recordings do
  not reach (the enabled flag, the type codes, the name priority, a non-ASCII name, a second time channel).
- **ch10setup and tmatswalk** (`test_ch10setup`, `test_tmatswalk`) - each setup step given a file that fails it (a file
  that will not open, one cut inside its first header, one without its TMATS first, a packet past the cap, a packet
  read twice, a data length past its packet or under its floor, a TMATS packet whose data length was rewritten with its
  header checksum), the Time Format 1 day digits the decoder's tables cannot hold (each refused, each accepted one
  decoded inside them), a time sync that skips a first time packet with day 399 and fails with every day out of range,
  and the fuzz target's own input (`timef1_day_439.ch10`), and the walk and the track-number rule on trees built by
  hand.
- **Ch10PacketReader** (`test_ch10packetreader`) - the single pass over `step_cal`: every packet once with one end
  marker, progress, abort, files cut or damaged at each kind of place, data sources whose TMATS lacks a CHE-n or CDT-n,
  routing and shared payloads, the attributes `prepare()` resolves, serialized setup across threads, a close that waits
  for the lock, readers (destroyed, or set up again) whose decoded TMATS does not grow the process, a PCM or TMATS
  packet whose data length does not fit it, a time packet with day 999 skipped and counted, P records with a parity
  transfer order and no parity type, and a TMATS with no bit rate or no P record (refused unless the Data Rate is
  given).
- **DQE, the packet writer and the DQE generator** (`test_dqe`, `test_ch10packetwriter`, `test_dqegen`) - the DQM's
  anchor points, its ends and every value back from its own BEP (to one count); the payload sizes; the header's bits;
  PCM Format 2's channel-specific word field by field, its frames laid end to end with the 32-bit mode's padding out
  (of a part frame too), and a payload size outside the standard's giving none.
  Packets for every checksum type and data size against irig106's own checksums and sizes, headers refused, and every
  packet of `step_cal` parsed and built again byte for byte. The synthetic recording built again and compared with the
  committed one, its packets and channel list, and Frame Sync (`FAC4`, the frame's length) locking where its side file
  says (a corrupted or dropped header, the stretch with no headers, the window with no packets, Invert); the wrapper,
  the TMATS rate, the damaged header; a twin of `step_cal` taken apart again (every other packet unchanged, the
  headers where and as the side file lists them, the stream unchanged beneath them, the blocks' times); and the full
  PRN-AGC twin's first 2,000 blocks against its side file, skipped while it is absent.
- **DQM/DQE analysis** (`test_dqeanalysis`) - in-memory streams with answers known beforehand (one DQM throughout, half
  the blocks missed reading 0.25, a missed header costing its own block, a wrong payload size, Invert, odd header
  fields, a window with no bits); DQE packets (Format 2) in memory (a part packet moving nothing where the same bits
  as Format 1 lose a block, a damaged header at a packet's start costing its own block, the packets' payload size
  over the setting and a later or non-standard one left out, a Frame Sync stream leaving them out); the job builder's
  defaults and refusals; the synthetic recording's channels, each window against the value its side file gives (the
  DQE packets of channel 6 too, at the packets' size whatever was set, and its TMATS PDTF); and the full PRN-AGC twin, 1e-8 in every window no missed block
  touches and a dip where one begins, skipped while it is absent.
- **PacketQueue** (`test_packetqueue`) - order, the bound, blocking on either side, `close()`, draining, and 20,000
  items through a small queue under a watchdog.
- **FrameProcessor** (`test_frameprocessor`) - real recordings in both modes, and synthetic streams at one second per
  bit with every value worked by hand: the windows on both clocks, lost lock and missed frames, gap
  extrapolation, the word map and calibration, the descrambler against an independent randomizer and against the
  bit-at-a-time rule for every length, inversion, and the
  exact text of everything it reports. The two "scan's output ... is what it was" cases hold the scan's output on synthetic streams to
  pinned hashes; for a change that is MEANT to move it, set `TMDQ_PRINT_SCAN_PINS` and run them (`-tc="FrameProcessor: the scan*"`): they
  print the new lists in place of checking.
- **PipelineRunner** (`test_pipelinerunner`) - a run's results and end on `step_cal`, a failing stream beside good ones,
  refusals, cancel at chosen moments (a thread parked on a log line), runs one after another, destruction while
  running, a sink that throws on a stream's thread, on the reader's (at its start, and part-way: the reader asked to
  report at a chosen packet, `requestProgress`), from a result or at the end, and a start that throws. It also holds **the throughput guard**, opt-in (`TMDQA_RUN_HEAVY_BENCH`) and run at release by
  `eng\run_throughput_bench.ps1` on the full PRN recording: four streams in parallel must cost about what the
  slowest costs alone, asserted as ratios, never milliseconds.
- **EventReporter** (`test_eventreporter`) and **IntervalGate** (`test_intervalgate`) - the null-safe forwarder every
  source reports through, and the progress throttle, with injected time.
- **ExceptionBoundary** (`test_exceptionboundary`) - `containExceptions`: a body that returns, what one throws reported
  in its own words (or as an unknown exception), and a report that throws in turn dropped.
- **FrameSetup** (`test_framesetup`) - the word map, the linear calibration for every range and polarity, the default
  map, and which step-calibration profiles attach.
- **ReceiverParamsFile** (`test_receiverparamsfile`) - the receiver-parameters file: both key spellings, round trips,
  the exact file written, the fallback to the default map, a word map that fails to load being replaced rather than
  mixed, and a save that cannot write saying so.
- **ReceiverNames** (`test_receivernames`) - the prefix for each channel position, the name made from a channel and a
  receiver, and the number and the channel part read back (a whole decimal number, or none; a negative one kept).
- **FrameSync** (`test_framesync`) - hex parsing, the pattern and mask decode, `applyAcquisition` setting every
  raw-affecting field and no other, and the full sync mask.
- **StreamJob** (`test_streamjob`) - one stream's settings into a job: validation and its messages, the word-map
  sources, the calibration and its profiles.
- **StepDetector** (`test_stepdetector`) - plateau detection on clean, noisy, inverted, split, railed and saturated
  sweeps, and the interpolation and its clamps.
- **StepPlateaus** (`test_stepplateaus`) - what counts as a run (changes above the threshold, one way; a reversal ends one
  and starts the next; a visitor can stop the walk), the transition direction, the sort of a profile's points, the merge of
  levels and the medians.
- **StepConfigFile** (`test_stepconfigfile`) - the step file (against the parser it replaced, over 4,000 generated files),
  its encodings and non-ASCII paths, its error messages, and which step file the dialog opens with.
- **CalibrationExtractor** and **CalibrationRequest** (`test_calibrationextractor`, `test_calibrationrequest`) - whole
  extractions of `step_cal` and the committed `agc_rnrz-l_trc_testfile` against recorded numbers, clips, the report's exact text in every
  scenario (`calibrationReport`, in `calibrationreport`), the lifecycle and cancel; and the request built from the dialog's fields with its refusals.
- **TomlDocument and textfile** (`test_tomldocument`, `test_textfile`) - the TOML subset (sections in order, arrays of
  tables, comments, escapes, the number and boolean rules, the exact bytes written), the text encodings, and `byteOrderMark` (which marks it names, and how many bytes it needs).
- **FrameSyncFile** (`test_framesyncfile`) - the pattern file both ways, Randomized only when the file has the key.
- **CsvSeries and SeriesColumnSchema** (`test_csvseries`, `test_seriescolumnschema`) - the CSV both ways and its clock
  stamp; every column header formatted and parsed back, source qualifiers, edge cases, and 40,000 generated headers.
- **PhasedArrayLog** (`test_phasedarraylog`) - an antenna's SNR log: the ISO 8601 UTC time (leap years, a month's and a day's ends,
  what is refused), three series a stream, skipped and empty rows, several units, midnight and a year's end, a mark, the two kinds of CSV
  told apart by their headers, and the committed 30-stream sample (`av_snr_log.csv`).
- **SeriesBuild** (`test_seriesbuild`) - a stream's series, the shared time base across sources, imported streams'
  order.
- **ChartGeometry** (`test_chartgeometry`) - the envelope, band, transforms and ticks, against the code they replaced
  over thousands of generated series and views, and worked by hand; a series' index, every run of a short series and
  random runs of long ones against a walk, and the envelope looked up in it against the one walked over 1,500 generated
  series (up to 200,000 samples, with gaps, repeated times and jumps).
- **TemplateMatcher** (`test_templatematcher`) - exact-set matching and its missing and extra lists.
- **TextFormat** (`test_textformat`) - fixed-point formatting with ties rounded away from zero, as v2.14 printed it.
- **Constants** (`test_constants`) - every constant something outside the code depends on, read against the shipped
  files that carry the same value.
- **Abi** (`test_abi_contract`, `_run`, `_calibration`, `_formats`, `_series` and `_chart`, one for each part of the ABI, over
  `test_abi_support.h`, which holds the fixtures and the helpers they share) - the C ABI compiled into the test executable and called as a host would: every struct's size
  and offsets, versioning both ways, each function against the core called directly (runs, calibration, the formats,
  series construction, the receiver-parameters file, the chart's geometry and a series' index), the callbacks' order
  and threads, cancel and free in flight, a wait or a free from the run's own `finished` callback (refused with a last
  error; another run's callback, or a callback that has returned, refuses nothing) and an over-large tick count (an
  error, never an exception), bad arguments and the last error; a DQM/DQE stream (its BEP and bit errors, its settings
  reaching the job) and a host built before revision 5; a channel's TMATS data type format and a host built before
  revision 6.

**The C# library** (`tests/TmDq.Core.Tests`): the struct layout against the native side (`LayoutTests`); the native
projects' source lists against the files on disk (`NativeProjectTests`); the repository's own files
(`RepoFilesTests`: no line of the source, the tests, the scripts or the build files longer than 120 characters, save a
value the format cannot break (an XML attribute or element text, a quoted YAML value, a doctest case's name), the
scripts, the installer script and the workflow ASCII-only, every .NET project's output out of a
platform folder, both .NET test hosts merging the shared UTF-8 manifest, the workflow's time limit and read-only token,
every kept mutant in `eng/mutants` still naming text that is in its file exactly once (skipped while `eng\mutate.ps1` has a mutant applied, `TMDQ_MUTATING`), every native case named
"Suite: what it holds, in words", every `-tc=` filter of a native mutant list still matching a case, and the installer script's files and the package
script's root still resolving from where they are; the MSI's own checks: per-user or per-machine with every registry
write following the install, `.ch10` offered and never another application's default taken, the Finish page's Launch
starting the exe from the install folder with its check box alone, and the wizard's pictures ours at the sizes it draws;
the local CI running the workflow's steps in its order, no file but the project's own named `CLAUDE.md` where Claude
Code would load it, the documentation's links resolving with its fences and headings in order, and no script but
`eng\common.ps1` typing the target framework or the import allow-list); the recordings' channels (`FileTests`); runs of
the committed recordings against numbers v2.14.2 produced, every setting reaching the job, failures, observers, cancel
and lifetimes (`RunTests`); calibration against the core's extractor (`CalibrationTests`, an extraction disposed from its own callback included); the file formats byte for
byte against the core (`FormatsTests`, `PhasedArrayLogTests` for an antenna's log); loading the DLL (`LibraryTests`, `IsolatedLoadTests` in a child process, the
suite's one skip); `eng\check_release_core.ps1`, the package script's refusal of a Debug core, run on real import lists and on the
built cores (`ReleaseCoreGuardTests`); `eng\check_publish_lock.ps1`, the package script's refusal of a publish that restored a
package the committed lock files do not name (changed contents, another version, an unnamed package, the wrong section,
nothing to compare), with the lock files, `Directory.Build.props` and the package script read (`PackageLockTests`);
`eng\check_release_hashes.ps1`, the weekly check of the published releases, given a
replaced, added and removed file, a moved and a deleted tag, a deleted and an unrecorded release, a file without a digest,
nothing to compare and a list that does not parse, with the committed list and the workflow read (`ReleaseHashesTests`); `eng\mutants_reanchor.ps1` on trees of its own, each case one the repository's history
had (a re-indent re-anchored, a deleted line, added lines moved with the re-indent, rewritten and repeated text left, a list's
quotes, byte order mark and every other byte kept), and on the repository's own lists (`MutantReanchorTests`); `ChartGeometryTests`, `ReceiverParamsTests`, `SeriesTests`, `ArenaTests`, `HandleTests` (a handle released once, when it is disposed and the last call or lease using it has
returned; a Dispose while another thread waits on a run, and a run disposed from its own callback, which still reports its end and is
released afterwards), `ObserverBridgeTests` (which thread is inside a callback, nested and after a throw); and `TempFilesTests`, the
helper every test cleans up and reads back through, which waits out a virus scanner's moment's hold.
The five managed tests that read the process's private memory before and after a loop (`ArenaTests`, `FormatsTests`, `HandleTests`
and `RunTests` hold them) share `ProcessMemoryCollection`, which runs alone: the number is the whole process's, so another test
allocating beside one (xunit runs classes in parallel) is counted as its leak.

**The application** (`tests/TmDq.App.Tests`, on the headless platform with Skia drawing). The files are in folders by area:
`Plot/` (the chart, its menu, Customize View, the draft), `Streams/` (Configure Streams, the setup dialogs, calibration, processing),
`Files/` (export, import, templates, Open to the chart), `Shell/` (the window, menus, title bar, names, preferences, the layers),
`Build/` (version, manifest, licenses, the manual's figures, the icon), `Soak/` (the soak's tests and its manifest) and `Support/`
(the helpers they share). Every class is in the namespace `TmDq.App.Tests` whichever folder it is in, so a `-class` filter does not change.

- **The run:** `OpenToChartTests` (Open to the drawn chart on the PRN sample, failures, the smoke report),
  `CompositionRootTests` (`App.Compose`: every service the menu needs wired, the window's view model and the plot's prompts, the preferences read from their folder, beside the exe for a portable copy, and the theme following them and the menu; the smoke test keeping nothing and running the defaults end to end; the session log handed to the crash report),
  `CrashReportTests` (the report's content, CR LF ends and file name; the last 200 log lines; an unreadable log, a folder that cannot be written and a non-exception object each handled; the same exception reported once and a second one in the same millisecond not overwriting the first; the newest ten kept and another file left alone; the folder beside the preferences; every frame's IL offset, inner exceptions too; the user told once whatever more arrives, with no box for the smoke run, and a box that fails not replacing the crash. The process-wide hook itself is not unit-tested, since installing it would hang a handler on the test process; `Program.Main` installs it),
  `ProcessingTests` (the log, the progress dialog and its Cancel, its token source released with the run, the run's lines in the order the core promises: the job lines,
  the summary, then each thread's own lines in order, the reader's and the streams' interleaving as they come; a report the observer could not handle, said and not dropped), `SeveralStreamsTests`.
- **Configure Streams:** `StreamRulesTests` and `StreamFilesTests` (the rules and files without a window),
  `StreamSetupViewModelTests`, `ConfigureStreamsTests`, `StreamWindowsTests`; `CalibrationDialogTests` (Extract
  Calibration, Apply Calibration and the clips' text entry), `CalibrationChannelTests` (the calibration recording's own PCM and time channels: listed, started on the stream's, re-extracted on a change; one extraction at a time, the latest, a typed clip once the typing stops); `NoSpinnersTests` (no up/down control in any
  source file or window, and `NumberText`).
- **The plot:** `PlotTests` (series, axes, view mode, the time window and zoom, the readout, the chart's drawing and
  gestures), `PlotDraftTests` (the draft a gesture - the wheel, a drag, a held pan or zoom key - paints on a heavy plot
  and the full picture after it, a dropout in both, the draft's lines and band outlines one device pixel thick at 2x and 3x
  display scaling, an export never drafted, each long series' index and when it goes, the cached layer and the indexes
  released when the chart leaves the window), and the classes around the chart, all but `PlotSourcesTests` sharing
  `Support\AroundTheChartSupport` (as `AccessibleNamesTests` does):
  `ChartPlotStateTests` (the plot's state the legend, chips and menu read, and which notifications repaint the data
  layer), `ChartMenuCommandTests` (the right-click menu's commands, asked through a fake of the prompts),
  `CustomizeViewStateTests` (Customize View's rows and what a choice in it does, each recording's streams on their own), `AutoColorTests` (Auto Color's
  hues, their order and contrast on both themes, what it colors as one, and Reset Colors), `ChartViewTests` (the legends and what
  rebuilds them, the zoom rule, chips, menu, keys, read from the controls and from rendered frames) and
  `ChartPromptWindowTests` (each prompt's window: OK answers, Cancel does not), `PlotSourcesTests` (the recordings' names, the one shown, the list and the next id, and what removing some does, on their own), and `RemoveFileTests` (Remove Files: a recording's series, name and CSV columns go and the others stay, several checked go in one redraw, the checklist's Select All, count, OK label and scrolling long list, what is refitted, the notice that keeps Save Template honest, the title that follows, what the dialog starts on, and elapsed zero moving up to the first sample left even when an imported time is not a number).
- **Files:** `ExportImportTests` (seven runs' CSVs byte for byte against recorded exports, v2.14.2's cells on the sample grid, the image pixel by pixel, Import
  CSV, two exports stacked and a batch's several recordings added beside one already there), `PhasedArrayImportTests` (each layout recognized from the file with no question, a file of neither one error, an antenna's log as 90 series read H, V and C, and none of it exported),
  `TemplateTests` and `TemplateBatchTests` (v2.x's templates byte for byte, the batch and its exports, named apart and keeping each file's colors, Apply Template with the core missing),
  `ImportedDataKeptTests` (opening a recording keeps what was imported and what was processed before, each run numbered apart, an import named for its file and added beside the run) and
  `OpenStacksTests` (Open on a plot that shows something: the plot kept, the new recording beside it, names told apart, a failed or canceled open changes nothing, an empty plot is where one starts).
- **The shell:** `ShellTests` (title bar, menu, Recent Files, keys, drag and drop, the sidebar and its divider, themes, Help), `StatusBarTests` (the bar's place, color and hairline, its marks, its trimming), `MenuStyleTests` (no icons, the accent row and white text, the dimmed shortcut, the row height and inset), `DialogAnatomyTests`
  (every window kind's footer band, padding, button widths and spacing, accent and cancel, in both themes; a status text following the theme), `PreferencesTests`
  (the preferences file, v2.x's INI file left unread, and each file dialog, the main window's and Configure Streams', starting
  where it was last used, never moved by another nor by a file that failed, else where the one it follows was),
  `MainWindowStartupTests`, `TitleBarThemeTests` (the title bar following the theme where Avalonia does not make it: the request
  Windows is given on a real window, which Windows versions need it, and windows left alone), `AccessibleNamesTests` (every control a person
  operates, in every window and in the windows filled with rows, has a name a screen reader can say, and no two in a window share one).
- **The layers:** `LayerTests` reads every model, view model and service type as compiled, its methods' code
  included. It fails on a model that reaches a view model, a service, a view or `Platform`; on a view model or service
  that reaches a view or `Platform`; on a view that reaches `Platform`; on any model, view model or service that reaches
  an Avalonia type other than `Color`; and on a type in `Services` that is not an interface.
- **The manual:** `ManualFiguresTests` renders every figure and checks each caption's claims. A re-render is the same, byte for
  byte in the pixels, but for one level of color in three pixels at a checkbox's edge in the receiver tree's figure: the run log's
  racing lines and its percentages and seconds are set in one order and wording before each capture (`Steady`, which
  the class tests), the progress bar is drawn at 70 %, and the chevrons are at rest (`AtRest`).
- **The build and the release:** `VersionTests`, `VersionBuildTests`, `ManifestTests` (the exe's manifest, this
  test host on the UTF-8 code page too, and the project compiling it in for a Native AOT publish), `ThirdPartyNoticesTests`,
  `SbomTests` (each component and file the SBOM must list, and every reference in it resolved), `PackageLicenseTests`, `LicenseBuildTests`, `IconTests` (the icon's sizes, its images in the built exe, and every
  window showing it).
- **The soak:** `SoakTests`, explicit, run by `eng\run_soak.ps1` (above).

## Future Feature Candidates

All identified feature items have been implemented. New work starts as a user story here, or as a note in
`docs/future_plans/`.

## Additional Resources

- [Avalonia documentation](https://docs.avaloniaui.net/)
- [IRIG 106 Chapter 10 Standard](https://www.irig106.org/)
