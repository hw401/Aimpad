using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed partial class TargetScanner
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

        private readonly Dictionary<string, int> positions = new(StringComparer.Ordinal);
        private readonly HashSet<string> parents = new(StringComparer.Ordinal);
        internal bool HasTarget(string id) => positions.ContainsKey(id);
        internal int IndexOf(string id) => positions.GetValueOrDefault(id, -1);
        internal bool HasChildren(string id) => parents.Contains(id);
        internal bool PatchPending { get; private set; }

        // A published array is never changed. Consecutive edits share the
        // coordinator's private copy until the batch is published.
        internal void Patch(int index, CachedTarget value)
        {
            if (!PatchPending) Committed = (CachedTarget[])Committed.Clone();
            Committed[index] = value;
            PatchPending = true;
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
            if (!ReferenceEquals(entries, Committed))
            {
                positions.Clear();
                parents.Clear();
                for (var i = 0; i < entries.Length; i++)
                {
                    var item = entries[i];
                    if (item.RuntimeId is not null) positions.TryAdd(item.RuntimeId, i);
                    foreach (var parent in item.Ancestors)
                        if (parent != item.RuntimeId) parents.Add(parent);
                }
            }
            PatchPending = false;
            CommittedTargets = NestedTargetFilter.Filter(entries);
            SpatialIndex.For(CommittedTargets);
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
}
