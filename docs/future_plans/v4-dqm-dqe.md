# Version 4.0: data quality from DQM/DQE

**Status:** planning (started 2026-12-17). Phases 1 to 7 are built: what remains waits on the lab recording (Open
questions). It is the next release: no 3.9.0 comes first.

## Why

Frame Sync Lock measures a link by how well the PCM minor-frame sync pattern holds. That needs the frame's sync
pattern and length, which are not always known. IRIG 106 gives a second measure that needs neither: a telemetry
receiver can wrap its output in **Data Quality Encapsulation (DQE)** frames, each carrying a **Data Quality Metric
(DQM)**, the receiver's own estimate of the bit error probability (BEP) of the bits in that frame. Version 4.0 adds
DQM/DQE as a third kind of analysis beside Frame Sync and Receiver SNR.

## Decided (the user, 2026-12-17 and 2026-12-18)

- The per-stream Mode drop-down in Configure Streams has **three entries: Frame Sync, DQM/DQE, SNR.** DQM/DQE is one
  entry and one analysis.
- **Each entry opens its own dialog** with only the settings that analysis needs. The single stream setup dialog of
  today is reworked into three.
- **The presentation is BEP, not the raw DQM number**, plotted over time the way Frame Sync Lock stands in for bit
  error rate today.
- No recording with DQE exists yet. The user will make one in the lab; until then the work runs on synthesized data.
- **A missed DQE header counts as zero.** When the link is unlocked the header is lost like any other bits, so the
  DQE sync word is searched for as a frame sync is. A block whose header was missed is thrown away and counted as
  DQM 0, the worst value (BEP 0.5), for that block's span (4096 bits of payload, say). The payload size therefore
  has to be known from the stream's settings: a header that is not there cannot give it.
- **Test data is of two kinds** (Phases, step 1): a small synthetic recording, and a DQE twin of the full PRN-AGC
  recording whose BEP is checked against Frame Sync Lock on the original.
- **Version 4.0 is the next release.** No 3.9.0 maintenance release comes before it.
- **A window's value is the average of its blocks' BEP, not of their DQM** (2026-12-18): the true error rate of the
  window. A partial dropout therefore reads far deeper than the same lock %: half the blocks missed reads BEP 0.25,
  near the bottom, where lock % reads 50.
- **BEP shares the left axis with lock %, aligned end to end** (2026-12-18): 0% is BEP 0.5 and 100% is BEP 1e-12.
  With both kinds plotted the tick labels read lock % with BEP in parentheses, "50 (1e-6)"; with one kind, that kind's
  numbers alone. BEP appears only when a DQM/DQE stream has been processed.
- **A DQM/DQE stream has two views, as Frame Sync has** (2026-12-18): BEP over time, and a running total of estimated
  bit errors. The total was chosen over a running average of BEP.
- **With both kinds plotted, three views** (2026-12-20): View Mode steps through Lock % / BEP, Accumulated Missed
  Frames and Accumulated Estimated Bit Errors, each running total on its own scale; with one kind plotted, two views
  as today. One view holding both totals on one scale was considered and not taken: a pass's estimated bit errors
  run to thousands where its missed frames are a handful, and one would flatten the other.
- **No DQE lock % series** (2026-12-18). The count of missed blocks goes in the stream's log line.
- **The operator enters the payload size and the DQE sync word; nothing is detected** (2026-12-18). The dialog
  starts from the IRIG defaults, 4096 bits and `FAC4`. A Detect button was decided earlier the same day and then
  withdrawn: it needs a pre-scan of the recording, and Frame Sync does not search for a frame length or a pattern
  either. Detection, for DQE and for Frame Sync alike, is an idea for a later release.
- **One drop-down, the Mode** (2026-12-18): Frame Sync, DQM/DQE, SNR. A second column for how the stream is packaged
  was considered and not wanted.
- **A window with no bits counts as BEP 0.5** (2026-12-18), as Frame Sync records 0% lock there.
- **No stripping inside the analysis** (2026-12-18). The only strip is the File menu command's standalone file:
  Frame Sync and SNR on DQE data are run on that stripped recording, as on any other. (Stripping in memory was put
  after 4.0, then in 4.0 as its last phase, then dropped the same day for this.)
- **4.0 writes a recording without the DQE headers** (2026-12-18): a command under the File menu, "Strip DQM/DQE
  Header" or the like, that takes a recording and writes a new Chapter 10 file holding the raw stream. The lab
  records with DQE; its customers often have no use for the headers. It is planned after the analysis work above.

## What the standard defines

IRIG 106 Chapter 2, Appendix 2-G (first in 106-17; read in 106-17, -19, -20, -22 and -23, quotes checked in 106-23).

### The DQE frame

"The block format is equivalent to a fixed-length PCM frame."

| Field | Bits | Content |
| --- | --- | --- |
| SW | 16 | Sync word, always `0xFAC4` |
| RSV | 12 | Reserved, zero |
| VER | 4 | 0 = 106-17, 1 = 106-22 |
| DQM | 16 | The metric, below |
| PAYLOAD | 1024 to 16,384 | The data bits, any multiple of 32 |

- The header is 48 bits, most significant bit first.
- **Payload size is the only setting the standard gives.** Its defaults: 4096 bits; 3200 with STC; the code's
  information block (1024 or 4096) with LDPC.
- The payload size is **not in the header**. A reader of a raw stream knows it by agreement or measures it from the
  spacing of the sync words.
- The stream's bit rate rises by (N + 48) / N for a payload of N bits: about 1.2% at 4096, 4.7% at 1024.
- "Any bit manipulation should be done prior to placing the data into the PAYLOAD field without affecting the 48 bits
  of header encapsulation. Examples of bit manipulation are inversion and de-randomization." So the header is never
  randomized, and the payload is normally derandomized and polarity-corrected already. It is a "should": a randomized
  payload is possible.
- The standard says nothing about how the payload lines up with the PCM minor frames inside it (treat it as
  unaligned), about sync acquisition, or about what a receiver sends with no signal.

### The DQM

- LR = BEP / (1 - BEP).
- DQM = floor(-log10(LR) x 65536 / 12), capped at 65535 (106-22 and later; earlier editions round, a difference of
  one count at most).
- Inverse: LR = 10^(-12 x DQM / 65536), BEP = LR / (1 + LR).
- 0 is a BEP of 0.5; 65535 is 1e-12 or better. 32767 is 1e-6.
- One value per frame: the "average quality of the data bits in the payload" of that frame. The payload size is
  therefore also the metric's update interval (N / bit rate).
- The standard "does not define how the telemetry receiver performs BEP estimates": accuracy is the vendor's.

### In a Chapter 10 recording

Two forms, and the app should read both.

1. **PCM Data, Format 2 (data type `0x0A`, "DQE PCM")**, Chapter 11 section 11.2.2.3, added in 106-19.
   - The packet body is whole DQE frames: "frame-aligned within the PCM Format 2 packets". No sync search is needed.
   - The channel-specific data word carries the **payload size** (bits 15-0), the LDPC rate and block size (bits
     19-16, 23-20), STC (bit 24) and the alignment mode (bit 25: 0 = 16-bit, 1 = 32-bit, which inserts 16 zero
     padding bits after the sync word).
   - TMATS names it: `R-x\PDTF-n` = 2 ("DQM/DQE"), Chapter 9, 106-22 and later.
2. **PCM Data, Format 1, throughput.** A recorder that does not know DQE records the stream as ordinary PCM at the
   raised rate. This is an inference, not from the standard. Here the reader searches for `0xFAC4` and needs the
   payload size from the user or from measuring the sync spacing.

## What the code has today

- **The sync search fits as it is.** `FrameProcessor::scanBits` takes any pattern up to 64 bits with a mask and any
  frame length in bits. `FAC4`, mask `FFFF`, frame N + 48 bits locks on a DQE stream.
- **The DQM is a word the scan already reaches.** Words are 16 bits; after the sync word, word 0 is RSV+VER and
  word 1 is the DQM. Receiver SNR reads words the same way (in lock, at a boundary-aligned sync, with a whole frame).
- **The reader takes only PCM Format 1** (`ch10packetreader.cpp`), and the vendored irig106 has no Format 2. The
  constant and the channel-specific word are read in our core: `third_party/irig106` is not edited.
- **Channels come from TMATS only** (`Chapter10Reader::loadChannels`): whether a Format 2 channel is listed today, and
  how `PDTF` is read, is to be checked.
- **There are two stream modes in three places** (core `StreamMode`, the ABI's `tmdq_stream_mode`, C# `StreamMode`)
  and **three metric types in three places** (SNR, lock, missed frames).
- **The chart has two linear Y axes** (left: lock % or missed frames; right: SNR). There is no log axis.
- **Receiver SNR and Frame Sync on a DQE-wrapped stream lose lock**: the 48-bit headers shift every minor frame.

## Design

Marked **(decided)** where the user chose it; the rest are proposals to confirm one at a time.

### Processing

- A third stream mode, DQM/DQE, in the core, the ABI (append-only: revision 5) and the binding.
- **Format 1 input:** the existing scan with the DQE pattern and frame length. Derandomize is off for the search (the
  header is never randomized). Invert stays available: at least one receiver inverts the header with the data, giving
  `0x053B`.
- **Format 2 input:** frames are cut by position, and the sync word is checked at each one. The 32-bit alignment
  mode's padding is skipped.
- **A missed header (decided):** a block whose sync word is not where the frame length puts it is thrown away and
  counted as DQM 0 (BEP 0.5) for its span. The scan already works this way for a minor frame: running past the frame
  length counts a missed frame and drops lock, and every further frame length out of lock counts another. Each of
  those is one block at DQM 0. Bits read out of lock are never taken as a DQM.
- **Payload size (decided):** a setting of the stream, since a missed header cannot give it. On Format 2 the
  packet's channel-specific word supplies the setting's value.
- **Per frame:** DQM to BEP by the inverse above. Frames with a nonzero RSV or an unknown VER are counted for the log.
- **Per window (decided): the mean of the frames' BEP, not of their DQM.** A mean of DQM is a geometric mean of BEP
  and hides the bad frames; the mean of BEP is the window's expected error rate, and the running total of errors
  agrees with it. This is the opposite of the SNR rule (raw counts averaged first, calibrated once) and the guide's
  domain invariants have to say so.

  | A window's blocks | Mean of BEP (decided) | Mean of DQM (not used) |
  | --- | --- | --- |
  | Half perfect, half missed | 0.25 (about 4% of the axis) | 1e-6 (50%) |
  | 99% perfect, 1% missed | 0.005 (about 19%) | about 1.3e-12 (99%) |

  So BEP and lock % share the axis's ends and direction, but a partial dropout reads much deeper as BEP than as
  lock %. The manual says so beside the axis.
  A missed block enters the mean as BEP 0.5, so a window of missed blocks reads 0.5, the worst the axis shows.
- **A window with no bits (decided):** a gap between packets records BEP 0.5 for the window, where Frame Sync
  records 0% lock, so the two agree across the same dropout. The running total adds half the bits the window should
  have held at the data rate, as Frame Sync adds the frames it should have held to Accumulated Missed Frames.
- **Payload size on Format 1:** entered, default 4096. Limits as the standard's: 1024 to 16,384 in steps of 32.
- **The sync word (decided):** entered like the payload size, default `FAC4`. The operator is taken to know what
  the receiver was set to, as with a Frame Sync pattern.
- **No detection in 4.0 (decided).** A wrong payload size finds no second header where one is expected, and the
  whole stream reads BEP 0.5. The stream's log line has to say so plainly (headers found against blocks expected),
  since nothing else will. Measuring the sync spacing to find the payload size is left for a later release.

### Results

- **BEP over time (decided)**, one series per stream, named and exported like the lock series. It is the
  counterpart of Lock %.
- **Accumulated estimated bit errors (decided):** a running total over the pass, each block's BEP times its payload
  bits. A missed block adds half its payload (BEP 0.5), and so does each block a window with no bits should have
  held. It is the counterpart of Accumulated Missed Frames: a count that only climbs, shown as the left axis's second
  view with its own scale, switched as Missed Frames is today.
- **No DQE lock % series (decided).** A missed header already shows in both views, as a dip to 0.5 and as a jump in
  the total. The count of missed blocks goes in the stream's log line with the frame totals.
- **The axis (decided): BEP is drawn on the lock % axis.** The DQM is already a linear count of the exponent, so a
  BEP value sits at -log10(BEP / (1 - BEP)) / 12 of the axis's height, which is DQM / 65536:

  | Lock % position | BEP |
  | --- | --- |
  | 100 | 1e-12 |
  | 75 | 1e-9 |
  | 50 | 1e-6 |
  | 25 | 1e-3 |
  | 0 | 0.5 |

  Grid lines at steps of 25 are round for both, and a missed header lands where 0% lock does. The series is drawn on
  the 0 to 100 axis that exists; only the labels' text changes, so there is no log axis to build.
- **The tick labels (decided):**
  - both kinds plotted: lock % with BEP in parentheses, "50 (1e-6)", and a title that names both;
  - only Frame Sync plotted: the labels of today;
  - only BEP plotted: the BEP numbers alone, titled BEP.
- **The positions align; the meanings do not.** A stream at 50% lock is not a stream at BEP 1e-6: the two share a
  top, a bottom and a direction. The manual says so where it shows the axis.
- BEP, its labels and the total's view appear only when a DQM/DQE stream has been processed.
- New metric types (core, ABI, C#), the series builder, CSV column suffixes with the import parser's classification,
  the Customize View tab, the legend and the smoke report.

### Dialogs (decided: three entries, a dialog each)

- **Frame Sync (decided: as today):** pattern, mask, bits per frame, Load/Save, data rate, average period,
  Derandomize, Invert. Nothing about DQE.
- **SNR (decided: as today):** the same frame-sync fields (SNR words are read only in lock) and the receiver group.
  Nothing about DQE.
- **DQM/DQE (decided, 2026-12-18):**

  | Control | Behavior |
  | --- | --- |
  | Sync word | Entered, default `FAC4`, the standard's |
  | Payload Size (bits) | Entered, default 4096, 1024 to 16,384 in steps of 32; from the packet on Format 2 |
  | Data Rate (Mbps) | As today: blank uses the recording's own rate |
  | Average Period | As today: 10 ms, 100 ms or 1 s |
  | Invert | As today, for a receiver that inverts the header with the data |
  | Apply to all | As today, to the other DQM/DQE streams |

  Left out: Derandomize (the header is never randomized), the Frame Sync pattern, mask and bits per frame, and
  Load and Save to a TOML file (there are two settings to keep, and templates carry a stream's settings).
- Templates gain the mode; Apply to all, readiness and the problem list follow the mode.
- A channel TMATS marks `PDTF` = 2 defaults to DQM/DQE.

### A recording without the headers (decided, in 4.0, the last phase)

A File menu command takes a recording made with DQE and writes a new Chapter 10 file with the 48-bit headers
removed: the stream as it was before the receiver wrapped it. It has two uses:

- **For a customer** who has no use for the DQM: the lab records with DQE and hands over the raw stream.
- **For Frame Sync and SNR on DQE data (decided):** the work is done in two steps. The recording is processed as
  DQM/DQE, which gives BEP for the whole file. Then it is stripped to a new file, and Frame Sync or SNR is run on
  that file as on any recording. Nothing is stripped inside an analysis, so those two modes and their dialogs never
  hear of DQE, and the calibration extractor is not touched. The two files plot together on one chart, as several
  files do today.

How it works:

- It writes a file and analyzes nothing.
- It is the inverse of phase 1's generator, which wraps a stream in DQE. The two share one Chapter 10 packet writer
  (headers, lengths, checksums), so that writer belongs in the core, not in the test tools.
- The headers are found as the analysis finds them: by position on Format 2, by the sync search on Format 1 with
  the sync word and payload size as entered. A stretch with no headers at the start (a recorder running before the
  telemetry comes up) is no different from one in the middle: no pass over the file comes first.
- **The time tags are kept as recorded.** Every packet keeps its own tag and loses only the header bits it held, so
  a stripped packet is a little shorter and nothing is recomputed. Only the bit rate stated in the file changes, by
  N / (N + 48), so that a bit's time inside a packet is still right.
- It removes headers and nothing else: a payload that is still randomized stays so, and Frame Sync's Derandomize
  handles it on the stripped file. The header is outside the randomization (the receiver adds it after the
  transmitter's randomizing, and Appendix 2-G keeps bit manipulation out of the 48 header bits).
- **The output's packets (decided, 2026-12-18): ordinary PCM, Format 1, throughput.** Every Chapter 10 reader
  handles it, the app's Frame Sync and SNR included.
  - A channel recorded as DQE packets (Format 2) becomes Format 1: its packets change type as well as losing the
    headers. Format 2 is defined as holding DQE frames, so a stripped one cannot stay Format 2.
  - The TMATS is updated to match: the DQE marker (`R-x\PDTF-n`) is removed and the stated bit rate falls by
    N / (N + 48), so the file describes what it holds.
  - Every other channel, time included, is copied as it is.
- **A missed header (decided, 2026-12-18): cut by spacing.** DQE blocks are a fixed length, so one damaged header
  does not move the next.
  - On Format 2 every header is cut where the packet layout puts it, damaged or not.
  - On Format 1, once the sync search has locked, a block whose sync word is not where the payload size puts it is
    still cut there: 48 bits come out at the expected place.
  - Once lock is lost (several misses in a row, as in dead air), the bits are copied through unchanged until the
    sync word is found again. How many misses in a row end it is set when the phase is scoped; the analysis drops
    lock at the first, but the strip has a reason to wait: with the block length fixed, the expected place is
    almost always the right one. Nothing is dropped, so the stripped file covers the same time as the original.
  - **Scoped (the user, 2026-12-20): follow the spacing.** "My main goal is to keep the timing synchronized, so
    whatever we need to do to keep the timing synchronized and provide the most accurate data is what I'm looking
    for." So no number of misses ends the lock: every expected place is cut, a stretch of dead air included. The
    spacing moves only to a sync word confirmed off it (three headers a block apart) within half a block, or a payload
    early (a dropped header). The stretch before the first header is cut backward on the same spacing, as far back as
    256 blocks. Bits are copied while unlocked only before the first header is found (past those 256 blocks) or on a
    channel with none.
  - The report gives the headers cut, how many of those were cut by spacing alone, and the bits copied through
    while unlocked.
- **Which channels (decided, 2026-12-18): a checkbox list.** The command lists the recording's PCM channels with a
  checkbox each, as Configure Streams does. A channel whose packets are marked DQE (Format 2) starts checked; the
  rest start unchecked, since a DQE stream recorded as Format 1 often carries no marker. One run strips every checked
  channel into one output file; an unchecked channel is copied as it is.
- **What it asks and reports (decided, 2026-12-18).**
  - File > Strip DQM/DQE Header... picks the recording, then opens one dialog: the channel checkbox list, each row
    with its Sync word (default `FAC4`) and Payload Size (default 4096; on Format 2 filled from the packet); the
    output file, by default the recording's name with `_stripped` added, beside it, with Browse; Strip and Cancel.
  - While it runs: a progress bar with Cancel. A canceled run deletes its partial file.
  - When done: a log line per channel (headers cut, how many by spacing alone, bits copied through while unlocked)
    and the output file's path, with an offer to open the stripped file for analysis.

### Time (decided: nothing to align)

Every packet is time-tagged, so a DQE block's BEP falls at its time as a frame's lock does: the DQM/DQE analysis
handles time exactly as Frame Sync does. The one place the rate shows is inside a packet, where a bit's time is the
packet's tag plus its position times the bit period. A DQE stream runs (N + 48) / N faster than its payload, so a
stated rate that is the payload's puts a bit off by about 1.2% of one packet's length: a fraction of a millisecond
that starts again at every packet. The Data Rate field corrects it, as today.

## Phases

Each is one PR or a small bundle, in this order.

1. **Test data (decided: two kinds). Done (2026-12-18).** A generator that wraps a recording's PCM in DQE, in both
   forms.
   - **A small synthetic recording**, committed: a known DQM in every block, chosen headers corrupted or dropped,
     payload sizes at the limits, inverted polarity. Every number the pipeline should give is known beforehand. It
     holds both forms (a Format 1 channel and a Format 2 channel), so phase 3's reader is tested from the start.
   - **A DQE twin of `tests\data\prn_agc_testfile, full.ch10`** (4.6 GB, local, not committed): the real PCM bits
     as 4096-bit payloads, and every packet keeps its time tag and gains the header bits, the stated bit rate rising
     to match (about 1.2%). **Format 1 only (decided, 2026-12-18):** phase 2 runs on Format 1, which is fully
     defined, while Format 2's byte order waits on the lab recording, and one twin is about 4.7 GB rather than two.
     The generator refuses `--format 2` until the lab file settles the order; a Format 2 twin is then a small
     change and one run.
   - **Each block's DQM, the two-state rule (decided, 2026-12-18).** The generator runs the Frame Sync scan on the
     original (PRN15, 32,767-bit frames) and reads, block by block, whether every bit of the block was in lock:
     - all of the block's bits in lock: a good header with **DQM 43690 (BEP 1e-8)**, one fixed value;
     - any of its bits out of lock: the header is **damaged**, so the analysis finds none there and counts the
       block as missed (BEP 0.5).

     Alongside the twin it writes a side file listing each block's time and DQM (or "missed"), from which the check
     computes the expected window values on its own. A good value varied with the recording's AGC was considered
     and not taken: it proves nothing more about the pipeline and would tie the twin to the SNR calibration. The
     small synthetic recording covers a spread of DQM values instead.
   - **How the twin is checked (follows from the mean of BEP):** not by overlaying the two curves, which differ in
     depth by design. Each window's BEP is computed independently from the DQM values the generator wrote and
     compared with the app's, and every dip in Frame Sync Lock on the original falls in the same windows as a dip
     in BEP on the twin.
   - **Where the generator lives (decided, 2026-12-18): a native tool, `tests/tools/dqegen`**, built from the core's
     own sources (listed through `tmdq_native.props` as the native tests are), outside `tmdq.sln` as the fuzzer is.
     - The two-state rule comes from the real Frame Sync scan, so "in lock" means what the app says it means.
     - The Chapter 10 packet writer it uses is new core code, the one phase 7's strip command writes with, so
       phase 1 tests it early. It gets native tests of its own (headers, lengths, checksums read back by the
       existing readers).
     - The small synthetic recording is made by the tool once and committed under `tests\data`. A native test
       makes it again and compares it byte for byte, so the tool cannot drift unnoticed.
     - The twin is made on demand by `eng\make_dqe_twin.ps1` into `tests\data` and never committed, like the full
       PRN recording; a test that reads it skips when it is missing.
     - A Python script in `eng\` was considered and not taken: it would need its own Frame Sync scan and Chapter 10
       writer, two copies of hard code to keep in step.
   - The twin proves the pipeline (the generator, the header search, missed counted as zero, DQM to BEP, the
     averaging, the plot). It does not prove the physics: the lab recording does that.
   - **As built:** the core gained `dqe` (the header and the DQM's conversion) and `ch10packetwriter`; the synthetic
     recording is `tests\data\dqe_synthetic.ch10` (634 KB: channels 2 to 5 Format 1 at 500 kbps with payloads 4096,
     1024, 16,384 and an inverted 4096, channel 6 Format 2 with its byte order provisional, 2 s each, a time channel)
     with `dqe_synthetic.blocks.csv`; the twin of the PRN-AGC recording is 4.86 GB, channel 11's 693,834 blocks,
     690,832 of them wholly in lock and 3,002 damaged, its rate 700,000 to 708,203 bps.
   - **A twin of DQM/DQE streams only (the user, 2026-12-20):** "I'd like the twin to truly be a DQM/DQE twin and
     only contain DQM/DQE." Channels 11 to 14 are each wrapped, channel 26 (the receivers' AGC) copied as it is (the
     user: "Leave channel 26 as it is, don't wrap it"). The twin is 4.91 GB; channel 11 is unchanged (the same
     693,834 blocks, 3,002 damaged), channel 12 has 1,486,794 blocks (27,329 damaged), 13 has 1,486,778 (39,692) and
     14 has 4,955,942 (100,874). The side file gains a channel column. Frame Sync Lock is compared by opening the
     original beside it: the manual's BEP figures do just that.
2. **Core mode on Format 1. Done (2026-12-19).** The scan, the DQM word, BEP per window, the ABI and the binding.
   - **As built:** `StreamMode::DqmDqe` (ABI `TMDQ_MODE_DQM_DQE`, revision 5, appended: the stream config's
     `dqe_payload_bits` and `dqe_sync_word_utf8`, the stream info's `bep` and `bit_errors`; a host built before
     revision 5 is still read and written). The job builder makes the DQE block a Frame Sync frame: the sync word
     (four hex digits, default `FAC4`) with mask `FFFF`, N + 48 bits, Derandomize forced off, Invert kept. The scan
     reads the header where its DQM ends (frame position 32, since a frame runs from the bit after a sync word to
     the next one's last bit) and gives every later bit of the frame, N + 16 of them, the block's BEP, each standing
     for N / (N + 16) of a payload bit; a bit out of lock is BEP 0.5 and stands for N / (N + 48). A window's BEP is
     its errors over that weight, so a window of whole blocks reads exactly their mean of BEP.
   - **Locking, DQM/DQE only:** a header found by search waits for the next a block on before it is taken (two
     syncs, where Frame Sync's default is one), so a wrong payload size locks on nothing and the run fails with
     "DQE sync word found but no header read in lock ... Is the payload size right?". The block grid is held through
     a missed header and through a search that stops on a false sync in a payload: a header where that grid puts it
     locks at once, so a missed header costs its own block and no more. (After a run of missed blocks in which the
     recording's grid itself moved, the next header is found and confirmed, and its block counts 0.5.)
   - No series, CSV column or dialog yet: the app processes a DQM/DQE stream only through the binding.
3. **Format 2 reader. Done (2026-12-19).** Data type `0x0A`, the channel-specific word, TMATS `PDTF`. A new reader of
   file content: it gets a fuzz target.
   - **As built:** the reader takes a Format 2 packet apart (`dqe::decodeFormat2Spec`, `dqe::unpackFormat2`: the
     frames laid end to end, the 32-bit alignment mode's padding out) and hands the frames on marked as such, with the
     word's payload size. A DQM/DQE stream sets its scan to a frame's start at each packet (`startDqeFrame`), so each
     sync word is checked where the packet puts it and the header locks at once: cut by position, no search, a
     damaged header costing its own block. The first packet's payload size is the stream's whatever was set (the
     log says so when they differ: phase 5's dialog shows the packets'), and a later packet of another size, or of
     one the standard does not allow, is left out and counted. Frame Sync and SNR streams leave DQE packets out.
   - **TMATS `PDTF`** is read by `Chapter10Reader` (irig106 already decodes it) and crosses the ABI at revision 6 in
     the channel info (`data_type_format`), for phase 5's Mode default. Every committed recording's PCM channels
     say 1.
   - **The fuzz target** is `dqe`: a packet's word and frames, taken apart and read by a DQM/DQE worker.
   - The byte order stays the generator's, provisional, until the lab recording (Open questions).
4. **Results. Done (2026-12-20).** Metric types, series, CSV export and import, BEP on the lock % axis with its
   labels, the running total's view.
   - **As built:** `MetricType::Bep` and `AccumulatedBitErrors` (ABI `TMDQ_METRIC_BEP` = 3 and
     `TMDQ_METRIC_ACCUMULATED_BIT_ERRORS` = 4, revision 7; the binding needs 7). A BEP series holds its **place on the
     axis**, 0 to 100 (`dqe::axisFromBep`; the binding reads it back with `BepAxis`), so zoom, the series index,
     the envelope and the axis's range work on it unchanged; the CSV column ` BEP` holds the BEP itself in scientific
     notation, `1.000000e-08` (six places would write it as 0), and the import turns it back into its place. The
     running total's column is ` Accumulated Estimated Bit Errors`.
   - The app: `LockAxisView.BitErrors` beside the other two; lock % and BEP share the first view, ticked every 25
     while a DQM/DQE stream is plotted, labeled `1e-6` or `50 (1e-6)`, titled BEP or `Frame Sync Lock (%) / BEP`,
     the left gutter widened for those labels; V and the chip step through the views that have series. The readout
     gives the BEP itself; the left legend is titled `DQM/DQE Series` or `Framesync / DQM/DQE Series`; a template
     keeps a look under `Bep` and `AccumulatedBitErrors`; a batch names a DQM/DQE file's images `_bep` (`_lock_bep`
     beside Frame Sync) and `_bit_errors`.
   - **Customize View:** a DQM/DQE stream is a row of the Frame Sync Lock tab (a stream's left-axis series are shown,
     named and colored as one), whose line names DQM/DQE when one is plotted; no tab of its own.
   - **The smoke report** is unchanged: it reads the first Frame Sync series, and the deploy scripts read its text.
   - The app cannot yet run a DQM/DQE stream (phase 5's dialog); until then its series reach the plot from a CSV, and
     the tests build them by hand.
5. **Dialogs. Done (2026-12-20).** The three-entry Mode, the three dialogs, templates.
   - **As built:** the Mode list reads Frame Sync Lock, DQM/DQE, Receiver SNR, in this order; a channel whose TMATS
     says `PDTF` 2 starts in DQM/DQE. DQM/DQE's dialog is new (`DqeSetupViewModel`, `DqeSetupWindow`) with the controls
     the table under Dialogs gives; on a channel of DQE packets its Payload Size is grayed out, the packets' size being
     used (the dialog cannot know it without reading the recording). The Frame Sync Lock and Receiver SNR dialog is
     the one of before, unchanged, so "three dialogs" are two windows of old and one new.
   - The DQM/DQE dialog leaves a row's frame sync as it was, and the mode it belongs to: a row tried in DQM/DQE and
     switched back keeps its frame sync settings.
   - Templates name the mode `DqmDqe` and carry a `dqe` block (`syncWord`, `payloadBits`) on a DQM/DQE row only.
   - The app now runs a DQM/DQE stream from Open to the plot (`DqeSetupTests`, on the synthetic recording).
6. **Documents and guards. Done (2026-12-20).** User stories (the user owns the text), both manuals and their figures,
   soak runs, mutation lists, the guide's test catalog.
   - **As built:** US11.0's criteria were each traced to what was built and checked; its text is unchanged. The soak
     has four DQM/DQE runs with an `expected` block (their own export, pinned): two on the synthetic recording, and
     two on the PRN-AGC twin, each held window for window to Frame Sync Lock on the original (`twinOf`). That is the
     twin check this plan asked for under Phases, step 1, now made through the application and its CSV export.
   - The manual's BEP figures are rendered from the local twin (the user's decision, 2026-12-20). They showed the
     Estimated Bit Errors view's labels drawn over the axis title; the plain gutter now fits the longest label.
   - The mutation lists over DQM/DQE are phase 1's to 5's (`dqe-test-data`, `dqe-analysis`, `dqe-results`,
     `dqe-binding`, `dqe-plot`, `dqe-dialogs`); `dqe-plot` gains the gutter's mutants.
7. **Strip DQM/DQE Header (decided, in 4.0, last). Done (2026-12-20).** The File menu command that writes a
   recording without the headers, on the packet writer phase 1 made. Stripping the twin and running Frame Sync on the
   result has to give back the original's lock, value for value: the command's own end-to-end check.
   - **As built:** the core's `dqestrip` (ABI revision 8, `tmdq_strip_*`), the binding's `StripRun`, and File > Strip
     DQM/DQE Header... with its dialog (`StripHeaderViewModel`) and the offer to open what it wrote. The end-to-end
     check is stronger than the plan asked: the twin strips back to the PRN-AGC recording it was made from byte for
     byte (4,853,968,684 bytes, 693,834 headers cut, 3,002 of them by spacing), so Frame Sync on it is the original's
     run, value for value. The generator's TMATS rate scaling moved into `dqestrip`, which scales it back.
   - A Format 1 channel that never shows a header (step_cal's) comes out byte for byte as it went in, its TMATS rate
     kept. The synthetic recording's channel 2 has 50,000 bits with no header from 1.2 s: following the spacing cuts
     about a dozen headers' worth of real bits there, the price of the user's timing-first rule.
   - Guards: native, managed and app tests, the `dqestrip` fuzz target (its first search found the dialog's payload
     read throwing on a bad packet header), and three mutation lists (`dqe-strip`, `dqe-strip-binding`,
     `dqe-strip-dialog`).

The manual moves with each phase that changes what it shows, as every change does.

## Open questions

Settled by the lab recording:

- **Format 2 byte and word order.** Chapter 11's tables are ambiguous, and its text says "a 24-bit header" where its
  own tables and Chapter 2 show 48. Until a real file is read, the Format 2 reader's order is provisional.
- **Which form the lab's recorder writes**: Format 2, Format 1, or either.
- **What the DQM reads, and whether frames keep coming, with no RF.**
- **Whether the payload arrives derandomized** from the receivers in use.

Not yet read:

- **RCC 218 (TMoIP):** whether it carries DQM was not confirmed.
- **RCC 118 Vol 2, Chapter 11:** the DQM test methods.
- The ITC papers beyond their abstracts. One (2025, Quasonix) reports DQE framing slips that tag bad data as good:
  a missed header counted as BEP 0.5 is the plan's answer to the first; the second no reader of the stream can see.
- Vendor details (Quasonix RDMS, Safran RX-1) came from manual copies that may be old revisions.

Nothing is left to decide before phase 1 starts. Everything this list held was decided on 2026-12-18 (see Decided,
A recording without the headers and Phases); what remains above waits on the lab recording or on reading.

## The lab recording: what to capture

- **Both forms** if the recorder allows: the same stream as Format 2 and as Format 1 throughput.
- **A payload the app already locks on** (PRN15 or a framed pattern), to check the stripped payload against Frame
  Sync.
- **A signal that varies:** attenuation in steps, and a stretch with no RF.
- **A second pass off the defaults:** a payload size other than 4096, and inverted data polarity.
- **The settings written down:** receiver model and firmware, payload size, derandomization, the recorder's PCM
  setup.

## Sources

- IRIG 106 Chapter 2, Appendix 2-G; Chapter 11, section 11.2.2.3 and Table 11-4; Chapter 9, `R-x\PDTF-n`:
  `https://www.irig106.org/docs/106-23/` (`chapter2.pdf`, `chapter11.pdf`, `chapter9.pdf`), and the same under
  `106-17`, `106-19`, `106-20`, `106-22`.
