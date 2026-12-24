using System;
using System.Globalization;

namespace TmDq.Core;

/// <summary>
/// The error-rate axis (version 4.0): the place of a BEP, or of a measured bit error rate, on it, and its labels. The
/// axis's 0 is a rate of 0.5 and its 100 is a likelihood ratio of 1e-12; between them a BEP sits at
/// -log10(BEP / (1 - BEP)) / 12 of the axis, which is the DQM it stands for over 655.36. A <see cref="MetricType.Bep"/>
/// or <see cref="MetricType.BitErrorRate"/> series holds these positions (the core makes them: dqe::axisFromBep); this
/// is the core's dqe::bepFromAxis, for the readout and the tick labels.
/// </summary>
public static class BepAxis
{
    /// <summary>The decades of likelihood ratio the axis spans.</summary>
    public const double Decades = 12.0;

    /// <summary>The BEP at <paramref name="percent"/> of the axis: 0.5 at or below 0, the BEP of a likelihood ratio of
    /// 1e-12 at or above 100; not a number stays one (a gap).</summary>
    public static double BepFromAxis(double percent)
    {
        if (double.IsNaN(percent)) return percent;
        if (percent <= 0.0) return 0.5;
        double lr = Math.Pow(10.0, -Math.Min(percent, 100.0) / 100.0 * Decades);
        return lr / (1.0 + lr);
    }

    /// <summary>A tick label for the BEP at <paramref name="percent"/> of the axis: "0.5" at the bottom, "1e-6" where
    /// the likelihood ratio is a whole power of ten (every 25 % of the axis is one), else two figures,
    /// "3.2e-5".</summary>
    public static string Label(double percent)
    {
        if (!(percent > 0.0)) return "0.5";
        double exponent = -Math.Min(percent, 100.0) / 100.0 * Decades;
        double whole = Math.Round(exponent);
        if (Math.Abs(exponent - whole) < 1e-9)
            return string.Create(CultureInfo.InvariantCulture, $"1e{whole:0}");
        return BepFromAxis(percent).ToString("0.#e0", CultureInfo.InvariantCulture);
    }
}
