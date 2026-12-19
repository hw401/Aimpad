using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
    private const int MaxConcurrentScans = 6;

    // Cycle identifies one revision of a subtree across the pipe, including retries.
    // Only the coordinator writes the shared map. An older ancestor walk cannot
    // publish into a branch handed off to a more recent revision.
    private sealed class ScanWork(string? id, string[] ancestors)
    {
        internal readonly string? Id = id;
        internal readonly string[] Ancestors = ancestors;
        internal readonly NodeRecovery Recovery = NodeRecovery.Empty();
        internal long Cycle, Started, RetryAt;
        internal int RemoteGeneration, SetupFailures, StartNumber;
        internal bool RemoteStarted;
        internal readonly HashSet<string> Excluded = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Patched = new(StringComparer.Ordinal);

        internal bool Owns(CachedTarget entry)
        {
            if (Id is not null && !Within(entry, Id)) return false;
            if (entry.RuntimeId is { } key && (Patched.Contains(key) || Excluded.Contains(key))) return false;
            if (Excluded.Count != 0)
                foreach (var parent in entry.Ancestors)
                    if (Excluded.Contains(parent)) return false;
            return true;
        }
    }

    private static bool Within(CachedTarget entry, string id) =>
        entry.RuntimeId == id || entry.Ancestors.Contains(id);

    private sealed class RootState(ScanRoot root)
    {
        internal readonly ScanRoot Root = root;
        internal RootScanSnapshot? Published;
        internal CachedTarget[] Committed { get; private set; } = [];
        internal Target[] CommittedTargets { get; private set; } = [];
        internal bool HasCommitted { get; private set; }
        internal string? RootRuntimeId;
        internal nint? ExplorerTab;
        internal string? ActiveTabRuntimeId;
        internal readonly List<ScanWork> Jobs = [];
        internal readonly List<long> CancelledCycles = [];
        internal bool Active => Jobs.Count != 0;
        internal bool Dirty = true, EventsSubscribed;
        internal int WatchGeneration, WatchAttempts, Starts;
        internal long WatchRetryAt;
        internal readonly TaskbarLayoutCheck? Layout = root.Scope == ScanScope.Taskbar ? new() : null;
        internal bool Probe, SuppressTargets;
        private HashSet<string>? disabledChecks;
        private long checkDisabledAt;

        private readonly Dictionary<string, int> positions = new(StringComparer.Ordinal);
        // Retain the last known path while a branch is empty. This also
        // handles child notifications arriving after their parent was revoked.
        private readonly Dictionary<string, string> parentOf = new(StringComparer.Ordinal);
        private readonly HashSet<string> parents = new(StringComparer.Ordinal);
        internal bool HasTarget(string id) => positions.ContainsKey(id);
        internal int IndexOf(string id) => positions.GetValueOrDefault(id, -1);
        internal bool HasChildren(string id) => parents.Contains(id);
        internal bool KnownScope(string id)
        {
            if (HasTarget(id) || HasChildren(id) || parentOf.ContainsKey(id)) return true;
            // A concurrent full pass can rebuild parentOf while a delegated
            // branch is empty. Its running walk is still subject to removal.
            foreach (var job in Jobs)
                if (job.Id == id || job.Ancestors.Contains(id)) return true;
            return false;
        }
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
            if (disabledChecks.Count <= MaxConcurrentScans) disabledChecks.Add(id);
        }

        internal void RecheckDisabled(long now)
        {
            if (Active || disabledChecks is not { Count: > 0 } || now < checkDisabledAt) return;
            if (disabledChecks.Count > MaxConcurrentScans) Dirty = true;
            else
                foreach (var id in disabledChecks)
                    if (!HasTarget(id)) QueueSubtreeScan(id, FindBaseAncestors(id));
            disabledChecks.Clear();
        }

        internal void Commit(CachedTarget[] entries, bool resetPaths = false)
        {
            if (!ReferenceEquals(entries, Committed))
            {
                positions.Clear();
                if (resetPaths) parentOf.Clear();
                parents.Clear();
                for (var i = 0; i < entries.Length; i++)
                {
                    var item = entries[i];
                    if (item.RuntimeId is not null) positions.TryAdd(item.RuntimeId, i);
                    string? previous = null;
                    foreach (var parent in item.Ancestors)
                    {
                        if (parent != item.RuntimeId) parents.Add(parent);
                        if (previous != null) parentOf[parent] = previous;
                        previous = parent;
                    }
                    if (item.RuntimeId is { } id && previous != null && previous != id) parentOf[id] = previous;
                }
            }
            PatchPending = false;
            CommittedTargets = NestedTargetFilter.Filter(entries);
            SpatialIndex.For(CommittedTargets);
            Committed = entries;
            HasCommitted = true;
        }

        // Keep active sessions at the head and rotate after every slice. New
        // requests wait behind them instead of escalating a burst to a full walk.
        internal ScanWork? Next(long now)
        {
            if (Dirty && !Jobs.Any(j => j.Id is null))
            {
                Dirty = false;
                var full = new ScanWork(null, []);
                foreach (var job in Jobs)
                    if (job.Id != null) full.Excluded.Add(job.Id);
                Jobs.Add(full);
            }
            var limit = Math.Min(Jobs.Count, MaxConcurrentScans);
            for (var i = 0; i < limit; i++)
            {
                var work = Jobs[0];
                Jobs.RemoveAt(0);
                Jobs.Insert(limit - 1, work);
                if (now >= work.RetryAt) return work;
            }
            return null;
        }

        internal void ForgetPaths()
        {
            parentOf.Clear();
            disabledChecks?.Clear();
        }

        internal void CancelBranch(string? id)
        {
            if (id != null && disabledChecks is { Count: > 0 })
                disabledChecks.RemoveWhere(key => key == id || FindBaseAncestors(key).Contains(id));
            for (var i = Jobs.Count - 1; i >= 0; i--)
            {
                var job = Jobs[i];
                if (id != null && job.Id != id && !job.Ancestors.Contains(id))
                {
                    // Also protect against a newly discovered node whose parent
                    // was not yet indexed when the notification arrived.
                    if (job.Cycle != 0) job.Excluded.Add(id);
                    continue;
                }
                if (job.Cycle != 0) CancelledCycles.Add(job.Cycle);
                Jobs.RemoveAt(i);
            }
        }

        internal void QueueSubtreeScan(string id, string[] ancestors)
        {
            // One owner per branch. An unstarted ancestor can consume this
            // change directly, unless it already delegated that branch.
            foreach (var job in Jobs)
            {
                if (job.Id != null && job.Id != id && !ancestors.Contains(job.Id)) continue;
                if (job.Cycle == 0 && !job.Excluded.Contains(id) && !ancestors.Any(job.Excluded.Contains)) return;
            }
            var work = new ScanWork(id, ancestors);
            foreach (var job in Jobs)
            {
                if (job.Id == null || ancestors.Contains(job.Id)) job.Excluded.Add(id);
                else if (job.Ancestors.Contains(id)) work.Excluded.Add(job.Id);
            }
            Jobs.Add(work);
        }

        internal string[] FindBaseAncestors(string subtreeId)
        {
            if (parentOf.ContainsKey(subtreeId))
            {
                var path = new List<string>();
                var cursor = subtreeId;
                while (parentOf.TryGetValue(cursor, out var parent) && !path.Contains(parent))
                {
                    path.Add(parent);
                    cursor = parent;
                }
                path.Reverse();
                return path.ToArray();
            }
            // Revocation removes the entries before a replacement is available.
            foreach (var job in Jobs)
            {
                if (job.Id == subtreeId) return job.Ancestors;
                var idx = Array.IndexOf(job.Ancestors, subtreeId);
                if (idx >= 0) return job.Ancestors[..idx];
            }
            return RootRuntimeId is not null && RootRuntimeId != subtreeId ? [RootRuntimeId] : Array.Empty<string>();
        }
    }
}
