using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
    private bool DrainChanges(nint foreground)
    {
        var patchedAny = false;
        // Win11 文件资源管理器专用：标签切换不改变前台 HWND，且可能不发结构事件。
        // Check between slices and during blocked requests, before accepting an old reply.
        foreach (var state in states.Values)
        {
            if (state.ExplorerTab is not { } previous) continue;
            var current = ExplorerTabs.Active(state.Root.Handle);
            if (previous == current) continue;
            state.ExplorerTab = current;
            state.CancelBranch(null);
            state.Dirty = true;
            if (state.ActiveTabRuntimeId is { } old && state.KnownScope(old))
                patchedAny |= Invalidate(state, old, foreground, removeOnly: true);
            else
                patchedAny |= Invalidate(state, null, foreground);
            state.ActiveTabRuntimeId = null;
            state.ForgetPaths();
        }
        var batch = pendingChanges.Take();
        if (batch is null) return patchedAny;
        foreach (var item in batch.Items)
        {
            if (!states.TryGetValue(item.Handle, out var state)) continue;
            if (ApplyTargetedChange(state, item.Change, foreground)) patchedAny = true;
        }
        foreach (var state in states.Values)
        {
            if (state.PatchPending) CommitPatched(state, state.Committed, foreground);
            if (batch.Overflow) patchedAny |= Invalidate(state, null, foreground);
        }
        return patchedAny;
    }

    private bool ApplyTargetedChange(RootState state, UiChangeEvent change, nint foreground)
    {
        if (change.Reason == ScanRefreshReason.Structure && change.StructureChangeType == 1 &&
            !string.IsNullOrWhiteSpace(change.RemovedRuntimeId))
            return Invalidate(state, change.RemovedRuntimeId, foreground, removeOnly: true);

        // Zero-scan leaf property patching for Name / IsEnabled / IsOffscreen / BoundingRectangle.
        if (change.Reason == ScanRefreshReason.Property && !string.IsNullOrWhiteSpace(change.RuntimeId) &&
            change.PropertyId is AutomationEventSink.NamePropertyId or AutomationEventSink.IsEnabledPropertyId
                or AutomationEventSink.IsOffscreenPropertyId or AutomationEventSink.BoundingRectanglePropertyId)
        {
            var id = change.RuntimeId;
            var index = state.IndexOf(id);
            var invalidVisibility = change.IsEnabled == false || change.IsOffscreen == true;
            var hasRect = change.X.HasValue && change.Y.HasValue && change.Width.HasValue && change.Height.HasValue;
            var invalidRect = hasRect && (!double.IsFinite(change.X!.Value) || !double.IsFinite(change.Y!.Value) ||
                !double.IsFinite(change.Width!.Value) || !double.IsFinite(change.Height!.Value) ||
                change.Width.Value < 4 || change.Height.Value < 4);
            if (invalidVisibility || invalidRect)
            {
                var changed = Invalidate(state, id, foreground, removeOnly: true);
                if (change.IsEnabled == false && index >= 0) state.CheckDisabledLater(id);
                return changed;
            }
            if (change.PropertyId == AutomationEventSink.BoundingRectanglePropertyId &&
                (id == state.RootRuntimeId || state.HasChildren(id)))
                return Invalidate(state, id, foreground);
            if (index >= 0)
            {
                var existing = state.Committed[index];
                var newBox = hasRect ? new Box(change.X!.Value, change.Y!.Value, change.Width!.Value, change.Height!.Value) : existing.Target.Bounds;
                if (hasRect && test is null && !shellOnly && NativeWindows.RootAt(newBox.Center) != state.Root.HitWindow)
                    return Invalidate(state, id, foreground, removeOnly: true);
                var newName = !string.IsNullOrWhiteSpace(change.Name) ? change.Name : existing.Target.Name;
                if (newName == existing.Target.Name && newBox == existing.Target.Bounds) return false;
                var updated = existing with { Target = existing.Target with { Name = newName, Bounds = newBox } };
                foreach (var job in state.Jobs)
                    if (job.Cycle != 0) job.Patched.Add(id);
                state.Patch(index, updated);
                return true;
            }
            // A hidden control can reappear. Never publish a property payload
            // alone as a target: the provider must confirm it is actionable.
            if (id == state.RootRuntimeId || !state.KnownScope(id)) state.Dirty = true;
            else return Invalidate(state, id, foreground);
            return false;
        }

        // Adding a child or invoking a control does not invalidate its siblings.
        var additive = change.Reason == ScanRefreshReason.Invocation ||
            change.Reason == ScanRefreshReason.Structure && change.StructureChangeType is 0 or 3;
        if (additive)
        {
            if (string.IsNullOrWhiteSpace(change.RuntimeId) || change.RuntimeId == state.RootRuntimeId || !state.KnownScope(change.RuntimeId))
                state.Dirty = true;
            else
            {
                var active = state.Jobs.Find(j => j.Id == change.RuntimeId);
                if (active == null) state.QueueSubtreeScan(change.RuntimeId, state.FindBaseAncestors(change.RuntimeId));
                else if (active.Cycle != 0) state.Dirty = true;
            }
            return false;
        }
        return Invalidate(state, change.RuntimeId, foreground);
    }

    private bool Invalidate(RootState state, string? id, nint foreground, bool removeOnly = false)
    {
        if (string.IsNullOrWhiteSpace(id) || id == state.RootRuntimeId) id = null;
        // Unindexed notifications (often a burst of brand-new UIA nodes)
        // share one reconciliation pass instead of one failed lookup per ID.
        if (id != null && !state.KnownScope(id))
        {
            if (!removeOnly) state.Dirty = true;
            foreach (var job in state.Jobs)
                if (job.Cycle != 0) job.Excluded.Add(id);
            return false;
        }
        var path = id is null ? [] : state.FindBaseAncestors(id);
        state.CancelBranch(id);
        if (id is null)
        {
            state.Dirty = !removeOnly;
            state.ForgetPaths();
        }
        else if (!removeOnly) state.QueueSubtreeScan(id, path);

        var kept = id is null ? [] : state.Committed.Where(e => !Within(e, id)).ToArray();
        if (kept.Length == state.Committed.Length && state.Published is null) return false;
        if (kept.Length != state.Committed.Length) state.Commit(kept);
        if (state.Published is not null)
            state.Published = state.Published with
            {
                Targets = state.CommittedTargets, Entries = state.Committed, RootRuntimeId = state.RootRuntimeId,
                Complete = !state.Active && !state.Dirty, Updated = Environment.TickCount64, Foreground = foreground
            };
        return true;
    }

    private void CommitPatched(RootState state, CachedTarget[] entries, nint foreground)
    {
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
}
