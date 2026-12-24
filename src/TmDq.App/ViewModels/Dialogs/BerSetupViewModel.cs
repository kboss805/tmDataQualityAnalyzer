using System;
using System.Collections.Generic;
using System.Linq;
using TmDq.App.Models.Streams;
using TmDq.Core;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>
/// A Bit Error Rate stream's setup dialog (version 4.0): the pattern the stream carries, which its bits are checked
/// against, and Derandomize; the rest is <see cref="SetupDialogViewModel"/>'s. No sync pattern or frame length: the
/// pattern is lined up on the data itself.
/// </summary>
public sealed class BerSetupViewModel : SetupDialogViewModel
{
    /// <summary>The patterns, in the Pattern list's order.</summary>
    private static readonly PrnPattern[] PatternOrder = { PrnPattern.Prn11, PrnPattern.Prn15 };

    private PrnPattern _pattern;
    private bool _randomized;

    /// <param name="edited">What the dialog opens with: <see cref="StreamRules.ForEditing"/> of the row.</param>
    public BerSetupViewModel(StreamSetup edited) : base(edited)
    {
        _pattern = edited.PrnPattern;
        _randomized = edited.Randomized;
        Recheck();
    }

    /// <summary>The Pattern list, in <see cref="PatternIndex"/>'s order.</summary>
    public static IReadOnlyList<string> Patterns { get; } =
        PatternOrder.Select(p => FormattableString.Invariant($"PRN{(int)p}")).ToList();

    /// <summary>The Pattern list's index. An index outside the list (the combo box's -1 while it is rebuilt) changes
    /// nothing.</summary>
    public int PatternIndex
    {
        get => Array.IndexOf(PatternOrder, _pattern);
        set
        {
            if (value >= 0 && value < PatternOrder.Length) Set(ref _pattern, PatternOrder[value]);
        }
    }

    /// <summary>Derandomize (RNRZ-L).</summary>
    public bool Randomized { get => _randomized; set => Set(ref _randomized, value); }

    protected override StreamSetup WithOwnSettings(StreamSetup setup) => setup with
    {
        PrnPattern = _pattern,
        Randomized = Randomized,
    };
}
