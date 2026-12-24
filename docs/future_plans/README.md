# Future plans

Scratch space for work that is scoped but not yet started, before it graduates into
a user story in `docs/guide.md` (the improvement plan it once fed is finished, and kept
in `docs/records/IMPROVEMENT_PLAN.md`). Anything substantial
gets its own file here plus a paragraph in this index; smaller items can live as a
section below until they earn one.

**Nothing here is committed to a version or a schedule.**

When an initiative ships, **delete its plan file** and add a row to the table at the
bottom. The shipped behavior is documented by the code, the user manual, and whatever
docs the work updated; a stale plan describing a *proposal* that no longer matches
what was built is worse than no plan at all.

## Open items

Add an entry here when something is scoped and not yet started, and give it its own file
once it needs more than a paragraph. An empty list is the normal resting state, not a
prompt to invent work.

- **Version 4.0: data quality from DQM/DQE** ([`v4-dqm-dqe.md`](v4-dqm-dqe.md)). A third kind of analysis beside Frame
  Sync and Receiver SNR: the bit error probability a receiver reports in IRIG 106 Data Quality Encapsulation frames
  (Chapter 2, Appendix 2-G), for links whose frame sync is not known. The plan holds what the standard defines, the
  user's decisions (three Mode entries with a dialog each, BEP on an error-rate axis with a running total of estimated
  bit errors, a missed header counted as the worst value, the two kinds of test data, a File menu command that
  writes a recording without the DQE headers), the phases, and what the lab recordings show. All seven
  phases are built and on main, unreleased; the release waited for a lab recording to validate them (the user,
  2026-12-21), and the first two (2026-12-22) read as they should.
- **Version 4.0: bit errors counted on a PRN stream** ([`v4-prn-bit-errors.md`](v4-prn-bit-errors.md)). A stream that
  carries PRN11 or PRN15 compared bit for bit with the sequence, for a measured bit error rate beside Frame Sync Lock
  and the receiver's BEP. A prototype counted the lab recordings' errors exactly at about 20% more processing time; the
  plan holds its findings, the user's decisions (its own Mode entry, Bit Error Rate; Frame Sync renamed Frame Sync
  Lock Rate; bits that cannot be compared counted half wrong; version 4.0 waits for it; BEP and BER on the left axis with Frame
  Sync Lock and SNR on the right), a proposed design and the
  phases. The core, the plot's side and the dialog are built (2026-12-23), with its
  figure, its soak runs and its user story (US12.0).

---

## Shipped

Plan files deleted on landing; this table is the pointer to where each one's real
documentation lived when it landed. Its paths are of their day, like the changelog's: `scripts\` is now `eng\`,
`resources\` is `assets\`, and the Qt sources and packaging (`include/view`, `PlotWidget`, `deploy/build_release.ps1`)
were deleted in v3.

| Initiative | Landed in | Documented in |
| --- | --- | --- |
| Version 3.8: the handoff for a session on the Windows machine (PR #450's verdicts, the sweep's open candidates, the release steps) | PRs #450-#460; released in v3.8.0 | `docs/changelog.md` (v3.8.0: each PR's findings, the user's decisions, verdicts and baselines). The handoff file was deleted in the release PR |
| One rule for "the same stream" on the plot (`PlotSeries.Stream`, `StreamId`), and an antenna stream's own name worked out once (`PlotViewModel.GroupOwnName`) | PR #450; released in v3.8.0 | `docs/changelog.md` (v3.8.0), `docs/guide.md` (US4.0, US10.0, the architecture's Customize View), `src/TmDq.App/ViewModels/Plot/PlotSeries.cs`, `eng/mutants/plot-sources.json`, `series-colors.json`, `phased-array-import.json`. Both open choices were answered from the code: the label stays in the identity (one run can process a channel twice under two labels), and an antenna log names its streams in its header |
| The file dialogs' folders, the rest of #446: Configure Streams' four dialogs in `FileDialogFolders`, every folder remembered only once its file was used, Save Template and the batch's template following each other, the batch's output folder given in full | PR #450; released in v3.8.0 | `docs/changelog.md` (v3.8.0), `docs/guide.md` (US1.0, US1.1, Preferences), `src/TmDq.App/Models/Settings/DialogFolders.cs`, `eng/mutants/file-dialog-folders.json`. The user chose the four answers the plan left open (each kind of file its own folder, Load in the shipped folder until used, on success, the templates following each other) |
| v3.5.1: a deep dive after v3.5.0 (the codebase and the documents read for efficiencies, loose ends and stale text; faster test suites and kept-mutant run) | PRs #414-#417; released in v3.5.1 | `docs/changelog.md` (v3.5.1: each PR's findings, verdicts and baselines), `eng\mutants_affected.ps1`, `docs/guide.md`. The plan file was deleted after the release, which had missed it |
| Move off Qt to Avalonia 12 on .NET 10 (the hybrid: the native core behind a C ABI, the UI in C#) | PRs #170-#249; released in v3.0.0 | `docs/claude.md` (architecture), `docs/changelog.md` (v3.0.0 and every plan step), `docs/records/parity.md` and `docs/records/soak.md`. The plan and the assessment were deleted on landing, as this index asks |
| Switch the toolchain from MinGW to MSVC | PR #40 | `CLAUDE.md`, `docs/claude.md`, `scripts/env.ps1`, `deploy/build_release.ps1` |
| Move CI to a self-hosted runner | PR #41, #42 | [`docs/records/ci_runner.md`](../records/ci_runner.md), `.github/workflows/ci.yml` |
| Ship sample `.ch10` files for CI | PR #41 | as above — self-hosting delivered it; small fixtures are committed, the full-size recording lives on the runner |
| Upgrade to Qt 6.11.1 | PR #53 | `scripts/env.ps1` + `.github/workflows/ci.yml` (`QT_VERSION`). Clean: 0 warnings, 341/0/1. NOTE the shipped v2.8.0 binaries were built on 6.10.3, so the next release needs a NEW version number - do not repackage 2.8.0 |
| Replace QCustomPlot with first-party charting | PR #55, #56, #57 | `include/view/tmchart.h`, `src/view/tmchart.cpp`, `tests/tst_tmchart.cpp`. Engine -> swap -> delete, so each step was revertible. Fixed a latent bug on the way: PDF export silently dropped the legend |
| Keyboard shortcuts for the plot | PR #54 | `docs/claude.md` (US4.1), `resources/usermanual.html` section 8. Widget-scoped in `PlotWidget::keyPressEvent`, not application-wide |
| Gate warnings in test code too | PR #50 | `.github/workflows/ci.yml` - one gate over both build logs |
| MSVC-flavored clangd config | PR #40 (found already done) | `docs/claude.md` -> clangd / IntelliSense; `scripts/gen_compile_flags.py`. Verified with `clangd --check` across QCustomPlot / Win32 / irig106 / test TUs: 0 errors |
| Speed up CI with a parallel build (`jom`) | PR #48 | `scripts/env.ps1` (`TMDQ_MAKE`), [`../records/ci_runner.md`](../records/ci_runner.md) - CI run 286s -> 93s |
| Simplify the plot window | PR #43 | `docs/claude.md` (US4.0 / US4.1), `resources/usermanual.html` §3 |
| Make the remaining plot shortcuts visible in the context menu | PR #71 | `PlotWidget::buildContextMenu`. `(V)` in the View Mode submenu title (Qt will not draw a shortcut on a submenu); new top-level **Reset View** carrying `R`, which is also the menu's only single-action equivalent of the on-chart Reset View chip. Both were tooltips, which discover nothing |
| Hide a Y axis when nothing is plotted against it | PR #68 | `include/view/tmchart.h` (`setLeftAxisVisible`/`setRightAxisVisible`), `PlotViewModel::hasVisibleLeftAxisSeries`/`hasVisibleRightAxisSeries`, `PlotWidget::updateAxisVisibility`. Keys on **visible** series. Rendering the reclaimed layout also caught the first X tick label clipping off the left edge |
| A comprehensive, task-oriented user manual | PR #75-#85, released in v2.10.0 | `docs/manual/walkthroughs.html` (the five walkthroughs), `scripts/build_manual.ps1` (figure registry + crop validation), `scripts/embed_manual_images.py` (one document object -> both manuals), `deploy/tmDataQualityAnalyzer.iss` (`fullmanual` task). Walkthrough headings carry no numbers and cross-references are anchors: the embedder numbers them and shifts the reference sections, so the same prose is correct in a manual that has the walkthroughs and one that does not. Registering a capture only validates its crop - it does not place it, and 8 of 23 sat in the repo and in neither manual until that was cross-checked |
| Settings on upgrade: correct US8.0 to describe what ships | v2.14.2 | `docs/claude.md` (US8.0), `UserGuide.txt` ("Your settings files, and what an upgrade does to them"). Two criteria claimed a `new_x.toml` merge that was never built - no `[Code]` section in the `.iss`, no merge logic anywhere - so they are replaced by the guarantee that is real: a settings file is never overwritten, and any file an earlier version wrote stays readable because every reader supplies its own default for a key the file lacks. That reader tolerance is named in the criteria, because it is load-bearing rather than incidental. Confirmed on a clean machine by `deploy/sandbox/`: a first run wrote nothing under `settings\` and no registry key |
