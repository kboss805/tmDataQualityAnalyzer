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
- **Project Version**: 4.0.2 — defined once in the `AppVersion` struct in `src/core/include/constants.h`; `eng/AppVersion.props` reads it for every assembly, and the package script and the manual build read it too, so no other file carries a duplicate version literal

## User Stories

The stories follow a first-time user's workflow: open a file and choose what to process (US1), define each stream's
parameters (US2), view the metrics (US3), customize the plot (US4), manage configuration files and calibration (US5),
export and re-import (US6), then input validation (US7), installation (US8) and theming (US9). US10 imports another
application's CSV, US11 reads DQM/DQE and writes a recording without its headers, and US12 measures a PRN stream's bit
error rate.

**Status:** US1.0 to US12.0 are **Complete**: every criterion is delivered (`[x]`) and held by a test or a recorded
manual check (`docs/records/parity.md` maps those of v3.0.0; later criteria have no row there). New work is a new
story after the last, its criteria open (`[ ]`) until built and tested. Story numbers are never reused or moved: the
code and the tests cite them.

**A criterion says what the user sees or can do, in one line.** How it is built is in Architecture, the logic notes
(`docs/framesync_logic.md`, `docs/snr_logic.md`) and the design notes (`docs/design/`); the tests are in Test Suites.
What the criteria of US1.0 to US10.0 carried before they were shortened (limits, edge cases, scope notes, each test
by name) is kept as written in `docs/records/user_stories_detailed.md`.

### US1.0: Open a Ch10 file and configure which streams to process — Complete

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
- [x] A frame-sync file holds the pattern, mask, words per frame, Invert Data and Derandomize.
- [x] Data Rate and Sample Rate are never in a file: they are set each session.
- [x] A file dialog starts where its kind of file was last used, in this session and the next, and until then in
  the shipped `settings` folder.
- [x] Process closes the dialog and the main window shows the processed data, and Cancel closes it.
- [x] Opening a recording adds it beside what the plot shows, as a recording of its own, and replaces nothing.
- [x] A recording is named for its file in Plot File and Remove Files; a second of the same name is "name (2)".
- [x] A failed or canceled run changes nothing on the plot.
- [x] A modal dialog shows progress while streams are processing.
- [x] Cancel during processing stops every stream being decommutated.

### US1.1: Batch-process multiple Ch10 files that share the same channel layout — Complete

**As a** telemetry engineer or data analyst
**I want to** configure once and process several Ch10 files with the same PCM channel IDs in one action
**So that** I don't re-configure every file for the same analysis.

**Acceptance Criteria:**

- [x] **File > Process Multiple Files...** applies a saved template to several files picked at once.
- [x] A template is made once: open a file, configure its streams, then **File > Save Template...**.
- [x] A template holds the Configure Streams settings and, optionally, series names and colors. It names no recording
  to process; the settings' own file paths (receiver parameters, step file, calibration recording) are kept in it.
- [x] A file whose channel-ID set differs from the template's is skipped, naming the missing and extra channels.
- [x] A template with settings the setup dialogs would refuse, or a channel processed twice, is not used; the log says
  which. The confirmation names any receiver-parameter file it would open from another computer.
- [x] Batch files use the linear slope and offset; step calibration (US5.3) is single-file only.
- [x] Every processed file stays in memory, and the plot starts on the first.
- [x] **Plot File** shows one file or all of them overlaid, and **Remove Files...** drops the checked ones.
- [x] An optional export writes each file's CSV and an image of each view of the left axis to a folder, named from
  its source file.
- [x] The output folder must be a full path: Process is unavailable for a relative one.
- [x] Progress is shown while the batch runs, and a summary reports how many files were processed and skipped.
- [x] Each main-window file dialog keeps its own start folder, in this session and the next.

### US2.0: Define the frame sync lock and missed-frame parameters — Complete

**As a** telemetry engineer or data analyst
**I want to** define the parameters that decommutate a stream for frame sync lock and missed frames
**So that** each stream can be set in Configure Streams (US1.0) and kept in files (US5.0).

**Acceptance Criteria:**

- [x] Each stream takes a frame sync pattern and a frame length.
- [x] The sync pattern and the sync mask are each up to 64 bits.
- [x] The frame length is up to 65,536 bits.
- [x] The PCM code format is NRZ-L or RNRZ-L.
- [x] Frame sync lock is calculated for every PCM stream in the file, with no cap on their number.

### US2.1: Define the receiver AGC parameters — Complete

**As a** telemetry engineer or data analyst
**I want to** define the parameters that decommutate a stream carrying receiver AGC samples
**So that** each stream can be set in Configure Streams (US1.0) and kept in files (US5.1).

**Acceptance Criteria:**

- [x] The frame sync pattern, mask, frame length and PCM code format take the values and limits of US2.0.
- [x] The user sets the number of receivers and of channels per receiver.
- [x] The user sets the AGC scale in dB/V.
- [x] The user sets the voltage range: 0-5 V, 0-10 V, ±5 V or ±10 V.
- [x] The user sets the AGC polarity: positive or negative.

### US2.2: Apply one stream's configuration to all matching streams — Complete

**As a** telemetry engineer or data analyst
**I want to** apply one stream's settings to every other selected stream of the same mode
**So that** I don't re-enter identical parameters.

**Acceptance Criteria:**

- [x] Each setup dialog has an "Apply to all `<mode>` streams" toggle beside OK and Cancel.
- [x] With it on, OK copies the settings to every selected stream of the same mode, and leaves other modes alone.
- [x] Each stream it reaches is marked ready.

### US3.0: View frame sync lock statistics — Complete

**As a** telemetry engineer or data analyst
**I want to** see the percentage of time each PCM stream of a .ch10 file is in sync
**So that** I can follow lock over time for one or more streams.

**Acceptance Criteria:**

- [x] Lock % (left axis) is plotted against time.
- [x] The user chooses which streams to show and the time window.
- [x] Lock % is computed over windows of 10 ms, 100 ms or 1 s.
- [x] A progress bar updates while processing.

### US3.1: View accumulated missed frames over time — Complete

**As a** telemetry data analyst
**I want to** plot the accumulated missed frames of each PCM stream
**So that** I can see how frame sync errors accumulate.

**Acceptance Criteria:**

- [x] Accumulated missed frames (left axis) are plotted against time.
- [x] **View Mode** switches the left axis between lock % and accumulated missed frames.
- [x] The user chooses which streams to show.
- [x] Each stream's missed frames are counted against its own frame parameters.
- [x] A missed frame is a frame boundary passed in lock with no sync match, never a bit error.
- [x] The count runs over the whole recording, and is labeled "Accumulated Missed Frames" everywhere.

### US3.2: View SNR from receiver AGC samples — Complete

**As a** telemetry engineer or data analyst
**I want to** see SNR in dB derived from receiver AGC samples (raw 0 to 65,535) in PCM streams of a .ch10 file
**So that** I can follow one or more receiver channels over time.

**Acceptance Criteria:**

- [x] SNR (right axis) is plotted against time.
- [x] The user chooses which receiver channels to show and the time window.
- [x] SNR is averaged over 1 s, 100 ms or 10 ms (the setup dialog's Average Period).
- [x] Raw counts become volts by the voltage range and polarity, then dB by the scale (dB/V).
- [x] A progress bar updates while processing.

### US4.0: Configure plot window navigation and information — Complete

**As a** telemetry engineer or data analyst
**I want to** control how lock and SNR data are shown in the plot
**So that** I can analyze them quickly.

**Acceptance Criteria:**

*Window and axes*

- [x] The plot fills the main window's center, beside a log sidebar that can be hidden.
- [x] Before anything is plotted the chart shows its empty grid, with no time labels.
- [x] The main window opens at 1920 x 1080, centered, no larger than the screen's working area.
- [x] **Set Plot Title...** sets the plot's title.
- [x] The left axis is titled average frame sync lock percent, the right axis SNR in dB, and the time axis elapsed
  file time (DDD:HH:MM:SS).
- [x] The Y axes fit the data, and the X axis fits the whole time span.
- [x] **X Axis > Set Time Window...** (DDD:HH:MM:SS) zooms to a range, clamped to the file with a warning in the
  log, and **Reset Span** restores the whole span.
- [x] **Y Axes > Set Left/Right Min/Max...** overrides an axis's end, and **Reset** clears them all. Each view of the left axis keeps its own limits.
- [x] No entry inverts or collapses an axis, and a limit left alone still fits the data.
- [x] The mouse wheel zooms the X axis, and click-and-hold pans it.
- [x] A large plot stays responsive while a wheel, drag or held key moves it.
- [x] A one-sample dropout shows at every zoom, moving or still.

*Legends*

- [x] The user can show or hide each Frame Sync Lock and Receiver SNR series.
- [x] Two movable legends float inside the chart, one for each side's axis, each listing its visible series with a
  swatch under a title that says what they are (**Frame Sync Series**, **SNR Series**, **Frame Sync / SNR Series**,
  **DQM/DQE Series**, **Bit Error Rate Series** or **Bit Error Series**); a legend with nothing to list is not drawn.
- [x] Either legend can be dragged anywhere inside the plot area.
- [x] Each session the legends start level at the top corners (Frame Sync left, SNR right).
- [x] **Show Legend** (or `L`) shows or hides both legends, the choice persists, and hidden legends are left out of
  exported images.
- [x] The legends' backgrounds are translucent.
- [x] A long legend scrolls its rows under a fixed title.
- [x] An SNR legend row shows a short label, with the full name in its tooltip and the CSV header.

*Names and colors*

- [x] Customize View names a Receiver SNR receiver, or a phased array antenna's stream (US10.0), in the box beside
  its color.
- [x] Its channels then read `Pod A L` (or `Pod A H`) in the legend, readout and Readout menu.
- [x] Each series keeps its own name as its CSV column, shown when the pointer rests on a named row.
- [x] Customize View renames or recolors a Frame Sync Lock stream, its lock and missed-frames series together.
- [x] Customize View recolors a Receiver SNR receiver: its swatch sets the combined channel (C), and its other
  channels take lighter shades.
- [x] Frame Sync Lock curves (and their missed frames) are solid, one of 15 hues per stream in stream order, the
  16th taking the first again.
- [x] Receiver SNR curves (a receiver, or an antenna's stream) are dotted in the same 15 hues taken from the last
  back, so a lock curve and an SNR curve are told apart by hue and line.
- [x] Within an SNR stream the combined channel (C) is the full hue and a little thicker, and the others are
  lighter tints.
- [x] Each SNR channel beyond a receiver's first three is one shade lighter again; lock streams are never shaded.
- [x] A new plot shows only each SNR stream's combined channel (all channels for a receiver with fewer than three);
  Frame Sync Lock curves all show.
- [x] **Customize View > Auto Color** gives every stream or receiver drawn the hue farthest from those in use,
  without asking.
- [x] **Customize View > Reset Colors...** asks, then gives every series its first color; Cancel changes nothing.

### US4.1: Distraction-free plot window — controls on the plot, not around it — Complete

**As a** telemetry engineer or data analyst
**I want to** see only the plot, with every control on a right-click menu or a small overlay on it
**So that** the screen shows data and stays uncluttered.

- Says where the controls are, not what they do: US4.0, US3.1 and US1.1 say that.
- Standing rule: a new plot control goes on the menu or an overlay, never around the chart.

**Acceptance Criteria:**

- [x] The chart fills the plot area, with no control rows around it.
- [x] Every plot control is on the chart's right-click menu or overlaid on the chart.
- [x] The menu holds, in order: **Set Plot Title...**, **Plot File**, **Remove Files...**, **Clear Plot...**, **View
  Mode**, **Customize View** (**Manual Override...**, **Auto Color**, **Reset Colors...**), **Show Legend**,
  **Readout**, **X Axis**, **Y Axes** and **Reset View**, each disabled until data is loaded.
- [x] **Remove Files...** drops the checked recordings, batch files and imports.
- [x] **Clear Plot...** asks, then drops them all, with the title and view.
- [x] Export is in the main menu beside Import from CSV, not on the chart's menu.
- [x] The on-chart controls are one chip bar at the top left (View Mode, Reset View); a chip hides when meaningless,
  and the empty bar takes no space.
- [x] Each chip has a label and a tooltip naming its action.
- [x] Ctrl+drag or middle-drag zooms to a time range, a double-click restores the whole span, and a crosshair reads
  every series at the cursor's time.
- [x] **Readout** pins the crosshair to a chosen series.
- [x] Adding data keeps a zoom; only a plot showing its whole span grows to the new one.
- [x] The log sidebar, open by default, sits flush beside the chart behind a divider that can be dragged, and its
  text wraps.
- [x] With the chart focused, single keys act: arrows step the window, `+`/`-` zoom, `Home` the whole span,
  `Backspace` back through zooms, `R` resets the axes, `V` switches metric and `L` the legend.
- [x] The menu shows the key beside each item that has one.
- [x] The keys are the chart's: a click focuses it, and typing elsewhere never triggers them.

### US5.0: Recall/store frame sync parameters in configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** keep a stream's frame sync pattern and frame length in a configuration file
**So that** I don't re-enter them every time.

**Acceptance Criteria:**

- [x] The user saves and loads the frame sync pattern and frame length to and from a file.
- [x] The file is TOML, stored where the user chooses.

### US5.1: Recall/store SNR parameters in configuration files — Complete

**As a** telemetry engineer or data analyst
**I want to** keep the SNR parameters in a configuration file
**So that** I don't re-enter them every time.

**Acceptance Criteria:**

- [x] The user saves and loads the SNR parameters to and from a file.
- [x] The file is TOML, stored where the user chooses.

### US5.2: Edit SNR parameters in a dialog — Complete

**As a** telemetry engineer or data analyst
**I want to** edit the SNR parameters in a dialog
**So that** I can match different stream formats.

**Acceptance Criteria:**

- [x] The dialog holds the number of receivers, channels per receiver, scale, slope (the Slope box, holding the
  voltage ranges) and polarity.
- [x] **Save** writes the parameters to the file, and **Cancel** cancels.

### US5.3: Non-Linear Receiver SNR Step Calibration — Complete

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
- [x] The steps are extracted automatically, for each receiver channel separately.
- [x] A turn-on transient before the sweep, or a ramp back down after it, is left out.
- [x] A channel that finds the expected steps gets a non-linear profile for the session, and one that fails falls
  back to the linear slope and offset.
- [x] A receiver saturated mid-sweep keeps its calibration over the steps in scale.
- [x] A summary names the calibrated receivers ("Calibrated: receivers 1, 3, 5, 6."), and each receiver that fell
  back with its channels and reason.
- [x] The summary flags a doubtful success: more levels swept than the file lists, or one channel swept and another
  flat.
- [x] Processing interpolates linearly between steps, and a raw value outside the range clamps to the end step's dB,
  never extrapolated.

### US6.0: Export the plot as an image file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the plot as an image
**So that** I can put it in reports and presentations without re-processing.

**Acceptance Criteria:**

- [x] The image is exactly what the chart shows: its series, the left axis's metric, the time window, the axis
  limits and the legends where they sit (or none when hidden).
- [x] The crosshair, a zoom band, the chips and "Loading..." are left out.
- [x] The format is SVG, PNG or PDF, and the user names the file and its folder.
- [x] One export dialog runs any combination of image, data and log in one action.
- [x] The dialog proposes the folder Export last wrote to, in this session and the next.
- [x] A file already there is replaced only once the dialog has said so and Replace is pressed.

### US6.1: Export the plotted data to a CSV file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the plotted lock, missed-frames and SNR data to CSV
**So that** I can analyze it in Excel or MATLAB.

**Acceptance Criteria:**

- [x] One CSV holds every Frame Sync Lock, Accumulated Missed Frames and Receiver SNR series, shown or hidden.
- [x] Hiding a series, the metric shown or a zoom never changes it.
- [x] It has a time column and one column per series, each header naming its stream and receiver/channel.
- [x] A row is one clock time: each column's times are rounded to its own sample rate, so a recording's channels
  share rows with every column filled.
- [x] The user names the file and its folder in the export dialog.

### US6.2: Export the log window contents to a text file — Complete

**As a** telemetry engineer or data analyst
**I want to** export the log to a text file
**So that** I keep a record of messages, warnings and calibration results.

**Acceptance Criteria:**

- [x] The log is exported as plain text to a file and folder the user names in the export dialog.

### US6.3: Import a previously exported CSV file — Complete

**As a** telemetry engineer or data analyst
**I want to** load a CSV this application exported (US6.1) into the plot
**So that** I can review old data without re-processing the .ch10 file.

- Reads only this application's exports, with no column-mapping dialog; US10.0 adds one other layout.

**Acceptance Criteria:**

- [x] A CSV is imported by **Import/Export > Import from CSV...** (a CSV-only dialog, disabled while processing),
  drag and drop, or Recent Files; **Open...** stays Chapter 10 only.
- [x] An import goes straight to the plot, without Configure Streams or processing.
- [x] An import is added beside what is shown, as a recording of its own, placed by clock time, and replaces nothing.
- [x] It is named for its file in Plot File and Remove Files; a second of the same name is "name (2)".
- [x] A batch's export adds each of its recordings as one of its own.
- [x] The format read is the export's: a `Time (DOY:HH:MM:SS.mmm)` column, then one column per series.
- [x] A file with that header and rows, none of which can be read, is refused as such ("has the right header, but
  none of its rows could be read"), not as a file of the wrong kind.
- [x] Columns are told apart by header and given their axis, metric and color.
- [x] Imported series behave as processed ones in the plot, legends and Customize View, can be exported again, and
  the file joins Recent Files.
- [x] A CSV of another format is refused with a clear error in the log, and the plot is unchanged.
- [x] Malformed or short rows are skipped, and the user is told how many.

### US7.0: Error Checking — Complete

**As a** telemetry engineer or data analyst
**I want to** have the values I enter checked
**So that** I avoid errors and export accurate data.

**Acceptance Criteria:**

- [x] Every input field is validated, and an invalid value shows an error.
- [x] The frame sync pattern holds hexadecimal digits only and is no longer than the frame.

### US8.0: Application Installer — Complete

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
- [x] It never overwrites a settings file and leaves them at uninstall, so new shipped defaults reach fresh
  installs only.
- [x] A settings file from any earlier version stays usable: a missing key falls back to its default.

### US9.0: Switch between light and dark theme — Complete

**As a** telemetry engineer or data analyst
**I want to** switch between a light and a dark theme
**So that** I work comfortably in any lighting.

**Acceptance Criteria:**

- [x] **Settings > Light Theme / Dark Theme** (a radio mark on the one in use) switches every window, dialog and the
  plot at once, and is remembered; dark is the default.
- [x] The hamburger menu opens **File** (Open..., Recent Files, Process Multiple Files..., Save Template...,
  Strip DQM/DQE Header...), **Import/Export** (Import from CSV..., Export...), **Settings** and **Help** (User Manual,
  About), with no Exit.
- [x] The main menu has no icons, and the title bar's buttons take the theme's colors.
- [x] The look is VS Code's Dark Modern / Light Modern: its colors, its menus, and the active menu row in the accent.
- [x] The title bar, log and chart are flush, with no gaps, borders or rounded corners.
- [x] Every dialog has its buttons in one footer band, equal and at the right; Enter accepts and Escape cancels.
- [x] An on/off setting (Derandomize, Invert Data, Legacy Chapter 10) is a toggle switch, and a choice among several
  is a check box.
- [x] A status bar under the log and chart says the last thing that happened in one short sentence, marked by kind:
  under way, finished, canceled or failed.
- [x] Details stay in the log; the version is the log's first line and in Help > About.
- [x] Every status takes the theme's status colors: log lines, ready marks, setup problems, the calibration label,
  batch glyphs and Extract Calibration's status lines.
- [x] On the light theme a series color too pale to read is darkened on the plot; the color saved and shown in
  Customize View stays its own.

### US10.0: Import a CSV file written by a third-party application — Complete

**As a** telemetry engineer or data analyst
**I want to** open an AV Inc. Phased Array Antenna Systems CSV log (ISO 8601 time, the SCU's name, a polarization
and one value per receive channel)
**So that** I can plot and compare another system's data with mine, without converting it.

- One more layout for US6.3's import, not a general importer.
- The file's streams are an antenna's receive channels, each measured in H, V and C; they are not receivers.

**Acceptance Criteria:**

- [x] The log opens through US6.3's entry points, and is told from an export by its first line, without asking.
- [x] The header is `Time`, `Name`, `Polarity`, then one column per stream; a column is named by its header, or
  `Stream n` when unnamed, and the spaces after commas are accepted.
- [x] The time is ISO 8601 UTC to the millisecond, placed on the time axis as an export's time is.
- [x] A sample is three rows of one time, `HPol`, `VPol` and `Comb` (H, V and C), in any order.
- [x] Each stream's three polarizations are three series (30 streams give 90), named for stream and polarization,
  with the SCU's name when the file has several.
- [x] Customize View renames a stream in the box beside its color, its series keeping their letter
  (`Stream 1 H` becomes `Pod A H`).
- [x] The series behave as processed ones on the plot, SNR legend and Customize View, in dB on the SNR axis, and the
  file joins Recent Files.
- [x] Only the combined (C) series shows at first; colors follow US4.0 (one hue a stream, dotted, C strongest).
- [x] A log is added beside what is shown, placed by clock time, and one that does not overlap is said so in the log
  and added anyway.
- [x] A log is never exported as data: Export Data leaves its series out, and is disabled with a reason for a plot of
  logs alone; the image export works as for any plot.
- [x] A file of neither layout, or this header with no row, is refused with an error naming both layouts; one with
  this header and rows of which none can be read says so; the plot is unchanged either way.
- [x] A malformed or short row, or one of an unknown polarization, is skipped, and the user is told how many.

### US11.0: View BEP from DQM/DQE-encapsulated PCM streams — Complete

**As a** telemetry engineer or data analyst
**I want to** plot the bit error probability (BEP) a receiver reports in its DQE headers
**So that** I can judge link quality without knowing the frame's sync pattern or length.

- A Mode of its own, DQM/DQE, beside Frame Sync Lock Rate, Bit Error Rate and Receiver SNR.
- Its own dialog: Sync Word, Payload Size, Data Rate, Average Period, Invert, Apply to all.
- Finds each DQE frame in the telemetry data by searching for its sync word.
- Two views: BEP over time, and accumulated estimated bit errors.

**Acceptance Criteria:**

- [x] Configure Streams' Mode offers DQM/DQE.
- [x] The DQM/DQE dialog starts from sync word `FAC4` and payload 4096 bits.
- [x] Payload Size accepts 1024 to 16,384 bits in steps of 32; anything else is a problem listed in the dialog.
- [x] Each block's DQM becomes BEP = LR / (1 + LR), LR = 10^(−12 × DQM / 65536).
- [x] A window's BEP is the mean of its blocks' BEP, never of their DQM.
- [x] A missed header, or a window with no bits, counts as BEP 0.5.
- [x] A wrong payload size fails the stream with a log line asking whether the payload size is right.
- [x] The stream's log line gives headers found against blocks expected.
- [x] BEP is drawn on the left axis, 0.5 at the bottom and 1e-12 at the top.
- [x] With BEP plotted, Frame Sync Lock moves to its own scale on the right; without it, lock stays on the left.
- [x] View Mode switches BEP to accumulated estimated bit errors, a running total of BEP × payload bits.
- [x] BEP series export to CSV and import back.
- [x] A template saves and restores a DQM/DQE stream's mode and settings.

### US11.1: Write a recording without its DQE headers — Complete

**As a** lab engineer
**I want to** strip the 48-bit DQE headers from a recording into a new Chapter 10 file
**So that** customers get the raw stream, and Frame Sync and SNR can run on it.

- File > Strip DQM/DQE Header... writes a file and analyzes nothing.

**Acceptance Criteria:**

- [x] The command lists the recording's PCM channels with a checkbox each, every one unchecked.
- [x] Each row takes a Sync Word and Payload Size (default `FAC4` and 4096).
- [x] The output defaults to the recording's name with `_stripped` added, beside it.
- [x] Stripped channels are written as plain telemetry data, the TMATS bit rate scaled by N / (N + 48) if it
  counted the headers, and kept if it did not.
- [x] Every other channel, and every time tag, is kept as recorded.
- [x] Frame Sync on a stripped channel reads what it reads on the same link recorded without DQE.
- [x] A canceled run deletes its partial file.
- [x] Bytes between packets that are no packet are left out, as an analysis steps over them, and the log warns how many.
- [x] The log gives, per channel, headers cut, how many by spacing alone, and bits copied while unlocked.

### US12.0: Measure the bit error rate of a PRN stream — Complete

**As a** telemetry engineer or data analyst
**I want to** check a stream that carries a PRN11 or PRN15 test pattern bit by bit
**So that** I know the link's actual bit error rate, and can compare it with what the receiver estimated.

**Acceptance Criteria:**

- [x] Configure Streams' Mode offers Frame Sync Lock Rate, Bit Error Rate, DQM/DQE and Receiver SNR.
- [x] The Bit Error Rate dialog takes a pattern (PRN11 or PRN15), and needs no sync pattern or frame length.
- [x] A window's rate is its wrong bits over all its bits; a bit that cannot be checked counts as half wrong.
- [x] Bits before the pattern first lines up count for nothing.
- [x] A stream that never lines up fails, with a log line asking if it is inverted, randomized or another pattern.
- [x] The rate shares the left axis with BEP, 0.5 at the bottom and 1e-12 at the top.
- [x] A window with no errors is drawn at the lowest rate it could show, and the readout says so.
- [x] View Mode switches to accumulated bit errors, on one scale with the receiver's estimate.
- [x] Both series export to CSV and import back.
- [x] A template saves and restores the mode and its settings.

## Tech Stack

- **The application**: C# on .NET 10, Avalonia 12 (MIT) with CommunityToolkit.Mvvm - `src/TmDq.App`.
- **The native core**: C++20, built by MSBuild into `tmdq_core.dll` (`src/core`), with a C ABI (`tmdq_abi.h`)
  that `src/TmDq.Core` binds.
- **Platform**: Windows x64.
- **External libraries**: irig106lib (a vendored C library, compiled into the core) and doctest (the native tests'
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

**Origin**: [irig106lib](https://github.com/bbaggerman/irig106lib), commit `1e9c5d731566c20868e94d6617faa3e1f4d594a4`
(2024-10-18, version 1.3.0, upstream's latest on 2026-12-29). All 29 files were compared with it: the sources and four
headers differ in white space only, the other twelve headers in an include line marked as added or uncommented. The
SBOM names the same commit (`eng\gen_sbom.ps1`). Upstream publishes no advisories, so before a release look at its
open issues and pull requests: that is where a flaw in this code is reported.

**Reason**: These files are maintained separately, by that project. Modifications would:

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
   (opaque handles, plain structs, a version and revision, every error as a code and a message), whose sources in
   `src/core/abi/` are one file an area (`abi_file`, `abi_formats`, `abi_run`, `abi_calibration`, `abi_series`,
   `abi_chart`, `abi_strip`, with `tmdq_core.cpp` beside them); `src/TmDq.Core` is its C# binding, and nothing above
   it touches a pointer.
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

**The axes and the left axis's views** (`LockAxisView`; version 4.0). Two series are **error rates**
(`PlotSeries.IsErrorRate`): a DQM/DQE stream's BEP and a Bit Error Rate stream's measured rate. Each is held at its place on the error-rate axis, 0 to 100 (0 is 0.5, 100 is 1e-12, each 25 a power of
ten of its likelihood ratio, the DQM over 655.36; the core's `dqe::axisFromBep`, the binding's `BepAxis`). While one is
drawn it has the left axis, ticked every 25 and labeled `1e-6` (`PlotViewModel.LeftTicks`, `LeftTickLabel`), and Frame
Sync Lock moves to the right; with none drawn lock is on the left, as it always was. Receiver SNR is always on the
right. There is nothing to choose: it follows what is plotted and what Customize View leaves shown (`AxisOf`,
`LeftAxisShowsErrorRate`, `LockAxisOnRight`; the user's decision of 2026-12-22). With lock and SNR both on the right each
has a scale and a title of its own, lock's beside the plot and SNR's outside it (`PlotChart.SnrAxisX`); the grid is the
left axis's, and lock is ticked at the same steps, so its labels sit on it. Lock's limits go with it: Y Axes then offers
Set Lock Min and Max beside the left's, which are the error rates' own. **Each quantity keeps its own left limits**
(lock %, the error rates, missed frames, bit errors), so switching the view never reads one as another. **A window with no bit errors** is drawn at the
least rate its stream could show, one error in the most bits any window counted
(`ProcessedStreamData::mostBitsCounted`); the readout tells it from a window with one error by the running total, which
did not move, and says `BER < 2.00e-7 (no bit errors)`.
The first view is lock % and the error rates; missed frames have a view of their own, and so do bit errors, estimated
(from BEP) and counted together, each on its own scale. V and the chip step through the views that have series
(`AvailableViews`, `NextView`): two for one kind of stream, three with Frame Sync beside an error rate. In the plain
views the left gutter fits `-000.0`, or the longest label drawn where it is wider (a running total of bit errors runs to
millions): `PlotChart.WidestPlainLabel` measures each such shape once, and reads the labels through
once until a range, the series or the font changes (the layout is asked for several times a mouse
move). The axis titles, the legends' titles (each lists
its side's axes), the menu's entries, the readout and a batch's image names (`ImageSuffix`) follow. A stream's color is
by its channel and its kind (`PlotColors.Assign`), so one channel's lock and its bit error rate are two colors.

**Processing templates** (US1.1, `docs/design/processing-template-design.md`): **File > Save Template...** captures one processed
recording's rows of Configure Streams, its time channel's place and byte order, and each series' name and color
(`TemplateFile`, the same JSON v2.x wrote); **File > Process Multiple Files...** checks each chosen file's PCM channel ids
against the template's (the core's `TemplateMatcher`, exact-set match), then runs every match in turn (`BatchRunner`),
optionally exporting a CSV and the plot images per file. It is the one action that clears the plot first, and the
confirmation says so (`BatchApplyViewModel.ClearsThePlot`); Cancel in the progress dialog stops the batch, the files after it
skipped and the ones processed kept (a file canceled before all its streams completed is not kept: `StreamsRun.Run` throws, for
Open too; one whose last stream had just completed is, and `RunOutcome.Canceled` stops the batch after it), and a file the core or the disk cannot finish is skipped like one that fails, with nothing of it left on the plot (its streams already drawn are removed, as a failed open's are) and its reason in the log.
The batch counts the streams that did not complete in the files it kept (`BatchResult.FailedStreams`): the log says how many
of each file's, the headline says how many in all, and neither the log's last line nor the status bar is green.
It counts the exports that could not be written too (`BatchResult.FailedExports`): its last line then says how many of
how many failed, or that no output was written, as a warning, and the status bar is not green. A template stores only a calibration's inputs, never its
profile, so a batch processes with the linear calibration.
A template file is not trusted: past 4 MiB it is not a template, a number that is not finite is the default, names are
one line, and `TemplateBatch.Problems` holds the rows it would process to `StreamRules.Problems`, one row a channel.
A receiver-parameter file on a share (`NetworkPaths.IsShare`) makes Windows sign in to that machine, so the
confirmation names it (`BatchApplyViewModel.NetworkNote`) and choosing Process is the user's consent.

### Core Components

#### The application (`src/TmDq.App`)

- **`MainWindow` / `MainWindowViewModel`** (`ViewModels`, `Views`): the shell - its own title bar (snap layouts on the
  maximize button), the hamburger menu (four submenus: File, Import/Export, Settings, Help; no Exit), Recent Files, drag and drop, the
  log sidebar (Ctrl+B), the themes, and the commands behind them: Open, Import from CSV, Export, Save Template, Process
  Multiple Files, Strip DQM/DQE Header (`MainWindowViewModel.Strip.cs`). Three jobs are types of their own: `ShellPreferences` (Recent Files, the theme, the sidebar, each file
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
- **Configure Streams** (`ConfigureStreamsViewModel` and its window) and the setup dialogs (`StreamSetupViewModel`, in
  Frame Sync Lock Rate or Receiver SNR mode, `BerSetupViewModel` for Bit Error Rate and `DqeSetupViewModel` for DQM/DQE,
  all three over `SetupDialogViewModel`), over the rules in `Models/Streams` (`StreamRules`, `StreamDefaults`, `StreamFiles`):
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
  **The Mode list** (`StreamRowViewModel.Modes`) is Frame Sync Lock Rate, Bit Error Rate, DQM/DQE, Receiver SNR (version 4.0's order;
  `ModeIndex` is a place in it, and the combo box's -1 changes nothing); every channel starts in Frame Sync Lock Rate.
  The mode was named Frame Sync Lock before 4.0; a template calls it `FrameSyncLock` still, and the series it plots keep
  the old words.
  **A Bit Error Rate or DQM/DQE row's gear opens its own dialog** (`BerSetupWindow` through
  `IStreamDialogs.EditBerStreamAsync`, `DqeSetupWindow` through `EditDqeStreamAsync`). All three setup view models share
  `SetupDialogViewModel`: Data Rate, Average Period, Invert Data, Apply to all, the problems, OK, and the checks of a
  text field (`CheckInteger`, `CheckNumber`). Bit Error Rate adds Pattern (PRN11 or PRN15) and Derandomize; DQM/DQE adds
  Sync Word and Payload Size. The form's and the hints' styles are the application's (`App.axaml`).
  `StreamRules.UsesFrameSync` is false for the
  two: such a row is ready once configured, its problems are its own (`IsDqeSyncWord`, `IsDqePayloadBits`, the data
  rate), `ForEditing` hands it over as it is, and `Accept` leaves `SettingsMode` (whose frame sync the row holds)
  as it was: neither dialog shows the frame sync, so a row switched back to Frame Sync Lock Rate keeps its own.
  Apply to all copies their own group (`WithPrn`, with Derandomize, or `WithDqe`) and `WithShared`: Invert Data, the data
  rate and the period.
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
  written or was there already: `Startup.RunSmokeAsync`, which `OpenToChartTests` runs): the installer's clean-machine test
  proves the whole path, native core included, with it.
- **DLLs come from the application's folder and System32 only** (`Platform/DllSearch`, the first call of
  `Program.Main`): never from the current directory, which a file association makes the recording's own folder, nor PATH.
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
  `ExtractCalibrationWindow`, `ProcessingWindow`, `ExportWindow`, `BatchApplyWindow`, `CustomizeViewWindow`,
  `DqeSetupWindow`, `StripHeaderWindow`), each
  loading itself through the generated `InitializeComponent()` (which fills its named controls; `AvaloniaXamlLoader.Load`
  alone leaves them null); every window without one is built in code on `DialogWindow` (`ChoiceWindow`,
  `ChecklistWindow` and the plot's prompts, which are `PromptWindow<T>`s, in `PromptWindows`, `OpenStrippedWindow`, and
  `ReportWindow`). The dialogs with an accepting command (Configure Streams, the setup dialogs, Extract Calibration,
  Export, the batch confirmation, Strip DQM/DQE Header's `StripHeaderViewModel`) have `DialogViewModel` as their base:
  `CloseRequested`, `Accepted`, Cancel and `Accept()`;
  `Platform/Modal` shows such a dialog the way every host does, the view model reaching no window.
- **The plot** (`ViewModels/Plot`): `PlotViewModel` (the series built by the core, the axes and overrides, the view mode, the
  readout's pin), with its jobs in types of their own: `PlotSources` (the recordings it holds:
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
  Rules of the plot that US4.0 and US9.0 state only as what the user sees:
  - **The draft** (US4.0, `PlotChart`): a gesture (the wheel, a drag, a held pan or zoom key) drafts only a plot whose
    last full paint took over `DefaultDraftThresholdMs` (30 ms): bands as outlines and lines one device pixel wide,
    until release or `DefaultRefineDelay` (150 ms) after the last wheel notch. The jump keys (`Home`, `Backspace`, `R`)
    are never drafted, nor is an export. A draft still spans each pixel column's minimum to maximum, so a one-sample
    dropout shows; the data, readout, CSV and image never change.
  - **The axes' limits** (US4.0): an override's maximum yields to its minimum, never closer than
    `PlotViewModel.MinAxisSpan` (1.0), so no entry inverts or collapses an axis.
  - **Auto Color** (US4.0, `PlotColors.AutoColorHues`): a unit is a lock stream with both its metrics, or an SNR
    receiver or antenna stream with its tints; two recordings' streams of one number are two units, and a unit with
    nothing drawn keeps its colors. The hues are the 15 less the gold (`AutoColorExcluded`), each next one the
    farthest in OKLab from those taken; every one is at least 2.0:1 against both themes' backgrounds.
  - **The light theme's darkening** (US9.0, `ChartPalette.SeriesColor`): a series color under 2.0:1 contrast (WCAG,
    `MinSeriesContrast`) against the light background is darkened by the least that reaches 2.0, in line, band and
    swatch alike; the color saved and shown in Customize View stays the one given.
- **Export and import** (`ExportViewModel`, `PlotImageExport`; `Models/Export`: `ImageFiles`, an image export's format
  from its file name, and `ExportKind`): the CSV through the core's writer (every series), the
  image through one Skia renderer for PNG, SVG and PDF (exactly what the chart shows; drawn in memory, the file made only
  once the image is whole), the log as text; Import CSV
  through the core's parser. A file that could not be written comes back as a `WriteResult` with the reason (the core's for a
  CSV, `textfile::lastFileError` behind it; the system's for an image or the log), which the log gives in brackets after the path. An import is read as what the file is, with no question (`PlotCsv.Parse`: this application's export first, then
  an AV phased array antenna's log, each reader refusing the other's at the first line; `CsvKind` in `Models/Export`, US10.0); a `PlotSeries` read from an antenna log is `IsPhasedArray`, which
  Customize View reads by its log's stream name with H, V and C and which `PlotCsv.Columns` never exports.
- **Templates** (`Models/Templates`): `TemplateFile` (the JSON), `TemplateBatch` (matching, a file's run), and
  beside the plot `PlotTemplates` (`ViewModels/Plot`: building a template from a recording's series, putting its looks
  back); the batch confirmation (`BatchApplyViewModel` and its window).
- **Preferences** (`Models/Settings`: `Preferences`, `PreferencesStore`): `preferences.json` in
  `%APPDATA%\tmDataQualityAnalyzer` (beside the exe for a portable copy), the defaults on a first run, and each default for
  a key the file lacks (written and read by `PreferencesJson`, a source-generated `JsonSerializerContext`: the release is
  Native AOT). A file past 1 MiB is not read, and a recent file on another machine (`NetworkPaths.IsRemote`) is kept
  without being looked for, so one that cannot be reached does not hold the start. v3.0.x imported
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
`StreamMode.DqmDqe` with `StreamResult.Bep` and `BitErrors`, revision 5; `MetricType.Bep` and `AccumulatedBitErrors`, a
DQM/DQE stream's series, with `BepAxis` to read a BEP series' axis place, revision 7; `StripRun`, Strip DQM/DQE Header
(a recording written again without its DQE headers, with progress, log, cancel and a report a channel), revision 8;
revision 9 took PCM Format 2 out; `StreamMode.BitErrorRate` with `StreamConfig.PrnPattern`, `StreamResult.BitErrorRate`
and `CountedBitErrors`, revision 10; `MetricType.BitErrorRate` and `CountedBitErrors`, that stream's series, revision 11;
whether a pattern file has `Inverted`, revision 12;
`Status.NoRows`, an imported file with the right header and no readable row, revision 13, which the binding needs). The public types are in
the folder's root and the file formats in `Formats/` (a type to a file); what touches the DLL is in `Interop/`: `Native`
(the C ABI's P/Invoke declarations) and `NativeStructs` (its structs and the struct ids), `Arena` the native memory for one
call's arguments (strings, refused with a `TmdqException` when UTF-8 cannot carry them as they are: a lone surrogate or a NUL; a copy of a list, or an array pinned for the library to read in place, `Pin`, which the CSV export's samples are; an array of pointers; a boxed struct; sizes in checked pointer-sized arithmetic), `Text` the strings that cross, `ObserverBridge` the callbacks a native run calls back into (an exception
never unwinds a native thread), and `Handles`: a `SafeHandle` for each kind of native handle (run, calibration run, stream
result, series set, series index, time base, strip), so one kind cannot be passed for another, a handle is released exactly once,
when it is disposed and the last hold on it has gone, and a call on a released one throws
`ObjectDisposedException` rather than passing a freed pointer. The marshaller holds a handle only for the length of the call, so a call whose
answer points into the native object (a label, a calibration's points) is made with its copy under a `Lease` (`HandleLease`,
`DangerousAddRef`/`DangerousRelease` in a `using`), which carries a Dispose from another thread out after the copy; the spans
`StreamResult` and `SeriesSet` hand out are views, no copy, valid only until the Dispose. A run's handle owns its `ObserverBridge`, freed with it, after the native free has waited for every thread that calls back: a release
asked for from one of the observer's own callbacks (`OnFinished` disposing its run), which the library refuses on that thread, is
queued to the thread pool and done once the callback has returned (`ObserverBridge.IsDelivering` knows the thread).
`Library` loads `tmdq_core.dll` (the app passes the one beside it, or, run from IL, `TMDQ_CORE_DLL`, which the
AOT release never reads: `NativeCore`) and refuses one whose ABI version or revision it does not know.

#### The native core (`src/core/include/`, `src/core/src/`)

1. **Chapter10Reader** (`chapter10reader`) - reads a recording's **metadata** up front: scans TMATS to catalog its
   time and PCM channels (`ChannelData` values in a map by id, names and data rates), with a failed load's reason in
   `lastError()`. Wraps the
   irig106 C library.
   Both readers start a recording through **`ch10setup`** (open - a file irig106 only warns about opens -, time sync,
   done by the core rather than by `enI106_SyncTime`, so that each time packet is vetted before irig106 decodes it -,
   first packet required to be TMATS, read within a 100 MB cap, decoded; and the read of one packet's data, which refuses
   a header whose data length is past the bytes that follow it or under its type's channel-specific word, since the
   decoders and the PCM copy trust that length) and walk
   a decoded TMATS tree through **`tmatswalk.h`** (the R records' data sources, and the one rule for the channel a data
   source names), so the two cannot differ about a file again. **No Time Format 1 packet reaches irig106's decoder
   unvetted:** the decoder looks a day-format message's day of year up in a 366-entry table (367 in a leap year) with
   no check, so `ch10setup::timeF1Decodable()` is asked first, and refuses a tens or units digit over 9, a day past
   the year's last, or a packet too short for its time (`packetData`: the buffer holds an earlier packet's bytes past it). The time sync skips such a packet and takes the next (none usable is `TimeSync`); the run skips it, keeps the
   last good reference, and logs how many it skipped. Anything new that decodes a time packet asks it too.
   **No TMATS text reaches irig106's decoder unvetted either:** the decoder copies each attribute's code name (what
   stands before the colon) into a heap block and into 2000-byte stack buffers without measuring it, and its G record
   decoder reads on when its scan matched nothing, so `readTmats` asks `ch10setup::tmatsDecodable()` first. It splits
   the text as the decoder does and refuses a code name over 256 characters, a `G` name that does not go on with a
   backslash and a character, text over 4 MiB and more than 16,384 attributes (the decoder's lookups grow with the
   square of its records: 1.1 s at that limit, 44 s at four times it, measured); a refused recording does not open
   (`Failure::TmatsText`).
   **No header is looked for by irig106 either:** its own search for the next header is a seek and a read for every
   byte, inside a call that Cancel does not reach, and a packet length shorter than the header made it read that
   header for ever. `ch10setup::HeaderWalk` reads the file itself (the C runtime's plain read and seek, as the library
   reads: a `std::ifstream` cost more than the reads it replaced), vets the header where one is due with irig106's own
   checksum functions (a bad checksum there ends the read, as it did) and searches in memory past anything that is not
   a header (a megabyte at a time, bad checksums skipped, as the library's search did). At open it then positions the
   library on the offset it found; in a run it gives the header and reads the packet's data itself, so the library
   reads nothing of the file and a run costs the reads it did (the throughput benchmark is the measure: a header read
   of 64 bytes, and no seek between a packet and the one after it). A search reads the caller's cancel flag and byte
   limit, and the walk counts what it passed. An open is held to `kMaxOpenSkipBytes` (64 MiB) of such bytes and `kMaxTimeSearchPackets` (1,000,000)
   packets before its first time packet, since it runs under the setup lock where nothing can cancel it; past either
   the recording does not open (`TimeSync`).
2. **Ch10PacketReader** (`ch10packetreader`) - the single-pass reader: `prepare()` opens the file, parses TMATS,
   resolves each stream's PCM attributes and routes channel ids to `PacketQueue`s; `run()`, on its own thread, reads
   the file once, tracks IRIG time, dispatches each PCM packet's payload to its queues, and ends each with a sentinel.
   It reads PCM Format 1 only: DQE frames arrive in throughput packets like any other stream's bits.
   `run()` takes each header, and each packet's data, from its `HeaderWalk` with the abort flag and no byte limit: bytes between packets that
   are not a packet are searched past, Cancel is read during the search, and the log ends with a warning that says how
   many bytes were skipped. Progress is the walk's position.
   `prepare()` refuses a stream whose bit period it cannot form (no P-x\D2 bit rate in the TMATS, or no P record at all,
   and no Data Rate from the operator), naming the channel; the word length is the application's own 16 bits, never
   irig106's (a source with no P record leaves the library's at 0).
   It owns the per-channel `ChannelInfo` table (by track number; the decoder's PCM attributes are owned, and given back with their buffers).
   irig106's `Set_Attributes_PcmF1` reads a P record's parity type (`P-x\F3`) whenever its parity transfer order
   (`P-x\F4`) is there, unchecked, and a null type ends the process in the CRT: `assembleAttributesFromTMATS` hides F4
   from that call when F3 is missing, and puts it back for the tree to free. The same call reads the common word length
   (`P-x\F1`) with `atol` into an unsigned count and builds a mask one bit per bit of it (an F1 of -4 is four billion
   turns, seconds of setup): an F1 that `ch10setup::pcmWordLengthDecodable()` refuses (outside 1 to 64 bits as `atol`
   reads it) is hidden the same way; `prepare()` supplies the word length afterwards in any case.
3. **PacketQueue** (`packetqueue.h`) - the bounded, thread-safe hand-off from the reader to one worker. The reader
   hands packets over sixteen at a time (`enqueueBatched()`, `kBatchSize`): a worker that keeps up sleeps on an empty
   queue, and waking it once a packet cost the reader about a second on the 4.85 GB PRN-AGC recording. The
   end-of-stream item goes with `enqueue()`, which carries the last part batch ahead of it.
4. **FrameProcessor** (`frameprocessor`) - the per-stream worker: drains its queue, runs the bit-serial frame-sync
   scanner (acquire and lock, off-phase rejection, bit-span lock %), and accumulates lock %, missed frames and (Receiver
   SNR) calibrated channel values, or (DQM/DQE) each window's BEP and the running total of estimated bit errors, into a
   `ProcessedStreamData`; derandomizes (a byte at a time) and inverts as told,
   stores a frame's words only when a parameter reads them, and applies the linear
   slope and offset or a non-linear `CalibrationProfile` per channel. It reads its word map through a `const FrameSetup*`
   and never changes it: the window's running sums of raw counts are the scan's own (`ScanState::channel_sums`).
   A packet is scanned in runs of bits that cannot close a window (`firstBitPastWindow` finds each run's end once per window);
   `scanBits` keeps the state machine's registers in locals for a run and writes them back at its end, and in lock takes a
   frame's bits between boundaries in one step (a match in them is off phase: ignored, and not a sync found), from a
   packet's 64th bit on in the frame the packet starts in.
   **Bit Error Rate** (version 4.0): no frame is searched for. Every bit, after the swap, Invert and
   Derandomize steps, goes to a `PrnBitCheck` (`prnbitcheck`): a copy of PRN11 or PRN15 lined up where 64 bits in a row
   obey the sequence's rule and compared bit for bit from there, lined up again where 64 clean bits say the stream
   slipped. A window's value is (errors + half the bits not compared) / (bits compared + not compared), beside a
   running total (`bitErrorRate`, `countedBitErrors`). Bits stop being compared after a block of 1,024 with three in
   eight or more wrong, and are compared again once a block reads better or the stream lines up; the bits before the
   first line-up count for nothing; a window with no bits reads 0.5 and adds half the bits it should have held; a
   stream that never lines up fails and says so. The job (`buildBerJob`) needs a pattern and asks for no sync pattern.
   **DQM/DQE** (version 4.0): the job builder makes the DQE block a frame
   (sync word, default `FAC4`, mask `FFFF`, payload + 48 bits, Derandomize off); in lock the scan reads the header
   where its DQM ends (frame position 32) and gives each later bit of the frame the block's BEP, weighted
   N / (N + 16), and each bit out of lock BEP 0.5, weighted N / (N + 48) (`closeDqeWindow`), so a window of whole
   blocks reads their mean of BEP. Only in this mode a header found by search waits for the next before it locks
   (`kDqeMinSyncs`), and the block grid is held through a missed header or a false sync (`dqe_grid_offset`), so a
   missed header costs its own block alone. The bits before the first lock are settled at it (`settleDqeStart`): the
   part block the recording starts in stands for nothing, each whole block after it has the BEP of its own header (kept
   in `dqe_candidates` as the search passed it), and one with no header is a missed block; the windows already recorded
   are rewritten.
5. **PipelineRunner** (`pipelinerunner`) - owns a run's lifecycle: the queues, the reader and one worker thread per
   stream, joined before it reports the end. Its input is the run's `RunSource` (the file and time channel, the same for
   every stream) and a `StreamJob` per stream: the validated `ProcessingParams` and the shared `FrameSetup`. No exception leaves one of its threads (it would end the host): each body runs inside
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
    `textfile::readText` reads no file over `kMaxTextFileBytes` (4 MiB: a settings file is kilobytes, and it is held
    whole), and the document asks a set, not its ordered lists, whether it has a section or a key, so a file of many
    costs its length and not the square of it. A step file has at most `kMaxSteps` (1,000) steps.
13. **CsvSeriesParser / CsvSeriesWriter** (`csvseriesparser`, `csvserieswriter`, `clocktime`) - the two directions of
    the application's CSV, matched inverses, with the `DDD:HH:MM:SS.mmm` stamp (the writer puts each column on the clock
    rounded to its own sample rate, `samplePeriodMs`, read on the times to the millisecond and kept only if the column
    on its grid reads as the same rate again, so a time is where a sample sits after its first export and a second
    export of a file read back is byte for byte the same; `clocktime::appendMilliseconds` writes the stamp in integers;
    a header field is quoted, RFC 4180, when its name holds a comma or a quote or starts or ends with whitespace, and
    the parser reads the header line quote by quote, an unquoted field trimmed as before, while data rows, all numbers,
    keep the plain split; a header a spreadsheet would run as a formula gets an apostrophe before it, taken off again on
    import: `SeriesColumnSchema::asFormulaText` and `fromFormulaText`). The writer merges the columns as it reads them, one cursor a column, when every column's
    slots run in order, and sorts the whole export's samples when any column's slots step back or a time is not a
    number; **SeriesColumnSchema** (`seriescolumnschema`) is the single source of the column headers both use. A
    DQM/DQE stream's ` BEP` column holds the BEP itself in scientific notation (`textformat::appendScientific`), while
    its series holds its place on the error-rate axis: the writer converts with `dqe::bepFromAxis` and the parser with
    `dqe::axisFromBep` (ABI revision 7); ` Accumulated Estimated Bit Errors` is its running total's column. A Bit Error
    Rate stream's two are ` Bit Error Rate`, written as BEP is, and ` Accumulated Bit Errors` (revision 11).
    **PhasedArrayLogParser** (`phasedarraylogparser`, US10.0) reads a third party's phased array antenna SNR log (ISO
    8601 UTC time, a unit name, HPol / VPol / Comb, one column a stream) into the same `CsvParseResult`, each stream
    three series H, V and C; both parsers read a file through `csvlines::LineSource` (`linesource`: UTF-8 or UTF-16 with
    a mark, any line end) and reach a host through one set of accessors (`tmdq_csv_*`; `tmdq_phased_array_parse`, ABI
    revision 4). Each column is a series made before a value is read, so both refuse a header of more than
    `csvlines::kMaxColumns` (10,000) columns, and the antenna log more than `kMaxUnits` (1,000) units.
14. **SeriesBuilder** (`seriesbuilder`, `seriesrange.h`) - a processed stream's plot series (lock %, missed frames, a
    DQM/DQE stream's BEP or a Bit Error Rate stream's measured rate as its place on the error-rate axis,
    `StreamSeries::bepAxis` or `bitErrorRateAxis`, and its bit errors, estimated or counted, then each SNR channel;
    `MetricType::Bep` and `AccumulatedBitErrors`, revision 7, `BitErrorRate` and `CountedBitErrors`, revision 11), the shared time base
    across sources, imported streams' order, and stream identity; **ChartGeometry** (`chartgeometry`) - the plot's
    envelope, culling, min-max band, transforms and time ticks (on round times of the clock: a ladder of seconds,
    minutes, hours and days, and under a second a tick round fractions of one down to 1 ms, which the plot labels to
    the millisecond); and `SeriesIndex`, a pyramid of each 32-sample block's
    minimum, maximum and sum, so a zoomed-out envelope is looked up (the same columns and band as walked, the mean to
    rounding) at a cost that follows the plot's width rather than the samples in view.
15. **TemplateMatcher** (`templatematcher`) - a file's PCM channel ids against a template's, exact-set.
16. **IRIG 106 Library** (`third_party/irig106/`) - the third-party C library for the Chapter 10 format (see Protected Files).
    Its setup is serialized (`irig106lock.h`).
17. **DQE and the packet writer** (`dqe`, `ch10packetwriter`; version 4.0) - the
    IRIG 106 Data Quality Encapsulation header (Chapter 2, Appendix 2-G: the sync word `FAC4`, the reserved and version
    fields, the DQM) encoded and decoded, the DQM's conversion to and from a bit error probability, the payload sizes
    the standard allows, and a host's sync word and payload size checked (`resolveSettings`, one set of rules and
    messages for a DQM/DQE stream and a channel to strip); and Chapter 10 packets written
    byte for byte (the header and its checksum, zero filler, the data checksum the flags name; no secondary header),
    with `parseHeader` to read one back and `readPacket` and `readTmats` to read a recording a packet at a time. The DQE test-data generator (`tests/tools/dqegen`) writes with them, the
    DQM/DQE analysis reads with `dqe`, and Strip DQM/DQE Header writes with both.
18. **Strip DQM/DQE Header** (`dqestrip`, `abi_strip.cpp`; version 4.0, US11.1) - a recording written again with the
    48-bit DQE headers cut out of the channels asked for, every packet keeping its time tag and every other packet copied
    as it is. Bytes between packets that are no packet are left out, found past as an analysis does it
    (`ch10setup::HeaderWalk`), and the log warns how many; a header with a bad checksum, where an analysis ends its
    read, still fails the strip, as does junk before the TMATS. A channel asked for more than once is refused (`repeatedChannelError`, by the ABI and by the strip): its
    packets would go to one request only. The first packet must be TMATS: it is written with each stripped channel's
    bit rate scaled by N / (N + 48) (`scaleTmatsBitRate`: the stated rate read as the analysis reads it, a number in
    exponent or decimal form too and nothing after it, and the result rounded to the bit per second; the DQE generator scales it the other way with the same
    function), and written again at the end if a rate turns out to have left the headers out (`rateLeavesHeadersOut`:
    `RateMeter` measures the channel's real rate from its packets' time tags, and it is (N + 48) / N of such a rate, as
    in the lab recordings): that rate is kept. A stripped channel goes through a `ChannelStripper`, which **follows the spacing** (the user's rule of 2026-12-20, to keep the timing): it searches
    both byte orders and both polarities for a sync word confirmed three blocks running, cuts the stretch before it
    backward on the same spacing within `kHoldBlocks` blocks, then cuts every expected place whether the sync word is
    there or not. Misses never end the lock; the spacing moves only to a header confirmed off it within half a block,
    or a payload early (a dropped header, which takes no payload bits). Each packet loses only the bits of the headers
    inside it, the channel's last packet filled to a 16-bit word, the bytes swapped back to the recorder's order. A
    channel where no header is found is copied as it was and keeps its TMATS rate. The recording is written to a work
    file of its own beside the output (`<output>.<16 random hex digits>.part`) and given the output's name only once
    it is whole, so a file already of that name stays as it was through a cancel or a failure, which remove the work
    file and nothing else; an output that cannot be written is found out before the recording is read, and the
    recording is never its own output. Packets are written in the recording's order, so a stripped channel's undecided
    packets hold the later ones back: more than `kMaxQueuedBytes` (1 GiB) waiting fails the strip, naming the channel
    (a channel that stops part-way through a long recording). `Stripper` runs it on a thread of its own, inside
    `containExceptions`, behind the ABI's `tmdq_strip_*` (revision 8), logging a line a channel (`reportLine`) and the
    file written.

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

### Where a Run's Time Goes

Measured on 2026-12-29 on the development machine (Release, the recording already in the file cache), so that the next
change to the reader starts from numbers and not from a guess. The first guess here was wrong twice.

- **The reader is what a run waits on, not the workers.** On the 4.85 GB PRN-AGC recording (539,059 packets; four
  Frame Sync streams and one SNR stream) the five workers were blocked on an empty queue for 60% to 95% of the run. The
  reader waited on a full queue only for the largest stream (2.5 GB of payload), about a second in all. That stream's
  worker was busy for about 2.1 s: the floor for the run however fast the reader gets.
- **Where the reader's 6.5 s went**, before the batched hand-off: irig106's body reads 2.4 s and header reads 1.4 s,
  waiting on the full queue 1.0 s, waking a worker once a packet 1.2 s (what `enqueueBatched()` removed), allocating
  and copying each payload 0.4 s, and everything else (the time conversion, time packets, progress) 0.1 s.
- **The core reads the packets itself since** (`ch10setup::HeaderWalk`, put in for damaged recordings and not for
  speed), and since 2026-12-30 it reads them 256 KB at a time, where irig106 read a header and a body with a system call
  each. Against the version before it, in alternated runs: the PRN-AGC recording's five streams 3.09 s to 1.92 s, one of
  them alone 1.17 s to 0.69 s; the 671 MB PRN recording's four streams (25,657 packets) 200 ms to 152 ms. That is close to
  the floor above: the next second is in the busiest worker, not in the reader.
- **Blocks are not always cheaper.** A run of one stream skips the other packets, and a block reads them. A read costs
  about what copying 16 KB does, so the walk keeps an average of the bytes it skips a packet and goes back to a read of
  64 bytes a header while that is more (`HeaderWalk::readSize()`): with blocks always, one stream of the PRN recording,
  whose packets are 26 KB, took 77 ms where it took 60.
- **Not measured:** a first read from disk (the drive's speed is then added to every figure), DQM/DQE and Bit Error
  Rate runs, where a worker does more for each bit, and a run with more streams than performance cores.

How it was measured: a scratch copy of the core with `steady_clock` laps around each step of
`Ch10PacketReader::run()` and around each side's wait in `PacketQueue`, run through the soak's `prn_agc-full-1s` and
`prn-full-10ms` (whose exports stayed the same), and a standalone loop over irig106's calls. Runs on this machine
differed by a second or more over an evening, so a before and after is only worth reading from alternated runs.

## Coding Conventions

### File Organization

- **The core** (`src/core/`, its project `tmdq_core.vcxproj`): headers in `include/`, all in the one folder (`constants.h`; the helpers `containerutil.h` for signed indexing, `saturate.h` for a double made an integer when it may be anything (a cast of one past the range is undefined), `exceptionboundary.h` for the top of a thread,
  `textformat.h` for fixed-point text that rounds a tie away from zero and `textparse.h` for the forgiving number rules the
  settings files are read with; and a header to each class, struct or enum of the core, none of them in a subfolder, so a
  header is included by its bare name),
  sources in `src/`, the ABI in `abi/`; the doctest suite in `tests/core/`. A new core or ABI source goes in
  `tmdq_native.props`, which the native projects import with the compiler switches they share (so the native tests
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
  (`new RelayCommand`) by hand; CommunityToolkit.Mvvm's source generators are not used. A class is `partial`
  beside its XAML, where a generator the platform needs writes the rest (`PreferencesJson`, `Native`), or when one
  view model is split by subject into files named for it (`PlotViewModel.Axes.cs`).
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
  outside a short allow-list. The native projects compile at warning level 4 with every warning an error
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
  SDK packages, which NuGet fetches for a publish outside any lock file (Microsoft-signed). WiX has no lock file either
  (`dotnet-tools.json` pins its version only), so `eng\check_wix.ps1` holds the tool and its UI extension to the hashes
  written there, before `build_msi.ps1` runs them: a new WiX version needs its hashes in the same change. The root
  `nuget.config` makes nuget.org the one source for all of these, whatever the machine has configured.
  The root `.editorconfig` holds the editor settings (charset, final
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
  With `TMDQ_MANUAL_FIGURES` set to a folder (the script sets it) `ManualFiguresTests` writes the figures there,
  and otherwise to a temporary folder it deletes.
- **The release**: `deploy\build_package.ps1` (Native AOT publish, signing, the portable ZIP, the
  MSI and the symbols ZIP); `.claude/skills/cut-release` is the procedure. The symbols ZIP
  (`tmDataQualityAnalyzer-vX.Y.Z_symbols.zip`: `tmDataQualityAnalyzer.pdb`, the exe's, for all of its code, and `tmdq_core.pdb`;
  `eng\symbolize_frames.ps1` reads a crash report's frames with them) is not shipped to
  users; it is kept with the release and **attached to its GitHub release**, because it is the only thing that turns a crash
  report's frames, or a crash dump, of that version into source lines. A symbol file matches its binary by an id the build wrote
  into both, so signing afterwards does not unmatch it; keep the ones of the build that shipped, since a rebuild is another
  binary with another id.
- **What the release's binaries must be**: `eng\check_hardening.ps1` reads a built file's headers and fails without
  ASLR, DEP, Control Flow Guard or CET shadow stack compatibility (and, for the core, the exception continuation
  table). The switches are in `tmdq_native.props` (Release, not the sanitizers' builds) and `TmDq.App.csproj`; the
  core's build runs it on the Release DLL and the package script on the published exe. They cost nothing measured: see
  the changelog. `eng\check_package_signatures.ps1` reads who signed each program file in the package, in any folder
  and under any extension: ours by the project's certificate (`Get-ProjectCertSha1` in `eng\common.ps1`), every other by
  a publisher on its list (Microsoft, AvaloniaUI). A valid signature of anyone else stops the package, so a new
  dependency with a native file needs its publisher added there. `ReleaseTrustTests` runs both on files that fail them.
- **The SBOM**: `tmDataQualityAnalyzer-vX.Y.Z_sbom.cdx.json`, the release's software bill of materials in CycloneDX 1.6,
  written by `eng\gen_sbom.ps1` after signing and **attached to the GitHub release** beside the packages (not shipped in
  them), so a user's scanner can match an advisory against what this release is made of. It lists every package and the
  .NET runtime pack from the publish's deps file (the list `THIRD-PARTY-NOTICES.txt` is made from: `Get-ShippedPackage` in
  `eng\common.ps1`), each with its package URL, NuGet's SHA-512 and its declared license; the Native AOT runtime the link
  puts into the exe (from the publish's lock file); irig106 at the version its `config.h` names and the commit it was taken from; the VC++ runtime DLLs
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
  the wizard asks "just for me, or everyone" on its first page. From the command line:
  nothing = elevated per-machine, not elevated per-user; `ALLUSERS=1` per-machine; `MSIINSTALLPERUSER=1` per-user even from
  an elevated prompt. Every registry write is `HKMU`; WiX writes `MSIINSTALLPERUSER=1` into such a package (which would make an
  elevated silent install per-user, into SYSTEM's profile), so `build_msi.ps1` deletes it and checks that it is gone
  (held by `RepoFilesTests` and mutants D7-D9). The Finish page's "Launch tmDataQualityAnalyzer" check box is WiX's,
  220 x 40 dialog units, and Windows Installer fills a check box's whole rectangle with the button-face gray, so
  `build_msi.ps1` also cuts it down to the box (its text kept, for a screen reader) and adds a transparent text control
  beside it for the words, refusing a dialog whose check box is not where WiX 6.0.2 put it (held by `RepoFilesTests`
  and mutants D13-D16). The optional pieces are features
  (`FileAssoc`, `Manual`, `DesktopShortcut`, the last off by default), and an administrator's switches are public
  properties: `ASSOCIATE_CH10=0`, `FULLMANUAL=0`, `DESKTOPSHORTCUT=1`, `APPLICATIONFOLDER=...`. **The folder of an install
  for all users must be one only administrators can write to**: Windows Installer gives a new folder the permissions of the one above it, which on a data drive lets any
  user replace the program the others run. The package sets no permissions of its own. **`FileAssoc` offers the
  application for `.ch10` and `.c10` and never takes the association:** it registers the ProgID and lists it under
  `.ch10\OpenWithProgids` and `.c10\OpenWithProgids`, and does not write either one's default value (a ProgId with an Extension would, and Windows
  Installer's uninstall deletes every value a package wrote, whoever's it has become: found by the Sandbox test, and held by
  `RepoFilesTests` and a mutant). Windows therefore asks once which application to use on a machine with no association; an
  administrator who wants this the default sets it with a default-associations file (`DISM /Import-DefaultAppAssociations`).
  `settings\` is generated into a
  fragment, one component a file, never overwritten (`NeverOverwrite`) and never removed (`Permanent`). **No settings
  file is ever merged or migrated** (US8.0): the `.wxs` is declarative with no custom action, no file carries a schema
  version, and the Sandbox test confirms a first run writes nothing under `settings\`. So **the tolerant readers are
  load-bearing**: `readReceiverParams` takes `[Receivers]` and the older `[Parameters]`, an absent `Randomized` or `Inverted` leaves
  the operator's choice alone, and `TemplateFile` keeps each missing key's default (`StreamFilesTests` holds it to
  `ReceiverParamsFile.Defaults()`). A merge would become necessary only when a missing key and a deliberate choice
  could not be told apart; a custom action was scoped for v2.14.2 and not taken. A major-upgrade rule
  replaces an older MSI and refuses a downgrade. **It does not upgrade an Inno Setup install**: a launch condition refuses
  to install beside one (its uninstall key `{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}_is1`) and says to uninstall it first.
  Windows Installer reports a package that does not claim newer Windows as Windows 8.1, so the Windows-version condition
  reads the real build from the registry. **US8.0 and the MSI:** the story describes the MSI (reworded by the user for v3.5.0). The Sandbox
  test installs, upgrades and uninstalls per-user with `MSIINSTALLPERUSER=1` under a restricted token, so with no elevation, but
  its account is an administrator and it drives `msiexec` silently: the "for all users or only for me" criterion was met by hand
  for v3.5.0, the user clicking through the wizard and installing per-user from a standard account with no switch.
- **The MSI's wizard** (`deploy/wizard.wxs`; WiX's own pages except the first). The first page has the license, "Just for
  me" and "Everyone who uses this computer", and Install, which has the administrator shield when Everyone is chosen;
  Options leads to the folder and the features. It starts at "Just for me", or at Everyone when only an all-users copy is
  installed, says when the installed version will be replaced, and warns when the choice would leave a copy in the other
  scope beside the new one (Windows Installer upgrades only within a scope). **It looks for the older version after the
  choice:** Windows Installer runs `FindRelatedProducts` once, before the first page, and for an administrator it takes the
  install to be per-machine then, so it skips a per-user copy ("current install is per-machine. Related install ... is
  per-user. Skipping"). WiX's `WixUI_Advanced`, used to v4.0.1, never looked again, and an upgrade "just for me" left both
  versions installed. Every button that leaves the first page sets the scope, clears what the early look found and runs
  `FindRelatedProducts` and `MigrateFeatureStates` again (held by `RepoFilesTests` and mutants D18-D21).
- **Portable ZIP**: the same files flat, with a `portable` marker (preferences in a `tmDataQualityAnalyzer` folder beside
  the exe), `UserManual.html`, `LICENSE.txt`, `THIRD-PARTY-NOTICES.txt` and `README.txt`.
- **Release notes**: `deploy/RELEASENOTES.txt` — installed beside the application (with a Start menu entry) and the GitHub
  release's text. The developer's record is `docs/changelog.md`.
- **Portable README**: `deploy/README_portable.txt` — copied as `README.txt` into the ZIP.
- **Clean-machine test**: `deploy/sandbox/run_sandbox_test.ps1` with `verify_install.ps1`, in Windows Sandbox: Smart App
  Control on, an unsigned control blocked, the MSI refused beside v2.14.2's Inno install, then installed, upgraded (the
  runner builds two newer, unsigned MSIs for that), refused on a downgrade, run, switched and uninstalled silently, and the
  portable ZIP run. It takes 15 to 20 minutes (every install of the MSI waits about two minutes in the Sandbox).
  With `-Wizard` it runs `verify_wizard.ps1` instead, which clicks through the wizard by UI Automation: a first install,
  an upgrade in each scope, a refused downgrade, and one without elevation through Options with the finish page's launch;
  a picture of each page goes to `deploy/sandbox/.work/out`, and the Sandbox closes itself.
- **Code signing**: the certificate's SHA-1 in `SIGN_CERT_SHA1` (falls back to the Certum OSS certificate), token-backed
  (SimplySign): unlock it first.

## Important Implementation Notes

### Chapter 10 File Handling

- Be careful with C/C++ interop (no exceptions in C code)
- File handles managed through `m_file_handle`
- irig106 setup and close are serialized (`lockIrig106Setup()`), the decoded TMATS is freed with the reader, and the path
  is passed in the process code page, which the UTF-8
  manifest makes UTF-8 (`.claude/CLAUDE.md`, Domain invariants)

### Time Handling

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

### Frame Sync Lock Statistics Calculation

- **What the code measures** (`.claude/CLAUDE.md`, Domain invariants; `docs/framesync_logic.md` §6): lock % is
  `valid_bits_in_window / total_bits_in_window × 100`, a **bit-span** quantity (the bits scanned while in lock over the
  bits scanned in the window; it cannot exceed 100, so nothing clamps it), not `time × bitrate`; off-phase syncs are rejected while
  locked; missed frames are extrapolated across a gap only when a window has no bits at all; a clock that leaps more than
  `PCMConstants::kMaxWindowsPerTimeJump` windows ahead in one step stops the stream with an error instead of writing a row for each,
  and so does a stream whose rows would pass `PCMConstants::kMaxResultRows` (fifty million: leaps that each pass the first limit add up).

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
   copy a row's settings through the lists in `StreamRules`, `WithShared` (every mode), `WithFrameSync` (Frame Sync Lock
   Rate and Receiver SNR), `WithReceiverSettings` (Receiver SNR), `WithPrn` (Bit Error Rate) and `WithDqe` (DQM/DQE): put it in the one it belongs to, and set it in
   `StreamRulesTests`'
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
- **The DQE test data** (version 4.0, phase 1): the generator in `tests/tools/dqegen` (compiled into the native tests, from the DLL's own packet writer and header)
  makes the synthetic recording for the DQM/DQE analysis: the committed
  `tests/data/dqe_synthetic.ch10` (493 KB) and its side file `dqe_synthetic.blocks.csv` (a row a block: channel, time,
  payload size, state, header fields): four DQE channels in PCM Format 1 throughput, payloads 1024, 4096 and 16,384,
  one inverted, with a spread of DQM values, corrupted and dropped headers, a
  stretch with no headers and a window with no packets; the native tests build it again and compare it byte for byte,
  so a change to the generator commits the recording it makes: run the native tests with
  `TMDQ_WRITE_DQE_SYNTHETIC=<folder>` set and that case writes both files there.
- **The DQE lab recordings** (`tests/data/PRN-15, 5.0M DQE.ch10` and `PRN-15, 20.0M DQE.ch10`, 209 and 653 MB, local, never
  committed): a receiver's own DQE, made on 2026-12-22. Channel 13 is a PRN15 link as it is, channel 14 the same bits in
  4096-bit DQE blocks, the signal faded down and back up. `test_dqelab` reads them; they replaced a 4.9 GB twin of the
  full PRN-AGC recording that a generator had wrapped in DQE. They have one payload size, upright polarity and no
  damaged header or gap: the synthetic recording covers those. `prn15_dqe_testfile, sample.ch10` (3.8 MB, committed) is
  three seconds of the 5 Mbps one, from its 119th second, where the signal comes back from the fade (BEP 2e-3 to 2e-4):
  the TMATS packet, then the time packets and channels 13 and 14 from one time packet up to the third after it, each
  packet as it was, the TMATS contact's phone number zeroed. `test_dqelab` reads it everywhere, CI included, and the
  full two where they are.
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
  walks the tree again and builds each PCM source's attributes, `csvexport` (File > Export CSV: the input describes up to four columns, their
  metric (all seven, the error rates and their totals too), source, name, times and values, and the clock
  base, and columns out of time order; the export, read back through `CsvSeriesParser` and exported again, must be the same bytes, its rows in time order; names carry no
  line break, no value rounds to a negative zero, and no name makes its header read back as another metric (an SNR
  name ending in ` BEP` or another left-axis suffix without the `NN - ` lead, or a left-axis name starting with it,
  as the schema's own `parseColumnHeader` reads it): the three things the format does not round-trip), `dqestrip`
  (Strip DQM/DQE Header on a recording, channels 2 to 5 asked for as the synthetic recording holds them, and the file
  it writes read back through the `ch10` target's steps) and `prncheck` (Bit Error Rate's counting, `PrnBitCheck`: the
  input is not a stream, which would never follow a PRN sequence once mutated, but the steps that make one - stretches
  of PRN11 or PRN15, wrong bits, slips, inversion, noise, constant bits, where the windows end and how the bits are
  handed over; every window's counts, the total and the line-ups must be those of `tests/core/prn_reference.h`, the
  bit-by-bit reference the native tests use, and the bits lie in a buffer that ends with their last byte), and `dqe` and `ber` (the `ch10` target's steps with the stream in DQM/DQE or Bit Error
  Rate; every one of the three runs the stream's worker over what was read). Five more came from the security deep dive's
  list of what no target reached: `run` (a recording opened and run through the C ABI as the application runs one, up to
  four streams at once on the library's threads, their settings the input's: every mode, Receiver SNR too, the sync
  pattern, the frame length, Invert Data, Derandomize, Legacy Chapter 10, a calibration, a cancel, or any number a
  template's file could hold; every array of every result is read, a lock percentage stays in 0 to 100, a BEP in 0 to
  0.5, a running total never falls, `finished` comes once), `tmatsrate` (Strip's TMATS rewrite, `scaleTmatsBitRate`:
  only the rate's digits change), `tomlwrite` (the settings writers: what is read is what was written, and a document
  read and written again is the same bytes), `chart` (the plot's geometry: the envelope looked up in an index is the one
  walked, ticks are finite, in order and inside the range) and `clock` (the stamps of any day and time: always the
  shape, every field in its range, and the time that was asked for). An exception the C ABI caught (`TMDQ_ERR_INTERNAL`)
  is a finding in `run`, `csv` and `phasedarray`. Five targets also hand their file to the **C ABI**, whose checks,
  handles and views the core's reader does not reach: `toml` (the frame-sync pattern, receiver parameters and step
  file readers), `ch10` (`tmdq_file_open`), `csvexport` (`tmdq_csv_write`, which must write the bytes the core's
  writer wrote), `calibration` (`tmdq_calibration_start`) and `dqestrip` (`tmdq_strip_start`).
  **A recording's settings are the input's own last bytes**
  (`takeSettings`, `fuzz_support.h`): 64 bytes and the word `TMDQ`, cut off before the recording is read; `run`,
  `dqestrip` and `calibration` take them, and an input without them runs with the settings the target always had.
  `tests/fuzz/dictionaries/<target>.dict` gives libFuzzer the words of a format (TMATS codes, TOML keys, CSV headers). A
  target's reach is checked as a test is, by planting a defect: seeds that never lock find nothing.
  One executable holds them, the target named by `TMDQ_FUZZ_TARGET`; each input
  is written to a file of the process's own, since the readers take a path. `tmdq_fuzz.vcxproj` sets
  `TmdqSanitize=fuzzer` (`tmdq_native.props`: `/fsanitize=address /fsanitize=fuzzer`, every source, into
  `out\<cfg>-fuzz`), so libFuzzer steers its inputs toward branches none has reached and ASan stops at the first bad
  access. Each target starts from its committed seeds (`tests/fuzz/seeds/<target>`: the settings files, the CSV fixtures
  and two with quoted headers (names with commas, doubled quotes, padding, a quote never closed), the head of the
  antenna log, the first 32 KiB of three recordings, `timef1_day_439.ch10`, the input that found irig106's unchecked
  day-of-year lookup on 2026-12-19, `step_cal_time_day_999.ch10`, step_cal's TMATS, a time packet, a PCM packet and a
  second time packet with day 999, which reaches the run's own time-packet check, and `tmats_parity_order_alone.ch10`,
  whose P record with F4 and no F3 ended a run inside irig106; for `calibration`, the first 64 KiB of step_cal, half a
  second that reaches step detection; for `stepdetect`, four staircases - eleven rising steps, eight falling, eleven
  after a lead-in level, and eight that rail at 65535 - each a valid profile, the railed one saturated; for `dqeheader`,
  the standard's anchor BEPs, the special values (0, negatives, 0.5 and above, infinities, NaN, the smallest double) and
  BEPs that are exactly `bepFromDqm(d)`; for `tmats`, the TMATS texts of step_cal, the RASA and Safran recordings and
  the DQE synthetic recording, each of which loads and sets up, and `negative_word_length.txt`, the input whose
  `P-4\F1:-4` held one setup inside irig106's mask loop for 8 s, and the three texts `tmatsDecodable()` was written
  for (`code_name_6000.txt`, `code_name_2100_g.txt`, `g_no_backslash.txt`); for `csvexport`, Lock and Missed Frames
  columns at 1 s, SNR columns of two sources at 100 ms, a mix of rates with a column of any doubles, a BEP and an
  estimated bit errors column, a measured rate and its counted bit errors, and the SNR name ending in ` BEP` its first search found; for `dqestrip`, the synthetic
  recording's first packets of each channel, its TMATS with channel 2's packets around the dropped header, and the
  input its first search found; for `prncheck`, a stream of each pattern with errors, slips, an inverted stretch, noise,
  constant bits, odd pieces, several times round the sequence, a block at the three-in-eight line, and a line-up just
  where the checker's copy starts again) and the corpus
  earlier runs grew (`out\fuzz\corpus`, kept between runs); an input that broke one is kept in
  `out\fuzz\crashes\<target>` and the script fails, naming it and the command that replays it. `NativeProjectTests`
  holds the project to its targets, the DLL's sources and the instrumentation. CI runs every target over its committed
  seeds once (`-Replay`: `-runs=0`, no search, seconds; the job `fuzz`), so each input that once broke a reader, kept as
  a seed, is checked on every pull request; the search runs here, `-Seconds 600` a target, after a change to a reader
  and before every release (cut-release's Step 5).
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

- **The side-by-side soak** (`eng\run_soak.ps1`, `SoakTests`): 36 runs over every recording on the development
  machine, each CSV held byte for byte to the manifest's `qt` blocks (`Soak/soak.json`): v2.14.2's exported values,
  with their times moved onto each column's sample grid since the export rounds to it (PR #380). The four DQM/DQE runs
  (version 4.0, a stream's `mode` `dqe`) have nothing of v2.14.2's to match: each has an `expected` block instead, this
  application's export pinned once its values were checked another way (its `source` says how). The synthetic
  recording's two runs rest on the native suite, which holds its windows to its side file; the two on the
  DQE lab recordings (a PRN15 link as Frame Sync, and with the receiver's DQE as DQM/DQE) rest on `test_dqelab`, which
  holds the core's windows and total to the recordings' own headers. The three Bit Error Rate runs (`mode` `ber`: the
  committed PRN sample, and the two lab links counted beside the receiver's estimate) are pinned the same way, on
  `test_prnbitcheck`, which holds each recording's total to a count of its own. The runs load the configuration's own core (`out\<Configuration>\tmdq_core.dll`, handed to the
  test exe by `TMDQ_CORE_DLL` and named on the script's first line), never the copy the app's last build left beside
  the exe: with `-NoBuild` that copy stayed whatever core was there when the tests were built. Most recordings are not
  committed, so CI runs only the 23 runs that read committed ones (`-Committed`; the manifest's `committed` key, which
  `RepoFilesTests` holds to `git ls-files`). `SoakTests` reads two variables the script sets: `TMDQ_SOAK_ONLY` (run
  names, comma separated) narrows the runs, and `TMDQ_SOAK_OUT` names the folder each run writes its CSV, plot image
  and `result.json` to. `docs/records/soak.md` is the record of how it was set up. Two batch runs read copies of one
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
and `app` (the Release core again, the app suite, the soak's runs whose recordings are committed and the Native AOT
analysis, `eng\check_aot.ps1`, above). The job `ci`
(the required check, a few seconds on `ubuntu-24.04`) waits for the three and passes only when each succeeded; it runs
`if: always()`, because a job skipped after a failure would count as a passed check, and
`TheRequiredCheckWaitsForEveryRequiredJobAndRunsWhenOneFailed` (`RepoFilesTests`) holds it to that. They were one job
until 2026-12-18: its steps ran one after another for a median 8.1 minutes, and the wait was the longest part of a
merge. **A pull request that changes documentation only skips them.** The job `changes` (`ubuntu-24.04`, no checkout)
lists the pull request's files from the API (a renamed one under both its names), and when every one is a Markdown file at the root or under `docs` or
`.claude`, every building job is skipped and the job `docs` runs in their place: the release consistency check and
`RepoFilesTests` alone (`eng\test_dotnet.ps1 -RepoFilesOnly`, which needs no core), about a minute and a half. `ci`
then requires `docs` instead of the three. The manual is not documentation here (`assets/usermanual.html` is compiled
into the app; its figures and `docs/manual/` are rendered by `ManualFiguresTests`), nor is Markdown anywhere else, and
a push to `main` or a run by hand always gets the full run, so every merged commit is still built and tested.
`OnlyMarkdownAtTheRootOrUnderDocsOrClaudeIsDocumentationToTheWorkflow` runs the workflow's pattern against paths on
both sides. The job `native-debug` runs beside them and runs the native suite in Debug (a Debug-only
failure, such as an evaluation order the compiler chose differently, was found by hand once, in PR #369). The job `native-asan` runs the native suite in Release under AddressSanitizer
(`test_native.ps1 -Sanitize`, above), and the job `fuzz`, on its own runner since the two in turn made the longest job,
replays every fuzz target's seeds (`eng\fuzz.ps1 -Replay`), uploading any input that broke one with its logs. None of the three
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
must be byte for byte the one the package script left in `deploy\`, and the MSI and what is in the portable ZIP signed
with the project's certificate: an unsigned build has the same file names), in a pull request of its own; until it merges the
check fails, by design, since an unrecorded release is what an intruder's would be. The repository also has GitHub's
**immutable releases** on (2026-12-17): a release published since cannot have its files or its tag changed at all, so
a release is created with its files in one `gh release create` (which publishes only after the uploads), never
published first and added to. The 32 releases before that date are not immutable; the weekly check is what holds
them. `ReleaseHashesTests` runs the script on each tampering.

**The packages are asked about every week too.** Dependabot sees no NuGet version here (GitHub reads the project files,
and the versions are in `Directory.Packages.props` and the lock files), so it can raise no alert for what the
application ships. NuGet's audit does, as a build error, but only when something builds. `.github/workflows/package-advisories.yml`
runs `eng\check_vulnerable_packages.ps1` every Monday: every package each project restores, transitive ones included,
against nuget.org's advisories. An answer that is missing or does not parse fails it.

### Test Suites

**The native core** (`tests/core`, one `test_<suite>.cpp` each):

- **Chapter10Reader and ChannelData** (`test_chapter10reader`) - five committed recordings' channel ids, names and
  TMATS data rates; every way a load fails, with its message; and edited copies of `step_cal` for what the recordings do
  not reach (the enabled flag, the type codes, the name priority, a non-ASCII name, a second time channel).
- **ch10setup and tmatswalk** (`test_ch10setup`, `test_tmatswalk`) - each setup step given a file that fails it (a file
  that will not open, one cut inside its first header, one without its TMATS first, a packet past the cap, a packet
  read twice, a data length past its packet or under its floor, a TMATS packet whose data length was rewritten with its
  header checksum), the Time Format 1 day digits the decoder's tables cannot hold (each refused, each accepted one
  decoded inside them), the PCM word lengths irig106 would loop on (refused) and 1 to 64 bits (accepted), a time sync
  that skips a first time packet with day 399 and fails with every day out of range,
  and the fuzz target's own input (`timef1_day_439.ch10`), the TMATS texts the decoder cannot be given (code names
  past the limit however they are written, G names its scan does not match, too much text, too many attributes; three
  of them as recordings neither reader opens) and one at the limits that it decodes, and the walk and the
  track-number rule on trees built by hand. The header walk: each header in turn, junk of every length searched past
  and counted (a search window's edges included), a bad checksum where a header is due and one met in a search, a
  packet length shorter than its header, a secondary header's checksum, the cancel flag and the byte limit, and an
  open's two limits at their boundaries.
- **Ch10PacketReader** (`test_ch10packetreader`) - the single pass over `step_cal`: every packet once with one end
  marker, progress, abort, files cut or damaged at each kind of place, data sources whose TMATS lacks a CHE-n or CDT-n,
  routing and shared payloads, the attributes `prepare()` resolves, serialized setup across threads, a close that waits
  for the lock, readers (destroyed, or set up again) whose decoded TMATS does not grow the process, a PCM or TMATS
  packet whose data length does not fit it, a time packet with day 999 skipped and counted, P records with a parity
  transfer order and no parity type, a P record whose word length is negative (set up in under 500 ms), and a
  TMATS with no bit rate or no P record (refused unless the Data Rate is
  given).
- **DQE, the packet writer and the DQE generator** (`test_dqe`, `test_ch10packetwriter`, `test_dqegen`) - the DQM's
  anchor points, its ends and every value back from its own BEP (to one count); the payload sizes; the header's bits.
  A BEP's place on the error-rate axis and
  back: the anchors, every 97th DQM at DQM / 655.36, the ends held, NaN, and the order kept.
  Packets for every checksum type and data size against irig106's own checksums and sizes, headers refused, and every
  packet of `step_cal` parsed and built again byte for byte. The synthetic recording built again and compared with the
  committed one, its packets and channel list, and Frame Sync (`FAC4`, the frame's length) locking where its side file
  says (a corrupted or dropped header, the stretch with no headers, the window with no packets, Invert); and the
  damaged header.
- **Strip DQM/DQE Header** (`test_dqestrip`, `test_abi_strip`) - the real rate measured from the packets' times, and a
  stated one that never counted the headers kept; the TMATS rate scaled by N / (N + 48) and back to the
  bit per second; a stream given back bit for
  bit with every header good, damaged ones (the first three among them, cut backward on the spacing), a dropped header
  (no payload bit taken for it), a stream that does not start on a byte, inverted and byte-swapped, headers on every bit
  of a byte in each order and polarity, three bits slipped in mid-stream, two blocks alone, and no header at
  all (every bit copied); the synthetic recording's DQE channels (the payload sizes at their limits, the inverted one)
  back as their PRN15 payloads bit for bit, their counts against its side file, the TMATS rewritten; a cancel,
  a failure and the recording as its own output leaving no file, one held for a moment by something else included, and
  a file that would not open left alone; a file of the output's name kept until the strip is whole, no file removed
  but the strip's own, a channel that stops part-way failing at the queue's limit, a TMATS ending in a million
  semicolons read once, and a throw on the strip's thread ending the strip; bytes between packets left out, the output
  that of the clean recording, counted and warned of, and a bad header checksum still refused; a secondary header
  refused on a stripped channel and copied on any other. Through the ABI: the thread, the lines a
  channel and the reports, every argument the dialog could get wrong refused, and a failure leaving no file.
- **DQM/DQE analysis** (`test_dqeanalysis`) - in-memory streams with answers known beforehand (one DQM throughout, half
  the blocks missed reading 0.25, a missed header costing its own block, the part block a recording starts in and the
  blocks before the first lock (windows already closed, the sync word by chance in a payload, blocks with no header, a
  gap), a wrong payload size, Invert, odd header
  fields, a window with no bits); the job builder's defaults and refusals; the synthetic recording's channels, each
  window against the value its side file gives.
- **The DQE lab recordings** (`test_dqelab`: the committed sample, and the full two where they are) - every header read from the bytes without the
  analysis: the app's 100 ms windows and running total are what those headers say; the BEP they give is the bit error
  rate counted in the PRN15 payload, to within a factor of two in each decade that has errors to count (down to about
  1e-6 in the full two); and the DQE channel stripped is the plain channel beside it bit for bit, through the whole fade, with Frame
  Sync's missed frames equal on both.
- **Bit errors on a PRN stream** (`test_prnbitcheck`) - `PrnBitCheck` on streams made in the test, each count worked
  beforehand or made by a bit-at-a-time reference: both sequences, the line-up at the 64th clean bit, errors alone and
  in adjacent pairs, a slip, a slip just after a window closed, inverted data and all zeros (no line-up), exactly three
  in eight wrong and one fewer, a fade that stays compared, the stream back at the same place, bits fed in pieces of
  every size; the mode through `FrameProcessor` (windows and the total, the half-wrong rule, a window with no bits,
  Invert and Derandomize, a wrong pattern failing, packets cut anywhere) and the job builder; and the recordings:
  both PRN channels of the committed PRN sample, the committed lab sample and the full two where they are, each
  against a count the test makes itself from the recording's own first bits.
- **PacketQueue** (`test_packetqueue`) - order, the bound, blocking on either side, `close()`, draining, and 20,000
  items through a small queue under a watchdog; the batched hand-off: a batch handed over when it fills, a part
  batch ahead of an `enqueue()` and at `flush()`, a batch deeper than the queue reaching a consumer that was asleep,
  and `close()` releasing a blocked flush.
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
- **StreamJob** (`test_streamjob`) - one stream's settings into a job: validation and its messages (Bits/Frame's floor
  and its ceiling, `PCMConstants::kMaxFrameLengthBits`, which only the dialogs held), the word-map sources, the
  calibration and its profiles.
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
  tables, comments, escapes, the number and boolean rules, the exact bytes written), the text encodings, and `byteOrderMark` (which marks it names, and how many bytes it needs);
  a file at the size limit and one byte over, and 200,000 sections or keys read in the time their length takes.
- **FrameSyncFile** (`test_framesyncfile`) - the pattern file both ways, Randomized and Inverted only when the file has the key.
- **CsvSeries and SeriesColumnSchema** (`test_csvseries`, `test_seriescolumnschema`) - the CSV both ways and its clock
  stamp; every column header formatted and parsed back, source qualifiers, edge cases, and 40,000 generated headers; a
  BEP column written as the BEP in scientific notation and read back to its axis place; the column limit; and
  `saturate` with the stamps and the export of a time no clock has (1e300 s, a NaN).
- **PhasedArrayLog** (`test_phasedarraylog`) - an antenna's SNR log: the ISO 8601 UTC time (leap years, a month's and a day's ends,
  what is refused), three series a stream, skipped and empty rows, several units, midnight and a year's end, a mark, the two kinds of CSV
  told apart by their headers, the column and unit limits, and the committed 30-stream sample (`av_snr_log.csv`).
- **SeriesBuild** (`test_seriesbuild`) - a stream's series (a DQM/DQE stream's BEP at its axis place and its estimated
  bit errors), the shared time base across sources, imported streams' order.
- **ChartGeometry** (`test_chartgeometry`) - the envelope, band, transforms and ticks, against the code they replaced
  over thousands of generated series and views (but for time ticks under a second apart, held there to the round
  fractions of a second instead), and worked by hand; a series' index, every run of a short series and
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
  reaching the job) and a host built before revision 5; a channel's info at its 24 bytes again (revision 9); a Bit
  Error Rate stream (its rate and counted bit errors, its settings reaching the job) and a host built before
  revision 10, which gives no pattern and is refused.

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
byte against the core (`FormatsTests`, `PhasedArrayLogTests` for an antenna's log); the BEP axis's reading (`BepAxisTests`); Strip DQM/DQE
Header through the binding (`StripRunTests`: a channel's sync word and payload size reach the core, the reports come
back in the request's order, a refused request throws before anything runs, a failure leaves no file); loading the DLL (`LibraryTests`, `IsolatedLoadTests` in a child process, the
suite's one skip); `eng\check_release_core.ps1`, the package script's refusal of a Debug core, run on real import lists and on the
built cores (`ReleaseCoreGuardTests`); `eng\check_publish_lock.ps1`, the package script's refusal of a publish that restored a
package the committed lock files do not name (changed contents, another version, an unnamed package, the wrong section,
nothing to compare), with the lock files, `Directory.Build.props` and the package script read (`PackageLockTests`);
`eng\check_release_hashes.ps1`, the weekly check of the published releases, given a
replaced, added and removed file, a moved and a deleted tag, a deleted and an unrecorded release, a file without a digest,
nothing to compare and a list that does not parse, with the committed list and the workflow read (`ReleaseHashesTests`);
who signed the package's files, the mitigations of the Release core with each one cleared in turn, the pinned WiX, the
one package source, the weekly advisories, and the release's smoke runs expecting today's answer (`ReleaseTrustTests`); `eng\mutants_reanchor.ps1` on trees of its own, each case one the repository's history
had (a re-indent re-anchored, a deleted line, added lines moved with the re-indent, rewritten and repeated text left, a list's
quotes, byte order mark and every other byte kept), and on the repository's own lists (`MutantReanchorTests`); `ChartGeometryTests`, `ReceiverParamsTests`, `SeriesTests`, `ArenaTests`, `HandleTests` (a handle released once, when it is disposed and the last call or lease using it has
returned; a Dispose while another thread waits on a run, and a run disposed from its own callback, which still reports its end and is
released afterwards), `ObserverBridgeTests` (which thread is inside a callback, nested and after a throw); and `TempFilesTests`, the
helper every test cleans up and reads back through, which waits out a virus scanner's moment's hold.
The managed tests that read the process's private memory before and after a loop are all in `ProcessMemoryTests`, whose
`ProcessMemoryCollection` runs alone: the number is the whole process's, so another test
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
  `StreamSetupViewModelTests`, `ConfigureStreamsTests`, `StreamWindowsTests`; `BerSetupTests` (the Bit Error Rate
  dialog as a view model and a window, Apply to all among its rows, and the whole path on the PRN sample, a stream of each
  pattern); `DqeSetupTests` (the DQM/DQE dialog as a
  view model and a window, the Mode list, Apply to all among DQM/DQE rows, and the whole path on the synthetic DQE
  recording, from Open to its BEP plotted); `CalibrationDialogTests` (Extract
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
  rebuilds them, the zoom rule, chips, menu, keys, the time axis's labels (to the millisecond on a 2 s view, none
  drawn over another, the last always drawn), read from the controls and from rendered frames) and
  `ChartPromptWindowTests` (each prompt's window: OK answers, Cancel does not), `BepAxisTests` (a DQM/DQE stream on the
  plot: the error-rate axis's ticks, labels, title and gutter, the views and V through them, the readout, the legends'
  titles, a batch's image names and the CSV round trip; and, with a measured rate: lock on the right on its own scale
  and limits, back on the left with the rates hidden, SNR's scale outside it, a window with no bit errors, and one
  channel's lock and rate in two colors), `PlotSourcesTests` (the recordings' names, the one shown, the list and the next id, and what removing some does, on their own), and `RemoveFileTests` (Remove Files: a recording's series, name and CSV columns go and the others stay, several checked go in one redraw, the checklist's Select All, count, OK label and scrolling long list, what is refitted, the notice that keeps Save Template honest, the title that follows, what the dialog starts on, and elapsed zero moving up to the first sample left even when an imported time is not a number).
- **Files:** `ExportImportTests` (seven runs' CSVs byte for byte against recorded exports, v2.14.2's cells on the sample grid, the image pixel by pixel, Import
  CSV, two exports stacked and a batch's several recordings added beside one already there), `PhasedArrayImportTests` (each layout recognized from the file with no question, a file of neither one error, an antenna's log as 90 series read H, V and C, and none of it exported),
  `TemplateTests` and `TemplateBatchTests` (v2.x's templates byte for byte, the batch and its exports, named apart and keeping each file's colors, Apply Template with the core missing),
  `StripHeaderTests` (Strip DQM/DQE Header: a row a PCM channel, none checked, the standard's sync word and payload
  size; the default output; each problem holding Strip; Browse; the window and the
  offer; then the command on the synthetic recording: the file, the log's lines, the offer declined and taken, Cancel
  deleting the partial file, and a canceled dialog or an unreadable recording writing nothing),
  `ImportedDataKeptTests` (opening a recording keeps what was imported and what was processed before, each run numbered apart, an import named for its file and added beside the run) and
  `OpenStacksTests` (Open on a plot that shows something: the plot kept, the new recording beside it, names told apart, a failed or canceled open changes nothing, an empty plot is where one starts).
- **The shell:** `ShellTests` (title bar, menu, Recent Files, keys, drag and drop, the sidebar and its divider, themes, Help), `StatusBarTests` (the bar's place, color and hairline, its marks, its trimming), `MenuStyleTests` (no icons, the accent row and white text, the dimmed shortcut, the row height and inset), `DialogAnatomyTests`
  (every window kind's footer band, padding, button widths and spacing, accent and cancel, in both themes; a status text following the theme), `SurroundingsTests`
  (what the application does not take from around it: the core's DLL and the DLL search, a file on another machine, a
  name that rewrites the line it is in), `PreferencesTests`
  (the preferences file, v2.x's INI file left unread, and each file dialog, the main window's and Configure Streams', starting
  where it was last used, never moved by another nor by a file that failed, else where the one it follows was),
  `MainWindowStartupTests`, `TitleBarThemeTests` (the title bar following the theme where Avalonia does not make it: the request
  Windows is given on a real window, which Windows versions need it, and windows left alone), `AccessibleNamesTests` (every control a person
  operates, in every window and in the windows filled with rows, has a name a screen reader can say, and no two in a window share one).
- **The layers:** `LayerTests` reads every model, view model and service type as compiled, its methods' code
  included. It fails on a model that reaches a view model, a service, a view or `Platform`; on a view model or service
  that reaches a view or `Platform`; on a view that reaches `Platform`; on any model, view model or service that reaches
  an Avalonia type other than `Color`; and on a type in `Services` that is not an interface.
- **The manual:** `ManualFiguresTests` renders every figure and checks each caption's claims. The BEP plot's two
  figures are rendered from the 5 Mbps DQE lab recording's two channels (a real link, not the synthetic recording's made-up
  values: the user's decision of 2026-12-20), so that test skips without it, CI included. A re-render is the same, byte for
  byte in the pixels, but for one level of color in three pixels at a checkbox's edge in the receiver tree's figure: the run log's
  racing lines and its percentages and seconds are set in one order and wording before each capture (`Steady`, which
  the class tests), the progress bar is drawn at 70 %, and the chevrons are at rest (`AtRest`).
- **The build and the release:** `VersionTests`, `VersionBuildTests`, `ManifestTests` (the exe's manifest, this
  test host on the UTF-8 code page too, and the project compiling it in for a Native AOT publish), `ThirdPartyNoticesTests`,
  `SbomTests` (each component and file the SBOM must list, and every reference in it resolved), `PackageLicenseTests`, `LicenseBuildTests`, `IconTests` (the icon's sizes, its images in the built exe, and every
  window showing it).
- **The soak:** `SoakTests`, explicit, run by `eng\run_soak.ps1` (above).

## Additional Resources

- [Avalonia documentation](https://docs.avaloniaui.net/)
- [IRIG 106 Chapter 10 Standard](https://www.irig106.org/)
