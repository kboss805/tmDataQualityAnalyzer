using Avalonia.Input;

namespace TmDq.App.Views.Plot;

/// <summary>
/// The pointers the chart and its legends show, made once: a <see cref="Cursor"/> is the platform's object and is
/// shared, so a press, a release and a lost capture no longer each make a new one.
/// </summary>
internal static class PlotCursors
{
    /// <summary>Over a plot with data, and over a legend at rest: it can be dragged.</summary>
    public static readonly Cursor Hand = new(StandardCursorType.Hand);

    /// <summary>While a band is dragged out to zoom into.</summary>
    public static readonly Cursor Cross = new(StandardCursorType.Cross);

    /// <summary>While the plot is dragged along its time axis.</summary>
    public static readonly Cursor Pan = new(StandardCursorType.SizeWestEast);

    /// <summary>While a legend is dragged.</summary>
    public static readonly Cursor Move = new(StandardCursorType.SizeAll);
}
