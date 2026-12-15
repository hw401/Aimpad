using System.Text.Json;
using System.Threading.Channels;

namespace MagicJoystick.Scanning;

// No element names, window titles or page/file contents are collected.
public sealed record ScanFailureDiagnostic(DateTimeOffset Utc, string Handle, string Scope, int Attempt,
    string Kind, string Operation, string? Phase, int AvailableControls, int Visited, int PendingDepth, bool NodeSkipped, string? Detail,
    string? NodeKey = null);

public static class ScanFailureLog
{
    private sealed record Work(ScanFailureDiagnostic Entry, string? Path, TaskCompletionSource Done);
    private static readonly Channel<Work> queue = Channel.CreateBounded<Work>(
        new BoundedChannelOptions(256) { SingleReader = true });
    private static long dropped;
    public static long Dropped => Interlocked.Read(ref dropped);

    static ScanFailureLog() => _ = Task.Run(ConsumeAsync);

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicJoystick", "scan-failures.jsonl");

    public static Task AppendAsync(ScanFailureDiagnostic entry, string? path = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (queue.Writer.TryWrite(new(entry, path, done))) return done.Task;
        Interlocked.Increment(ref dropped);
        return Task.CompletedTask;
    }

    private static async Task ConsumeAsync()
    {
        await foreach (var (entry, path, done) in queue.Reader.ReadAllAsync())
        {
            try
            {
                var target = path ?? DefaultPath;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target) && new FileInfo(target).Length >= 256 * 1024)
                    File.Move(target, target + ".previous", true);
                File.AppendAllText(target, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            finally { done.TrySetResult(); }
        }
    }
}
