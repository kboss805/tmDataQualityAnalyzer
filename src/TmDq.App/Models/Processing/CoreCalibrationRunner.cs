using System;
using TmDq.Core;

namespace TmDq.App.Models.Processing;

/// <summary>The product's runner: the core's <see cref="CalibrationRun"/>, member for member.</summary>
public sealed class CoreCalibrationRunner : ICalibrationRunner
{
    public static readonly CoreCalibrationRunner Instance = new();

    public ICalibrationRunning Start(CalibrationRequest request, IRunObserver observer) =>
        new Running(CalibrationRun.Start(request, observer));

    private sealed class Running(CalibrationRun run) : ICalibrationRunning
    {
        private readonly CalibrationRun _run = run;

        public bool IsRunning => _run.IsRunning;
        public void Cancel() => _run.Cancel();
        public void Wait() => _run.Wait();
        public Exception? ObserverException => _run.ObserverException;
        public CalibrationResult GetResult() => _run.GetResult();
        public void Dispose() => _run.Dispose();
    }
}
