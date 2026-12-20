using System.Collections.Concurrent;
using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed record ScannerDiagnostics(long StructureEvents, long PropertyEvents, long FocusEvents,
    long InvocationEvents, long ForegroundChanges, long InputRequests, long RefreshBatches,
    bool FocusSubscribed, int SubscribedRoots, string LastReason,
    long AppScanPasses, long DesktopScanPasses, long TaskbarScanPasses, long WindowLifecycleEvents,
    bool LifecycleHookRegistered, int AppWorkerThreadId, int ShellWorkerThreadId,
    long NodeFailures, long NodeRetries, long NodeSkips, long TransportFailures, long EmptyScans, long FocusQueries,
    int AppHostProcessId, int ShellHostProcessId, int FocusHostProcessId, ScanFailureDiagnostic? LastFailure,
    long LeafPatches = 0, long SubtreeScanPasses = 0, long SupersededScans = 0, long TaskbarChanges = 0, long ChangeOverflows = 0);

public sealed record ScannerTestOptions(Func<nint> Foreground, Func<bool, nint, nint, ScanRoot[]> Roots,
    Func<ScanRoot, int, string> Behavior, int TimeoutMs = 1500, Action<ScanFailureDiagnostic>? FailureReported = null,
    Func<nint>? Attention = null, string? FocusBehavior = null);

public sealed partial class TargetScanner : IDisposable
{
    private readonly Thread worker;
    private readonly bool shellOnly;
    private readonly Action<ScanScope>? beforeScan;
    private readonly ScannerTestOptions? test;
    private readonly UiaHostClient host;
    private readonly UiaHostClient? focusHost;
    private readonly TargetScanner? shellScanner;
    private readonly ApplicationWindowMonitor? windowMonitor;
    private readonly Func<nint, bool>? skipApplication;
    private volatile bool appScanSkipped;
    // Odd versions are paused. Even a pause shorter than a worker iteration
    // invalidates all in-flight requests and cached roots.
    private volatile int pauseVersion;
    private int workerVersion;
    private bool Paused => (pauseVersion & 1) != 0;
    private bool Cancelled => stop || workerVersion != pauseVersion || Paused;
    private readonly AutoResetEvent wake = new(false);
    private readonly ScanRefreshGate refresh = new();
    private readonly ConcurrentDictionary<nint, byte> dirtyTaskbars = new();
    private nint probeHandle;
    private long nextProximityCheck, supersededScans, taskbarChanges;
    private readonly ChangeInbox pendingChanges = new();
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
    private ScanSnapshot ownSnapshot = new([], 0, L.Get("ScanAppWaiting"));
    private ScanSnapshot snapshot = new([], 0, L.Get("ScanGenericWaiting"));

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
                shell?.TaskbarChanges ?? Interlocked.Read(ref taskbarChanges), Interlocked.Read(ref pendingChanges.Overflows));
        }
    }

    public TargetScanner(Action<ScanScope>? beforeScan = null, ScannerTestOptions? test = null,
        Func<nint, bool>? skipApplication = null, bool startPaused = false)
        : this(false, beforeScan, test, skipApplication, startPaused) { }

    private TargetScanner(bool shellOnly, Action<ScanScope>? beforeScan, ScannerTestOptions? test,
        Func<nint, bool>? skipApplication, bool startPaused)
    {
        this.shellOnly = shellOnly; this.beforeScan = beforeScan; this.test = test;
        this.skipApplication = skipApplication;
        pauseVersion = startPaused ? 1 : 0;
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
                { Interlocked.Increment(ref focusVersion); Interlocked.Increment(ref focusEvents); RequestRefresh(ScanRefreshReason.Focus); }
                else RootChanged((nint)message.Handle, message.Change ?? new UiChangeEvent(message.Reason));
            }, test is not null);
            shellScanner = new(true, beforeScan, test, null, startPaused); shellScanner.published = PublishCombined;
        }
        worker = new Thread(Work) { IsBackground = true, Name = shellOnly ? "Desktop/taskbar coordinator" : "App scan coordinator" };
        refresh.Signal(ScanRefreshReason.Startup); worker.Start();
        if (!shellOnly && test is null) windowMonitor = new(() =>
        { Interlocked.Increment(ref windowLifecycleEvents); RequestRefresh(ScanRefreshReason.WindowLifecycle); },
            () => shellScanner!.InvalidateTaskbar(0));
    }

    private nint Foreground() => test?.Foreground() ?? NativeWindows.GetForegroundWindow();

    // The input thread owns the decision. Only the workers stop their own
    // hosts, so a blocked provider cannot stall input or race a pipe write.
    public void SetPaused(bool paused)
    {
        if (Paused == paused) return;
        shellScanner?.SetPaused(paused);
        lock (snapshotLock)
        {
            // Invalidate the previous editor immediately, even for pause/resume
            // cycles shorter than one coordinator iteration.
            Interlocked.Increment(ref focusVersion);
            pauseVersion++;
            Volatile.Write(ref snapshot, new([], observedForeground,
                L.Get(paused ? "ScanPaused" : "ScanGenericWaiting")));
        }
        Signal(paused ? ScanRefreshReason.None : ScanRefreshReason.Startup);
    }

    private ScanRoot[] Roots(nint foreground, nint attention) => test?.Roots(shellOnly, foreground, attention) ??
        (shellOnly ? ScanRoots.DiscoverShell() : ScanRoots.DiscoverActive(foreground, attention));

    public void NotifyForegroundWindow(nint foreground)
    {
        if (Interlocked.Exchange(ref observedForeground, foreground) == foreground) return;
        Interlocked.Increment(ref focusVersion);
        Interlocked.Increment(ref foregroundChanges); RequestRefresh(ScanRefreshReason.Foreground);
    }

    public void RequestRefresh(ScanRefreshReason reason = ScanRefreshReason.Explicit)
    {
        if ((reason & ScanRefreshReason.ContextChanged) != 0) reason |= ScanRefreshReason.Explicit;
        if (stop || Paused || shellOnly && !ScanPolicy.ShouldRefreshShell(reason)) return;
        if (!shellOnly && ScanPolicy.ShouldRefreshShell(reason))
        {
            shellScanner!.RequestRefresh(reason);
            reason &= ~(ScanRefreshReason.TaskbarLayout | ScanRefreshReason.TaskbarProbe);
            if (reason == ScanRefreshReason.None) return;
        }
        // Clicks and scrolls in a scan-free client should not wake its UIA
        // worker. Foreground and settings changes must still get through.
        if (appScanSkipped && (reason & (ScanRefreshReason.Foreground | ScanRefreshReason.Explicit)) == 0) return;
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
        if (stop || Paused) return;
        dirtyTaskbars[handle] = 0;
        Interlocked.Increment(ref taskbarChanges);
        Signal(reason | ScanRefreshReason.TaskbarLayout);
    }

    // Called only during actual snap searches. No UIA calls on the input thread.
    public void CheckNearbyTaskbar(Vec origin, double radius)
    {
        var now = Environment.TickCount64;
        if (shellScanner is null || stop || Paused || now < nextProximityCheck) return;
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
        if (stop || Paused) return;
        if (change.Reason == ScanRefreshReason.Structure) Interlocked.Increment(ref structureEvents);
        if (change.Reason == ScanRefreshReason.Property) Interlocked.Increment(ref propertyEvents);
        if (change.Reason == ScanRefreshReason.Invocation) Interlocked.Increment(ref invocationEvents);
        pendingChanges.Enqueue(handle, change);
        Signal(change.Reason);
    }

    private void Signal(ScanRefreshReason reason)
    { refresh.Signal(reason); try { wake.Set(); } catch (ObjectDisposedException) { } }

    private UiaMessage Send(UiaHostClient client, UiaRequest request, nint foreground, int? timeout = null) =>
        client.Send(request, () => Cancelled || !shellOnly && Foreground() != foreground,
            timeout ?? test?.TimeoutMs ?? NodeRetryPolicy.TimeoutMs,
            // Stay responsive to removals even when a provider stalls inside
            // one node. This callback runs only on the coordinator thread.
            !shellOnly && request.Operation is "begin" or "advance" ? () =>
            {
                if (DrainChanges(foreground)) Publish(foreground);
            } : null);

    private void Report(ScanFailureDiagnostic entry)
    {
        Volatile.Write(ref lastFailure, entry);
        if (test is null) _ = ScanFailureLog.AppendAsync(entry); else test.FailureReported?.Invoke(entry);
    }

    private void ApplyNode(RootState state, ScanWork job, NodeProgress node, string kind = "NodeError")
    {
        var previous = job.Recovery.Failures.GetValueOrDefault(node.Key);
        job.Recovery.Apply(node);
        if (!shellOnly && state.HasCommitted && node.Read is { Rejection: NodeRejection.Disabled, RuntimeId: { } id } &&
            state.HasTarget(id))
            state.CheckDisabledLater(id);
        if (!node.Failed || node.Attempt <= previous) return;
        Interlocked.Increment(ref nodeFailures);
        if (previous == 0) Interlocked.Increment(ref nodeRetries);
        var skipped = node.Attempt >= NodeRetryPolicy.MaximumAttempts;
        if (skipped) Interlocked.Increment(ref nodeSkips);
        Report(new(DateTimeOffset.UtcNow, $"0x{state.Root.Handle:X}", state.Root.Scope.ToString(), node.Attempt,
            kind, "node", node.Phase, job.Recovery.TargetCount,
            state.Published?.Visited ?? 0, state.Published?.PendingDepth ?? 0, skipped, node.ErrorType, node.Key));
    }

    private void DrainNodes()
    {
        while (nodeEvents.TryDequeue(out var message))
        {
            if (message.Node is not { } node || !states.TryGetValue((nint)message.Handle, out var state)) continue;
            foreach (var job in state.Jobs)
                if (job.Cycle == message.Cycle) { ApplyNode(state, job, node); break; }
        }
    }

    private void ClearScanState()
    {
        editor = null;
        CancelFocus();
        host.Stop();
        focusHost?.Stop();
        states.Clear();
        nodeEvents.Clear();
        pendingChanges.Take();
        dirtyTaskbars.Clear();
        Interlocked.Exchange(ref probeHandle, 0);
        Volatile.Write(ref subscribedRoots, 0);
        focusPending = !shellOnly;
        focusAttempts = 0;
        focusRetryAt = 0;
        publishedPending = -1;
    }

    private void Work()
    {
        nint foreground = 0, attention = 0;
        focusPending = !shellOnly;
        try
        {
            while (!stop)
            {
                try
                {
                    if (workerVersion != pauseVersion)
                    {
                        var version = pauseVersion;
                        ClearScanState();
                        appScanSkipped = false;
                        foreground = attention = 0;
                        lock (snapshotLock)
                        {
                            ownSnapshot = new([], 0, L.Get("ScanGenericWaiting"));
                            workerVersion = version;
                        }
                    }
                    if (Paused) { wake.WaitOne(); continue; }
                    if (Cancelled) continue;
                    DrainNodes();
                    var now = Environment.TickCount64; var current = Foreground();
                    var changed = !shellOnly && current != foreground;
                    if (!shellOnly) NotifyForegroundWindow(current);
                    if (changed) { CancelFocus(); host.Stop(); attention = 0; focusPending = true; focusAttempts = 0; focusRetryAt = 0; }
                    foreground = current;
                    var reasons = refresh.Consume(now);
                    if (reasons != ScanRefreshReason.None)
                    {
                        Interlocked.Increment(ref refreshBatches); Volatile.Write(ref lastReason, reasons.ToString());
                        if (!shellOnly) { focusPending = true; focusAttempts = 0; focusRetryAt = 0; }
                    }
                    // The worker can see a new foreground HWND before the input
                    // thread gets its next poll. Never start UIA on that window.
                    if (skipApplication is not null && (changed || (reasons & ScanRefreshReason.Explicit) != 0))
                    {
                        var skip = foreground != 0 && skipApplication(foreground);
                        if (skip && !appScanSkipped)
                        {
                            ClearScanState();
                            attention = 0;
                        }
                        appScanSkipped = skip;
                    }
                    if (appScanSkipped)
                    {
                        Publish(foreground);
                        wake.WaitOne(100);
                        continue;
                    }
                    if (changed || states.Count == 0 || shellOnly && ScanPolicy.ShouldRefreshShell(reasons))
                        SynchronizeRoots(Roots(foreground, attention), foreground);
                    if (DrainChanges(foreground)) Publish(foreground);
                    if (shellOnly || reasons != ScanRefreshReason.None) ApplyRefresh(reasons, now, foreground);
                    if ((reasons & (ScanRefreshReason.ContextChanged | ScanRefreshReason.TaskbarLayout)) != 0) Publish(foreground);
                    if (!shellOnly && !Cancelled) PumpFocus(foreground, now, ref attention);
                    foreach (var state in states.Values)
                    {
                        if (Cancelled || !shellOnly && Foreground() != foreground) break;
                        now = Environment.TickCount64;
                        state.RecheckDisabled(now);
                        // ElementFromHandle during event registration can stall even when
                        // traversal works. Publish the first taskbar first and bound retries.
                        var canWatch = shellOnly && state.Layout is not null && state.HasCommitted && !state.Active && !state.Dirty;
                        if (canWatch && state.WatchAttempts < 2 && now >= state.WatchRetryAt && !WatchActive(state))
                        {
                            state.WatchAttempts++;
                            try
                            {
                                state.EventsSubscribed = Send(host, new(0, "watch", Handle: state.Root.Handle,
                                    Scope: state.Root.Scope, OwnerProcessId: Environment.ProcessId), foreground,
                                    400).EventsSubscribed;
                                state.WatchGeneration = host.Generation;
                                if (state.EventsSubscribed) state.WatchAttempts = 0;
                            }
                            catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException)
                            { state.EventsSubscribed = false; ReportInfrastructure(state, ex, "watch", foreground); }
                            state.WatchRetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
                        }
                        if (!AdvanceRoot(state, foreground, now)) continue;
                        Publish(foreground);
                    }
                    Publish(foreground);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    publishedPending = -1;
                    Volatile.Write(ref ownSnapshot, ownSnapshot with { Status = L.Format("ScanSchedulerError", ex.GetType().Name) }); PublishCombined();
                }
                var pending = states.Values.Any(state => state.Active || state.Dirty ||
                    (!shellOnly || state.Layout is not null && state.HasCommitted) && state.WatchAttempts < 2 && !WatchActive(state)) || focusPending;
                // Advance a cold root promptly until it has usable controls.
                var cold = pending && states.Values.Any(r => r.Active && r.Jobs.Any(j => j.RetryAt <= Environment.TickCount64) && r.Published?.Targets.Length is null or 0);
                var wait = cold ? 4 : pending ? 20 : shellOnly ? int.MaxValue : 100;
                var timestamp = Environment.TickCount64;
                var gateWait = refresh.WaitMs(timestamp);
                if (gateWait != Timeout.Infinite) wait = Math.Min(wait, gateWait);
                if (shellOnly)
                    foreach (var state in states.Values)
                        if (state.Layout?.NextAt is { } due) wait = (int)Math.Clamp(due - timestamp, 0, wait);
                wake.WaitOne(wait == int.MaxValue ? Timeout.Infinite : wait);
            }
        }
        finally { CancelFocus(); host.Dispose(); focusHost?.Dispose(); wake.Dispose(); }
    }

    private bool WatchActive(RootState state) => state.EventsSubscribed && state.WatchGeneration == (shellOnly ? host : focusHost!).Generation;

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
        {
            if (states.TryGetValue(root.Handle, out var state) && state.Root == root) continue;
            states[root.Handle] = new(root)
            {
                ExplorerTab = test == null && ExplorerTabs.AppliesTo(root) ? ExplorerTabs.Active(root.Handle) : null
            };
        }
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
