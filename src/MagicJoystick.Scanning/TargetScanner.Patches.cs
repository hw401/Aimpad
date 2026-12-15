using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed partial class TargetScanner
{
    private bool DrainChanges(nint foreground)
    {
        var batch = pendingChanges.Take();
        if (batch is null) return false;
        var patchedAny = false;
        foreach (var item in batch.Items)
        {
            if (!states.TryGetValue(item.Handle, out var state)) continue;
            if (ApplyTargetedChange(state, item.Change, foreground)) patchedAny = true;
        }
        foreach (var state in states.Values)
        {
            if (state.PatchPending) CommitPatched(state, state.Committed, foreground);
            if (batch.Overflow) state.QueueFullScan();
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
        // Direct removal for StructureChangeType.ChildRemoved when removed RuntimeId is known.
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
            var index = state.IndexOf(id);
            if (change.PropertyId == AutomationEventSink.BoundingRectanglePropertyId &&
                state.HasChildren(id))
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
                state.Patch(index, updated);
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
}
