using System;
using TmDq.App.ViewModels.Plot;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>The rules of the number prompt: what it opens with, which text is a number (a whole number, when there are
/// no decimals), why OK is held, and the answer.</summary>
public sealed class NumberPromptViewModel
{
    private readonly double _min, _max;
    private readonly int _decimals;

    public NumberPromptViewModel(double value, double min, double max, int decimals)
    {
        _min = min;
        _max = Math.Max(min, max);
        _decimals = decimals;
        Text = NumberText.FormatFixed(PlotCommands.SpinValue(value, min, max, decimals), decimals);
    }

    /// <summary>What the box holds.</summary>
    public string Text { get; set; }

    /// <summary>Why OK is held, or null while the text is a number.</summary>
    public string? Problem => Text.Trim().Length == 0 ? "Enter a " + (_decimals == 0 ? "whole " : "") + "number."
        : Entered is null ? "Not a " + (_decimals == 0 ? "whole " : "") + "number."
        : null;

    /// <summary>The number entered, kept inside the range and rounded to the decimals; null for text that is not
    /// one.</summary>
    public double? Answer => Entered is double v ? PlotCommands.SpinValue(v, _min, _max, _decimals) : null;

    private double? Entered => _decimals == 0
        ? NumberText.ParseInteger(Text)
        : NumberText.ParseNumber(Text);
}
