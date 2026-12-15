using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
    private void Publish(nint foreground)
    {
        // The worker also wakes to check the foreground. Reuse the immutable snapshot on idle wakes.
        var previous = ownSnapshot;
        int pending = 0, subscribed = 0, length = 0, count = 0, skipped = 0;
        var changed = previous.Foreground != foreground;
        foreach (var state in states.Values)
        {
            if (state.Active || state.Dirty || state.DirtySubtrees.Count > 0) pending++;
            var watching = WatchActive(state);
            if (watching) subscribed++;
            if (state.Published is not { } root) continue;
            if (root.EventsSubscribed != watching) state.Published = root = root with { EventsSubscribed = watching };
            if (length >= previous.Roots.Length || !ReferenceEquals(root, previous.Roots[length])) changed = true;
            length++;
            count += root.Targets.Length;
            skipped += root.SkippedNodes;
        }
        Volatile.Write(ref subscribedRoots, subscribed);
        if (!changed && length == previous.Roots.Length && pending == publishedPending) return;
        publishedPending = pending;
        var roots = new RootScanSnapshot[length];
        var index = 0;
        foreach (var state in states.Values)
            if (state.Published is { } root) roots[index++] = root;
        var now = Environment.TickCount64;
        var status = appSkipped
            ? L.Get("ScanAppWhitelisted")
            : L.Format("ScanControlsCount", shellOnly ? L.Get("ScanShellLabel") : "App", count) +
              (pending > 0 ? L.Format("ScanPendingRegions", pending) : L.Get("ScanReady")) +
              (skipped > 0 ? L.Format("ScanSkippedNodes", skipped) : "");
        Volatile.Write(ref ownSnapshot, new(roots, now, foreground, status)); PublishCombined();
    }

    private void PublishCombined()
    {
        lock (snapshotLock)
        {
            var app = Volatile.Read(ref ownSnapshot); var shell = shellScanner?.Snapshot;
            Volatile.Write(ref snapshot, shell is null ? app : new(app.Roots.Concat(shell.Roots).ToArray(), Environment.TickCount64, app.Foreground, app.Status + " | " + shell.Status));
        }
        published?.Invoke();
    }
}
