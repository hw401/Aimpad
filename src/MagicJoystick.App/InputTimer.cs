using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MagicJoystick.App;

// Use a per-thread waitable timer. No process-wide timeBeginPeriod or busy wait.
internal sealed class InputTimer : IDisposable
{
    private readonly AutoResetEvent wake;
    private readonly EventWaitHandle? timer;
    private readonly WaitHandle[] handles;

    internal InputTimer(AutoResetEvent wake)
    {
        this.wake = wake;
        var handle = CreateWaitableTimerExW(0, 0, 2, 0x00100002);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            handles = [];
            return;
        }
        timer = new EventWaitHandle(false, EventResetMode.AutoReset) { SafeWaitHandle = handle };
        handles = [wake, timer];
    }

    internal void Wait(bool active, double elapsedMs)
    {
        if (!active) { wake.WaitOne(120); return; }
        var remaining = Math.Max(1, 8 - elapsedMs);
        var due = -(long)(remaining * 10000);
        if (timer is null || !SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, 0, 0, false))
            wake.WaitOne((int)Math.Ceiling(remaining));
        else WaitHandle.WaitAny(handles);
    }

    public void Dispose() => timer?.Dispose();

    [DllImport("kernel32.dll")]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint state, bool resume);
}
