using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TmDq.Core;

// One class for each kind of native handle, so that a handle of one kind cannot be passed to a function of another,
// and so that each is released exactly once: when it is disposed (or finalized) and the last hold on it has gone.
// Native.cs takes these in place of IntPtr for every handle that outlives the call that made it (a handle opened and
// freed inside one method - a file being read, a step list, a frame-sync file, a match, a CSV, a geometry - stays an
// IntPtr, freed in that method's finally, and never escapes), and the marshaller holds the handle open for the length
// of the call, so a call that races a Dispose never passes a freed handle, and a call after it throws
// ObjectDisposedException instead.
// That hold ends when the call returns, though, and several calls return pointers into the native object (a label, a
// result's samples) that are read only afterwards: a Dispose on another thread in between would free them under the
// read. Such a call and its copy are made under a Lease, which holds the handle open until the copy is done. A span the
// binding hands out over native memory is no copy, and no lease can cover it: it is valid until the Dispose.
// Only the free functions, which run in ReleaseHandle, take the raw value. The implicit public parameterless
// constructors are the marshaller's, for a handle a function returns.

/// <summary>What every handle has in common: it is invalid when zero (or -1), and owned.</summary>
internal abstract class NativeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    protected NativeHandle() : base(ownsHandle: true)
    {
    }

    protected NativeHandle(IntPtr handle) : this() => SetHandle(handle);

    /// <summary>The native free of this kind of handle, which <see cref="ReleaseHandle"/> calls.</summary>
    protected abstract void Free(IntPtr native);

    protected override bool ReleaseHandle()
    {
        Free(handle);
        return true;
    }

    /// <summary>
    /// Holds the handle open until the lease is disposed, as the marshaller does for the length of one call: a Dispose
    /// meanwhile is carried out when the lease ends. For a call that returns pointers into the native object together
    /// with the copy of what they point at, both of which must happen before it can be freed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The handle has been released.</exception>
    public HandleLease Lease() => new(this);
}

/// <summary>A hold on a <see cref="NativeHandle"/>, taken by <see cref="NativeHandle.Lease"/> and given back by
/// <see cref="Dispose"/> (a <c>using</c>). A ref struct, so that it cannot be stored, boxed or carried across an
/// await.</summary>
internal readonly ref struct HandleLease
{
    private readonly NativeHandle? _handle;

    internal HandleLease(NativeHandle handle)
    {
        bool added = false;
        handle.DangerousAddRef(ref added);   // throws ObjectDisposedException once the handle is released
        _handle = added ? handle : null;
    }

    public void Dispose() => _handle?.DangerousRelease();
}

/// <summary>
/// What a run, an extraction and a strip have in common: they call back from native threads, so releasing one cancels
/// and waits for those threads, and only then frees what they call back into. The native library refuses that wait on
/// a thread it is calling back on (the thread would wait for itself), so a release asked for from one of the
/// observer's own callbacks, which the observer may well ask for from OnFinished, is carried out from the thread
/// pool, once the callback has returned. Freeing the context at once instead would leave the run alive, calling back
/// into a freed <see cref="System.Runtime.InteropServices.GCHandle"/>: a crash, in a native thread no one can catch
/// it on.
/// </summary>
internal abstract class CallbackRunHandle : NativeHandle
{
    /// <summary>What the run calls back into; freed with the run, never before the native threads are gone.</summary>
    internal ObserverBridge? Bridge { get; set; }

    /// <summary>The native calls a run, an extraction and a strip each make on their own kind of handle.</summary>
    protected abstract bool NativeRunning();
    protected abstract void NativeCancel();
    protected abstract void NativeWait();

    // What CallbackRun offers: after the release there is nothing running, nothing to cancel and nothing to wait
    // for, so the ObjectDisposedException the marshaller throws then is that answer.

    /// <summary>True from a successful start until just before the observer is told it has finished; false once
    /// released.</summary>
    internal bool IsRunning
    {
        get
        {
            try
            {
                return NativeRunning();
            }
            catch (ObjectDisposedException)
            {
                return false;   // released
            }
        }
    }

    /// <summary>Asks the run to stop; nothing once released. Safe from any thread.</summary>
    internal void Cancel()
    {
        try
        {
            NativeCancel();
        }
        catch (ObjectDisposedException)
        {
            // released: nothing is running
        }
    }

    /// <summary>Blocks until every thread of the run has ended; returns at once once released.</summary>
    internal void Wait()
    {
        try
        {
            NativeWait();
        }
        catch (ObjectDisposedException)
        {
            // released: every thread has ended
        }
    }

    protected override bool ReleaseHandle()
    {
        IntPtr native = handle;
        ObserverBridge? bridge = Bridge;
        if (bridge is { IsDelivering: true })
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => Release(native, bridge), null);
            return true;
        }

        Release(native, bridge);
        return true;
    }

    private void Release(IntPtr native, ObserverBridge? bridge)
    {
        Free(native);       // so that no native thread can still hold the context...
        bridge?.Dispose();  // ...which is freed only now
    }
}

/// <summary>A processing run in flight. Releasing it cancels and waits, then frees the callbacks' context.</summary>
internal sealed class RunHandle : CallbackRunHandle
{
    protected override void Free(IntPtr native) => Native.tmdq_run_free(native);
    protected override bool NativeRunning() => Native.tmdq_run_running(this) != 0;
    protected override void NativeCancel() => Native.tmdq_run_cancel(this);
    protected override void NativeWait() => Native.tmdq_run_wait(this);
}

/// <summary>
/// A calibration extraction in flight. Releasing it cancels and waits, then frees the callbacks' context.
/// </summary>
internal sealed class CalibrationRunHandle : CallbackRunHandle
{
    protected override void Free(IntPtr native) => Native.tmdq_calibration_free(native);
    protected override bool NativeRunning() => Native.tmdq_calibration_running(this) != 0;
    protected override void NativeCancel() => Native.tmdq_calibration_cancel(this);
    protected override void NativeWait() => Native.tmdq_calibration_wait(this);
}

/// <summary>A Strip DQM/DQE Header in flight. Releasing it cancels and waits, then frees the callbacks' context.
/// </summary>
internal sealed class StripRunHandle : CallbackRunHandle
{
    protected override void Free(IntPtr native) => Native.tmdq_strip_free(native);
    protected override bool NativeRunning() => Native.tmdq_strip_running(this) != 0;
    protected override void NativeCancel() => Native.tmdq_strip_cancel(this);
    protected override void NativeWait() => Native.tmdq_strip_wait(this);
}

/// <summary>A stream's processed data. No function returns one (a callback hands it over as a pointer), so it has no
/// parameterless constructor for the marshaller.</summary>
internal sealed class StreamResultHandle : NativeHandle
{
    public StreamResultHandle(IntPtr handle) : base(handle)
    {
    }

    protected override void Free(IntPtr native) => Native.tmdq_stream_result_free(native);
}

/// <summary>A stream's series on the shared time axis.</summary>
internal sealed class SeriesSetHandle : NativeHandle
{
    protected override void Free(IntPtr native) => Native.tmdq_series_set_free(native);
}

/// <summary>A series' envelope index.</summary>
internal sealed class SeriesIndexHandle : NativeHandle
{
    /// <summary>No index: what a geometry is asked for when it is to be walked, not looked up.</summary>
    internal static readonly SeriesIndexHandle None = new();

    protected override void Free(IntPtr native) => Native.tmdq_series_index_free(native);
}

/// <summary>The clock the shared elapsed axis hangs from.</summary>
internal sealed class TimeBaseHandle : NativeHandle
{
    protected override void Free(IntPtr native) => Native.tmdq_time_base_free(native);
}
