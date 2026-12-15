using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MagicJoystick.Core;

namespace MagicJoystick.App;

// UI owns the queue. A write only sees its private copy of the settings.
// Shutdown and explicit restart can join the tail without pumping UI messages.
internal sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions options = new() { WriteIndented = true };
    private Task<string?> tail = Task.FromResult<string?>(null);

    internal Settings Load() => File.Exists(path) ? Settings.FromJson(File.ReadAllText(path)) : new Settings();

    internal Task<string?> Save(Settings source)
    {
        var snapshot = source.Copy();
        tail = tail.ContinueWith(_ => Write(snapshot), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
        return tail;
    }

    internal string? Flush() => tail.GetAwaiter().GetResult();

    private string? Write(Settings snapshot)
    {
        try
        {
            snapshot.Clamp();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, options));
            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ex.Message;
        }
    }
}
