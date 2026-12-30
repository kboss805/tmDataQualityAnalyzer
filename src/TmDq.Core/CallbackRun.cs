using System;

namespace TmDq.Core;

/// <summary>
/// What a <see cref="ProcessingRun"/>, a <see cref="CalibrationRun"/> and a <see cref="StripRun"/> have in common: work
/// on the library's own threads that reports to an <see cref="IRunObserver"/>, can be canceled and waited for, and is
/// canceled, waited for and released when disposed.
/// </summary>
public abstract unsafe class CallbackRun : IDisposable
{
    private readonly ObserverBridge _bridge;
    private readonly CallbackRunHandle _handle;

    private protected CallbackRun((ObserverBridge Bridge, CallbackRunHandle Handle) started)
    {
        (_bridge, _handle) = started;
    }

    /// <summary>A native start call, given the callbacks to hand the library (null for no observer).</summary>
    private protected delegate int NativeStart<THandle>(CallbacksNative* callbacks, out THandle handle);

    /// <summary>Starts the native work with <paramref name="observer"/>'s callbacks: the bridge to them lives as long
    /// as the handle, and is disposed here when the start fails.</summary>
    private protected static (ObserverBridge, THandle) StartNative<THandle>(
        IRunObserver? observer, NativeStart<THandle> start)
        where THandle : CallbackRunHandle
    {
        var bridge = new ObserverBridge(observer);
        try
        {
            CallbacksNative callbacks;
            CallbacksNative* callbacksPointer = bridge.Fill(&callbacks, observer is not null);

            Library.Check(start(callbacksPointer, out THandle handle));
            handle.Bridge = bridge;   // freed with the run, once no native thread can call back
            return (bridge, handle);
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>True from a successful start until just before the observer is told the work has finished.</summary>
    public bool IsRunning => _handle.IsRunning;

    /// <summary>
    /// The first exception an observer method threw, or null. It was caught, not allowed to unwind the native thread.
    /// </summary>
    public Exception? ObserverException => _bridge.ObserverException;

    /// <summary>
    /// Asks the work to stop; it ends with <see cref="IRunObserver.OnFinished"/>(false), and a strip deletes its
    /// partial output. Safe from any thread.
    /// </summary>
    public void Cancel() => _handle.Cancel();

    /// <summary>
    /// Blocks until every thread of the work has ended, so every observer call has returned. From one of the observer's
    /// own methods it returns at once: it would be waiting for itself.
    /// </summary>
    public void Wait() => _handle.Wait();

    /// <summary>
    /// Cancels work still in flight, waits for it, and releases it. Safe to call twice. A <see cref="Wait"/> on another
    /// thread keeps it open until it returns, so it is canceled first. From one of the observer's own methods
    /// (<see cref="IRunObserver.OnFinished"/>, say) it cannot wait for the thread it is on: it cancels, and the release
    /// is carried out, from another thread, as soon as that method has returned.
    /// </summary>
    public void Dispose()
    {
        Cancel();
        _handle.Dispose();
        GC.SuppressFinalize(this);
    }
}
