using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed partial class TargetScanner
{
    private void ApplyRefresh(ScanRefreshReason reasons, long now)
    {
        var layout = (reasons & ScanRefreshReason.TaskbarLayout) != 0;
        var allTaskbars = layout && dirtyTaskbars.TryRemove(0, out _);
        var probe = (reasons & ScanRefreshReason.TaskbarProbe) != 0 ? Interlocked.Exchange(ref probeHandle, 0) : 0;
        foreach (var state in states.Values)
        {
            if (state.Layout is { } check)
            {
                if (layout && (dirtyTaskbars.TryRemove(state.Root.Handle, out _) || allTaskbars))
                {
                    check.Start(now);
                    state.Probe = false;
                    state.WatchAttempts = 0;
                    state.SuppressTargets = true;
                    if (state.Published is { } previous) state.Published = previous with { Targets = [], Entries = [], Complete = false };
                    state.QueueFullScan();
                }
                else if (!state.Active && !state.Dirty && (check.NextAt <= now ||
                    (reasons & ScanRefreshReason.TaskbarProbe) != 0 && (probe == 0 || probe == state.Root.Handle) && !check.Checking))
                {
                    state.Probe = !check.Checking;
                    check.SampleStarted();
                    state.QueueFullScan();
                }
                continue;
            }
            // An explicit refresh also requests another pass but does not itself
            // invalidate data. Repeated hints must not starve long App scans.
            if ((reasons & (ScanRefreshReason.Startup | ScanRefreshReason.WindowLifecycle | ScanRefreshReason.Input |
                ScanRefreshReason.Explicit | ScanRefreshReason.Foreground | ScanRefreshReason.Focus)) != 0)
                state.QueueFullScan(invalidate: (reasons & ScanRefreshReason.ContextChanged) != 0);
            if ((reasons & (ScanRefreshReason.Input | ScanRefreshReason.Explicit | ScanRefreshReason.Foreground)) != 0)
                state.WatchAttempts = 0;
        }
        if (layout)
            foreach (var handle in dirtyTaskbars.Keys)
                if (handle != 0 && !states.ContainsKey(handle)) dirtyTaskbars.TryRemove(handle, out _);
    }

    private bool DiscardIfSuperseded(RootState state)
    {
        if (state.ScanRevision == state.Revision &&
            (state.Layout is null || !dirtyTaskbars.ContainsKey(0) && !dirtyTaskbars.ContainsKey(state.Root.Handle)) &&
            (shellOnly || (refresh.Pending & ScanRefreshReason.ContextChanged) == 0)) return false;
        state.DiscardScan();
        Interlocked.Increment(ref supersededScans);
        return true;
    }
}
