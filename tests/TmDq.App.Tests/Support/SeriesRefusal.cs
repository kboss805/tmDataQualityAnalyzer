using System;
using TmDq.App.ViewModels.Plot;
using TmDq.Core;

namespace TmDq.App.Tests;

/// <summary>The core refusing a stream's series, stood in for: the notice the plot raises once a stream is drawn throws
/// the core's exception the first time <c>when</c> holds, so the failure leaves the caller with that stream's series on
/// the plot, as a refusal of the next stream would.</summary>
internal sealed class SeriesRefusal
{
    /// <summary>Whether the refusal was thrown: a test that never reached it tested nothing.</summary>
    public bool Thrown { get; private set; }

    private SeriesRefusal()
    {
    }

    public static SeriesRefusal OnceWhen(PlotViewModel plot, Func<bool> when)
    {
        var refusal = new SeriesRefusal();
        plot.SeriesChanged += (_, _) =>
        {
            if (refusal.Thrown || !when()) return;
            refusal.Thrown = true;
            throw new TmdqException(Status.Internal, "stand-in refusal");
        };
        return refusal;
    }
}
