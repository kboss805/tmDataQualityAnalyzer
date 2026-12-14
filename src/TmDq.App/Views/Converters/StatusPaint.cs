using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Streams;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Controls;

namespace TmDq.App.Views.Converters;

/// <summary>What a status means, as Fluent names it: success, caution, critical, or neither (neutral).</summary>
public enum StatusLevel
{
    Success,
    Caution,
    Critical,
    Neutral,
}

/// <summary>
/// The one place a status becomes a color. A view model says what the state is (a match, a calibration's status, a log
/// line's level); this says which of Fluent's status tokens (<c>SystemFillColorSuccess</c>, ...) paints it, so every
/// status in the application, the log's and the dialogs', is the same color, in each theme.
/// </summary>
public static class StatusPaint
{
    /// <summary>Paints a text with its status color, following the theme:
    /// <c>cv:StatusPaint.Level="{Binding ...}"</c>.</summary>
    public static readonly AttachedProperty<StatusLevel?> LevelProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, StatusLevel?>("Level", typeof(StatusPaint));

    /// <summary>A status line's level (the log's levels: information has no color of its own) as a status.</summary>
    public static readonly IValueConverter OfLog =
        new FuncValueConverter<LogLevel, StatusLevel?>(l => LogView.StatusOf(l));

    /// <summary>The mark before a status line: a check mark for a success, a warning sign, a cross for an
    /// error.</summary>
    public static readonly IValueConverter Mark = new FuncValueConverter<LogLevel, string>(l => MarkOf(l));

    /// <summary>The batch confirmation's glyph (<see cref="OfMatch"/>).</summary>
    public static readonly IValueConverter Match = new FuncValueConverter<bool, StatusLevel?>(ok => OfMatch(ok));

    /// <summary>Extract Calibration's two status lines (<see cref="Of(CalibrationStatusKind)"/>).</summary>
    public static readonly IValueConverter Calibration =
        new FuncValueConverter<CalibrationStatusKind, StatusLevel?>(k => Of(k));

    /// <summary>Configure Streams' Ready column (<see cref="Of(Readiness)"/>).</summary>
    public static readonly IValueConverter OfReadiness = new FuncValueConverter<Readiness, StatusLevel?>(r => Of(r));

    /// <summary>A line that is neutral (gray) until what it reports is done, then in the text's own color: a stream's
    /// calibration line.</summary>
    public static readonly IValueConverter NeutralUntil =
        new FuncValueConverter<bool, StatusLevel?>(done => done ? null : StatusLevel.Neutral);

    static StatusPaint() => LevelProperty.Changed.AddClassHandler<TextBlock>((text, e) =>
    {
        if (e.NewValue is StatusLevel level)
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(BrushKey(level)));
        else text.ClearValue(TextBlock.ForegroundProperty);
    });

    public static StatusLevel? GetLevel(TextBlock text) => text.GetValue(LevelProperty);

    public static void SetLevel(TextBlock text, StatusLevel? level) => text.SetValue(LevelProperty, level);

    public static string MarkOf(LogLevel level) => level switch
    {
        LogLevel.Success => Glyphs.Ok,
        LogLevel.Warning => Glyphs.Warn,
        LogLevel.Error => Glyphs.Fail,
        _ => "",
    };

    /// <summary>Success for a file that matches the template, critical for one that does not.</summary>
    public static StatusLevel OfMatch(bool ok) => ok ? StatusLevel.Success : StatusLevel.Critical;

    /// <summary>Success for a row that will be processed, neutral for an unchecked one, critical for a checked one
    /// that cannot be processed yet.</summary>
    public static StatusLevel Of(Readiness readiness) => readiness switch
    {
        Readiness.Ready => StatusLevel.Success,
        Readiness.Idle => StatusLevel.Neutral,
        _ => StatusLevel.Critical,
    };

    /// <summary>Success, caution (a warning) or critical, and neutral while pending.</summary>
    public static StatusLevel Of(CalibrationStatusKind kind) => kind switch
    {
        CalibrationStatusKind.Ok => StatusLevel.Success,
        CalibrationStatusKind.Warn => StatusLevel.Caution,
        CalibrationStatusKind.Fail => StatusLevel.Critical,
        _ => StatusLevel.Neutral,
    };

    /// <summary>The name of the level's token (and of its brush with "Brush" after it).</summary>
    public static string TokenOf(StatusLevel level) => level switch
    {
        StatusLevel.Success => "SystemFillColorSuccess",
        StatusLevel.Caution => "SystemFillColorCaution",
        StatusLevel.Critical => "SystemFillColorCritical",
        _ => "SystemFillColorNeutral",
    };

    public static string BrushKey(StatusLevel level) => TokenOf(level) + "Brush";

    /// <summary>The level's brush in a theme: for what is drawn from code at one moment (the log's lines).</summary>
    public static IBrush? BrushOf(StatusLevel level, ThemeVariant? theme) =>
        Application.Current is { } app &&
        app.TryFindResource(BrushKey(level), theme ?? ThemeVariant.Default, out object? found)
            ? found as IBrush
            : null;
}
