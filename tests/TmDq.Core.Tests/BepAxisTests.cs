using System;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>The binding's reading of a BEP series' axis place (version 4.0): the core's dqe::bepFromAxis, for the
/// readout and the tick labels; the core makes the places (dqe::axisFromBep), and a DQM/DQE run's series are checked
/// against this in <see cref="RunTests"/>.</summary>
public sealed class BepAxisTests
{
    [Theory]
    [InlineData(0.0, 1.0)]       // likelihood ratio 1: BEP 0.5
    [InlineData(25.0, 1e-3)]
    [InlineData(50.0, 1e-6)]
    [InlineData(75.0, 1e-9)]
    [InlineData(100.0, 1e-12)]
    public void EveryQuarterOfTheAxisIsAPowerOfTenOfTheLikelihoodRatio(double percent, double lr)
    {
        Assert.Equal(lr / (1.0 + lr), BepAxis.BepFromAxis(percent), lr * 1e-12);
    }

    [Fact]
    public void OutsideTheAxisItIsHeldAtItsEnds()
    {
        Assert.Equal(0.5, BepAxis.BepFromAxis(-3));
        Assert.True(double.IsNaN(BepAxis.BepFromAxis(double.NaN)));   // a gap stays a gap
        Assert.Equal(0.5, BepAxis.BepFromAxis(double.NegativeInfinity));
        Assert.Equal(BepAxis.BepFromAxis(100), BepAxis.BepFromAxis(1000));
        Assert.Equal(BepAxis.BepFromAxis(100), BepAxis.BepFromAxis(double.PositiveInfinity));
    }

    [Fact]
    public void ADqmsPlaceIsTheDqmOver65536ths()
    {
        // DQM d stands for a likelihood ratio of 10^(-12 d / 65536): its place is d / 655.36.
        for (int d = 0; d <= 65535; d += 4099)
        {
            double lr = Math.Pow(10.0, -12.0 * d / 65536.0);
            Assert.Equal(lr / (1.0 + lr), BepAxis.BepFromAxis(d / 655.36), lr * 1e-9);
        }
    }
}
