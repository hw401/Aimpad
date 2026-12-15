using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed partial class TargetScanner
{
    // Only one request may own the focus host at a time. The coordinator alone
    // changes root state or publishes results. Never join this lane for a scan.
    private Task<UiaMessage>? focusRequest;
    private RootState? watchRequest;
    private volatile bool cancelFocus;
    private bool focusPending;
    private int focusAttempts;
    private long focusRetryAt;

    private void CancelFocus()
    {
        if (focusRequest is null) return;
        cancelFocus = true;
        try { focusRequest.GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { focusRequest = null; watchRequest = null; cancelFocus = false; }
    }

    private void PumpFocus(nint foreground, long now, ref nint attention)
    {
        if (focusRequest is { IsCompleted: false }) return;
        if (focusRequest is { } completed)
        {
            var watch = watchRequest;
            watchRequest = null;
            focusRequest = null;
            try
            {
                var result = completed.GetAwaiter().GetResult();
                if (watch is not null)
                {
                    watch.EventsSubscribed = result.EventsSubscribed;
                    watch.WatchGeneration = focusHost!.Generation;
                    if (watch.EventsSubscribed) watch.WatchAttempts = 0;
                }
                else
                {
                    attention = (nint)result.Attention;
                    if (attention != 0 && skipApplication?.Invoke(attention) == true) attention = 0;
                    focusAttempts = 0;
                    SynchronizeRoots(Roots(foreground, attention), foreground);
                }
            }
            catch (Exception ex) when (ex is UiaNoResponseException or UiaRemoteException)
            {
                if (watch is null)
                {
                    focusPending |= ++focusAttempts < NodeRetryPolicy.MaximumAttempts;
                    focusRetryAt = now + NodeRetryPolicy.RecoveryDelayMs;
                }
                else watch.EventsSubscribed = false;
                ReportInfrastructure(watch, ex, watch is null ? "focus" : "watch", foreground);
            }
            finally
            {
                if (watch is not null) watch.WatchRetryAt = now + NodeRetryPolicy.RecoveryDelayMs;
            }
        }
        foreach (var state in states.Values)
        {
            if (state.WatchAttempts >= 2 || now < state.WatchRetryAt || WatchActive(state)) continue;
            state.WatchAttempts++;
            watchRequest = state;
            StartFocusRequest(new(0, "watch", Handle: state.Root.Handle, Scope: state.Root.Scope,
                OwnerProcessId: Environment.ProcessId), foreground);
            return;
        }
        if (!focusPending || now < focusRetryAt) return;
        focusPending = false;
        Interlocked.Increment(ref focusQueries);
        StartFocusRequest(new(0, "focus", Handle: test?.Attention?.Invoke() ?? 0,
            Foreground: foreground, TestBehavior: test?.FocusBehavior), foreground);
    }

    private void StartFocusRequest(UiaRequest request, nint foreground)
    {
        focusRequest = Task.Run(() => focusHost!.Send(request,
            () => stop || cancelFocus || Foreground() != foreground, test?.TimeoutMs ?? NodeRetryPolicy.TimeoutMs));
        _ = focusRequest.ContinueWith(_ =>
        {
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
