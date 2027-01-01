---
name: code-cleanup
description: >-
  Run a whole-codebase cleanup sweep of tmDataQualityAnalyzer: find orphaned/dead code (unreferenced
  functions, classes, files, includes, constants), readability and naming-convention drift, MVVM
  layering violations, and documentation that has fallen out of sync with the code (the test catalog
  in docs/guide.md, User Story acceptance criteria). Use this WHENEVER the user asks for a "code
  cleanup", "cleanup pass", "find dead code", "check for orphans", "tidy up the codebase", "look for duplication
  or inconsistencies", or wants a periodic health check of the project as a whole, and BEFORE EVERY RELEASE
  (cut-release's Step 0) — as opposed to reviewing one change, which is tm-code-review's job. It has two
  passes: the whole tree, and everything that changed since the last release, which is where duplication
  and inconsistency creep in. The main hazard is false positives — several things in this codebase look
  orphaned but are deliberately kept (see ExportCsv in PlotViewModel and its partner LoadCsv /
  LoadCsvAsync, the CSV import's matched pair, kept together) — so this skill's first move is always checking
  docs/guide.md and the project's auto-loaded MEMORY.md for a documented reason before flagging
  anything as dead.
---

# Code Cleanup Sweep — tmDataQualityAnalyzer

This is a **whole-codebase** pass, not a diff review — run it periodically, when asked for a
cleanup, and **before every release** (it is Step 0 of **cut-release**), not automatically before
every commit (that's **tm-code-review**, which is diff-scoped and catches this project's domain-invariant
bugs). The two are complementary: tm-code-review asks "did this change break something," this skill asks
"does the whole tree still look like it was written on purpose."

It has two passes, and a release needs both:

- **The whole tree**: orphans, convention drift, layering, stale docs (the sections below).
- **Everything since the last release** (`git diff v<last>..main -- src tests eng deploy`): read it as one
  body of work, not PR by PR. Each PR was reviewed alone; what none of those reviews could see is what the PRs
  did to each other. Before v3.6.1 every finding came from this pass, and none from the whole-tree one.

## Before flagging anything: check for a documented reason

**The single biggest risk here is a false positive**, because "no caller found by grep" and "dead"
are not the same thing in this codebase. The case that taught it (in the v2.x application, deleted in plan
step 6.1): `PlotViewModel::loadCsvFile()` had no production call site and looked deletable, but it was the
symmetric partner of the live `exportCsv()`, its signals drove the loading overlay, and ~20 test cases used
it as a fixture. Deleting it would have looked like a harmless cleanup and removed real, deliberate
coverage. Cases like it are recorded in this project's memory so they don't get re-discovered and
re-broken.

Before flagging a function, class, file, or constant as unused:

1. **Search `docs/guide.md`.** The Architecture/Component sections document a number of
   intentionally-kept, low-call-count paths and explain *why* they exist.
2. **Search the auto-loaded `MEMORY.md`** (this session's persistent project memory, described in
   `.claude/CLAUDE.md`'s "Memory" section). Design decisions and prior review remediation live
   here, not just in the code — the `loadCsvFile` case above is exactly this.
3. **Check whether it's a test-only symbol.** A helper called only from the test projects
   (`tests/core`, `tests/*.Tests`) is not orphaned — it's doing its job. Grep them
   explicitly rather than trusting a search of the product code alone.
4. **Check for uses no C# or C++ call site shows.** A property or command bound by name in `.axaml`
   (`{Binding Name}`), an ABI export reached by P/Invoke (`Interop/Native.cs`), and a test discovered by its
   attribute all look unreferenced to a plain grep for a call. (The toolkit's source generators are not used
   here: a view model's properties and commands are written out, so they are in the source.)

If none of the four account for it, it's a real candidate — but report it as "no caller found in
the product or the tests, and no documented reason in `.claude/CLAUDE.md`/`MEMORY.md`" rather than a flat
"unused," so the user can correct you if there's context you're missing (a downstream consumer, a
planned feature, an in-progress branch).

## What's off-limits

`third_party/irig106/**` is third-party and protected — never edit it, and never flag it for cleanup even if
something in it looks dead, unused, or oddly styled by this project's conventions. It is maintained
upstream; this project's job is to wrap it, not tidy it. (See `.claude/CLAUDE.md` "Hard rules".)

## Finding orphaned code

This is naturally a broad sweep across `src/` (the core in `src/core`, the .NET projects beside it) and `tests/` — if you're running it as an
agent, consider delegating the initial grep pass to an Explore agent rather than doing dozens of
searches inline.

**Files**: cross-check what's on disk against what's actually built. `NativeProjectTests` already fails on
a `.cpp` the native projects do not list; a header in `src/core/include/` that nothing includes is dead weight it
cannot see. The .NET projects compile every `.cs` under their folder, so a dead C# file still builds:
look for types nothing uses.

**Functions/classes/constants**: grep the symbol name across the whole tree and count
non-declaration hits. One hit (the declaration) or hits only inside its own `.cpp` means nothing
outside calls it — check for a documented reason (above) before flagging. The constants namespaces
in `constants.h` (`PCMConstants`, `TimeConstants`, `ReceiverConstants`, `SettingsConstants`, `ChartConstants`, ...) are worth a pass on their own: the
v2.8.0 cleanup found ~20 unreferenced constants and 37 unused includes that had accumulated over
time, so this class of drift is real and recurring here, not hypothetical.

**Unused includes**: a header pulled in but nothing from it referenced in that translation unit.
`clangd --check=<file>` (see `docs/guide.md` → clangd / IntelliSense) can surface some of this
directly, once `compile_flags.txt` is regenerated and current.

## Duplication and inconsistency (the pass since the last release)

Read the files the release changed most, whole, and look for:

- **One rule written several ways.** "Is this metric the one the left axis shows" was spelled four ways in two
  files before `PlotViewModel.ShownInView` held it. Search for the idea, not the text: the copies never match a grep.
- **A repeated ending or preamble.** Three methods ended with the same four lines that an existing method
  (`CommitAppearance`) already was.
- **Twin types.** Two classes carrying the same fields, property and check, differing in a variable's name. If the
  names differ only because a mutant list needed each line to be unique, that is the sign: fold them and one mutant
  guards both.
- **Duplicated markup.** The same control written out twice in an `.axaml` with a dozen attributes each, where a
  style holds them once. A class on one copy and not the other means a style was meant and never written.
- **Repeated literals and fallbacks**: a color's RGB typed twice, the same `?? new X(0, 0, 0)` three times.
- **A field plus a property that only tests read**: one property with a private setter.
- **One word meaning two things** in neighboring methods (`shift` was "how far the data moved" in one and "where
  the import starts" in the next).
- **Sibling paths that should behave alike.** When a feature changed one of a pair (a run and an import, export and
  import, open and batch), read its partner: the feature usually belongs in both, and the partner often still does
  something the feature made wrong. v3.6.0 kept a zoomed window on both paths; only the import still cleared
  the zoom history and the readout's pin.

A behavior difference found this way is a finding for the user, not a cleanup to apply: say what each path does
and let them choose.

## Routine checks: each stays at zero, or every hit has its reason

Cheap searches, run every release. All were clean at v3.6.1; the point is to notice the first one that is not.

- **Markers**: `git grep -nE '\b(TODO|FIXME|HACK|XXX)\b' -- src tests eng deploy` finds nothing. A note about a real
  risk goes in `docs/future_plans/` or an issue, not a comment.
- **Skipped tests**: the only tests that do not run are the soak's explicit cases and the throughput benchmark
  (and the probe `IsolatedLoadTests` runs in a child process). A new `Skip =`, `Explicit = true` or
  `doctest::skip` needs its reason beside it, and the baselines in `.claude/CLAUDE.md` say how many.
- **Suppressions**: every `SuppressMessage`, `#pragma warning disable`, `NOLINT` and every rule switched off in
  `.editorconfig` has its reason beside it (the project's rule). Read the reasons: one that names code since
  deleted or a bug since fixed is a suppression to remove.
- **Debug output and probes**: no `Console.Write`, `Debug.Write`, `printf` or `std::cout` in `src` that is not the
  application's own output, no `C:\tmp` path or `look.png` left in a test (verify-ui-change's probes).
- **Commented-out code**: delete it; git has it. A comment explains, it does not store.
- **Switches nothing reads**: a `TMDQ_*` environment variable, a preference key or an MSI property that is set or
  documented and no longer read (and the reverse: read, and documented nowhere).
- **Packages**: `dotnet list package --vulnerable --include-transitive`, then `--deprecated`, each on its own (the
  flags cannot be combined), naming a `.csproj` each time: over `tmdq.sln` the `.vcxproj` projects stop it.
  An upgrade it calls for goes in a PR of its own, never in the cleanup.

## Language and naming

- **The C# shapes `docs/guide.md` asks for** (Coding Conventions, C#): a constructor that only stores its arguments
  is a primary constructor with `readonly` fields, and a backing field only its property touches is `field`. A
  storing-only constructor written out, or a `_x` field only its own property reads, is drift.
- **American English everywhere** the project writes: identifiers, comments, docs, UI text, scripts, mutant
  notes (color, canceled, license, center, behavior, gray). The exceptions are text that is not ours or is history:
  `third_party/**`, the earlier entries of `docs/changelog.md` and `docs/records/**`, earlier releases' notes,
  and a pattern that must match someone else's spelling (the `LICENCE` file-name regex in
  `eng/gen_third_party_notices.ps1`). A quick check:
  `git grep -niE 'colour|cancell(ed|ing)|licence|centre|behaviour|grey|[a-z]isation|[a-z]ised\b' -- . ':!third_party' ':!docs/changelog.md' ':!docs/records' ':!deploy/RELEASENOTES.txt'`.
- **User-visible text says one thing one way**: a menu item, its dialog's title, its tooltip and the manual use
  the same words and the same spelling.
- **File names follow their folder's convention**: `eng/mutants/*.json` are lower-case with hyphens,
  `eng/*.ps1` and `eng/*.py` lower-case with underscores, MSBuild files PascalCase, test files `<Subject>Tests.cs`
  in the folder of what they test. A rename moves every reference with it; search for the old name afterwards.
- **Kept for a tool we no longer use?** The dead-code checks cannot see this: `tmdq_core.vcxproj` listed every header
  for Visual Studio's Solution Explorer long after the project moved to VS Code, with a test to keep the list
  honest. Ask of each list, generated file and ignore rule which tool reads it, and whether that tool is still used.

## Readability and coding-standard drift

Don't restate the rules here — `docs/guide.md`'s **Coding Conventions** section (naming, the `m_`
prefix, include ordering, the working method) is the single source of truth, and copying it into this
skill risks the copy going stale while the real rules move on. Read it, then check the tree against
it:

- Naming: PascalCase classes, `kPascalCase` constants in namespaces, `m_`-prefixed snake_case
  members, camelCase methods — flag drift; don't silently mass-rename if the pattern turns out
  to be widespread, since that's a bigger conversation than a cleanup sweep.
- Include ordering in the core (Google C++ style) — mechanical, safe to note file-by-file.
- **MVVM layering**: views (`src/TmDq.App/Views`) hold no rules — look for code-behind that computes
  rather than displays; view models reach no Avalonia control; the core knows no UI at all, and the
  presentation state is C# while the data and file formats are the core's (plan decision D3). This
  project is explicit about the boundary (see `docs/guide.md` Architecture section), and a leak here
  is worth flagging even without an accompanying functional bug.

## Stale documentation

`docs/guide.md` describes the codebase in prose, and prose drifts silently in a way code doesn't
(nothing fails to compile when a comment goes stale). Two spots worth checking every sweep:

- **The Test Suites catalog.** Compare its list of suites and coverage claims against the test files
  actually there (`tests/core/test_*.cpp`, `tests/*.Tests/*Tests.cs`). A suite renamed, extended, or
  removed without updating its one-paragraph description is silent drift that compounds over
  releases.
- **User Story acceptance criteria.** Spot-check a story or two against the behavior it actually
  describes, especially in areas that saw recent changes. A `[x]` next to something the code no
  longer does is worse than an open item, because nothing signals it needs attention.

This is a sampling check, not a line-by-line re-audit of every story on every sweep — use judgment
about which areas have seen recent churn and are most likely to have drifted.

## Reporting findings

Group by category (User-visible inconsistencies / Duplication / Dead code / Routine checks / Language & naming /
Readability & convention drift / MVVM layering / Stale docs), the ones a user would notice first. For
each: **file:line** (or just the filename, for a whole orphaned file), what you found, your
confidence that it's actually unused (say explicitly whether you checked `.claude/CLAUDE.md`/`MEMORY.md`),
and a concrete suggested fix. List real findings only — an empty category is a fine result, not a
failure to find something.

**This sweep proposes; it doesn't delete.** Deletions, renames, and doc rewrites need the user's
go-ahead before you apply them. Present findings, let the user pick what to act on, then apply only
those: look at what a deletion removes before removing it, as everywhere else in this project.

## After applying any fix

Deleting a file or a symbol changes what compiles. Run the **build-and-test** skill afterward — a
green full suite (0 warnings, 0 failed) is the bar here, same as for any other change.

**A fold is a behavior change until a mutant says otherwise.** Folding three copies of a refresh into one call
showed that no test checked a run telling the chart its series had arrived: the mutant that removed the call
survived the whole app suite. So for each fold, add a mutant that takes the folded call (or the shared rule) out,
in the list that already guards that code, and add the test when it survives. Re-anchor every kept mutant the edit
moved in the same change: `RepoFilesTests` (managed suite) names each one whose old text is no longer in its file
exactly once, `eng\mutants_reanchor.ps1 -Apply` re-anchors the ones that were only re-indented (a fold rewrites
most of what it touches, which stays yours), and `eng\mutants_affected.ps1` names the lists the change reaches.

**Traps when the edits are scripted** (a sweep across many files):

- Keep each file's own line endings and bytes; compare line counts before and after (a pure substitution adds
  and removes the same number of lines).
- Never load and re-save a mutant list as JSON: it rewrites every line's formatting. Edit the text.
- A backslash typed through a shell heredoc becomes a control character (`\n` a newline): build it with
  `chr(92)` and scan the result for control bytes.
- A mutant's id must be unique within its list; `eng\mutate.ps1` refuses the whole list otherwise, and a
  filtered log shows that as silence, not as a failure.
- A re-rendered figure that differs is not noise until measured: count the differing pixels and where they are.
  A handful at a checkbox's edge, a level or two apart, is the known antialiasing noise; anything else is a change.
