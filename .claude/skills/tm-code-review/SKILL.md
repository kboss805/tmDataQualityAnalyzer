---
name: tm-code-review
description: >-
  Review changes to the tmDataQualityAnalyzer codebase for correctness, security, and quality, with
  the project-specific domain invariants a generic reviewer cannot know. Use this WHENEVER you are
  reviewing a diff, a commit, or a file in this repo, or before committing/opening a PR — including
  when the user says "review this", "check my changes", "is this safe?", "did I break an invariant?",
  or asks about code quality of telemetry processing, frame-sync, SNR calibration, the C/irig106
  interop, or the TOML config boundaries. It layers the frame-sync, calibration, threading, and
  protected-file rules of THIS project on top of a general correctness/security pass so review catches
  the silent domain bugs (mis-calibrated SNR, double-counted missed frames, widened TOML round-trips,
  edited third-party libs) that have actually bitten this project before.
---

# Project Code Review — tmDataQualityAnalyzer

This skill reviews changes the way a maintainer of *this* codebase would. Run a general correctness +
security + quality pass, then explicitly check the project invariants below — they are where real
bugs hide and where a generic reviewer is blind.

## How to run it

1. Get the diff under review. Default to the working tree / current branch vs `main`:
   `git diff main...HEAD` and `git status`. If the user named files or a PR, scope to those.
2. Read each changed file with enough surrounding context to judge it — not just the hunk.
3. For broader, adversarially-verified correctness coverage you can also invoke the native
   `/code-review` skill; this skill is the project-aware layer that complements it. It supersedes the
   ad-hoc generic review prompts this project used before, which targeted web concerns like SQL/XSS
   that don't apply to a desktop app.
4. Report findings grouped by severity (Critical / High / Medium / Low). For each: **file:line**,
   **what's wrong**, **why it matters here**, **concrete fix**. List real issues only — do not pad.

## Protected files — a hard stop

`third_party/irig106/**` is third-party and MUST NOT be modified. If the diff
touches them, that is a Critical finding on its own: the fix belongs in the core that wraps it
(`chapter10reader.cpp`, `ch10packetreader.cpp`, `frameprocessor.cpp`). Flag it and
stop endorsing the change until it moves.

A pull request from a fork that touches `.claude/`, `.vscode/`, `.github/`, `eng/` or `deploy/` is read on GitHub, not
checked out: those files run, or are followed as instructions, once the branch is open on this machine.

## Visual and layout changes

**Visual/layout changes need more than a read-through.** If the diff touches control sizes,
spacing, styles, the themes or the plot's drawing, the test suite asserts little about it — use the
**verify-ui-change** skill (render it AND measure the controls) rather than reasoning from the code.

## Domain invariants to verify (the high-value checks)

### SNR / calibration path (`frameprocessor.cpp`, `calibrationextractor.cpp`, `stepdetector.cpp`)

- **Average raw first, then calibrate.** Within an output window the code accumulates *raw counts*
  (`ScanState::channel_sums`) and applies calibration once to the windowed mean in
  `recordTimeSample()`. Reject any change that calibrates per-sample then averages —
  `mean(interpolate(raw))` biases every non-linear plateau off its true step. See `docs/snr_logic.md` §3.
- **The extractor must mirror the main run exactly.** A calibration extraction run must use the same
  word map and every raw-count-affecting flag as the real run (`isRandomized`, `isInverted`, sync
  pattern/mask, frame geometry) — only `slope=1.0 / scale=0.0 / profile cleared` and the data-rate
  clock differ. A divergence silently mis-keys or mis-scales every profile. This has bitten the
  project twice (word-map off-by-one; missing `isInverted`). Both resolve the word map through
  `resolveReceiverWordMap` and the flags through `applyAcquisition`; a word-map rule written anywhere else is a
  finding. See `docs/snr_logic.md` §4.2.
- **Out-of-range interpolation clamps, never extrapolates** — readings past the calibrated range peg
  to the nearest end-step dB (`interpolateCalibration()`), so an out-of-cal receiver reads the
  ceiling/floor instead of diverging per channel.
- **Empty window emits 0.0**, never a divide-by-zero or a calibrated meaningless average
  (`n_samples == 0`).

### Frame-sync / lock path (`frameprocessor.cpp`)

- **Lock % is a bit-span quantity**, not `time × bitrate`: `valid_bits_in_window /
  total_bits_in_window`. Time only delimits the averaging window. Don't reintroduce a data-rate
  dependency into the numerator/denominator. See `docs/framesync_logic.md` §6.
- **Off-phase sync matches are rejected while locked** — a sync match that isn't at the exact frame
  boundary is counted for diagnostics but must leave frame-collection state intact, or PRN data
  re-introduces the spiky 98–100% lock artifact.
- **Missed-frame accounting must not double-count.** Windows that contain real bits already counted
  their misses bit-by-bit (the rollover at `minor_frame_bit_count > bits_in_frame`); only a genuine
  recording gap (no bits at all) extrapolates from the expected data rate. Watch any edit to
  `FrameProcessor::closeElapsedWindows`, where that guard lives: it was added to fix a real bias on
  long-frame streams.
- **Missed frames are monotonic** and counted over the whole recording. They are a loss-of-lock
  event count, NOT a bit-level/BER metric.

### DQM/DQE, Bit Error Rate and Strip (`frameprocessor.cpp`, `dqe.cpp`, `prnbitcheck.cpp`, `dqestrip.cpp`)

- **A DQE window's value is the mean of its blocks' BEP**, never of their DQM (the opposite of SNR's rule), and a
  missed block counts as 0.5.
- **Only DQM/DQE waits for a second header before it locks** and holds the block grid through a missed one; the part
  block a recording starts in counts for nothing (`settleDqeStart`). The receiver makes the header, so RF loss reads as
  a low DQM and a missed header means bits lost after the receiver. Frame Sync's locking must not change with it.
- **Bit Error Rate counts a bit it cannot compare as half an error**, and bits before the first line-up as nothing.
  The stream is compared with a copy of the sequence, not each bit with its own two earlier bits.
- **Strip keeps the timing:** once a header is found it cuts every expected place, damaged or not (misses never end
  the lock), and each packet keeps its time tag. The recording is never its own output, and a cancel or failure removes
  only the strip's own work files: a file already of the output's name stays until the strip is whole.

### TOML config boundaries (`framesyncfile.cpp`, `Models/Streams/StreamFiles.cs`)

- **Frame-sync Load/Save round-trips** the sync pattern, sync mask, words/frame and the two
  **stream-format flags** (`Inverted`, `Randomized`): they describe the recording's PCM code format,
  like the pattern itself. `Data Rate` and `Sample Rate` are per-session operator inputs and stay out.
  Do not widen `readFrameSyncFile`/`writeFrameSyncFile` (the core) or the setup dialog's Load/Save
  (`StreamFiles`) past that. See the TOML boundary invariant in `.claude/CLAUDE.md`.
- Calibration profiles are **session-only** and never serialized to disk.

### Threading / lifecycle (`pipelinerunner.cpp`, `ch10packetreader.cpp`, `packetqueue.h`)

- One `Ch10PacketReader` thread reads the file **once** and routes packets to bounded per-stream
  queues; one `FrameProcessor` worker per stream consumes concurrently. Don't reintroduce per-worker
  file opens (the old 4× I/O bug).
- **irig106 setup and close are serialized:** anything that opens or closes a recording holds `lockIrig106Setup()`
  (`irig106lock.h`) for the whole setup and for the close. Reading from an open handle needs no lock. The decoded
  TMATS is the reader's to free; a struct zeroed before a decode orphans the old tree.
- Abort must stay cooperative and deadlock-free: workers/reader check `m_abort_requested`
  (`memory_order_relaxed`) and queues must be closed so no thread blocks forever on enqueue/dequeue.
- `PacketItem::payload` is a `PacketPayload`, a shared, read-only `std::vector<uint8_t>` that every
  stream's queue receives without a copy; a worker that swaps, inverts or derandomizes copies it into
  its own buffer first. Verify any new mutate-in-place path works on that copy, never the shared bytes.

### C / irig106 interop (`ch10packetreader.cpp`, `chapter10reader.cpp`)

- Validate at the trust boundary: read a track number through `tmatswalk::trackNumber` (malformed or
  negative: skipped), check `ulDataLen > data_offset` before pointer arithmetic, and read packet data through
  `ch10setup::readPacketData` (refuses a packet over `kMaxPacketBufferSize` and contradicting lengths, catches
  `bad_alloc`). New parsing code must keep these guards.
- Anything the C layer allocates needs an owner that gives it back: `Ch10PacketReader`'s PCM attributes are a
  `ChannelInfo::pcm` (its deleter calls `FreeOutputBuffers_PcmF1` before the delete). Flag any leak or double-free.
- No C++ exceptions may propagate across the C boundary.

## General pass (still do this)

Correctness/edge cases (off-by-one, overflow in the bit math — note `uint64_t` shift registers and
`UINT64_MAX` sentinels), input validation, ownership across the ABI (every handle freed once: the C
functions' `*_free`, the binding's `IDisposable`), threading (the core reports on its own threads; the app
posts to the UI thread), naming and
convention adherence (`docs/guide.md` "Coding Conventions"), and DRY against the single-source
helpers (`FrameSetup::buildDefaultReceiverMap`, `receivernames::channelPrefix`, `receivernames::receiverParameterName`).

## After review

If asked to fix, apply the changes and re-verify with the **build-and-test** skill (a green full
suite is the bar). Security-sensitive interop changes also warrant the native `/security-review`.
