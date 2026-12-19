using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed partial class TargetScanner
{
    private void ReportInfrastructure(RootState? state, Exception error, string operation, nint foreground, int attempts = 0)
    {
        var noResponse = error as UiaNoResponseException;
        Report(new(DateTimeOffset.UtcNow, $"0x{state?.Root.Handle ?? foreground:X}", state?.Root.Scope.ToString() ?? "FocusDiscovery",
            attempts, noResponse?.Kind ?? "RemoteError", operation,
            noResponse?.Phase ?? (error as UiaRemoteException)?.Phase, state?.Published?.Targets.Length ?? 0, 0, 0, false, error.GetType().Name));
    }

    private void PauseSetup(RootState state, ScanWork job, Exception error, nint foreground)
    {
        job.SetupFailures++; job.RetryAt = Environment.TickCount64 + NodeRetryPolicy.RecoveryDelayMs;
        if (job.SetupFailures >= 2)
        {
            state.Jobs.Remove(job);
            state.CancelledCycles.Add(job.Cycle);
            state.Layout?.Stop(); // Allow the next proximity probe to recover a failed refresh.
        }
        ReportInfrastructure(state, error, "setup", foreground, job.SetupFailures);
    }

    private void PublishRecovery(RootState state, ScanWork job, nint foreground, Exception error)
    {
        // Never restore invalid taskbar coordinates during node recovery.
        var targets = state.SuppressTargets ? Array.Empty<Target>() : state.CommittedTargets;
        var noResponse = error as UiaNoResponseException;
        var remote = error as UiaRemoteException;
        state.Published = new(state.Root, targets, Environment.TickCount64, foreground, false, state.Published?.Visited ?? 0,
            state.Published?.PendingDepth ?? 0, 0, 0, 0, job.Recovery.Failures.Values.Sum(), 0)
        {
            EventsSubscribed = WatchActive(state), NodeRetries = job.Recovery.Retries, SkippedNodes = job.Recovery.SkippedNodes,
            SkippedBranches = job.Recovery.SkippedBranches, Failure = state.Jobs.Contains(job) ? L.Get("ScanNodeRecovering") : L.Get("ScanInitIncomplete"),
            FailureKind = noResponse?.Kind ?? "RemoteError",
            FailureOperation = noResponse?.Operation ?? remote?.Operation,
            FailurePhase = noResponse?.Phase ?? remote?.Phase,
            Entries = !state.SuppressTargets && state.HasCommitted ? state.Committed : Array.Empty<CachedTarget>(),
            RootRuntimeId = state.RootRuntimeId
        };
    }
}
