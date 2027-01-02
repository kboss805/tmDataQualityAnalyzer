# tmDataQualityAnalyzer — Claude Code guide

Windows desktop app for analyzing data quality of IRIG 106 Chapter 10 PCM telemetry: per-stream **Frame Sync
Lock** stats and **Receiver AGC/SNR**, plotted vs. time. **Avalonia 12 on .NET 10** (`src/TmDq.App`, MVVM) over a
C++20 single-reader / parallel-worker processing core built as `tmdq_core.dll` (`src/core/`: `include/`, `src/` and the C ABI in `abi/`).
v3.0.0 replaced the v2.x application; `docs/changelog.md` records the move. **Current version: 4.0.2.**

> **Full reference:** `docs/guide.md` is the canonical, detailed guide (user stories, architecture,
> conventions, test catalog); `docs/changelog.md` is the history (every release, every step of the move
> to Avalonia). Read them when you need depth. This file is the quick orientation that
> loads every session — keep it lean. It lives in `.claude/` beside the settings and skills, which
> Claude Code loads exactly as it would a root `CLAUDE.md`; the root `.gitignore` re-includes it
> (`!.claude/CLAUDE.md`), since everything else under `.claude/` is ignored.

## Build & test

Everything is in `tmdq.sln`. What the scripts share (the msbuild-and-check block, the import allow-list, the target framework, the version read) is in `eng\common.ps1`, and `eng\check_scripts.ps1` (PSScriptAnalyzer, a CI step) holds `eng\` and `deploy\` to the rules in `eng\PSScriptAnalyzerSettings.psd1`. The native scripts find MSVC themselves: they dot-source `eng\env.ps1` (which imports
`vcvars64.bat`) when `msbuild` is not on PATH; the .NET scripts need only `dotnet` (the projects find `mt.exe`
themselves). Use the **PowerShell** tool.

- **Native core DLL:** `powershell -ExecutionPolicy Bypass -File eng\build_core_dll.ps1
  [-Configuration Debug|Release] [-Rebuild]` builds `src/core/` (MSBuild) into
  `out/<config>/tmdq_core.dll`, then fails on any compiler warning or on an import outside a short
  allow-list (the C runtime, `KERNEL32`, `WS2_32`, `USER32`). CI runs it for Debug and Release. **A new core or ABI
  source goes in `src/core/tmdq_native.props`** (headers are not listed: MSBuild finds them by `#include`), which both
  native projects import with the compiler switches, so the native tests compile the very sources the DLL is made of;
  a new test file goes in `tests/core/tmdq_core_tests.vcxproj`. `NativeProjectTests` (managed suite) fails until
  every `src/core/src` source, ABI source and test file is listed. **A change that deletes or renames a header is verified only by a `-Rebuild`.**
- **Native core tests (doctest):** `powershell -ExecutionPolicy Bypass -File eng\test_native.ps1
  [-Configuration Debug|Release] [-Rebuild] [-NoBuild] [<doctest args>]` builds `tests/core`
  (MSBuild; the framework is the single header in `third_party/doctest`) with **zero warnings and imports only the allow-list**, then runs it.
  Run it **filtered** while iterating: `-tc="TomlDocument*"`. Green baseline **745 test cases** (1 skipped: the
  benchmark below; 5 without the full lab recordings, the Bit Error Rate case and the three DQE cases over them).
  **`-Sanitize`** builds and runs it under **AddressSanitizer** (into `out\<cfg>-asan`; CI's `native-asan` job,
  Release): an out-of-bounds access or a use after free stops the run at its line. Its baseline is
  **744 passed, 2 skipped** (the TMATS memory-growth case means nothing under ASan's quarantine;
  6 skipped without the full lab recordings).
  The suites read `tests/data` (committed recordings) and `tests/fixtures`; in a
  worktree, junction `tests/data` to the main checkout's or the full-recording tests have nothing to read.
  **The throughput guard:** the heavy PRN benchmark ("PipelineRunner throughput", `test_pipelinerunner.cpp`) is
  skipped unless `TMDQA_RUN_HEAVY_BENCH=1`, because it walks a 640 MB recording eleven times. At release
  `eng\run_throughput_bench.ps1` builds the native tests in Release, runs them all, then runs that case **pinned to
  the performance cores** (absolute times were bimodal ~1.9x on this hybrid CPU) and **asserts** the parallel-vs-solo
  ratios: the decommutation pipeline's only performance guard. It needs `tests/data/prn_testfile,
  full.ch10` (gitignored); the committed sample carries data for 2 of the 4 channels it times and cannot stand in.
  **Most of the uncommitted recordings were lost on 2026-12-09**; the full PRN recording came back on 2026-12-12, so
  the guard runs again (v3.8.0 shipped without it). On a machine without that recording `-SkipMissing` runs the
  native suite and reports the benchmark SKIPPED: the pipeline's speed is then not guarded, and the release notes
  say so. **Every recording a test reads is directly in `tests\data`** (the `test files` folder under it is gone).
- **Fuzzing the readers (libFuzzer + ASan):** `powershell -ExecutionPolicy Bypass -File eng\fuzz.ps1 [-Target
  toml,csv,phasedarray,ch10,calibration,stepdetect,dqeheader,tmats,csvexport,dqestrip,prncheck,dqe,ber,run,tmatsrate,tomlwrite,chart,clock] [-Seconds 300]` (two or more targets
  from `-Command`: `-File` passes them as one string) builds `tests/fuzz` (one exe, the target named by
  `TMDQ_FUZZ_TARGET`) and feeds each reader of a user's file inputs grown from `tests/fuzz/seeds/<target>`; a crash or
  hang fails it and keeps the input in `out\fuzz\crashes`. **Run it for minutes after changing a reader** (TOML, CSV
  import, antenna log, Chapter 10 open and run, calibration extraction, step detection, the DQE header, TMATS, the CSV export's round trip, the DQE header strip) or the bit error count (`dqe` and `ber` run the two workers over a recording, `run` any stream settings through the C ABI); CI's `fuzz` job only replays the seeds (`-Replay`, seconds), and `cut-release`
  runs every target for 600 s. A new reader of user files gets a target there.
- **Managed library and its tests (.NET 10):** `powershell -ExecutionPolicy Bypass -File eng\test_dotnet.ps1
  [-Configuration Debug|Release] [-NoBuild] [-RepoFilesOnly]` builds `src/TmDq.Core` (the C# binding of the DLL's C ABI) and
  `tests/TmDq.Core.Tests` (xunit v3, warnings are errors) and runs the test exe against
  `out/<config>/tmdq_core.dll` (build that first; `TMDQ_CORE_DLL` overrides). The tests run the
  committed recordings through the library and compare with numbers v2.14.2's pipeline produced. An xunit v3
  project is an executable; the build merges a UTF-8 code-page manifest into it with `mt.exe`, because the vendored
  irig106 opens files with a narrow `open()` that reads the active code page. The .NET projects find `mt.exe` in the
  Windows SDK themselves (`eng\WindowsSdkTools.targets`), so a plain `dotnet build` (VS Code's) needs no developer
  prompt. Green baseline **575 passed / 0
  failed / 1 skipped** (the skip is the probe `IsolatedLoadTests` runs in a child process). CI runs it. A run with no
  Debug core in `out\Debug` is 574 / 2: `ReleaseCoreGuardTests`' Debug case skips without one.
- **The app:** `src/TmDq.App` (Avalonia 12, CommunityToolkit.Mvvm) and `tests/TmDq.App.Tests` (xunit v3 on
  `Avalonia.Headless.XUnit`), both in `tmdq.sln`, which VS Code opens by default (`dotnet.defaultSolution`).
  `powershell -ExecutionPolicy Bypass -File eng\test_app.ps1 [-Configuration Debug|Release] [-NoBuild | -BuildOnly]` builds the
  app with its tests and runs them against `out\<cfg>\tmdq_core.dll` (build it first; `TMDQ_CORE_DLL`
  overrides). The app: Open, or a recording path on the command line, then Configure Streams and every checked stream
  processed; with `TMDQ_SMOKE_REPORT=<file>` it skips the dialog, runs the first channel with the defaults, writes one
  result line and exits. The repository's `settings/` is copied beside the exe (the app root). Its preferences are
  `%APPDATA%\tmDataQualityAnalyzer\preferences.json` (beside the exe in a `tmDataQualityAnalyzer` folder when a
  `portable` file sits there; v3.0.x imported v2.x's INI there on its first run, 3.1.0 does not): to run a dev build
  without touching yours, put a `portable` file beside it. Its manuals are `assets\usermanual.html` (compiled in) and
  `UserManual.html` (the full one, with `docs\manual\walkthroughs.html`; generated, untracked and ignored: the package script makes it), their figures rendered from the app by
  `ManualFiguresTests` into `docs\manual_images`: after a change to what a figure shows, and after every version bump (four figures show the log's version line;
  `docs\manual_images\rendered-version.txt` names the version that rendered them and the consistency check refuses another), rebuild with
  `powershell -ExecutionPolicy Bypass -File eng\build_manual.ps1` (`-NoCapture` reuses the figures: prose changes only). CI runs the
  app suite. Green baseline **1088 passed / 0 failed / 0 skipped**, and **37 not run**: the soak's 36 explicit cases and `DllSearchProbe`, which a child process runs (xunit's `Total: 1125` counts them, so
  passed is the total less 37). Without the 5 Mbps DQE lab recording, CI included, the BEP and bit error rate figures' tests skip: 1086 / 2 skipped.
  **The side-by-side soak:** `powershell -ExecutionPolicy Bypass -File eng\run_soak.ps1 [-NoBuild]
  [-Only <run>,...] [-SkipMissing]` runs every run in `tests\TmDq.App.Tests\Soak\soak.json` (`SoakTests`, explicit, one process a
  run) and fails unless each CSV export is byte for byte the manifest's `qt` blocks: v2.14.2's cells with their times on each column's sample grid (3.4.0; checked value for value against v2.14.2's own export). The four DQM/DQE runs and the three Bit Error Rate runs have an `expected` block instead (their own export, pinned once checked another way). Most
  runs read the full and local recordings under `tests\data`, which are not committed, so CI runs only the others, and a
  missing recording fails. CI runs the runs whose recordings are committed (`-Committed`, 23 of the 36). Run it after a change to processing, the plot's series or the CSV writer. With
  `-SkipMissing` a run whose recordings are not here is listed MISSING and left out, and the script warns how many:
  run it so on a machine without the full PRN-AGC recording and the DQE lab recordings (6 of 36 runs left out; the runs left still guard what
  they read). The full Safran recording, lost on 2026-12-09, is gone for good and its run was removed: the committed
  sample's runs hold Legacy Chapter 10.
  **The analyzers are on and every finding breaks the build:** `AnalysisLevel` `latest-recommended` plus the rules in
  the root `.editorconfig` (CA2000, CA1031, CA1307, CA5392 and IDE0005, an unused `using`); a rule is switched off, or a
  finding suppressed, with its reason beside it (tests have a shorter list: the `[tests/**.cs]` section).
  **Never type a version in a .csproj** (nor a package's: `Directory.Packages.props` holds those, Avalonia's as one
  `AvaloniaVersion`; **after changing one, `dotnet restore tmdq.sln` and commit the `packages.lock.json` files it
  rewrites**: they pin every package by content hash, CI restores in locked mode and fails on a stale one, and the
  package script checks the publish against them with `eng\check_publish_lock.ps1`): `Directory.Build.props` at the
  root imports
  `eng/AppVersion.props`, which reads `AppVersion`, into every .NET project, and **`Directory.Build.targets`**
  **imports `eng/PackageLicenses.targets`** (no licensed tooling; the project stays GPL-3.0): a package (transitive ones too) outside the open-source allow-list
  in `eng/check_package_licenses.ps1` fails the build, and a license *file* passes only when its SHA-256 is in that
  script's `$Reviewed` table, so read it before adding it. That script runs under Windows PowerShell 5.1 inside builds
  started from PowerShell 7, which inherits 7's `PSModulePath`: avoid cmdlets from script modules (`Get-FileHash` fails).
- **The release package:** `powershell -ExecutionPolicy Bypass -File
  deploy\build_package.ps1 [-SignCertSha1 '']` publishes with **Native AOT** (every managed assembly, the .NET runtime's
  included, compiled to machine code in our exe: no JIT, the window up in about 440 ms, a ZIP of 21 MB; so the certificate
  signs only our own code: the exe and `tmdq_core.dll`; it refuses to sign any other unsigned file). **The tests run from IL,
  so code the AOT exe cannot run passes them**: reflection-based JSON (use a `JsonSerializerContext`; its generated reader gives an init-only property with a default `default(T)` when the key is missing, so `Preferences` is settable), `Marshal.SizeOf(Type)`
  (`SizeOf<T>()`), `StackFrame.GetMethod()`. **`eng\check_aot.ps1`** (a CI step) builds with the AOT analyzers and fails
  on one (IL2026, IL3050); the publish fails on any AOT warning, and its smoke run checks the crash reporter's AOT form. A
  crash report's frames are offsets in the exe: `eng\symbolize_frames.ps1` reads them with the release's symbols ZIP. It adds the VC++ runtime DLLs `tmdq_core.dll` imports, generates `THIRD-PARTY-NOTICES.txt`
  and the release's SBOM (`eng\gen_sbom.ps1`: CycloneDX, every component and shipped file; attached to the GitHub release)
  (`eng\gen_third_party_notices.ps1`, from the publish's deps file), and builds the portable ZIP and the **MSI**
  (`deploy\tmDataQualityAnalyzer.wxs`, built by `deploy\build_msi.ps1` with WiX 6.0.2, a repo-local dotnet tool
  pinned in `dotnet-tools.json`: **per-user or per-machine** (elevated, e.g. a deployment tool: per-machine; a user without admin
  rights: per-user, no elevation; `build_msi.ps1` deletes the `MSIINSTALLPERUSER=1` WiX writes, or an elevated silent install
  would be per-user), silent switches `ASSOCIATE_CH10=0` `FULLMANUAL=0`
  `DESKTOPSHORTCUT=1`, `settings\` never overwritten or removed, and it **refuses to install beside an Inno Setup install**
  (every release before the MSI used one: no upgrade path, by the user's choice). The package script's release gate
  refuses while `docs/changelog.md` has an Unreleased section, so a build for testing is staged by hand). It runs
  `check_release_consistency.ps1 -ReleaseMode` first. **Unlock SimplySign first.** Clean-machine test under Smart App
  Control: `deploy\sandbox\run_sandbox_test.ps1 [-Setup <setup.msi>]`, which tests the newest MSI in `deploy\` (15 to 20
  minutes: each install of it waits about 2 minutes in the Sandbox) with the payload it needs by default (the portable ZIP
  beside it, `staging\unsigned`, the PRN sample, v2.14.2's setup from `deploy\` of this checkout, else `G:\My Drive\Software Releases` (`-OldSetupDir`): it is its
  GitHub release's asset, and the MSI's refusal needs a real Inno install; and two newer MSIs the runner builds for the upgrades;
  `-Payload` overrides the list, separated by semicolons because recording names contain commas; **`-Wizard` clicks through
  the wizard instead** (`deploy\wizard.wxs`, its first page ours), upgrades in each scope included: run both) (an unsigned build must
  be BLOCKED, or the pass means nothing). After closing the Sandbox window wait for `WindowsSandboxServer` to exit before
  running it again. The UTF-8 manifest is merged into every SDK host (`apphost`,
  `singlefilehost`, `apphost_publish`): patching `bin\` misses a published exe; a Native AOT publish creates no host and
  takes the assembly's resources, so for it `ApplicationManifest` compiles the manifest in.
- **Mutation check (every behavior change):** `powershell -ExecutionPolicy Bypass -File eng\mutate.ps1 -List <mutants.json>
  [-Only <id>,...] [-Parts 2 -Part <k>] [-Out <file>]`. For each exact-text mutant in a JSON list it applies the
  change, builds, runs one suite (`native`, `managed` or `app`, with the test exe's arguments) and restores the file
  byte for byte. The verdicts are CAUGHT, SURVIVED, COMPILE, or one saying nothing ran. It refuses the main checkout
  (run it from a `git worktree add C:\tmp\<name>`) and needs a green baseline first. A mutant's `expect` makes a kept
  list a regression check, and the managed suite (`RepoFilesTests`) fails when a kept mutant's `old` text is no longer
  in its file exactly once: **re-anchor the list in the change that moved the text.** `powershell -ExecutionPolicy Bypass
  -File eng\mutants_reanchor.ps1 [-List <list>,...] [-Apply]` re-anchors the ones that were only re-indented and names
  the rest, which are yours (it never guesses at rewritten text). The list format and the traps it guards are in the script's header;
  `eng\mutants\example.json` is the sample. **Keep one list per area of code** (`processing-flow.json`, `plot-sources.json`, ...):
  a change extends the list that already guards what it touches, so a later move re-anchors one list, not five.
  **Which lists a change reaches:** `powershell -ExecutionPolicy Bypass -File eng\mutants_affected.ps1 [-Base main] [-Run]
  [-Parts <n> -Part <k>]` names the lists whose mutated files (or whose test classes) the change touches, and `-Run` runs them
  in turn; a release runs every list (`-All`).

**IntelliSense:** clangd reads a generated, gitignored `compile_flags.txt` — run `py eng/gen_compile_flags.py`
after a fresh clone. **Run it inside each worktree too**: the paths are absolute, and a worktree otherwise silently
resolves headers from the main checkout while still reporting zero errors (see `docs/guide.md` → clangd /
IntelliSense).

**Toolset is pinned to Visual Studio 2022 (MSVC 14.44, v143).** `env.ps1` asks vswhere for
`[17.0,18.0)` rather than `-latest`; installing VS 2026 had silently moved every build to
MSVC 14.51 and left two compilers' objects in one tree. Override with `TMDQ_VS_RANGE`
(a vswhere range). **After changing the compiler, rebuild the core with `-Rebuild`.**

## Docs and history

- **Every change gets a changelog entry** under `### Unreleased` at the top of `docs/changelog.md`: what changed and
  why, how it was checked (the mutation check's verdicts), and any baseline that moved. `cut-release` folds it into the
  release's section, and `check_release_consistency.ps1 -ReleaseMode` refuses a release with it left.
- **`docs/guide.md`** describes the code as it is; update it in the same PR as a change it describes.
- **The manual moves with the change.** A change to what a manual says or shows (a menu item, a dialog, a default, a
  figure) updates `assets/usermanual.html` and `docs/manual/walkthroughs.html` and re-renders its figures
  (`eng\build_manual.ps1`) in the same PR, never at the release: left for later, the words drift from the figures one
  change at a time. `cut-release`'s Step 0 is the deep dive that checks the pieces still add up before a release.
- **American English** in everything the project writes (color, canceled, license, center, behavior); history files keep
  what they were written with. `code-cleanup`'s "Language and naming" has the check.
- **"plan step X.Y"** in a comment or an entry names a step of the move to Avalonia (the plan was deleted when it finished,
  in 6.5): search `docs/changelog.md` for the step's section.
- **`docs/records/`** keeps finished work as written: the parity review (each acceptance criterion and the test that
  holds it), the soak's record, the old improvement plan and the self-hosted runner's removal. Design notes for
  features that shipped are in `docs/design/`.

## Project skills (`.claude/skills/`)

`build-and-test` · `write-test` · `add-stream-setting` · `verify-ui-change` · `tm-code-review` · `cut-release` ·
`code-cleanup`. Invoke explicitly (`/build-and-test`) or let them trigger by intent.

## Hard rules

- **Never edit** `third_party/irig106/**` (third-party; deny-listed in
  `.claude/settings.json`). Adapt in the core (`chapter10reader.cpp`, `ch10packetreader.cpp`,
  `frameprocessor.cpp`, …) instead.
- **A pull request from a fork is read on GitHub, never checked out** into a session with tools, when it touches
  `.claude/`, `.vscode/`, `.github/`, `eng/` or `deploy/`: those files act, or are followed, as soon as the branch is
  open here, on the machine that signs.
- **Version is single-sourced** in `AppVersion` (`src/core/include/constants.h`); `eng/AppVersion.props`, the package
  script and the manuals read it. Never type a version anywhere else.

## Domain invariants (silent-bug territory — see `tm-code-review` skill & `docs/*_logic.md`)

- **Ch10 paths:** both readers pass irig106 the path in the process code page (`path.string()`),
  never as UTF-8 bytes - its narrow `open()` reads that code page, which the UTF-8 code-page manifest
  merged into the app (`src/TmDq.App/app.manifest`) and into all three test hosts (the shared `assets/utf8codepage.manifest`) makes UTF-8.
- **DQM/DQE:** a window's value is the mean of its blocks' BEP (a missed block 0.5), never of their DQM: the
  opposite of SNR's rule. Only this mode waits for a second header before it locks and holds the block grid through
  a missed one, and the part block a recording starts in counts for nothing (`settleDqeStart`). **The receiver makes
  the DQE header, so it is there with no signal too** (the user, 2026-12-22): RF loss reads as a low DQM, and a missed
  header means bits lost after the receiver. Frame Sync's locking is unchanged. DQE frames are
  read only as PCM Format 1 throughput, found by the sync search (the user, 2026-12-21: no PCM Format 2).
- **SNR:** average raw counts first, calibrate once per window. Out-of-range interpolation **clamps**,
  never extrapolates. The calibration extractor must mirror the main run's word map + raw-affecting
  flags exactly: both build them through `applyAcquisition` (`src/core/include/framesync.h`), so a new
  raw-affecting field goes there and nowhere else.
- **irig106 setup and close are serialized:** the vendored library keeps unlocked process-wide state (the handle
  table, the TMATS decoder's statics), so two simultaneous setups can crash. `Chapter10Reader::loadChannels`
  and `Ch10PacketReader::prepare` hold `lockIrig106Setup()` (`src/core/include/irig106lock.h`) for their whole
  setup, and a close takes it too (it gives a slot back to that table); anything new that opens or closes a
  recording must too. Reading from an open handle needs no lock. **The decoded TMATS is the reader's to free**
  (`enI106_Free_TmatsInfo` in its destructor): never zero the struct before a decode, which orphans the old tree.
- **Frame sync:** lock % is a **bit-span** quantity, not `time × bitrate`. Reject off-phase syncs
  while locked. Don't double-count missed frames (gap extrapolation only when a window has zero bits).
- **TOML boundary:** frame-sync Load/Save round-trips the sync pattern, sync mask, words/frame and
  the two **stream-format flags** (`Inverted`, `Randomized`) — they describe the recording's PCM code
  format, like the pattern itself. `Data Rate`/`Sample Rate` are per-session operator inputs and stay
  out. Calibration profiles are session-only, never serialized.

## Memory

Project memory index lives at the auto-loaded `MEMORY.md` (frame-sync fixes, calibration history,
review-remediation status). Check it for prior context before deep work.
