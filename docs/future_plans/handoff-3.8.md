# Handoff: version 3.8 work, from the cloud session

Written for a Claude Code session on the Windows machine, which can build and run what the cloud session could not.
**Delete this file when 3.8 ships** (or once each section is done or dropped), as the future-plans index asks of a plan.

## The short version

- **3.8 had no plan when this started** (no issues, no milestone, no future plans). Its work so far came from a
  code-cleanup sweep after v3.7.2.
- **Everything built so far is in one open PR,**
  [#450](https://github.com/kboss805/tmDataQualityAnalyzer/pull/450), on branch `claude/practical-clarke-7haczk`
  (`7e3c66d`). CI is green there.
- **The PR's mutation verdicts are run and recorded** (2026-12-07, on the Windows machine: 475 mutants, three fixed;
  the changelog's two entries have the counts). Section 1's "Next" is done; what is left of it is the merge.
- **The sweep also listed tidy-ups the user has not chosen yet.** This file is their only record: section 3.
- **The release itself (cut-release) has not started.** The version is still 3.7.2 and the changelog has an Unreleased
  section.

Order of work: (1) finish PR #450 → (2) the user picks any of section 3 → (3) cut-release.

---

## 1. PR #450: finish it

**CI on `7e3c66d`:**

| Suite | Result |
| --- | --- |
| Native | 579 test cases, 1 skipped |
| Managed | 452 passed, 1 skipped |
| App | 960 passed, 34 not run (Total 994) |

`.claude/CLAUDE.md` already records 960 / Total 994. Nobody is watching the PR: the cloud session unsubscribed and its
scheduled check-in is deleted.

### The commits

Each has an Unreleased entry in `docs/changelog.md` with the details.

1. **`2684f78` (docs only).** The sweep's documentation fixes:
   - US6.0's export folder criterion, which #446 made wrong
   - a US1.1 criterion for #446's folders
   - the `RepoFilesTests` catalog entry
   - the manual's "Save Template" wording and its calibration folder
   - `...CentredOnOneLine` renamed to `...CenteredOnOneLine`

   It also wrote two plans into `docs/future_plans/`. Both are now implemented and deleted, with rows in that folder's
   Shipped table.
2. **`d504da8`: every file dialog keeps its own folder.** The user chose these four answers:
   - each kind of file has its own folder
   - Load starts in the shipped `settings` subfolder until that kind is used
   - a folder is remembered on success only
   - Save Template and the batch's template follow each other

   The one rule is `DialogFolders` (`src/TmDq.App/Models/Settings/DialogFolders.cs`). One deviation, told to the user:
   Open counts as successful once the recording's channels are read, when it joins Recent Files. So canceling
   Configure Streams after a good open keeps the folder.
3. **`d224934`: one rule for "the same stream", and an antenna stream's own name worked out once.**
   - `PlotSeries.Stream` (`PlotStream`: recording, stream order and label) is the one rule for "the same stream".
   - `PlotSeries.StreamId` (`StreamId`: recording and stream order) is a recording's channel, which templates and the
     SNR groups key on.
   - `PlotViewModel.GroupOwnName` and `GroupName` give the Receiver SNR group's label, its starting name and its reset
     tests.

   Decided from the code:
   - **The label stays in the identity.** One run can process a channel twice under two labels: `PlotTests` runs
     CH 13 as "first" and "second".
   - **SNR groups key on `StreamId` without the label.** The test fixtures give each SNR series its own label. Real
     data gives all of a stream's SNR series one label.

   This commit also fixed d504da8's CI failure: a 122-character line in `StreamFiles.cs`.
4. **`7e3c66d` (docs only).** Records the app baseline CI confirmed.

### Next: run the mutants, fix, record

From a worktree (the script refuses the main checkout), with a green baseline first:

```powershell
git worktree add C:\tmp\pr450 claude/practical-clarke-7haczk
cd C:\tmp\pr450
powershell -ExecutionPolicy Bypass -File eng\mutants_affected.ps1 -Base main -Run
```

To rerun only some mutants:
`eng\mutate.ps1 -List eng\mutants\<list>.json -Only <id>,...`

| List | Re-anchored | Added | Removed |
| --- | --- | --- | --- |
| `file-dialog-folders.json` (also runs `CalibrationDialogTests`) | FD6–FD9, FD12, FD13, FD16, FD17 | FD22–FD42 | |
| `stream-setup-load-save.json` | L1, L5, L6, S1, S3, S4 | L7, L8, S6 | |
| `apply-template-busy.json` | B2, B4 | | |
| `plot-sources.json` | ID1, CV1, CV4, SI1–SI5 | CV5, CV6, SS1–SS5 | |
| `series-colors.json` | A9, A10 | A21 | |
| `phased-array-import.json` | I6, R17, R19, R32, R33, R34, R37, R38 | R40 | R16, R20 |

Why R16 and R20 went:
- **R16** mutated an empty-name fallback in `ReceiverGroup`. It was deleted because `GroupName` is never empty.
- **R20's case** (an antenna stream given back its log's name) no longer depends on the branch R20 flipped. R38 holds it
  now.

Handling each verdict:
- **SURVIVED:** add or tighten a test until it is caught (the `write-test` skill). Don't weaken the mutant.
- **COMPILE:** the mutant's `new` text doesn't build. An analyzer can do this as well as a plain type error: IDE0005 for
  an unused using, or an unused local. Rewrite the `new` text so it builds and still breaks the behavior its `note`
  names.
- **Nothing ran:** usually an `args` test class that matches nothing. Fix the list's `args`.

The ones written with the least certainty:
- SS1, which leans on `PlotTests.StreamsKeepTheirJobOrderAndTheViewDecidesWhichMetricIsShown`
- CV4's `with` expression
- R32 and R33, the receiver reset typed with and without the space
- the FD22–FD42 block, the largest group written blind

Recording the verdicts: both behavior entries in the changelog say "Verdicts not yet run". Replace that with the counts,
or name each fix. A test added while fixing moves the app baseline: update the entry and `.claude/CLAUDE.md` together.
Then the PR is ready to merge. Merging is the user's call.

---

## 2. Not yet checked by anyone

The project's `MEMORY.md` was not in the cloud container. The sweep's "is this deliberately kept?" check therefore looked
at `docs/guide.md`, the changelog and code comments only. Before acting on any "used only by tests" item below, check
`MEMORY.md`.

---

## 3. The sweep's other candidates: the user's call, none started

The user chose the three behavior findings (now PR #450) and the docs fixes. These were listed and not chosen. Each is
small, and each would be its own PR.

**Duplication and markup**
- **Status colors are set in five places.**
  - `StatusPaint` says it is "the one place a status becomes a color".
  - The same tokens are also set in `StreamSetupWindow`, `ConfigureStreamsWindow`, `ExtractCalibrationWindow` and
    `PromptWindows.cs` (~line 80).
  - `StatusPaint.cs` (~line 29) has a doc comment with the wrong syntax.
- **The sidebar toggle copies the title-bar button style.**
  - `MainWindow.axaml` (~131–138) repeats 11 attributes by hand.
  - The icon-font string is typed three times.
  - `ToggleButton` derives from `Button`, so one selector could hold them.
- **Layout numbers are typed twice.**
  - `MainWindow.axaml.cs` defines `LogMinWidth`, `SplitterWidth` and `SplitterReach`, and the markup repeats the numbers
    as literals.
  - Only a test reads `SplitterReach`.
- **`deploy/build_msi.ps1` (~151–224) writes the open/run/close steps for an installer query six times.**
  - Each view must also be added by hand to the `finally` list.
  - One missed keeps the MSI open, and signtool then fails with "file is being used".
- **"Exactly once" is counted two ways.**
  - `mutate.ps1` and `mutants_reanchor.ps1` skip overlapping matches.
  - `RepoFilesTests` counts them on purpose: `"aa"` in `"aaa"` is once to the scripts and twice to the test.
- **Minor:**
  - `PlotView.axaml` (~19–28) has two identical chip styles.
  - `CustomizeViewWindow.axaml` (~28) hardcodes a swatch border color that nearly disappears on the dark theme. This one
    is visual: use the `verify-ui-change` skill.
  - The file-name comparer is copied in `BatchRunner.cs` (~71) and `MainWindowViewModel.cs` (~751).

**Members only tests reach** (no written reason found; check `MEMORY.md` first)
- **Native:**
  - `ChannelData::channelCount`
  - `Chapter10Reader::getFirstPCMChannelID`
  - `AppVersion::toString`
  - `ProcessedStreamData::hasSamples`
  - `TomlDocument::arrayTables`
- **C#:** `Library.AbiVersion` and `AbiRevision`, and `ChartGeometry.Ticks` (the only caller of the export
  `tmdq_chart_ticks`). These could be `internal`.
- `tmdq_chart_geometry` has no P/Invoke on purpose (ABI compatibility). Leave it.

**Tooling and settings**
- **`.editorconfig`:**
  - The reason for switching off CA5392 in tests names "the one kernel32 import"; there are now imports in three files.
  - CA1003 and CA2227 may have nothing left to fire on. Try switching them back on with a Windows build.
- **The `code-cleanup` skill's catalog glob** `tests/*.Tests/*Tests.cs` misses every app test, since they all live in
  subfolders.
- **`.gitignore`** has rules from tools no longer used (`*.out`, ...).

**Package upgrades** (nothing flagged vulnerable or deprecated)
- **Avalonia 12.2.0 → 12.2.1** (`AvaloniaVersion` in `Directory.Packages.props`).
- **xunit.v3 3.2.2 → 4.0.4**, a major version.
- Each is its own PR. A package's license must pass `eng/check_package_licenses.ps1`; read any new license file before
  adding its hash. Transitive packages were not checked (no `dotnet` in the cloud).

---

## 4. Cutting 3.8: not started

Follow the `cut-release` skill (`.claude/skills/cut-release/SKILL.md`), in order:

- **Step 0, a cleanup pass and a manual deep dive, each its own PR.** This round's sweep was the cleanup pass, but run it
  again over whatever lands after #450.
- **Bump `AppVersion`** (`src/core/include/constants.h`, the single source), probably 3.8.0. Nowhere else.
- **Fold Unreleased** into a 3.8.0 section of `docs/changelog.md`, and write the user's "What's New"
  (`deploy/RELEASENOTES.txt`). `check_release_consistency.ps1 -ReleaseMode` refuses a release with Unreleased left.
- **Re-render the manual figures after the bump** (`eng\build_manual.ps1`). Four figures show the version, and
  `docs/manual_images/rendered-version.txt` must match.
- **At release, run the throughput guard** (`eng\run_throughput_bench.ps1`; needs the full PRN recording, which is
  gitignored) and the side-by-side soak (`eng\run_soak.ps1`). Run every mutant list (`eng\mutants_affected.ps1 -All`).
- **Unlock SimplySign, then build the package:** `deploy\build_package.ps1`.
- **Clean-machine test:** `deploy\sandbox\run_sandbox_test.ps1`. An unsigned build must be BLOCKED there.
- **Commit or tag only when asked.**

---

## Rules to keep in mind (from `.claude/CLAUDE.md`)

- **Edit the mutant lists as text.** Don't re-save them through a JSON serializer. Each `old` must occur exactly once in
  its file, which `RepoFilesTests` enforces. After moving code, run `eng\mutants_reanchor.ps1`.
- **120 characters per line in `.cs` and `.ps1` files**, also enforced by `RepoFilesTests`. This is what failed d504da8.
- **Analyzers are errors.** An unused `using` breaks the build (IDE0005), and every `cref` must resolve.
- **Every change gets a changelog entry.** `docs/guide.md` and the manual move in the same PR.
- **American English** in everything new.
- **Never edit `third_party/irig106/**`.**
- **Commit or push only when the user asks.**
