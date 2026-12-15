using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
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
            SkippedBranches = state.Recovery.SkippedBranches, Failure = state.Active ? L.Get("ScanNodeRecovering") : L.Get("ScanInitIncomplete"),
            FailureKind = noResponse?.Kind ?? "RemoteError",
            FailureOperation = noResponse?.Operation ?? remote?.Operation,
            FailurePhase = noResponse?.Phase ?? remote?.Phase,
            Entries = !state.SuppressTargets && state.HasCommitted ? state.Committed : Array.Empty<CachedTarget>(),
            RootRuntimeId = state.RootRuntimeId
        };
    }
}
