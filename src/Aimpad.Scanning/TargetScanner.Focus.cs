using Aimpad.Core;

namespace Aimpad.Scanning;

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
    private long requestedVersion;
    private long nextEditorCheck;
    private volatile bool monitorEditors;

    // Only refresh focus metadata, never invalidate or rescan the whole window.
    // Some providers don't raise an event when an existing element becomes editable.
    public void MonitorEditors(bool enabled)
    {
        if (monitorEditors == enabled) return;
        monitorEditors = enabled;
        if (enabled) wake.Set();
    }

    private sealed record Editor(nint Window, string? Id, Box? Bounds, long Version);
    private volatile Editor? editor;
    private long focusVersion;

    // A confirmed non-editor differs from a focus query still in flight on resume.
    public bool TryGetEditor(nint foreground, out string? id) => TryGetEditor(foreground, out id, out _);

    public bool TryGetEditor(nint foreground, out string? id, out Box? bounds)
    {
        id = null;
        bounds = null;
        if (Paused) return false;
        if (appScanSkipped) return true;
        if (editor is not { } current || current.Window != foreground ||
            current.Version != Interlocked.Read(ref focusVersion)) return false;
        id = current.Id;
        bounds = current.Bounds;
        return true;
    }

    public string? FocusedEditor(nint foreground) => TryGetEditor(foreground, out var id) ? id : null;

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
        if (monitorEditors && now >= nextEditorCheck && focusRequest is null)
            focusPending = true;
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
                    if (requestedVersion == Interlocked.Read(ref focusVersion))
                        editor = new(foreground, result.EditorId, result.EditorId is null ? null : result.EditorBounds?.ToBox(), requestedVersion);
                    else
                        focusPending = true;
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
                    editor = null;
                    nextEditorCheck = now + 3000;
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
        nextEditorCheck = now + 500;
        requestedVersion = Interlocked.Read(ref focusVersion);
        Interlocked.Increment(ref focusQueries);
        StartFocusRequest(new(0, "focus", Handle: test?.Attention?.Invoke() ?? 0,
            Foreground: foreground, TestBehavior: test?.FocusBehavior), foreground);
    }

    private void StartFocusRequest(UiaRequest request, nint foreground)
    {
        focusRequest = Task.Run(() => focusHost!.Send(request,
            () => Cancelled || cancelFocus || Foreground() != foreground, test?.TimeoutMs ?? NodeRetryPolicy.TimeoutMs));
        _ = focusRequest.ContinueWith(_ =>
        {
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
