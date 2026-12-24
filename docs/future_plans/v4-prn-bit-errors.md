# Version 4.0: bit errors counted on a PRN stream

**Status:** phases 1 (Core), 2 (Results) and 3 (Dialog) are built (2026-12-23; as built, below): a stream can be run as
Bit Error Rate from Configure Streams to the plot and the CSV. Phase 4 is the user story (US12.0), the figure, the soak
runs and the throughput guard (Phase 4 as built, below). Planning
started 2026-12-22 (the user: "Plan it for 4.0"), and a prototype measured what it costs and how well it counts. Every
decision asked of the user is made (Decided, below).

## Decided (the user, 2026-12-22)

- **It is its own entry in the Mode drop-down, named Bit Error Rate**, with its own dialog.
- **The Frame Sync entry is renamed Frame Sync Lock Rate.**
- **The drop-down's order:** Frame Sync Lock Rate, Bit Error Rate, DQM/DQE, SNR ("the original dropdown can be Frame
  Sync Lock Rate. This dropdown can be Bit Error Rate, and then the rest").
- **Bits that cannot be compared count as half wrong** (rate 0.5), as a missed DQE block does: a stretch where the
  stream stops obeying the rule (no signal) reads at the bottom of the plot, not as a gap. The bits before a
  recording's first line-up are the exception proposed with it and count for nothing, so that a clean recording's
  first window is not falsely bad (the DQM/DQE first window, fixed in #518).

## Why

PRN11 and PRN15 are known sequences, so every bit of a stream that carries one can be checked. That gives a
**measured** bit error rate, where the application has two indirect measures today:

- **Frame Sync Lock** sees only the 32-bit sync word, about 0.1% of a PRN15 frame. On the 5 Mbps lab recording it stayed
  at 100% for most of a minute while the bit error rate was already rising.
- **DQM/DQE** is the receiver's estimate. On the lab recordings it is within 2% over a whole recording and reads low by
  up to 1.7 times between 1e-4 and 1e-6.

A count of real bit errors is the reference both are judged by. It works only on a link that carries PRN (a test
setup), never on mission data.

## The sequences

Each bit is the sum (XOR) of two earlier bits. Both rules are confirmed on recordings in `tests\data`.

| | Polynomial | Each bit is the XOR of the bits | Period | Confirmed on |
| --- | --- | --- | --- | --- |
| PRN11 | x^11 + x^9 + 1 | 9 and 11 back | 2,047 | `prn_testfile, sample.ch10`, channel 15 |
| PRN15 | x^15 + x^14 + 1 | 14 and 15 back | 32,767 | the same file's channel 13, and both lab recordings |

- **Version 4.0 waits for it** ("4.0 waits"): one release with the four modes, and the rename lands once.

- **The axes: with BEP or BER plotted, the error rates take the left axis and Frame Sync Lock and SNR the right**
  ("Layout B"); with neither, Frame Sync Lock is on the left and SNR on the right as before (The axes, below).
- **Lock is not converted to a bit error rate.** A view that did so was added to the plan and withdrawn the same day.

## What the prototype found (2026-12-22)

The prototype is a header (`prncheck.h`, class `PrnBitCheck`) fed every packet in `FrameProcessor::process` after the
swap, Invert and Derandomize steps, with two test cases over the lab recordings. It is on the local branch
`proto/prn-bit-check` (not pushed, not for merging); this section holds what matters from it.

- **The simple rule is not enough.** Checking each bit against its own two earlier bits needs no alignment, and one
  wrong bit makes three mismatches. Dividing by three read **33% low** on every lab recording, because 99 to 100% of
  their errors come in adjacent pairs, and a pair makes four mismatches, not six. What a link's errors look like cannot
  be assumed, so this count is not the answer.
- **The exact method works.** A copy of the sequence is lined up wherever 64 received bits in a row obey the rule
  (they then name their own place in the sequence), and the stream is compared with it bit for bit. A clean word found
  somewhere the copy does not expect is a bit slip, and lines the copy up again.
  - Its count equals an independent count on channel 13 of both lab recordings and the committed sample: 0 different
    over 4,676,640 errors.
  - It lined up once a recording and never again: no bit slips, through a fade to one bit in twenty wrong.
- **Cost:** a Frame Sync run of the 20 Mbps recording's channel 13 (130 s, 324 MB) takes about 900 ms without the check
  and about 1,075 ms with it, **+20%**, pinned to the performance cores, three runs between +19% and +20%. The check
  alone runs at 1.9 GB/s. The code is not tuned.
- **A lead on the DQM's low reading:** if the receiver estimates the chance of one error event and each event damages
  two bits, its BEP would read up to two times low. Not verified.

## Proposed design

Each item is a proposal until the user decides it; the Mode entry and its name are decided (above).

- **The Bit Error Rate dialog** holds a pattern (PRN11 or PRN15), Invert, Derandomize and the sample period. No sync
  pattern or frame length to give.
- **The rename to Frame Sync Lock Rate** changes the entry's text wherever the drop-down's words appear: Configure
  Streams, the dialog's title if it repeats them, both manuals and their figures. A template that stores the mode by
  name must still load the old one.
- **The core:** `PrnBitCheck` becomes a class of its own with tests, run by `FrameProcessor` as a fourth `StreamMode`
  with no frame search at all. A window's value is its bit errors over its bits compared.
- **What is plotted:** the measured bit error rate on the error-rate axis it shares with DQM/DQE's BEP (The axes,
  below), and a running total, Accumulated Bit Errors. A measured rate and a receiver's estimate of the same link
  then lie on one scale.
- **When a stretch stops being compared** was the design's to settle in phase 1, and is settled (Phase 1 as built,
  below): blocks of 1,024 compared bits, and a block with three in eight or more wrong ends the comparing. The lab
  recordings' fade, one bit in twenty wrong, stays compared throughout.
- **Inverted data** never lines up. The dialog's Invert covers it; the log should say when nothing lined up and
  suggest it.
- **CSV:** two columns a stream, as DQM/DQE has, exported and imported.
- **Out of scope:** counting errors inside a DQE channel's payload in one pass. Strip DQM/DQE Header, then this mode
  on the result, does it; so does running it on the plain channel recorded beside it.

## The axes (decided: the error rates take the left)

- **With a BEP or BER series plotted:** the left axis is the error rate, one scale for both, 0.5 at the bottom and
  1e-12 at the top. Frame Sync Lock and SNR are on the right, in any combination.
- **With neither plotted:** as it has always been, Frame Sync Lock on the left and SNR on the right.
- **Nothing to choose:** the axes follow what is plotted and what Customize View leaves visible, as an empty axis
  hides today.
- **Lock and SNR both on the right** have a scale each, each with its title, not one set of numbers for both.
- **This replaces the paired axis** of DQM/DQE's phase 4 (lock % with BEP in parentheses, "50 (1e-6)", decided
  2026-12-17): `BepAxis`'s paired labels, the view's title, both manuals' figures and their tests are reworked.
  Unreleased, so no released version changes.

**Lock converted to a bit error rate was considered and withdrawn** (the user, 2026-12-22: it "doesn't really tell a
good story because it insinuates that the lock is pretty terrible"). Lock = (1 - p)^N for an N-bit sync word fits the
lab recordings (N = 32; fitted 36 to 40), but lock cannot show a rate better than one missed frame a window (2e-4 at
5 Mbps, PRN15, 1 s), so on an error-rate scale a healthy link sits at a poor-looking floor. Lock stays a percentage.

**A measured rate's floor is acceptable** (the user): one bit error a window, 1 / bits in the window; 2e-7 at 5 Mbps
and 1 s, 2e-5 at 10 ms. The receiver's BEP has none short of about 1e-12.

What was left to settle when it was built is settled (Phase 2 as built, below).

## Phases

1. **Core. Built 2026-12-23** (Phase 1 as built, below). `PrnBitCheck` (both sequences, line-up, slip, a stream
   that never lines up, the last part word), the mode in `FrameProcessor`, the job builder's refusals and the ABI's
   revision 10. Held to an independent count on the committed lab sample and on the committed PRN sample, whose two
   PRN channels turned out not to be clean. The binding's API is left to phase 2: only its struct layouts moved.
2. **Results. Built 2026-12-23** (Phase 2 as built, below). Metric types, series, the axes and the views, CSV export
   and import, and the binding's API.
3. **Dialog. Built 2026-12-23** (Phase 3 as built, below). The Mode entry, its dialog, templates, Apply to all, Frame
   Sync's entry renamed, and the manuals' text for them.
4. **Documents and guards.** A user story (the user owns its text), a manual figure (measured bit errors
   beside BEP on the lab recording), soak runs, mutation lists, and the throughput guard run again.

## Phase 1 as built (2026-12-23)

- **The pieces:** `PrnBitCheck` (`src/core/include/prnbitcheck.h`), `StreamMode::BitErrorRate` with
  `ProcessingParams::prnPattern`, a job from `buildStreamJob` (a pattern other than PRN11 or PRN15 is refused; no sync
  pattern or frame length asked for), and two series a stream, `bitErrorRate` and `countedBitErrors`, through
  `tmdq_stream_config.prn_pattern` and `tmdq_stream_info` (ABI revision 10). Invert, Derandomize, the byte swap and
  the sample period are Frame Sync's own.
- **Lining up:** where 64 bits in a row obey the rule, the last 15 (or 11) name the place. All zeros obey the rule
  and are nowhere in the sequence: they line nothing up. Inverted data never obeys it.
- **The rule for "stopped being compared":** the compared bits are taken in blocks of 1,024, counted from the
  line-up. A block with 384 or more differing (three in eight) is no better than chance, and the bits after it are
  not compared: each counts half wrong. The block that showed it stays compared, as it read. The copy goes on running
  underneath, and comparing starts again when a block of it reads below three in eight (the stream came back where it
  was) or when 64 clean bits line it up (anywhere, the same place included).
  - *Why it does not trip in a fade:* a block's errors at rate p are about 1,024 p, with a standard deviation under 20
    even when they come in adjacent pairs. At one bit in twenty that is 51 of the 384 needed; at one in four, 256. A
    stream with no signal reads 512, and one inverted in mid-recording reads half wrong after its first block, not all
    wrong.
  - A stretch never compared costs at most one block read as it was (1,024 bits, about half wrong, which is what the
    rule gives them anyway).
- **A slip** is a line-up somewhere the copy does not expect. The 64 bits that showed it were right, so what they
  were counted wrong against the copy's old place is taken back, within the open window only (a window that has closed
  keeps what it reported).
- **A window's rate** is (errors + half the bits not compared) / (bits compared + bits not compared). The bits before
  the first line-up count for nothing, so a window with nothing else in it reads 0.5 and adds nothing to the total.
- **A window with no bits** (a gap in the recording) reads 0.5 and adds half the bits it should have held (sample
  period x bit rate), once the stream has ever lined up: Frame Sync's gap rule for missed frames.
- **A stream that never lines up fails**, and the log asks whether the data is inverted or randomized, or another
  pattern. Otherwise the log's last line gives the bit errors, the bits compared and not compared, and how many times
  it lined up.
- **The committed PRN sample is not clean** (`prn_testfile, sample.ch10`), which the plan had assumed: channel 15
  (PRN11) holds 7,771 bit errors and channel 13 (PRN15) 36,532, with eight seconds missing (80 windows of 100 ms) after
  which it lines up a second time. The tests hold both to an independent count, as they do the lab recordings.
- **Checked on the lab recordings** (local): on channel 13 of both, the run's total equals a count made in the test
  with a sequence continued from the recording's own first bits, with no bit left uncompared and one line-up.
- **Left for later:** tuning. The cost has not been measured again since the prototype's +20%.

## Phase 4 as built (2026-12-24)

- **The user story** is US12.0 in `docs/guide.md`, its text approved by the user. US11.0's first criterion, which listed
  the modes, now says only that Mode offers DQM/DQE.
- **Three soak runs** (39 in all): the committed PRN sample with a stream of each pattern, and both lab recordings with
  the link counted (channel 13) beside the receiver's estimate (channel 14). Pinned once each run's total equaled the
  native suite's own count from the recording's bytes and each window's rate its step of that total over its bits.
- **Counted against estimated:** 3,941,424 against 3,908,164 at 5 Mbps (0.8% apart), 719,968 against 731,211 at 20 Mbps
  (1.6%).
- **The manual's figure** is the 5 Mbps link measured and estimated on the one axis.
- **The cost, measured:** the 20 Mbps recording's channel 13 takes 0.37 s as Bit Error Rate and 0.92 s as Frame Sync
  Lock Rate (the median of seven runs each, taken in turn, pinned to the performance cores). The prototype's +20% was the
  check beside a frame search; the mode has no frame search. The throughput guard passes: four Frame Sync streams at once
  take 1.00x the slowest alone.

## Phase 3 as built (2026-12-23)

- **The pieces:** `BerSetupViewModel` and `BerSetupWindow` (Pattern, Data Rate, Average Period, Derandomize, Invert Data,
  Apply to all), sharing `PlainSetupViewModel` with DQM/DQE's dialog; `StreamSetup.PrnPattern`, PRN15 to start;
  `StreamRules.UsesFrameSync`, false for the two modes that find their own place in a stream.
- **Data Rate is in the dialog too**, which the proposal did not list: the core needs it for a window's length, and a
  recording whose TMATS gives none could not be run without it.
- **A template** calls the mode `BitErrorRate` and keeps the pattern's number (`"ber": {"prnPattern": 15}`), on such a
  row alone. Frame Sync Lock Rate is still `FrameSyncLock` there, so templates load both ways. A template with a pattern
  there is none of reads as PRN15.
- **The rename** is the mode's: the Mode list, the setup dialog's title and Apply to all, and both manuals. What the mode
  plots keeps its words (the axis `Frame Sync Lock (%)`, Customize View's Frame Sync Lock Streams tab, the CSV's column).
- **The list's last entry reads Receiver SNR**, as it did.

## Phase 2 as built (2026-12-23)

- **The pieces:** `MetricType::BitErrorRate` and `CountedBitErrors` (ABI 5 and 6, revision 11, which the binding needs);
  the columns ` Bit Error Rate`, in scientific notation as BEP is, and ` Accumulated Bit Errors`;
  `StreamMode.BitErrorRate` and `StreamConfig.PrnPattern` in the binding; and in the plot the axes as decided above.
- **A window with no bit errors is drawn at its floor**, one error in the most bits any one window of the stream counted
  (2e-7 at 5 Mbps and 1 s), where a window with one error is. The top of the axis would claim 1e-12, which nothing
  measured. The CSV writes that floor for it too, and its total, which does not move, tells the two apart; the readout
  says `BER < 2.00e-7 (no bit errors)`. The core's own result still holds 0.
- **Estimated and counted bit errors share a view, and a scale:** they are the same quantity, and side by side they are
  the check of one on the other (on the lab recording they end within 1%). Missed frames keep their own.
- **Lock's right-hand scale is beside the plot and SNR's is outside it.** The grid is the left axis's; lock is ticked at
  the same steps of 25, so its labels sit on the grid too unless a limit is set. The readout is the nearest series, as
  before.
- **Limits go with the quantity, not the side:** a lock minimum of 98 set on the left still holds when lock moves to the
  right, where Y Axes offers Set Lock Min and Max; the error rates have their own.
- **Colors are by channel and kind.** By channel alone, one channel's lock and its bit error rate, both solid and now on
  two axes, came out in one color.

## Open decisions

None. What is left to settle when each part is built is listed with it.
