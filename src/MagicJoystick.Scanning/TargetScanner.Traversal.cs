using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed partial class TargetScanner
{
    private bool AdvanceRoot(RootState state, nint foreground, long now)
    {
        if (state.Active && DiscardIfSuperseded(state)) return false;
        if (state.Layout is not null && (dirtyTaskbars.ContainsKey(0) || dirtyTaskbars.ContainsKey(state.Root.Handle))) return false;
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
        if (!state.Active || now < state.RetryAt) return false;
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
            if (DiscardIfSuperseded(state)) return false;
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
            if (state.SuppressTargets) return false;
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
        return true;
    }
}
