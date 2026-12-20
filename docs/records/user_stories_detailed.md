# User stories US1.0 to US10.0, as detailed before they were shortened

> A record, kept as written. These are the stories of `docs/guide.md` as they stood on 2026-12-20, before each
> criterion was cut to one line of what the user sees: the limits, edge cases and scope notes under each criterion,
> and the tests named beside them. The class and test names are those of that day. The stories themselves are in
> `docs/guide.md`; this file is not updated when they change.

## US1.0: Open a Ch10 file and configure which streams to process — Complete

**As a** telemetry engineer or data analyst
**I want to** choose and configure the streams to process in one dialog when I open a Ch10 file
**So that** each stream is decommutated with its own US2.0 / US2.1 parameters.

**Acceptance Criteria:**

- [x] Opening a Ch10 file opens a dialog that lists every stream in it.
- [x] Each stream can be selected for Frame Sync Lock and/or SNR processing.
- [x] Each row shows a Ready mark (check or X): whether the stream is configured and valid.
- [x] An "All" toggle checks or unchecks every stream's Process flag.
- [x] Each stream takes its frame sync pattern, frame length, sync mask and bit rate.
- [x] Each stream takes its SNR parameters.
- [x] Frame-sync and SNR parameters can be loaded from and saved to configuration files.
  - **Frame-sync files** round-trip the pattern, mask, words/frame and the two stream-format flags, **Invert Data**
    and **Derandomize** (they describe the recording's encoding, as the pattern does). **Data Rate** and **Sample
    Rate** stay out: they are per-session choices. The core's `FrameSyncFile` reads and writes symmetrically
    (`StreamFiles.LoadFrameSync` / `SaveFrameSync`).
  - **Compatibility:** a file with no `Randomized` key leaves the operator's choice alone.
- [x] Each kind of file (frame-sync, receiver parameters, Extract Calibration's step file and recording) starts its
  dialog where that kind was last read or written, in this session and the next, else in the shipped `settings`
  folder (`StreamSetupViewModelTests.LoadStartsInTheShippedFolderUntilEachKindHasItsOwnAndSaveInItsOwn`,
  `CalibrationDialogTests.BrowseStartsInTheShippedStepFilesThenWhereItLastReadOne`,
  `PreferencesTests.ConfigureStreamsKeepsEachOfItsDialogsFoldersBetweenSessions`).
  - The calibration recording starts where the step file was until a recording has been read. A folder is
    remembered once its file was read or written, even if the dialog is then canceled.
- [x] Process closes the dialog and the main window shows the processed data, and Cancel closes it.
- [x] Opening a recording adds it beside what the plot shows, as a recording of its own, and replaces nothing.
  - It is named for its file in Plot File and Remove Files; a second file of the same name (compared as Windows
    compares names) is "name (2)".
  - The title and colors stay; the first recording into an empty plot titles it. A failed or canceled run changes
    nothing. **Remove Files...** and **Clear Plot...** start again.
- [x] A modal dialog shows progress while streams are processing.
- [x] Cancel during processing stops every stream being decommutated.

## US1.1: Batch-process multiple Ch10 files that share the same channel layout — Complete

**As a** telemetry engineer or data analyst
**I want to** configure once and process several Ch10 files with the same PCM channel IDs in one action
**So that** I don't re-configure every file for the same analysis.

**Acceptance Criteria:**

- [x] **File > Process Multiple Files...** applies a saved template to several files picked at once.
- [x] A template is made once: open a file, configure its streams, then **File > Save Template...**.
- [x] A file whose channel-ID set differs from the template's is skipped, naming the missing and extra channels.
- [x] Every processed file stays in memory, and an optional export writes each one's CSV and lock and missed-frames
  images to a folder, named from its source file.
  - A name is the source's up to its first dot; a name another file of the batch already has is "2024 (2)".
- [x] Progress is shown while the batch runs, and a summary reports how many files were processed and skipped.
- [x] Each main-window file dialog keeps its own start folder, in this session and the next, and using one never
  moves another's (`PreferencesTests.EachFileDialogStartsWhereItWasLastUsedAndUsingOneNeverMovesAnother`,
  `PreferencesTests.ADialogNotUsedYetStartsWhereTheOneItFollowsWasElseInTheFolderItHadBefore`,
  `TemplateBatchTests.ApplyTemplateReadsTheTemplateChecksTheFilesAndRunsTheOnesThatMatchOnceConfirmed`).
  - The dialogs: Open, Import from CSV, Export, Save Template, and the batch's template, recordings and output folder.
  - One not used yet starts where the one it follows was (Save Template and the batch's template follow each other;
    the batch's recordings follow its template, its output folder its recordings; Export as US6.0 says), else in the
    folder they all shared before.
  - A folder is remembered only once what was chosen was used; a file that could not be opened, or a batch canceled
    at its confirmation, leaves it as it was.
  - The output folder must be a full path: Process is unavailable for a relative one.
- [x] A template round-trips the Configure Streams settings (frame sync, SNR, calibration references) and,
  optionally, per-series names and colors.
  - **Scope:** matching is the exact channel-ID set. Templates carry settings, never file paths. The batch is the
    only multi-file entry point (no multi-file Open). Orthogonal to US2.2.
  - **Config:** each file's run takes the template's `StreamConfig`s unchanged (`TemplateBatch.ToRunRequest`).
  - **Calibration:** a template stores only the calibration inputs, so **batch files use the linear slope/offset**;
    non-linear step calibration is single-file only.
  - **Names and colors:** captured when saving from a customized plot (`PlotTemplates.Build`) and reapplied to each
    file (`PlotTemplates.ApplyAppearance`, matched by channel id, metric, receiver and channel), with a receiver's
    name; every file's copy of a channel shares them.
  - **Plot File and Remove Files:** a batch leaves the plot on its first file; the right-click **Plot File** chooses
    a file or "All files (overlaid)" (`SetVisibleSource`, orthogonal to series visibility and View Mode). **Remove
    Files...** (`ChecklistWindow`, through `IPlotPrompts.ChooseManyAsync`) drops the checked files' series in one
    redraw (`PlotViewModel.RemoveSources`); elapsed zero moves to the earliest sample left.
  - **Per-file export** is a post-pass (`BatchRunner`, through `SessionExport`): CSV, `_framesync_lock.png` and
    `_missed_frames.png`, each named with the file's Plot File name (`MainWindowViewModel.UniqueName`).
  - Tested in `TemplateTests` and `TemplateBatchTests`; design in `docs/design/processing-template-design.md`.

## US2.0: Define the frame sync lock and missed-frame parameters — Complete

**As a** telemetry engineer or data analyst
**I want to** define the parameters that decommutate a stream for frame sync lock and missed frames
**So that** each stream can be set in Configure Streams (US1.0) and kept in files (US5.0).

**Acceptance Criteria:**

- [x] Each stream takes a frame sync pattern and a frame length.
- [x] The sync pattern and the sync mask are each up to 64 bits.
- [x] The frame length is up to 65,536 bits.
- [x] The PCM code format is NRZ-L or RNRZ-L.
- [x] Frame sync lock is calculated for every PCM stream in the file, with no cap on their number.

## US2.1: Define the receiver AGC parameters — Complete

**As a** telemetry engineer or data analyst
**I want to** define the parameters that decommutate a stream carrying receiver AGC samples
**So that** each stream can be set in Configure Streams (US1.0) and kept in files (US5.1).

**Acceptance Criteria:**

- [x] The frame sync pattern, mask, frame length and PCM code format take the values and limits of US2.0.
- [x] The user sets the number of receivers and of channels per receiver.
- [x] The user sets the AGC scale in dB/V.
- [x] The user sets the voltage range: 0-5 V, 0-10 V, ±5 V or ±10 V.
- [x] The user sets the AGC polarity: positive or negative.

## US2.2: Apply one stream's configuration to all matching streams — Complete

**As a** telemetry engineer or data analyst
**I want to** apply one stream's settings to every other selected stream of the same mode
**So that** I don't re-enter identical parameters.

**Acceptance Criteria:**

- [x] Each setup dialog has an "Apply to all `<mode>` streams" toggle beside OK and Cancel.
- [x] With it on, OK copies the settings to every selected stream of the same mode, and leaves other modes alone.
- [x] Each stream it reaches is marked ready.
  - **Scope:** it copies what the setup dialog writes (`StreamRules.ApplyToAll`, from `ConfigureStreamsViewModel`)
    and does not widen US1.0's Frame Sync file.

## US3.0: View frame sync lock statistics — Complete

**As a** telemetry engineer or data analyst
**I want to** see the percentage of time each PCM stream of a .ch10 file is in sync
**So that** I can follow lock over time for one or more streams.

**Acceptance Criteria:**

- [x] Lock % (left axis) is plotted against time.
- [x] The user chooses which streams to show and the time window.
- [x] Lock % is computed over windows of 10 ms, 100 ms or 1 s.
- [x] A progress bar updates while processing.

## US3.1: View accumulated missed frames over time — Complete

**As a** telemetry data analyst
**I want to** plot the accumulated missed frames of each PCM stream
**So that** I can see how frame sync errors accumulate.

**Acceptance Criteria:**

- [x] Accumulated missed frames (left axis) are plotted against time.
- [x] **View Mode** switches the left axis between lock % and accumulated missed frames.
- [x] The user chooses which streams to show.
- [x] Each stream's missed frames are counted against its own frame parameters.
  - **Scope:** a missed frame is a loss-of-lock event: in lock, the stream ran past the frame boundary
    (`bits_in_frame`) without a sync match. The count is cumulative over the recording, never a bit-error count. The
    label is "Accumulated Missed Frames" everywhere (`PlotViewModel.MissedFramesAxisLabel`).

## US3.2: View SNR from receiver AGC samples — Complete

**As a** telemetry engineer or data analyst
**I want to** see SNR in dB derived from receiver AGC samples (raw 0 to 65,535) in PCM streams of a .ch10 file
**So that** I can follow one or more receiver channels over time.

**Acceptance Criteria:**

- [x] SNR (right axis) is plotted against time.
- [x] The user chooses which receiver channels to show and the time window.
- [x] SNR is averaged over 1 s, 100 ms or 10 ms (the setup dialog's Average Period).
- [x] Raw counts become volts by the voltage range and polarity, then dB by the scale (dB/V).
- [x] A progress bar updates while processing.

## US4.0: Configure plot window navigation and information — Complete

**As a** telemetry engineer or data analyst
**I want to** control how lock and SNR data are shown in the plot
**So that** I can analyze them quickly.

**Acceptance Criteria:**

*Window and axes*

- [x] The plot fills the main window's center, beside a log sidebar that can be hidden.
- [x] Before anything is plotted the chart shows its empty grid: the left axis's 0.0 to 100.0 and the time ticks,
  with no time labels.
- [x] The main window opens at 1920 x 1080, centered, no larger than the screen's working area.
- [x] **Set Plot Title...** sets the plot's title.
- [x] The left axis is titled average frame sync lock percent, the right axis SNR in dB, and the time axis elapsed
  file time (DDD:HH:MM:SS).
- [x] The Y axes fit the data, and the X axis fits the whole time span.
- [x] **X Axis > Set Time Window...** (DDD:HH:MM:SS) zooms to a range, clamped to the file with a warning in the
  log, and **Reset Span** restores the whole span.
- [x] **Y Axes > Set Left/Right Min/Max...** overrides an axis's end, and **Reset** clears all four.
  - A limit left alone still fits the data; the maximum yields to a minimum, never closer than
    `PlotViewModel.MinAxisSpan`, so no entry inverts or collapses an axis.
- [x] The mouse wheel zooms the X axis, and click-and-hold pans it.
- [x] A large plot stays responsive while a wheel, drag or held key moves it (`PlotDraftTests`, `test_chartgeometry`).
  - A dense series is drawn from each pixel column's minimum, maximum and mean, looked up in an index the core
    builds once per long series.
  - While a gesture moves a plot that takes over 30 ms to paint, bands are drawn as outlines and lines one pixel
    wide, until release or 150 ms after the last wheel notch. Jump keys (`Home`, `Backspace`, `R`) are never drafted.
  - The draft still spans each column's minimum to maximum, so a one-sample dropout shows; the data, readout, CSV
    and image never change.

*Legends*

- [x] The user can show or hide each Frame Sync Lock and Receiver SNR series.
- [x] Two movable legends float inside the chart, **Framesync Series** and **SNR Series**, each listing the
  visible series of its kind with a swatch; a legend with nothing to list is not drawn.
- [x] Either legend can be dragged anywhere inside the plot area.
- [x] Each session the legends start level at the top corners (Framesync left, SNR right), inside the axes' labels
  and below the chips.
- [x] **Show Legend** (or `L`) shows or hides both legends, the choice persists, and hidden legends are left out of
  exported images.
- [x] The legends' backgrounds are translucent.
- [x] A legend's height is capped and its rows scroll under a fixed title (for 48+ SNR channels).
- [x] An SNR legend row shows a short label (channel id, or a template's stream name, plus the receiver/channel
  code), with the full name in its tooltip and the CSV header.

*Names and colors*

- [x] A Receiver SNR receiver, or a phased array antenna's stream (US10.0), is named in Customize View's box beside
  its color, and its channels read `Pod A L` (or `Pod A H`) in the legend, readout and Readout menu
  (`CustomizeViewStateTests`, `ChartPromptWindowTests`, `PhasedArrayImportTests`, `ExportImportTests`).
  - One code names both: `ReceiverGroup`, `PlotViewModel.RenameReceiver`, kept in `PlotSeries.ReceiverName`
    (`PlotViewModel.LegendLabel`, `ReadoutName`); for every SNR file, processed or imported.
  - The name is the plot's and the dialog's only: each series keeps its own name (the CSV column), shown when the
    pointer rests on a named row. Typing a group's own name ("RCVR n", the log's name) takes the given one away.
  - An antenna's row keeps its unit's name first in a log of several units (`PlotSeries.AntennaLead`).
  - Nothing renames a stream (v3.6.0's Stream name box was removed); a template's stream name is still shown, and an
    older export's column without a channel id (`Ch 13 L_RCVR1`) is read as the core reads it.
- [x] Customize View renames (trimmed; an empty name renames nothing) or recolors a Frame Sync Lock stream, its lock
  and missed-frames series together (`CustomizeViewStateTests`, `AutoColorTests`, `PlotTests`).
  - A stream is its recording, channel and label (`PlotSeries.Stream`): a rerun replaces its series, and Auto Color,
    View Mode and Customize View each take it as one; one channel run twice under two labels is two streams.
- [x] Customize View recolors a Receiver SNR receiver: its swatch sets the combined channel's (C) color, and its
  other channels take lighter shades of it (`PlotColors.ChannelColor`, `CustomizeViewStateTests`,
  `ChartPromptWindowTests`).
- [x] Frame Sync Lock curves (and their missed frames) are solid, one of 15 hues per stream in stream order, the
  16th taking the first again.
- [x] Receiver SNR curves (a receiver, or an antenna's stream) are dotted in the same 15 hues taken from the last
  back, so a lock curve and an SNR curve are told apart by hue and line.
- [x] Within an SNR stream the combined channel (C) is the full hue and a little thicker, the other two (L and R, or
  H and V) lighter tints, and the legend swatch is dotted at the line's thickness.
- [x] A new plot shows only each SNR stream's combined channel (all channels for a receiver with fewer than three);
  Frame Sync Lock curves all show.
- [x] Each SNR channel beyond a receiver's first three is one shade lighter again; lock streams are never shaded.
- [x] **Customize View > Auto Color** recolors every unit with a series drawn, each taking the hue farthest (in
  OKLab) from those given, from the 15 hues less the gold (`AutoColorTests`).
  - A unit is a lock stream with both metrics, or an SNR receiver or antenna stream with its tints; two recordings'
    streams of one number are two units. A unit with nothing drawn keeps its colors.
  - Every hue is at least 2.0:1 against both themes' backgrounds; line style, tints and weight stay. It asks nothing
    and refreshes once.
- [x] **Customize View > Reset Colors...** asks, then gives every series its first color, undoing Customize View, a
  template and Auto Color; Cancel changes nothing (`AutoColorTests`).

## US4.1: Distraction-free plot window — controls on the plot, not around it — Complete

**As a** telemetry engineer or data analyst
**I want to** see only the plot, with every control on a right-click menu or a small overlay on it
**So that** the screen shows data and stays uncluttered.

**Acceptance Criteria:**

- [x] The chart fills the plot area, with no control rows around it.
- [x] Every plot control is on the chart's right-click menu or overlaid on the chart.
- [x] The menu holds, in order: **Set Plot Title...**, **Plot File**, **Remove Files...**, **Clear Plot...**, **View
  Mode**, **Customize View** (**Manual Override...**, **Auto Color**, **Reset Colors...**), **Show Legend**,
  **Readout**, **X Axis**, **Y Axes** and **Reset View**, each disabled until data is loaded.
  - **Remove Files...** drops the checked recordings, batch files and imports (the file shown alone starts checked,
    else the first); **Clear Plot...** drops them all, with the title and view, after asking.
  - Nothing that acts on files is here: Export lives in the main menu beside Import from CSV.
- [x] The on-chart controls are one chip bar at the top left (View Mode, Reset View); a chip hides when meaningless,
  and the empty bar takes no space.
- [x] Each chip has a label and a tooltip naming its action.
- [x] Ctrl+drag or middle-drag zooms to a time range, a double-click restores the whole span, and a crosshair reads
  every series at the cursor's time.
- [x] **Readout** pins the crosshair to a chosen series.
- [x] Adding data keeps a zoom: a window narrower than the whole span stays on its clock times, and only a plot
  showing its whole span grows to the new one (`OpenStacksTests`, `PhasedArrayImportTests`).
- [x] The log sidebar, open by default, sits flush beside the chart behind a one-pixel divider that can be dragged
  (no narrower than 200 px), and its text wraps.
  - The divider thickens and takes the accent under the pointer, and can be grabbed a few pixels either side.
- [x] With the chart focused, single keys act: arrows step the window, `+`/`-` zoom, `Home` the whole span,
  `Backspace` back through zooms, `R` resets the axes, `V` switches metric and `L` the legend; the menu shows the
  keys it has an item for.
  - **The keys are the chart's** (bindings on `PlotView`'s root), so typing elsewhere never triggers them; a click
    focuses the chart (`TheKeysAreTheChartsAndNotTheWindows`, `AClickOnTheChartGivesItTheKeys`).
  - A key acts only bare (`+` with Shift too) and only when its command can run; otherwise it goes to the window.
  - The menu shows each key as its item's gesture (`TheMenuAdvertisesEveryKeyOfThePlot`).
  - **Standing rule:** a new plot control goes on the menu or an overlay, never around the chart
    (`ThePlotViewIsTheChartWithItsControlsOverItAndNothingAround`).
  - **Scope:** where controls are, not what they do; US4.0, US3.1 and US1.1 say that.

## US5.0: Recall/store frame sync parameters in configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** keep a stream's frame sync pattern and frame length in a configuration file
**So that** I don't re-enter them every time.

**Acceptance Criteria:**

- [x] The user saves and loads the frame sync pattern and frame length to and from a file.
- [x] The file is TOML, stored where the user chooses.

## US5.1: Recall/store SNR parameters in configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** keep the SNR parameters in a configuration file
**So that** I don't re-enter them every time.

**Acceptance Criteria:**

- [x] The user saves and loads the SNR parameters to and from a file.
- [x] The file is TOML, stored where the user chooses.

## US5.2: Edit SNR parameters in a dialog — Complete

**As a** telemetry engineer or data analyst
**I want to** edit the SNR parameters in a dialog
**So that** I can match different stream formats.

**Acceptance Criteria:**

- [x] The dialog holds the number of receivers, channels per receiver, scale, slope (the Slope box, holding the
  voltage ranges) and polarity.
- [x] **Save** writes the parameters to the file, and **Cancel** cancels.

## US5.3: Non-Linear Receiver SNR Step Calibration — Complete

**As a** telemetry engineer or data analyst
**I want to** calibrate Receiver SNR from a calibration CH10 file and a TOML list of its steps
**So that** receiver non-linearities are removed instead of relying on a linear slope and offset.

**Acceptance Criteria:**

- [x] **Apply Calibration** in an SNR stream's setup dialog opens Extract Calibration.
- [x] The user loads a TOML file of the expected steps (dB), preloaded with the file this stream last used, else the
  shipped default, and the status says so.
- [x] The user loads the calibration CH10 file and picks its PCM and time channels, starting on the stream's own.
- [x] Optional Clip Start and Clip End trim seconds from either end before step detection, and a clip past the
  recording is reported.
- [x] The steps are extracted automatically, for each receiver channel separately (48 by default: 16 receivers of 3).
  - Selection is polarity-agnostic: the first maximal monotonic run of plateaus, keeping its last `expected` ones,
    which drops a turn-on transient and an operator's down-ramp. The sample period adapts to the frame rate (100 ms
    floor).
- [x] A channel that finds the expected steps gets a non-linear profile for the session, and one that fails falls
  back to the linear slope and offset.
  - A receiver saturated mid-sweep keeps its calibration over the steps in scale, clamped at the top measured step.
- [x] A summary names the calibrated receivers ("Calibrated: receivers 1, 3, 5, 6."), and each receiver that fell
  back with its channels and reason.
- [x] The summary flags a doubtful success: more levels swept than the file lists, or one channel swept and another
  flat (a word map that does not match).
- [x] Processing interpolates linearly between steps, and a raw value outside the range clamps to the end step's dB,
  never extrapolated.

## US6.0: Export the plot as an image file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the plot as an image
**So that** I can put it in reports and presentations without re-processing.

**Acceptance Criteria:**

- [x] The image is exactly what the chart shows: its series, the left axis's metric, the time window, the axis
  limits and the legends where they sit (or none when hidden).
  - **Scope:** the view, not the data (US6.1). The crosshair, a zoom band, the chips and "Loading..." are left out.
- [x] The format is SVG, PNG or PDF, and the user names the file and its folder.
- [x] One export dialog runs any combination of image, data and log in one action.
- [x] The dialog proposes the folder Export last wrote to, in this session and the next
  (`ExportImportTests.ExportProposesTheFolderItLastWroteToInThisSessionAndTheNext`).
  - Until it has written one: the last recording's folder, else the last import's, else the folder the dialogs
    shared before v3.7.2, else the application's own.

## US6.1: Export the plotted data to a CSV file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the plotted lock, missed-frames and SNR data to CSV
**So that** I can analyze it in Excel or MATLAB.

**Acceptance Criteria:**

- [x] One CSV holds every Frame Sync Lock, Accumulated Missed Frames and Receiver SNR series, shown or hidden.
  - **Scope:** the data, not the view: hiding, the metric shown or a zoom never change it; only the batch's per-file
    export narrows it, to one source.
- [x] It has a time column and one column per series, each header naming its stream and receiver/channel (quoted when
  the name holds a comma or a quote).
- [x] A row is one clock time: each column's times are rounded to its own sample rate, so a recording's channels
  share rows with every column filled.
  - The rate is the median gap between samples as 1, 2, 5, 10, 20, 50 ... ms, up to 100 s; a column with no
    steady rate, or whose rate its own grid would change, keeps its times to the millisecond.
- [x] The user names the file and its folder in the export dialog.

## US6.2: Export the log window contents to a text file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the log to a text file
**So that** I keep a record of messages, warnings and calibration results.

**Acceptance Criteria:**

- [x] The log is exported as plain text to a file and folder the user names in the export dialog.

## US6.3: Import a previously exported CSV file — Complete

**As a** telemetry engineer or data analyst
**I want to** load a CSV this application exported (US6.1) into the plot
**So that** I can review old data without re-processing the .ch10 file.

**Acceptance Criteria:**

- [x] A CSV is imported by **Import/Export > Import from CSV...** (a CSV-only dialog, disabled while processing),
  drag and drop, or Recent Files; **Open...** stays Chapter 10 only.
- [x] An import goes straight to the plot, without Configure Streams or processing.
- [x] An import is added beside what is shown, as a recording of its own, placed by clock time, and replaces nothing.
  - Named for its file in Plot File and Remove Files; a second of the same name is "name (2)".
  - A batch's export adds each of its recordings, numbered apart from those shown ("batch, Source 3").
  - Into an empty plot it titles the plot; a refused file changes nothing.
- [x] The format read is the export's: a `Time (DOY:HH:MM:SS.mmm)` column, then one column per series.
- [x] Columns are told apart by header (`Lock (%)`, `Accumulated Missed Frames`, `_RCVR<N>`) and given their axis,
  metric and color.
- [x] Imported series behave as processed ones in the plot, legends and Customize View, can be exported again, and
  the file joins Recent Files.
- [x] A CSV of another format (the legacy `Day,Time,…`, a wrong header, no readable rows) is refused with a clear
  error in the log.
- [x] Malformed or short rows are skipped, and the user is told how many.
  - **Scope:** the core's parser (`CsvSeriesParser`, through `PlotCsv.Parse`) behind `PlotViewModel.LoadCsv` /
    `LoadCsvAsync`, the partner of the export (`PlotViewModel.ExportCsv` / `ExportCsvAsync`, `CsvSeriesWriter`,
    written off the UI thread with the columns taken before the first await). No column-mapping dialog; only this
    application's files (US10.0 adds one other layout).

## US7.0: Error Checking — Complete

**As a** telemetry engineer or data analyst
**I want to** have the values I enter checked
**So that** I avoid errors and export accurate data.

**Acceptance Criteria:**

- [x] Every input field is validated, and an invalid value shows an error.
- [x] The frame sync pattern holds hexadecimal digits only and is no longer than the frame.

## US8.0: Application Installer — Complete

**As a** developer
**I want to** an installer
**So that** users get the software and updates with every folder and settings file they need.

**Acceptance Criteria:**

- [x] The application executable and the MSI are code-signed.
- [x] The MSI deploys silently (Group Policy, SCCM, Intune), and a silent elevated install is for all users.
- [x] It installs **for all users** into Program Files (admin), or **only for me** into a folder of the user's choice
  (default `%LocalAppData%\Programs\tmDataQualityAnalyzer`, no admin).
- [x] It shows progress while installing.
- [x] It refuses to install beside an Inno Setup install (v3.4.0 and earlier) and says to uninstall that first.
- [x] It never overwrites a settings file, written only when absent (`NeverOverwrite`) and left at uninstall
  (`Permanent`), so new shipped defaults reach fresh installs only.
- [x] A settings file from any earlier version stays usable: a missing key falls back to its default.
  - **No merge:** `deploy/tmDataQualityAnalyzer.wxs` is declarative, with no custom action, and no migration or
    schema version exists anywhere; `deploy/sandbox/` confirms a first run writes nothing under `settings\`.
  - **The tolerant readers are load-bearing:** `FrameSetup::readReceiverParams()` takes `[Receivers]` and the older
    `[Parameters]`, an absent `Randomized` leaves the choice alone, and `TemplateFile` keeps each key's default
    (`StreamFilesTests` holds it to `ReceiverParamsFile.Defaults()`).
  - **A merge becomes necessary** only when a missing key and a deliberate choice cannot be told apart. A custom
    action was scoped and not taken (changelog v2.14.2, "US8.0 now describes the installer that exists").

## US9.0: Switch between light and dark theme — Complete

**As a** telemetry engineer or data analyst
**I want to** switch between a light and a dark theme
**So that** I work comfortably in any lighting.

**Acceptance Criteria:**

- [x] **Settings > Light Theme / Dark Theme** (a radio mark on the one in use) switches every window, dialog and the
  plot at once, and is remembered; dark is the default.
- [x] The hamburger menu opens **File** (Open..., Recent Files, Process Multiple Files..., Save Template...),
  **Import/Export** (Import from CSV..., Export...), **Settings** and **Help** (User Manual, About), with no Exit.
- [x] The main menu has no icons, and the title bar's buttons are font glyphs in the theme's colors.
- [x] Menu rows are drawn as VS Code's: 28 px high, 12 px text padding, inset 4 px, and the active row the accent
  with white text, shortcut and chevron.
  - `AccentFillColorDefault` and `TextOnAccentFillColorPrimary` through the `MenuFlyoutItem*` brushes; the shortcut
    is secondary text otherwise.
- [x] The theme is VS Code's Dark Modern / Light Modern: chrome #181818 / #F8F8F8, content #1F1F1F / white,
  one-pixel dividers #2B2B2B / #E5E5E5, text #CCCCCC / #3B3B3B, accent #0078D4 / #005FB8, and Fluent's controls in
  VS Code's fills and borders.
  - The title bar, log and chart are flush, with no gaps, borders or rounded corners.
- [x] The theme is written in Fluent's semantic tokens, a Color and a Brush each, and every Fluent brush is an alias
  of one.
  - Segoe UI Variable; Fluent's type scale with VS Code's body size (caption 12, body 13,
    `ControlContentThemeFontSize`); Fluent's corners (4 px controls, 8 px overlays); each a resource.
- [x] Every dialog has ContentDialog's anatomy: 24 px padding over one footer band with equal buttons at the right.
  - `ContentDialogPadding`, `DialogFooter`, buttons at least 96 px (`ContentDialogButtonMinWidth`) and 8 px apart.
  - Enter is the accent default and Escape cancels (not in the progress dialog); "Apply to all" and "All" sit at the
    footer's left. Code-built dialogs use `DialogFooter.Compose`.
- [x] An on/off setting (Derandomize, Invert Data, Legacy Chapter 10) is a toggle switch, and a choice among several
  is a check box.
- [x] A status bar under the log and chart says the last thing that happened in one short sentence, marked by kind.
  - Under way, finished, canceled or failed ("Processing x.ch10...", "Imported x.csv.", "Batch complete: 2
    processed, 1 skipped.", "Could not read the template. See the log.").
  - A success, warning or error gets a check, warning sign or cross in Fluent's status color; details stay in the
    log; the version is the log's first line and in Help > About. A long sentence is cut with an ellipsis and
    whole in its tooltip.
- [x] Every status is painted in Fluent's status colors for the theme (`SystemFillColorSuccess`, `Caution`,
  `Critical`, `Neutral`): log lines, ready marks, setup problems, the calibration label, batch glyphs and Extract
  Calibration's status lines.
- [x] On the light theme only, a series color under 2.0:1 contrast (WCAG) is darkened by the least that reaches 2.0
  (`ChartPalette.SeriesColor`), in line, band and swatch; the color saved and shown in Customize View stays its own.

## US10.0: Import a CSV file written by a third-party application — Complete

**As a** telemetry engineer or data analyst
**I want to** open an AV Inc. Phased Array Antenna Systems CSV log (ISO 8601 time, the SCU's name, a polarization
and one value per receive channel)
**So that** I can plot and compare another system's data with mine, without converting it.

**Acceptance Criteria:**

- [x] The log opens through US6.3's entry points, and is told from an export by its first line, without asking.
  - `Time, Name, Polarity, …` against `Time (DOY:HH:MM:SS.mmm),…`; an export is read exactly as US6.3 reads it.
- [x] The header is `Time`, `Name`, `Polarity`, then one column per stream; a column is named by its header, or
  `Stream n` when unnamed, and the spaces after commas are accepted.
- [x] The time is ISO 8601 UTC to the millisecond, placed on the time axis as an export's time is.
- [x] A sample is three rows of one time, `HPol`, `VPol` and `Comb` (H, V and C), in any order.
- [x] Each stream's three polarizations are three series (30 streams give 90), named for stream and polarization,
  with the SCU's name when the file has several.
- [x] Customize View renames a stream in the box beside its color, its series keeping their letter
  (`Stream 1 H` becomes `Pod A H`) (`PhasedArrayImportTests`, `ChartPromptWindowTests`).
  - Trimmed, an empty name renames nothing, the SCU keeps its name, and typing the stream's own name takes the given
    one away (`PlotViewModel.GroupOwnName`).
- [x] The series behave as processed ones on the plot, SNR legend and Customize View, in dB on the SNR axis, and the
  file joins Recent Files.
- [x] Only the combined (C) series shows at first; colors follow US4.0 (one hue a stream, dotted, C strongest).
- [x] A log is added beside what is shown, placed by clock time, and one that does not overlap is said so in the log
  and added anyway.
- [x] A log is never exported as data: Export Data leaves its series out, and is disabled with a reason for a plot of
  logs alone; the image export works as for any plot.
- [x] A file of neither layout, or this header with no readable time or rows, is refused with an error naming both
  layouts, and the plot is unchanged.
- [x] A malformed or short row, or one of an unknown polarization, is skipped, and the user is told how many.
  - **Scope:** one more layout for US6.3's parser behind `PlotViewModel.LoadCsv` / `LoadCsvAsync`, not a general
    importer; a telemetry CSV is read as before.
  - **The source:** an antenna's receive channels (the file's streams), each measured in H, V and C; they are not
    turned into receivers.
  - **The sample** is `tests/data/av_snr_log.csv` (1.3 MB, CR LF): 7,437 rows in 2,479 samples, 19:15:35.513Z to
    19:56:53.474Z on 2026-11-13, one SCU, 30 streams, values -1.9 to 19.0, every cell filled.
