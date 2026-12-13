using System.Text.Json;

namespace MagicJoystick.Scanning;

// No element names, window titles or page/file contents are collected.
public sealed record ScanFailureDiagnostic(DateTimeOffset Utc, string Handle, string Scope, int Attempt,
    string Kind, string Operation, string? Phase, int AvailableControls, int Visited, int PendingDepth, bool NodeSkipped, string? Detail,
    string? NodeKey = null);

public static class ScanFailureLog
{
    private static readonly object gate = new();
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicJoystick", "scan-failures.jsonl");

    public static Task AppendAsync(ScanFailureDiagnostic entry, string? path = null) => Task.Run(() =>
    {
        try
        {
            lock (gate)
            {
                var target = path ?? DefaultPath;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target) && new FileInfo(target).Length >= 256 * 1024)
                    File.Move(target, target + ".previous", true);
                File.AppendAllText(target, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    });
}
