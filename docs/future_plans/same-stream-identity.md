# One rule for "the same stream" on the plot

**Status:** scoped, not started. Found by the code-cleanup sweep after v3.7.2. Nothing here is committed to a version.

#444 (v3.7.1) made every comparison of a series' recording and channel go through `PlotSeries.StreamId`
(`(Source, Stream)`: the source id and the stream's order). Three spellings of "the same stream" are left, and #442's
"a group's own name" has a third spelling too. Nothing is known to be wrong on screen today; the risk is that the
spellings disagree on a case no test holds.

## 1. "The same stream" is decided three ways

### What it does now (`src/TmDq.App/ViewModels/Plot/`)

- **Adding a stream** (`PlotViewModel.AddStream`) removes the series it replaces by building a
  `StreamKey(SourceId, StreamLabel, StreamOrder)` for each series already on the plot and asking the core
  (`StreamKey.IsSameStream`): one native call per series on the plot.
- **A rename or a color reaching a series' siblings** (`PlotViewModel.IsSibling`, used by the rename and by the color)
  compares `StreamId` and `StreamLabel` by hand: the same identity again, written out.
- **Customize View** (`CustomizeViewModel`) groups by `StreamId` alone, without the label.

The tuple type `(int Source, int Stream)` is also written out in about five places (`IGrouping`, `Dictionary` keys).

### Proposal

- One member of `PlotSeries` for the whole identity, used by `AddStream`'s removal and by `IsSibling` (and by
  `StreamKey`'s construction, if the core's comparison stays).
- A named `record struct` for `(Source, Stream)`, so the tuple is written once.
- **(decide)** Whether two series of one source can have the same order and different labels. If they cannot (the
  label follows from the order), Customize View's grouping is right and the label can leave the identity. If they can,
  Customize View should group by the label too.

### Checks it needs

- `eng/mutants/plot-sources.json` already guards the plot's sources: add a mutant for each folded comparison (the label
  dropped, the order dropped), each caught by a test that adds two series differing only there.
- Re-anchor the kept mutants the fold moves (`eng\mutants_reanchor.ps1`, then by hand for the rewritten lines).

## 2. An antenna stream's own name is spelled a third way

### What it does now

- **Customize View's label** for an antenna group is made up as `"Stream {index}"` (`CustomizeViewModel.ReceiverGroup.LabelOf`).
- **The name in its box** comes from the log: `PlotViewModel.AntennaStreamName` reads it, through `SplitAntennaName`,
  from the series' name.
- **A typed name counts as "the group's own"**, which clears it back to the log's, only when it equals the log's name
  (`PlotViewModel.RenameReceiver`: `given == parts.Stream`).

If a log names a stream something other than "Stream n", where n is its index, the label beside the box is not the name
that resets it. For a receiver the two agree: the label and the reset test both use `ReceiverLabel` / `ReceiverTag`.

Also, Customize View picks a group's starting name two ways (`CustomizeViewModel`, the `ReceiverGroup` construction):
`AntennaStreamName` for an antenna; `ReceiverName ?? ""`, with `LabelOf` as the fallback, for a receiver.

### Proposal

- **(decide, after checking the antenna log format)** Whether an antenna log's stream name is always "Stream n" with n
  the group's index. If it is, say so where `LabelOf` makes the name up. If it is not, have one
  `PlotViewModel.GroupOwnName(PlotSeries)` give the label, the starting name and both reset tests.
- A test with an antenna log whose stream names are not "Stream n", if the format allows one.
