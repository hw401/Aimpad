using System.Diagnostics;
using System.Text.Json;

internal static class DiagnosticHelpers
{
    internal static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    internal static void WriteJson(string path, object payload, bool echo = true)
    {
        var output = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var json = JsonSerializer.Serialize(payload, IndentedJson);
        File.WriteAllText(output, json);
        if (echo) Console.WriteLine(json);
    }

    internal static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000, int pollMs = 30)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < timeoutMs) await Task.Delay(pollMs);
        return condition();
    }
}
