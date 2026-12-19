using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed class UiaNoResponseException(string message, string kind = "HostExited", string operation = "", string? phase = null,
    NodeProgress? node = null) : Exception(message)
{
    public string Kind { get; } = kind;
    public string Operation { get; } = operation;
    public string? Phase { get; } = phase;
    public NodeProgress? Node { get; } = node;
}

public sealed class UiaRemoteException(string message, string operation, string? phase) : Exception(message)
{
    public string Operation { get; } = operation;
    public string? Phase { get; } = phase;
}

// The coordinator never executes UIA. A blocked provider call is recovered by
// terminating only our owned host, including its blocked COM apartment.
public sealed class UiaHostClient(bool shellOnly, Action<UiaMessage> changed, bool fixture = false) : IDisposable
{
    private Process? process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<UiaMessage>> replies = new();
    private long nextId;
    private sealed record RequestProgress(string? Phase, NodeProgress? Node, long At);
    private readonly ConcurrentDictionary<long, RequestProgress> phases = new();
    private int generation, processId;
    private volatile bool focusSubscribed;

    public int Generation => Volatile.Read(ref generation);
    public int ProcessId => Volatile.Read(ref processId);
    public bool FocusSubscribed => focusSubscribed;

    public UiaMessage Send(UiaRequest request, Func<bool> cancelled, int timeoutMs = NodeRetryPolicy.TimeoutMs, Action? whileWaiting = null)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (process is null || process.HasExited)
        {
            Stop();
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Aimpad.UiaHost.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("--parent"); start.ArgumentList.Add(Environment.ProcessId.ToString());
            if (fixture) start.ArgumentList.Add("--fixture");
            Process current;
            try { current = Process.Start(start) ?? throw new UiaNoResponseException("UIA host could not start"); }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
            { throw new UiaNoResponseException("UIA host could not start: " + ex.Message, "Launch", "initialize"); }
            process = current;
            Volatile.Write(ref processId, current.Id);
            var currentGeneration = Interlocked.Increment(ref generation);
            _ = Task.Factory.StartNew(() =>
            {
                try
                {
                    using var reader = new BinaryReader(new BufferedStream(current.StandardOutput.BaseStream, 16384));
                    while (currentGeneration == Generation)
                    {
                        var message = HostFrames.Read(reader);
                        if (currentGeneration != Generation) continue;
                        if (message.Kind == "event") changed(message);
                        else if (message.Kind == "progress" && replies.ContainsKey(message.Id))
                        {
                            phases[message.Id] = new(message.Phase, message.Node, Environment.TickCount64);
                            if (message.Node is { Failed: true } or { ReadCompleted: true }) changed(message);
                        }
                        else if (message.Kind == "reply" && replies.TryRemove(message.Id, out var pending)) pending.TrySetResult(message);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonException or InvalidDataException or FormatException) { }
                finally
                {
                    if (currentGeneration == Generation)
                    {
                        Volatile.Write(ref processId, 0);
                        focusSubscribed = false;
                        foreach (var pending in replies.Values) pending.TrySetException(new UiaNoResponseException("UIA host exited"));
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _ = Task.Run(async () => { try { await current.StandardError.ReadToEndAsync(); } catch (Exception) { } });
            var initialized = Exchange(new(0, "initialize", ShellOnly: shellOnly, OwnerProcessId: Environment.ProcessId), cancelled, timeoutMs);
            focusSubscribed = initialized.FocusSubscribed;
        }
        return Exchange(request, cancelled, timeoutMs, whileWaiting);
    }

    private UiaMessage Exchange(UiaRequest request, Func<bool> cancelled, int timeoutMs, Action? whileWaiting = null)
    {
        var id = Interlocked.Increment(ref nextId);
        var pending = new TaskCompletionSource<UiaMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        replies[id] = pending;
        var startedAt = Environment.TickCount64;
        try
        {
            process!.StandardInput.WriteLine(JsonSerializer.Serialize(request with { Id = id }));
            process.StandardInput.Flush();
            while (!pending.Task.IsCompleted)
            {
                if (cancelled()) { Stop(); throw new OperationCanceledException(); }
                whileWaiting?.Invoke();
                var last = phases.GetValueOrDefault(id);
                if (Environment.TickCount64 - (last?.At ?? startedAt) >= timeoutMs)
                {
                    Stop(); throw new UiaNoResponseException($"UIA {request.Operation} timed out after {timeoutMs} ms", "Timeout", request.Operation,
                        last?.Phase, last?.Node is { Pending: true } node ? node : null);
                }
                try { pending.Task.Wait(10); }
                catch (AggregateException) { }
            }
            var message = pending.Task.GetAwaiter().GetResult();
            if (cancelled()) { Stop(); throw new OperationCanceledException(); }
            if (message.Error is not null) throw new UiaRemoteException(message.Error, request.Operation, phases.GetValueOrDefault(id)?.Phase);
            return message;
        }
        catch (UiaNoResponseException ex) when (ex.Operation.Length == 0)
        {
            var last = phases.GetValueOrDefault(id);
            throw new UiaNoResponseException(ex.Message, ex.Kind, request.Operation, last?.Phase,
                last?.Node is { Pending: true } node ? node : null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        { Stop(); throw new UiaNoResponseException(ex.Message, "Transport", request.Operation, phases.GetValueOrDefault(id)?.Phase); }
        finally { replies.TryRemove(id, out _); phases.TryRemove(id, out _); }
    }

    public void Stop()
    {
        var current = process; process = null;
        Volatile.Write(ref processId, 0);
        Interlocked.Increment(ref generation);
        focusSubscribed = false;
        foreach (var pending in replies.Values) pending.TrySetException(new UiaNoResponseException("UIA host reset"));
        if (current is null) return;
        try { if (!current.HasExited) current.Kill(); current.WaitForExit(300); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        current.Dispose();
    }

    public void Dispose() => Stop();
}
