namespace Aimpad.Core;

[Flags]
public enum ScanScope { Foreground = 1, Desktop = 2, Taskbar = 4, Attention = 8 }

[Flags]
public enum ScanRefreshReason
{
    None = 0, Startup = 1, Structure = 2, Property = 4, Focus = 8,
    Foreground = 16, Invocation = 32, Input = 64, Explicit = 128, WindowLifecycle = 256,
    TaskbarLayout = 512, TaskbarProbe = 1024, ContextChanged = 2048
}

public static class ScanPolicy
{
    public static bool IsShellScope(ScanScope scope) => (scope & (ScanScope.Desktop | ScanScope.Taskbar)) != 0;
    public static bool ShouldRefreshShell(ScanRefreshReason reason) =>
        (reason & (ScanRefreshReason.Startup | ScanRefreshReason.WindowLifecycle |
            ScanRefreshReason.TaskbarLayout | ScanRefreshReason.TaskbarProbe)) != 0;
    public static bool IsValidBounds(Box box) => box.IsValid && box.Width >= 4 && box.Height >= 4;

    public static bool IsActionable(bool isWindow, bool isContainer, bool hasActionPattern,
        bool hasValuePattern, bool focusable, bool typicalInteractiveType, bool unknownType = false) =>
        !isWindow && (unknownType || hasActionPattern || hasValuePattern || (!isContainer && (focusable || typicalInteractiveType)));

    public static bool IsUsable(ScanScope scope, nint capturedForeground, nint currentForeground, bool desktopHasFocus) =>
        (scope & ScanScope.Taskbar) != 0 ||
        ((scope & ScanScope.Desktop) != 0 ? desktopHasFocus : capturedForeground == currentForeground);
}

// A window being shown again after minimization or Task View is not a new app.
// Owned by the native event thread; it retains hidden windows until destruction.
public sealed class WindowLifecycleTracker
{
    private readonly HashSet<nint> windows = new();
    private readonly HashSet<nint> hidden = new();
    public void Seed(nint handle) { if (handle != 0) windows.Add(handle); }
    public bool Open(nint handle, bool eligible) => handle != 0 && eligible && windows.Add(handle);
    public bool Hide(nint handle) => windows.Contains(handle) && hidden.Add(handle);
    public bool Restore(nint handle) => hidden.Remove(handle);
    public bool Close(nint handle) { hidden.Remove(handle); return windows.Remove(handle); }
}

// Multiple UIA callbacks may arrive on different threads. Only the scanner consumes
// the merged reasons; a continuous event stream cannot postpone work indefinitely.
public sealed class ScanRefreshGate(int minimumIntervalMs = 80)
{
    private int pending;
    private long lastConsumed = -minimumIntervalMs;
    public ScanRefreshReason Pending => (ScanRefreshReason)Volatile.Read(ref pending);
    public int WaitMs(long now) => Pending == ScanRefreshReason.None ? Timeout.Infinite :
        (int)Math.Max(0, lastConsumed + minimumIntervalMs - now);
    public void Signal(ScanRefreshReason reason) => Interlocked.Or(ref pending, (int)reason);
    public ScanRefreshReason Consume(long now)
    {
        if (now - lastConsumed < minimumIntervalMs) return ScanRefreshReason.None;
        var reasons = (ScanRefreshReason)Interlocked.Exchange(ref pending, 0);
        if (reasons != ScanRefreshReason.None) lastConsumed = now;
        return reasons;
    }
}
