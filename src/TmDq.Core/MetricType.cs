namespace TmDq.Core;

/// <summary>Which kind of measurement a series carries (tmdq_metric_type).</summary>
public enum MetricType
{
    /// <summary>A receiver channel's calibrated SNR, in dB.</summary>
    Snr = 0,

    /// <summary>Frame-sync lock percentage.</summary>
    FrameSyncLock = 1,

    /// <summary>Cumulative missed frames.</summary>
    AccumulatedMissedFrames = 2,

    /// <summary>A DQM/DQE stream's BEP, held as its position on the lock % axis, 0 to 100 (<see cref="BepAxis"/>):
    /// 0 is BEP 0.5, 100 is 1e-12. A CSV column holds the BEP itself.</summary>
    Bep = 3,

    /// <summary>A DQM/DQE stream's running total of estimated bit errors.</summary>
    AccumulatedBitErrors = 4,
}
