# Version 4.0: bit errors counted on a PRN stream

**Status:** planning (started 2026-12-22, the user: "Plan it for 4.0"). A prototype measured what it costs and how well
it counts. Nothing is built for release. Every decision asked of the user is made (Decided, below).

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
- **When a stretch stops being compared** is the design's to settle in phase 1: the copy stays lined up through bit
  errors, however many, so "cannot be compared" needs a rule (so many words in a row near half wrong, say) that a
  deep fade does not trip. The lab recordings' fade, one bit in twenty wrong, must stay compared throughout.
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

To settle when it is built:

- how a window with no bit errors is drawn (at its floor, or at the top of the axis);
- the running totals' views: Accumulated Missed Frames as today, and whether Estimated Bit Errors (from BEP) and
  Accumulated Bit Errors (counted) share one view;
- where the second right-hand scale sits, and which of the two the readout and the grid follow.

## Phases

1. **Core.** `PrnBitCheck` (both sequences, line-up, slip, a stream that never lines up, the last part word), the mode
   in `FrameProcessor`, the job builder's refusals, the ABI's next revision and the binding. Held to an independent
   count on the committed lab sample (PRN15 with errors) and to zero errors on the committed PRN sample (PRN11 and
   PRN15, clean).
2. **Results.** Metric types, series, the axis and the view, CSV export and import, with the axes as the user decides
   them.
3. **Dialog.** The Mode entry, its dialog, templates, Apply to all (the `add-stream-setting` checklist), and Frame
   Sync's entry renamed.
4. **Documents and guards.** A user story (the user owns its text), both manuals and a figure (measured bit errors
   beside BEP on the lab recording), soak runs, mutation lists, and the throughput guard run again.

## Open decisions

None. What is left to settle when each part is built is listed with it.
