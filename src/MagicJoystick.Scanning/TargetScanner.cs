using System.Collections.Concurrent;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed record ScanSnapshot(RootScanSnapshot[] Roots, long Created, nint Foreground, string Status)
{
    public Target[] Targets
    {
        get
        {
            var now = Environment.TickCount64;
            return Roots.SelectMany(root => root.Candidates(now)).ToArray();
        }
    }

    public IEnumerable<Target> UsableTargets(nint foreground, long now) => UsableTargets(foreground, now, ScanRoots.DesktopHasFocus(foreground));

    public IEnumerable<Target> UsableTargets(nint foreground, long now, bool desktopHasFocus) => Roots
        .Where(root => ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus))
        .SelectMany(root => root.Candidates(now));

    public void CollectNearby(nint foreground, bool desktopHasFocus, Vec origin, double radius,
        Func<Vec, nint> rootAt, List<Target> result)
    {
        result.Clear();
        var left = origin.X - radius;
        var right = origin.X + radius;
        var top = origin.Y - radius;
        var bottom = origin.Y + radius;
        foreach (var root in Roots)
        {
            if (!ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus)) continue;
            foreach (var target in root.Targets)
            {
                var box = target.Bounds;
                if (box.X > right || box.Y > bottom || box.X + box.Width < left || box.Y + box.Height < top) continue;
                if (box.EdgeDistance(origin) <= radius && rootAt(box.Center) == target.Window) result.Add(target);
            }
        }
    }
}

public sealed record ScannerDiagnostics(long StructureEvents, long PropertyEvents, long FocusEvents,
    long InvocationEvents, long ForegroundChanges, long InputRequests, long RefreshBatches,
    bool FocusSubscribed, int SubscribedRoots, string LastReason,
    long AppScanPasses, long DesktopScanPasses, long TaskbarScanPasses, long WindowLifecycleEvents,
    bool LifecycleHookRegistered, int AppWorkerThreadId, int ShellWorkerThreadId,
    long NodeFailures, long NodeRetries, long NodeSkips, long TransportFailures, long EmptyScans, long FocusQueries,
    int AppHostProcessId, int ShellHostProcessId, int FocusHostProcessId, ScanFailureDiagnostic? LastFailure,
    long LeafPatches = 0, long SubtreeScanPasses = 0, long SupersededScans = 0, long TaskbarChanges = 0);

public sealed record ScannerTestOptions(Func<nint> Foreground, Func<bool, nint, nint, ScanRoot[]> Roots,
    Func<ScanRoot, int, string> Behavior, int TimeoutMs = 1500, Action<ScanFailureDiagnostic>? FailureReported = null,
    Func<nint>? Attention = null);

public sealed class TargetScanner : IDisposable
{
    private const int MaxCoalescedSubtrees = 6;

    private sealed class RootState(ScanRoot root)
    {
        internal readonly ScanRoot Root = root;
        internal RootScanSnapshot? Published;
        internal CachedTarget[] Committed { get; private set; } = [];
        internal Target[] CommittedTargets { get; private set; } = [];
        internal bool HasCommitted { get; private set; }
        internal string? RootRuntimeId;
        internal NodeRecovery Recovery = NodeRecovery.Empty();
        internal readonly Queue<string> DirtySubtrees = new();
        internal readonly HashSet<string> DirtySubtreeSet = new(StringComparer.Ordinal);
        internal string? ActiveSubtreeId;
        internal string[]? ActiveSubtreeAncestors;
        internal bool Dirty = true, Active, RemoteStarted, EventsSubscribed;
        internal int RemoteGeneration, WatchGeneration, WatchAttempts, SetupFailures, Starts;
        internal long Cycle, RetryAt, WatchRetryAt;
        internal long Revision, ScanRevision, ScanStarted;
        internal readonly TaskbarLayoutCheck? Layout = root.Scope == ScanScope.Taskbar ? new() : null;
        internal bool Probe, SuppressTargets;
        private HashSet<string>? disabledChecks;
        private long checkDisabledAt;

        internal bool HasTarget(string id)
        {
            foreach (var entry in Committed)
                if (entry.RuntimeId == id) return true;
            return false;
        }

        // Some providers omit IsEnabled=true after a brief disable. Verify only
        // controls we actually lost, once, without polling permanently disabled UI.
        internal void CheckDisabledLater(string id)
        {
            disabledChecks ??= new(StringComparer.Ordinal);
            if (disabledChecks.Count == 0) checkDisabledAt = Environment.TickCount64 + 250;
            if (disabledChecks.Count <= MaxCoalescedSubtrees) disabledChecks.Add(id);
        }

        internal void RecheckDisabled(long now)
        {
            if (Active || disabledChecks is not { Count: > 0 } || now < checkDisabledAt) return;
            if (disabledChecks.Count > MaxCoalescedSubtrees) QueueFullScan();
            else
                foreach (var id in disabledChecks)
                    if (!HasTarget(id)) QueueSubtreeScan(id);
            disabledChecks.Clear();
        }

        internal void Commit(CachedTarget[] entries)
        {
            CommittedTargets = NestedTargetFilter.Filter(entries);
            Committed = entries;
            HasCommitted = true;
        }

        internal void QueueFullScan(bool invalidate = true)
        {
            if (invalidate) Revision++;
            Dirty = true;
            DirtySubtrees.Clear();
            DirtySubtreeSet.Clear();
        }

        internal void QueueSubtreeScan(string subtreeId)
        {
            Revision++;
            if (Dirty) return;
            if (DirtySubtreeSet.Add(subtreeId)) DirtySubtrees.Enqueue(subtreeId);
            if (DirtySubtrees.Count > MaxCoalescedSubtrees) QueueFullScan();
        }

        internal void DiscardScan()
        {
            // A superseded full scan can contain unrelated work. Repeat the original
            // scope even when the only newer change was an in-place property patch.
            if (ActiveSubtreeId is { } id) QueueSubtreeScan(id);
            else QueueFullScan();
            Active = RemoteStarted = false;
            ActiveSubtreeId = null;
            ActiveSubtreeAncestors = null;
            Recovery = NodeRecovery.Empty();
            if (!HasCommitted) Published = null;
        }

        internal string[] FindBaseAncestors(string subtreeId)
        {
            foreach (var entry in Committed)
            {
                var idx = Array.IndexOf(entry.Ancestors, subtreeId);
                if (idx > 0) return entry.Ancestors[..idx];
                if (idx == 0) return Array.Empty<string>();
            }
            return RootRuntimeId is not null && RootRuntimeId != subtreeId ? [RootRuntimeId] : Array.Empty<string>();
        }
    }

    private readonly Thread worker;
    private readonly bool shellOnly;
    private readonly Action<ScanScope>? beforeScan;
    private readonly ScannerTestOptions? test;
    private readonly UiaHostClient host;
    private readonly UiaHostClient? focusHost;
    private readonly TargetScanner? shellScanner;
    private readonly ApplicationWindowMonitor? windowMonitor;
    private readonly Func<nint, bool>? skipApplication;
    private bool appSkipped;
    private readonly AutoResetEvent wake = new(false);
    private readonly ScanRefreshGate refresh = new();
    private readonly ConcurrentDictionary<nint, byte> dirtyTaskbars = new();
    private nint probeHandle;
    private long nextProximityCheck, supersededScans, taskbarChanges;
    private readonly ConcurrentQueue<(nint Handle, UiChangeEvent Change)> pendingChanges = new();
    private readonly ConcurrentQueue<UiaMessage> nodeEvents = new();
    private readonly Dictionary<nint, RootState> states = new();
    private readonly object snapshotLock = new();
    private volatile Action? published;
    private volatile bool stop;
    private nint observedForeground;
    private long nextCycle, structureEvents, propertyEvents, focusEvents, invocationEvents, foregroundChanges, inputRequests, refreshBatches;
    private long appScanPasses, desktopScanPasses, taskbarScanPasses, windowLifecycleEvents;
    private long nodeFailures, nodeRetries, nodeSkips, transportFailures, emptyScans, focusQueries, leafPatches, subtreeScanPasses;
    private int subscribedRoots;
    private int publishedPending = -1;
    private string lastReason = "Startup";
    private ScanFailureDiagnostic? lastFailure;
    private ScanSnapshot ownSnapshot = new(Array.Empty<RootScanSnapshot>(), 0, 0, "App · 等待控件扫描");
    private ScanSnapshot snapshot = new(Array.Empty<RootScanSnapshot>(), 0, 0, "等待控件扫描");

    public ScanSnapshot Snapshot => Volatile.Read(ref snapshot);

    public ScannerDiagnostics Diagnostics
    {
        get
        {
            var shell = shellScanner?.Diagnostics;
            var ownFailure = Volatile.Read(ref lastFailure);
            var latest = ownFailure is null ? shell?.LastFailure : shell?.LastFailure is { } other && other.Utc > ownFailure.Utc ? other : ownFailure;
            return new(Interlocked.Read(ref structureEvents), Interlocked.Read(ref propertyEvents), Interlocked.Read(ref focusEvents),
                Interlocked.Read(ref invocationEvents), Interlocked.Read(ref foregroundChanges), Interlocked.Read(ref inputRequests),
                Interlocked.Read(ref refreshBatches), focusHost?.FocusSubscribed == true, Volatile.Read(ref subscribedRoots), Volatile.Read(ref lastReason),
                Interlocked.Read(ref appScanPasses), shell?.DesktopScanPasses ?? Interlocked.Read(ref desktopScanPasses),
                shell?.TaskbarScanPasses ?? Interlocked.Read(ref taskbarScanPasses), Interlocked.Read(ref windowLifecycleEvents),
                windowMonitor?.Registered == true, shellOnly ? 0 : worker.ManagedThreadId,
                shell?.ShellWorkerThreadId ?? (shellOnly ? worker.ManagedThreadId : 0),
                Interlocked.Read(ref nodeFailures) + (shell?.NodeFailures ?? 0), Interlocked.Read(ref nodeRetries) + (shell?.NodeRetries ?? 0),
                Interlocked.Read(ref nodeSkips) + (shell?.NodeSkips ?? 0), Interlocked.Read(ref transportFailures) + (shell?.TransportFailures ?? 0),
                Interlocked.Read(ref emptyScans) + (shell?.EmptyScans ?? 0), Interlocked.Read(ref focusQueries),
                shellOnly ? 0 : host.ProcessId, shell?.ShellHostProcessId ?? (shellOnly ? host.ProcessId : 0),
                focusHost?.ProcessId ?? 0, latest,
                Interlocked.Read(ref leafPatches), Interlocked.Read(ref subtreeScanPasses),
                Interlocked.Read(ref supersededScans) + (shell?.SupersededScans ?? 0),
                shell?.TaskbarChanges ?? Interlocked.Read(ref taskbarChanges));
        }
    }

    public TargetScanner(Action<ScanScope>? beforeScan = null, ScannerTestOptions? test = null,
        Func<nint, bool>? skipApplication = null) : this(false, beforeScan, test, skipApplication) { }

    private TargetScanner(bool shellOnly, Action<ScanScope>? beforeScan, ScannerTestOptions? test, Func<nint, bool>? skipApplication = null)
    {
        this.shellOnly = shellOnly; this.beforeScan = beforeScan; this.test = test;
        this.skipApplication = skipApplication;
        // Shell layout notifications stay in the Shell host. App focus and
        // property subscriptions survive a traversal host restart.
        host = new(true, message =>
        {
            if (message.Reason == ScanRefreshReason.TaskbarLayout) InvalidateTaskbar((nint)message.Handle);
            else nodeEvents.Enqueue(message);
        }, test is not null);
        if (!shellOnly)
        {
            focusHost = new(false, message =>
            {
                if (message.Reason == ScanRefreshReason.Focus)
                { Interlocked.Increment(ref focusEvents); RequestRefresh(ScanRefreshReason.Focus); }
                else RootChanged((nint)message.Handle, message.Change ?? new UiChangeEvent(message.Reason));
            }, test is not null);
            shellScanner = new(true, beforeScan, test); shellScanner.published = PublishCombined;
        }
        worker = new Thread(Work) { IsBackground = true, Name = shellOnly ? "Desktop/taskbar coordinator" : "App scan coordinator" };
        refresh.Signal(ScanRefreshReason.Startup); worker.Start();
        if (!shellOnly && test is null) windowMonitor = new(() =>
        { Interlocked.Increment(ref windowLifecycleEvents); RequestRefresh(ScanRefreshReason.WindowLifecycle); },
            () => shellScanner!.InvalidateTaskbar(0));
    }

    private nint Foreground() => test?.Foreground() ?? NativeWindows.GetForegroundWindow();

    private ScanRoot[] Roots(nint foreground, nint attention) => test?.Roots(shellOnly, foreground, attention) ??
        (shellOnly ? ScanRoots.DiscoverShell() : ScanRoots.DiscoverActive(foreground, attention));

    public void NotifyForegroundWindow(nint foreground)
    {
        if (Interlocked.Exchange(ref observedForeground, foreground) == foreground) return;
        Interlocked.Increment(ref foregroundChanges); RequestRefresh(ScanRefreshReason.Foreground);
    }

    public void RequestRefresh(ScanRefreshReason reason = ScanRefreshReason.Explicit)
    {
        if (stop || shellOnly && !ScanPolicy.ShouldRefreshShell(reason)) return;
        if (!shellOnly && ScanPolicy.ShouldRefreshShell(reason))
        {
            shellScanner!.RequestRefresh(reason);
            reason &= ~(ScanRefreshReason.TaskbarLayout | ScanRefreshReason.TaskbarProbe);
            if (reason == ScanRefreshReason.None) return;
        }
        if (shellOnly && (reason & (ScanRefreshReason.WindowLifecycle | ScanRefreshReason.TaskbarLayout)) != 0)
        {
            InvalidateTaskbar(0, reason);
            return;
        }
        if ((reason & ScanRefreshReason.Input) != 0) Interlocked.Increment(ref inputRequests);
        Signal(reason);
    }

    private void InvalidateTaskbar(nint handle, ScanRefreshReason reason = ScanRefreshReason.TaskbarLayout)
    {
        if (stop) return;
        dirtyTaskbars[handle] = 0;
        Interlocked.Increment(ref taskbarChanges);
        Signal(reason | ScanRefreshReason.TaskbarLayout);
    }

    // Called only during actual snap searches. No UIA calls on the input thread.
    public void CheckNearbyTaskbar(Vec origin, double radius)
    {
        var now = Environment.TickCount64;
        if (shellScanner is null || stop || now < nextProximityCheck) return;
        nextProximityCheck = now + 150;
        foreach (var root in shellScanner.Snapshot.Roots)
        {
            if (root.Root.Scope != ScanScope.Taskbar || now - root.Updated < 2500 ||
                !NativeWindows.NearWindow(root.Root.Handle, origin, radius)) continue;
            Interlocked.Exchange(ref shellScanner.probeHandle, root.Root.Handle);
            shellScanner.Signal(ScanRefreshReason.TaskbarProbe);
            break;
        }
    }

    public void NotifyChange(nint handle, UiChangeEvent change) => RootChanged(handle, change);

    private void RootChanged(nint handle, UiChangeEvent change)
    {
        if (stop) return;
        if (change.Reason == ScanRefreshReason.Structure) Interlocked.Increment(ref structureEvents);
        if (change.Reason == ScanRefreshReason.Property) Interlocked.Increment(ref propertyEvents);
        if (change.Reason == ScanRefreshReason.Invocation) Interlocked.Increment(ref invocationEvents);
        pendingChanges.Enqueue((handle, change));
        Signal(change.Reason);
    }

    private void Signal(ScanRefreshReason reason)
    { refresh.Signal(reason); try { wake.Set(); } catch (ObjectDisposedException) { } }

    private UiaMessage Send(UiaHostClient client, UiaRequest request, nint foreground, int? timeout = null) =>
        client.Send(request, () => stop || !shellOnly && Foreground() != foreground, timeout ?? test?.TimeoutMs ?? NodeRetryPolicy.TimeoutMs);

    private void Report(ScanFailureDiagnostic entry)
    {
        Volatile.Write(ref lastFailure, entry);
        if (test is null) _ = ScanFailureLog.AppendAsync(entry); else test.FailureReported?.Invoke(entry);
    }

    private void ApplyNode(RootState state, NodeProgress node, string kind = "NodeError")
    {
        var previous = state.Recovery.Failures.GetValueOrDefault(node.Key);
        state.Recovery.Apply(node);
        if (!shellOnly && state.HasCommitted && node.Read is { Rejection: NodeRejection.Disabled, RuntimeId: { } id } &&
            state.HasTarget(id))
            state.CheckDisabledLater(id);
        if (!node.Failed || node.Attempt <= previous) return;
        Interlocked.Increment(ref nodeFailures);
        if (previous == 0) Interlocked.Increment(ref nodeRetries);
        var skipped = node.Attempt >= NodeRetryPolicy.MaximumAttempts;
        if (skipped) Interlocked.Increment(ref nodeSkips);
        Report(new(DateTimeOffset.UtcNow, $"0x{state.Root.Handle:X}", state.Root.Scope.ToString(), node.Attempt,
            kind, "node", node.Phase, state.Recovery.TargetCount,
            state.Published?.Visited ?? 0, state.Published?.PendingDepth ?? 0, skipped, node.ErrorType, node.Key));
    }

    private void DrainNodes()
    {
        while (nodeEvents.TryDequeue(out var message))
            if (message.Node is { } node && states.TryGetValue((nint)message.Handle, out var state) && message.Cycle == state.Cycle)
                ApplyNode(state, node);
    }

    private bool DrainChanges(nint foreground)
    {
        var patchedAny = false;
        while (pendingChanges.TryDequeue(out var item))
        {
            if (!states.TryGetValue(item.Handle, out var state)) continue;
            if (ApplyTargetedChange(state, item.Change, foreground)) patchedAny = true;
        }
        return patchedAny;
    }

    private bool ApplyTargetedChange(RootState state, UiChangeEvent change, nint foreground)
    {
        if (!state.HasCommitted)
        {
            state.QueueFullScan();
            return false;
        }
        // Direct O(1) removal for StructureChangeType.ChildRemoved when removed RuntimeId is known.
        if (change.Reason == ScanRefreshReason.Structure && change.StructureChangeType == 1 && !string.IsNullOrWhiteSpace(change.RemovedRuntimeId))
        {
            var removedId = change.RemovedRuntimeId;
            var kept = state.Committed.Where(entry => entry.RuntimeId != removedId && !entry.Ancestors.Contains(removedId)).ToArray();
            if (kept.Length != state.Committed.Length)
            {
                CommitPatched(state, kept, foreground);
                return true;
            }
            if (!string.IsNullOrWhiteSpace(change.RuntimeId) && change.RuntimeId != state.RootRuntimeId)
            {
                state.QueueSubtreeScan(change.RuntimeId);
                return false;
            }
            return false;
        }
        // Zero-scan leaf property patching for Name / IsEnabled / IsOffscreen / BoundingRectangle.
        if (change.Reason == ScanRefreshReason.Property && !string.IsNullOrWhiteSpace(change.RuntimeId) &&
            change.PropertyId is AutomationEventSink.NamePropertyId or AutomationEventSink.IsEnabledPropertyId
                or AutomationEventSink.IsOffscreenPropertyId or AutomationEventSink.BoundingRectanglePropertyId)
        {
            var id = change.RuntimeId;
            if (id == state.RootRuntimeId && change.PropertyId == AutomationEventSink.BoundingRectanglePropertyId)
            {
                state.QueueFullScan();
                return false;
            }
            var index = Array.FindIndex(state.Committed, entry => entry.RuntimeId == id);
            if (change.PropertyId == AutomationEventSink.BoundingRectanglePropertyId &&
                state.Committed.Any(entry => entry.RuntimeId != id && entry.Ancestors.Contains(id)))
            {
                state.QueueSubtreeScan(id);
                return false;
            }
            var invalidVisibility = change.IsEnabled == false || change.IsOffscreen == true;
            var hasRect = change.X.HasValue && change.Y.HasValue && change.Width.HasValue && change.Height.HasValue;
            var invalidRect = hasRect && (!double.IsFinite(change.X!.Value) || !double.IsFinite(change.Y!.Value) ||
                !double.IsFinite(change.Width!.Value) || !double.IsFinite(change.Height!.Value) ||
                change.Width.Value < 4 || change.Height.Value < 4);
            if (index >= 0)
            {
                if (invalidVisibility || invalidRect)
                {
                    if (change.IsEnabled == false) state.CheckDisabledLater(id);
                    var kept = state.Committed.Where(entry => entry.RuntimeId != id && !entry.Ancestors.Contains(id)).ToArray();
                    CommitPatched(state, kept, foreground);
                    return true;
                }
                var existing = state.Committed[index];
                var newBox = hasRect ? new Box(change.X!.Value, change.Y!.Value, change.Width!.Value, change.Height!.Value) : existing.Target.Bounds;
                if (hasRect && test is null && !shellOnly && NativeWindows.RootAt(newBox.Center) != state.Root.HitWindow)
                {
                    var kept = state.Committed.Where(entry => entry.RuntimeId != id).ToArray();
                    CommitPatched(state, kept, foreground);
                    return true;
                }
                var newName = !string.IsNullOrWhiteSpace(change.Name) ? change.Name : existing.Target.Name;
                if (newName == existing.Target.Name && newBox == existing.Target.Bounds) return false;
                var updated = existing with { Target = existing.Target with { Name = newName, Bounds = newBox } };
                var next = (CachedTarget[])state.Committed.Clone();
                next[index] = updated;
                CommitPatched(state, next, foreground);
                return true;
            }
            if (invalidVisibility || invalidRect) return false;
            if (id != state.RootRuntimeId) state.QueueSubtreeScan(id);
            else state.QueueFullScan();
            return false;
        }
        // Container-scoped changes (Structure add/invalidate/reorder, ExpandCollapse, Scroll, MenuOpened).
        if (!string.IsNullOrWhiteSpace(change.RuntimeId) && change.RuntimeId != state.RootRuntimeId)
        {
            state.QueueSubtreeScan(change.RuntimeId);
            return false;
        }
        state.QueueFullScan();
        return false;
    }

    private void CommitPatched(RootState state, CachedTarget[] entries, nint foreground)
    {
        state.Revision++;
        state.Commit(entries);
        Interlocked.Increment(ref leafPatches);
        if (state.Published is not null)
        {
            state.Published = state.Published with
            {
                Targets = state.CommittedTargets,
                Entries = state.Committed,
                Updated = Environment.TickCount64,
                Foreground = foreground,
                EventsSubscribed = WatchActive(state)
            };
        }
    }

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
            // A focus/input hint requests another pass but does not itself
            // invalidate data. Repeated hints must not starve long App scans.
            if ((reasons & (ScanRefreshReason.Startup | ScanRefreshReason.WindowLifecycle | ScanRefreshReason.Input |
                ScanRefreshReason.Explicit | ScanRefreshReason.Foreground | ScanRefreshReason.Focus)) != 0)
                state.QueueFullScan(invalidate: (reasons & ScanRefreshReason.Explicit) != 0);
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
            (shellOnly || (refresh.Pending & ScanRefreshReason.Explicit) == 0)) return false;
        state.DiscardScan();
        Interlocked.Increment(ref supersededScans);
        return true;
    }

    private void Work()
    {
        nint foreground = 0, attention = 0;
        var focusPending = !shellOnly; var focusAttempts = 0;
        long focusRetryAt = 0;
        try
        {
            while (!stop)
            {
                try
                {
                    DrainNodes();
                    var now = Environment.TickCount64; var current = Foreground();
                    var changed = !shellOnly && current != foreground;
                    if (!shellOnly) NotifyForegroundWindow(current);
                    if (changed) { host.Stop(); attention = 0; focusPending = true; focusAttempts = 0; }
                    foreground = current;
                    var reasons = refresh.Consume(now);
                    if (reasons != ScanRefreshReason.None)
                    {
                        Interlocked.Increment(ref refreshBatches); Volatile.Write(ref lastReason, reasons.ToString());
                        if (!shellOnly) { focusPending = true; focusAttempts = 0; focusRetryAt = 0; }
                    }
                    // Filtering only the cursor would still walk Steam's web UI and
                    // receive its event stream. Pause both app workers, never Shell.
                    if (skipApplication is not null && (changed || (reasons & ScanRefreshReason.Explicit) != 0))
                    {
                        var skip = foreground != 0 && skipApplication(foreground);
                        if (skip != appSkipped) publishedPending = -1;
                        appSkipped = skip;
                        if (appSkipped)
                        {
                            if (!changed) host.Stop();
                            focusHost!.Stop();
                            states.Clear();
                            attention = 0;
                        }
                    }
                    if (appSkipped) focusPending = false;
                    else if (changed || states.Count == 0 || shellOnly && ScanPolicy.ShouldRefreshShell(reasons))
                        SynchronizeRoots(Roots(foreground, attention), foreground);
                    if (DrainChanges(foreground)) Publish(foreground);
                    if (shellOnly || reasons != ScanRefreshReason.None) ApplyRefresh(reasons, now);
                    if (shellOnly && (reasons & ScanRefreshReason.TaskbarLayout) != 0) Publish(foreground);
                    // Discovery is event-driven and independent of every scan state.
                    if (!shellOnly && focusPending && now >= focusRetryAt)
                    {
                        try
                        {
                            Interlocked.Increment(ref focusQueries);
                            attention = (nint)Send(focusHost!, new(0, "focus", Handle: test?.Attention?.Invoke() ?? 0, Foreground: foreground), foreground).Attention;
                            if (attention != 0 && skipApplication?.Invoke(attention) == true) attention = 0;
                            focusPending = false; focusAttempts = 0;
                            SynchronizeRoots(Roots(foreground, attention), foreground);
                        }
                        catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException)
                        {
                            focusAttempts++; focusPending = focusAttempts < NodeRetryPolicy.MaximumAttempts;
                            focusRetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
                            ReportInfrastructure(null, ex, "focus", foreground);
                        }
                    }
                    foreach (var state in states.Values)
                    {
                        if (stop || !shellOnly && Foreground() != foreground) break;
                        now = Environment.TickCount64;
                        state.RecheckDisabled(now);
                        var watcher = shellOnly ? host : focusHost!;
                        // ElementFromHandle during event registration can stall even when
                        // traversal works. Publish the first taskbar first and bound retries.
                        var canWatch = !shellOnly || state.Layout is not null && state.HasCommitted && !state.Active && !state.Dirty;
                        if (canWatch && state.WatchAttempts < 2 && now >= state.WatchRetryAt && !WatchActive(state))
                        {
                            state.WatchAttempts++;
                            try
                            {
                                state.EventsSubscribed = Send(watcher, new(0, "watch", Handle: state.Root.Handle,
                                    Scope: state.Root.Scope, OwnerProcessId: Environment.ProcessId), foreground,
                                    shellOnly ? 400 : null).EventsSubscribed;
                                state.WatchGeneration = watcher.Generation;
                                if (state.EventsSubscribed) state.WatchAttempts = 0;
                            }
                            catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException)
                            { state.EventsSubscribed = false; ReportInfrastructure(state, ex, "watch", foreground); }
                            state.WatchRetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
                        }
                        if (state.Active && DiscardIfSuperseded(state)) continue;
                        if (state.Layout is not null && (dirtyTaskbars.ContainsKey(0) || dirtyTaskbars.ContainsKey(state.Root.Handle))) continue;
                        if (!state.Active && (state.Dirty || state.DirtySubtrees.Count > 0))
                        {
                            if (state.Dirty)
                            {
                                state.Dirty = false;
                                state.DirtySubtrees.Clear();
                                state.DirtySubtreeSet.Clear();
                                state.ActiveSubtreeId = null;
                                state.ActiveSubtreeAncestors = null;
                            }
                            else
                            {
                                var subtreeId = state.DirtySubtrees.Dequeue();
                                state.DirtySubtreeSet.Remove(subtreeId);
                                state.ActiveSubtreeId = subtreeId;
                                state.ActiveSubtreeAncestors = state.FindBaseAncestors(subtreeId);
                            }
                            state.Active = true; state.RemoteStarted = false; state.SetupFailures = 0;
                            state.ScanRevision = state.Revision; state.ScanStarted = Environment.TickCount64;
                            state.Recovery = NodeRecovery.Empty(); state.Cycle = ++nextCycle; state.Starts++;
                            beforeScan?.Invoke(state.Root.Scope);
                        }
                        if (!state.Active || now < state.RetryAt) continue;
                        try
                        {
                            if (!state.RemoteStarted || state.RemoteGeneration != host.Generation)
                            {
                                var beginReply = Send(host, new(0, "begin",
                                    Handle: state.Root.Handle, HitWindow: state.Root.HitWindow, Scope: state.Root.Scope,
                                    Foreground: foreground, VerifyOcclusion: !shellOnly, OwnerProcessId: Environment.ProcessId,
                                    TestBehavior: test?.Behavior(state.Root, state.Starts), Recovery: state.Recovery, Cycle: state.Cycle,
                                    SubtreeRuntimeId: state.ActiveSubtreeId, SubtreeAncestors: state.ActiveSubtreeAncestors), foreground);
                                if (state.ActiveSubtreeId is not null && !beginReply.SubtreeResolved)
                                {
                                    // Subtree node is no longer indexed (e.g., host restarted or new element);
                                    // fall back seamlessly to a full double-buffered scan.
                                    state.ActiveSubtreeId = null;
                                    state.ActiveSubtreeAncestors = null;
                                    state.Recovery = NodeRecovery.Empty();
                                    state.Cycle = ++nextCycle;
                                    Send(host, new(0, "begin",
                                        Handle: state.Root.Handle, HitWindow: state.Root.HitWindow, Scope: state.Root.Scope,
                                        Foreground: foreground, VerifyOcclusion: !shellOnly, OwnerProcessId: Environment.ProcessId,
                                        TestBehavior: test?.Behavior(state.Root, state.Starts), Recovery: state.Recovery, Cycle: state.Cycle), foreground);
                                }
                                state.RemoteStarted = true; state.RemoteGeneration = host.Generation;
                            }
                            var scan = Send(host, new(0, "advance", Handle: state.Root.Handle, Foreground: foreground, Cycle: state.Cycle), foreground).Scan
                                ?? throw new UiaRemoteException("Missing scan snapshot", "advance", null);
                            DrainNodes();
                            // The provider can take a full slice to reply. Apply any patches
                            // received in that interval before accepting even a partial result.
                            if (DrainChanges(foreground)) Publish(foreground);
                            if (DiscardIfSuperseded(state)) continue;
                            if (scan.Complete)
                            {
                                var entries = scan.GetEntries(state.Recovery);
                                state.Active = false; state.RemoteStarted = false;
                                state.Recovery = NodeRecovery.Empty();
                                if (state.ActiveSubtreeId is { } subtreeId)
                                {
                                    var merged = state.Committed
                                        .Where(entry => entry.RuntimeId != subtreeId && !entry.Ancestors.Contains(subtreeId))
                                        .Concat(entries)
                                        .DistinctBy(entry => entry.Target.Bounds)
                                        .ToArray();
                                    state.Commit(merged);
                                    state.ActiveSubtreeId = null;
                                    state.ActiveSubtreeAncestors = null;
                                    Interlocked.Increment(ref subtreeScanPasses);
                                }
                                else
                                {
                                    state.Layout?.Completed(state.ScanStarted, Environment.TickCount64, state.Committed, entries, state.Probe);
                                    state.Probe = state.SuppressTargets = false;
                                    state.Commit(entries);
                                    if (scan.RootRuntimeId is not null) state.RootRuntimeId = scan.RootRuntimeId;
                                    if (entries.Length == 0) Interlocked.Increment(ref emptyScans);
                                    if ((state.Root.Scope & ScanScope.Desktop) != 0) Interlocked.Increment(ref desktopScanPasses);
                                    else if ((state.Root.Scope & ScanScope.Taskbar) != 0) Interlocked.Increment(ref taskbarScanPasses);
                                    else Interlocked.Increment(ref appScanPasses);
                                }
                            }
                            // Cold scans expose partial data. Rescans reuse the last filtered buffer until commit.
                            if (state.SuppressTargets) continue;
                            var visible = state.HasCommitted ? state.Committed : scan.GetEntries(state.Recovery);
                            var targets = state.HasCommitted ? state.CommittedTargets : NestedTargetFilter.Filter(visible);
                            state.Published = scan.ToSnapshot(state.Root, foreground, visible, targets) with { EventsSubscribed = WatchActive(state) };
                        }
                        catch (UiaNoResponseException ex)
                        {
                            DrainNodes(); host.Stop(); state.RemoteStarted = false;
                            Interlocked.Increment(ref transportFailures);
                            if (ex.Node is { } failedNode)
                            {
                                ApplyNode(state, failedNode with { Pending = false, Failed = true, ErrorType = ex.Kind }, ex.Kind);
                                state.RetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
                            }
                            else PauseSetup(state, ex, foreground);
                            PublishRecovery(state, foreground, ex);
                        }
                        catch (UiaRemoteException ex)
                        { DrainNodes(); state.RemoteStarted = false; PauseSetup(state, ex, foreground); PublishRecovery(state, foreground, ex); }
                        Publish(foreground);
                    }
                    Publish(foreground);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    publishedPending = -1;
                    Volatile.Write(ref ownSnapshot, ownSnapshot with { Status = "扫描调度错误 · " + ex.GetType().Name }); PublishCombined();
                }
                var pending = states.Values.Any(state => state.Active || state.Dirty || state.DirtySubtrees.Count > 0 ||
                    (!shellOnly || state.Layout is not null && state.HasCommitted) && state.WatchAttempts < 2 && !WatchActive(state)) || focusPending;
                var wait = pending ? 20 : shellOnly ? int.MaxValue : 100;
                var timestamp = Environment.TickCount64;
                var gateWait = refresh.WaitMs(timestamp);
                if (gateWait != Timeout.Infinite) wait = Math.Min(wait, gateWait);
                if (shellOnly)
                    foreach (var state in states.Values)
                        if (state.Layout?.NextAt is { } due) wait = (int)Math.Clamp(due - timestamp, 0, wait);
                wake.WaitOne(wait == int.MaxValue ? Timeout.Infinite : wait);
            }
        }
        finally { host.Dispose(); focusHost?.Dispose(); wake.Dispose(); }
    }

    private bool WatchActive(RootState state) => state.EventsSubscribed && state.WatchGeneration == (shellOnly ? host : focusHost!).Generation;

    private void ReportInfrastructure(RootState? state, Exception error, string operation, nint foreground)
    {
        var noResponse = error as UiaNoResponseException;
        Report(new(DateTimeOffset.UtcNow, $"0x{state?.Root.Handle ?? foreground:X}", state?.Root.Scope.ToString() ?? "FocusDiscovery",
            state?.SetupFailures ?? 0, noResponse?.Kind ?? "RemoteError", operation,
            noResponse?.Phase ?? (error as UiaRemoteException)?.Phase, state?.Published?.Targets.Length ?? 0, 0, 0, false, error.GetType().Name));
    }

    private void PauseSetup(RootState state, Exception error, nint foreground)
    {
        state.SetupFailures++; state.RetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
        if (state.SetupFailures >= 2)
        {
            state.Active = false; state.Dirty = false; state.ActiveSubtreeId = null;
            state.Layout?.Stop(); // Allow the next proximity probe to recover a failed refresh.
        }
        ReportInfrastructure(state, error, "setup", foreground);
    }

    private void PublishRecovery(RootState state, nint foreground, Exception error)
    {
        // Never restore invalid taskbar coordinates during node recovery.
        var targets = state.SuppressTargets ? Array.Empty<Target>() :
            state.HasCommitted ? state.CommittedTargets : NestedTargetFilter.Filter(state.Recovery.CollectCachedTargets());
        if (!state.HasCommitted && targets.Length == 0) targets = state.Published?.Targets ?? Array.Empty<Target>();
        var noResponse = error as UiaNoResponseException;
        var remote = error as UiaRemoteException;
        state.Published = new(state.Root, targets, Environment.TickCount64, foreground, false, state.Published?.Visited ?? 0,
            state.Published?.PendingDepth ?? 0, 0, 0, 0, state.Recovery.Failures.Values.Sum(), 0)
        {
            EventsSubscribed = WatchActive(state), NodeRetries = state.Recovery.Retries, SkippedNodes = state.Recovery.SkippedNodes,
            SkippedBranches = state.Recovery.SkippedBranches, Failure = state.Active ? "节点恢复中" : "本次初始化未完成，等待界面变化",
            FailureKind = noResponse?.Kind ?? "RemoteError",
            FailureOperation = noResponse?.Operation ?? remote?.Operation,
            FailurePhase = noResponse?.Phase ?? remote?.Phase,
            Entries = !state.SuppressTargets && state.HasCommitted ? state.Committed : Array.Empty<CachedTarget>(),
            RootRuntimeId = state.RootRuntimeId
        };
    }

    private void SynchronizeRoots(ScanRoot[] roots, nint foreground)
    {
        var handles = roots.Select(root => root.Handle).ToHashSet();
        foreach (var key in states.Keys.Where(key => !handles.Contains(key)).ToArray())
        {
            states.Remove(key);
            foreach (var client in new[] { host, focusHost })
                if (client is not null && client.ProcessId != 0)
                    try { Send(client, new(0, "remove", Handle: key), foreground, 250); }
                    catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException) { client.Stop(); }
        }
        foreach (var root in roots)
            if (!states.TryGetValue(root.Handle, out var state) || state.Root != root) states[root.Handle] = new(root);
    }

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
        var status = appSkipped ? "App · 白名单已暂停扫描" : (shellOnly ? "桌面 / 任务栏" : "App") + $" · {count} 个控件" +
            (pending > 0 ? $" · {pending} 个区域继续扫描" : " · 已就绪") + (skipped > 0 ? $" · 已跳过 {skipped} 个异常节点" : "");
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

    public static Target[] InspectWindow(nint handle)
    {
        var recovery = NodeRecovery.Empty();
        using var inspector = new UiaHostClient(true, message =>
        {
            if (message.Node is { } node) recovery.Apply(node);
        });
        inspector.Send(new(0, "begin", Handle: handle, HitWindow: NativeWindows.GetAncestor(handle, NativeWindows.GaRoot),
            Scope: ScanScope.Foreground, Foreground: handle, VerifyOcclusion: false), () => false);
        WireScan? scan; var until = Environment.TickCount64 + 3000;
        do { scan = inspector.Send(new(0, "advance", Handle: handle, Foreground: handle), () => false).Scan; }
        while (scan is { Complete: false } && Environment.TickCount64 < until);
        return scan is null ? [] : Array.ConvertAll(scan.GetEntries(recovery), entry => entry.Target);
    }

    public void Dispose()
    {
        stop = true; windowMonitor?.Dispose(); shellScanner?.Dispose();
        try { wake.Set(); } catch (ObjectDisposedException) { }
        worker.Join(1000);
    }
}
