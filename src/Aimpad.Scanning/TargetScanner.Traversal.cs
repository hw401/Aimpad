using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
    private bool AdvanceRoot(RootState state, nint foreground, long now)
    {
        if (InvalidationPending(state)) return false;
        if (state.CancelledCycles.Count > 0)
        {
            var cancelled = state.CancelledCycles.ToArray();
            state.CancelledCycles.Clear();
            Interlocked.Add(ref supersededScans, cancelled.Length);
            if (host.ProcessId != 0)
            {
                try { Send(host, new(0, "cancel", Handle: state.Root.Handle, CancelCycles: cancelled), foreground); }
                catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException)
                { host.Stop(); ReportInfrastructure(state, ex, "cancel", foreground); }
            }
        }
        if (state.Next(now) is not { } job) return false;
        if (job.Cycle == 0)
        {
            job.Cycle = ++nextCycle;
            job.Started = now;
            job.StartNumber = ++state.Starts;
            beforeScan?.Invoke(state.Root.Scope);
        }
        try
        {
            if (!job.RemoteStarted || job.RemoteGeneration != host.Generation)
            {
                var begin = Send(host, new(0, "begin",
                    Handle: state.Root.Handle, HitWindow: state.Root.HitWindow, Scope: state.Root.Scope,
                    Foreground: foreground, VerifyOcclusion: !shellOnly, OwnerProcessId: Environment.ProcessId,
                    TestBehavior: test?.Behavior(state.Root, job.StartNumber), Recovery: job.Recovery, Cycle: job.Cycle,
                    SubtreeRuntimeId: job.Id, SubtreeAncestors: job.Ancestors, ExplorerTab: state.ExplorerTab), foreground);
                if (!state.Jobs.Contains(job)) return false;
                if (job.Id != null && !begin.SubtreeResolved)
                {
                    // A new node or restarted provider may have no index. Reconcile
                    // in a full pass, keeping independent subtree owners intact.
                    state.Jobs.Remove(job);
                    state.Dirty = true;
                    return false;
                }
                job.RemoteStarted = true;
                job.RemoteGeneration = host.Generation;
            }
            var scan = Send(host, new(0, "advance", Handle: state.Root.Handle, Foreground: foreground, Cycle: job.Cycle), foreground).Scan
                ?? throw new UiaRemoteException("Missing scan snapshot", "advance", null);
            DrainNodes();
            if (!state.Jobs.Contains(job)) return false;
            if (job.Id == null && scan.RootRuntimeId != null) state.RootRuntimeId = scan.RootRuntimeId;
            // A notification can arrive inside a slice. Revoke its scope before
            // publishing any newly read coordinates, including partial replies.
            if (DrainChanges(foreground)) Publish(foreground);
            if (!state.Jobs.Contains(job) || InvalidationPending(state)) return false;
            if (scan.ActiveTabRuntimeId != null) state.ActiveTabRuntimeId = scan.ActiveTabRuntimeId;
            if (job.Id != null && scan.RootRuntimeId != job.Id && (scan.Complete || scan.RootRuntimeId != null))
            {
                // A cached provider reference may outlive the element it used
                // to represent. Never attach an unrelated tree to this path.
                state.Jobs.Remove(job);
                if (!scan.Complete) state.CancelledCycles.Add(job.Cycle);
                state.Dirty = true;
                return false;
            }

            if (scan.Complete || !shellOnly)
            {
                var entries = scan.GetEntries(job.Recovery);
                if (scan.Complete)
                {
                    state.Jobs.Remove(job);
                    if (job.Id != null) Interlocked.Increment(ref subtreeScanPasses);
                    else
                    {
                        state.Layout?.Completed(job.Started, Environment.TickCount64, state.Committed, entries, state.Probe);
                        state.Probe = state.SuppressTargets = false;
                        if (entries.Length == 0) Interlocked.Increment(ref emptyScans);
                        if (state.Root.Scope == ScanScope.Desktop) Interlocked.Increment(ref desktopScanPasses);
                        else if (state.Root.Scope == ScanScope.Taskbar) Interlocked.Increment(ref taskbarScanPasses);
                        else Interlocked.Increment(ref appScanPasses);
                    }
                }
                MergeSlice(state, job, entries, scan.Complete);
            }
            if (state.SuppressTargets) return false;
            var visible = shellOnly && !state.HasCommitted ? scan.GetEntries(job.Recovery) : state.Committed;
            var targets = state.HasCommitted ? state.CommittedTargets : NestedTargetFilter.Filter(visible);
            state.Published = scan.ToSnapshot(state.Root, foreground, visible, targets) with
            {
                Complete = scan.Complete && !state.Active,
                RootRuntimeId = state.RootRuntimeId, EventsSubscribed = WatchActive(state)
            };
        }
        catch (UiaNoResponseException ex)
        {
            DrainNodes(); host.Stop(); job.RemoteStarted = false;
            Interlocked.Increment(ref transportFailures);
            if (!state.Jobs.Contains(job)) return false;
            if (ex.Node is { } failedNode)
            {
                ApplyNode(state, job, failedNode with { Pending = false, Failed = true, ErrorType = ex.Kind }, ex.Kind);
                job.RetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
            }
            else PauseSetup(state, job, ex, foreground);
            PublishRecovery(state, job, foreground, ex);
        }
        catch (UiaRemoteException ex)
        {
            DrainNodes();
            if (!state.Jobs.Contains(job)) return false;
            job.RemoteStarted = false;
            PauseSetup(state, job, ex, foreground);
            PublishRecovery(state, job, foreground, ex);
        }
        return true;
    }

    private static void MergeSlice(RootState state, ScanWork job, CachedTarget[] entries, bool complete)
    {
        if (complete && job.Id == null && job.Excluded.Count == 0 && job.Patched.Count == 0)
        {
            state.Commit(entries, resetPaths: true);
            return;
        }
        // A partial reply is cumulative. Replace only IDs actually observed so
        // far. The final reply additionally drops vanished nodes in this scope.
        // Protected entries win collisions with results from an older walk.
        var incoming = entries.Where(job.Owns).ToArray();
        if (!complete && incoming.Length == 0) return;
        var seen = incoming.Select(e => e.RuntimeId).ToHashSet(StringComparer.Ordinal);
        var merged = state.Committed.Where(e => !job.Owns(e))
            .Concat(incoming)
            .Concat(complete ? [] : state.Committed.Where(e => job.Owns(e) && !seen.Contains(e.RuntimeId)))
            .DistinctBy(e => e.Target.Bounds).ToArray();
        state.Commit(merged, resetPaths: complete && job.Id == null);
    }
}
