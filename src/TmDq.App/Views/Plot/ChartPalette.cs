using System;
using Avalonia.Media;
using Avalonia.Styling;

namespace TmDq.App.Views.Plot;

/// <summary>
/// The plot's colors in each theme (US9.0): the chart's background, axes and text, grid, title, and the
/// translucent legend over it (the chips' brushes are App.axaml's). A series keeps its own color in both.
/// They are VS Code's Dark Modern and Light Modern: the chart is the editor's color (#1F1F1F and white, a shade
/// lighter than the log beside it in the dark theme), its axes and text the editor's (#CCCCCC and #3B3B3B), its title
/// the links' (#4DAAFC and #005FB8).
/// <para>A series keeps its own color in both themes, except that the light theme draws one too pale to read on its
/// white darker (<see cref="SeriesColor"/>): the yellow of the Receiver SNR primaries, and the paler shades beyond
/// the primaries.</para>
/// </summary>
public sealed record ChartPalette(Color Background, Color Foreground, Color Grid, Color Title,
                                  Color LegendBackground, Color LegendBorder, Color LegendText)
{
    /// <summary>The lowest contrast ratio (WCAG's, 1 to 21) against <see cref="Background"/> a series may be drawn
    /// at; 0, no least. 2.0 leaves every Frame Sync Lock and Receiver SNR primary as it is except the yellow (1.7 on
    /// white; the orange, the lowest of the rest, is 2.3).</summary>
    public double MinSeriesContrast { get; init; }

    /// <summary>The color <paramref name="series"/> is drawn in: itself, or, when its contrast against the background
    /// is below <see cref="MinSeriesContrast"/>, the same color, its channels scaled down by the least that reaches
    /// it (the same hue and saturation, darker). The stored color, the Customize View swatch and the template are not
    /// touched.</summary>
    public Color SeriesColor(Color series)
    {
        if (Contrast(series, Background) >= MinSeriesContrast) return series;
        for (int percent = 99; percent > 0; percent--)
        {
            var darker = Color.FromRgb(Scale(series.R, percent), Scale(series.G, percent), Scale(series.B, percent));
            if (Contrast(darker, Background) >= MinSeriesContrast) return darker;
        }
        return Colors.Black;
    }

    private static byte Scale(byte channel, int percent) =>
        (byte)Math.Round(channel * percent / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>WCAG's contrast ratio of two opaque colors: (lighter + 0.05) / (darker + 0.05), in relative
    /// luminance.</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    // Each color as App.axaml writes its theme's token, so the two read alike (ThePalettesAreVsCodeModerns holds the
    // values); the legend's background is the chart's, translucent.
    public static readonly ChartPalette Light = new(
        Rgb(0xFFFFFF), Rgb(0x3B3B3B), Rgb(0xC8C8C8), Rgb(0x005FB8), Legend(0xFFFFFF), Rgb(0xCECECE), Rgb(0x3B3B3B))
    {
        MinSeriesContrast = 2.0,
    };

    public static readonly ChartPalette Dark = new(
        Rgb(0x1F1F1F), Rgb(0xCCCCCC), Rgb(0x3C3C3C), Rgb(0x4DAAFC), Legend(0x1F1F1F), Rgb(0x3C3C3C), Rgb(0xCCCCCC));

    private static Color Rgb(uint rgb) => Color.FromUInt32(0xFF000000 | rgb);

    private static Color Legend(uint rgb) => Color.FromUInt32(((uint)PlotLegend.BackgroundAlpha << 24) | rgb);

    /// <summary>The palette of <paramref name="theme"/>: the dark one for the dark theme, else the light one.</summary>
    public static ChartPalette For(ThemeVariant? theme) => theme == ThemeVariant.Dark ? Dark : Light;
}
