namespace Aimpad.Core;

public enum AppFilterMode { Normal, SkipAppScan, Pause }

public static class AppFilterPolicy
{
    public static bool IsTaskManager(string? processName) =>
        string.Equals(NormalizeProcessName(processName), "Taskmgr", StringComparison.OrdinalIgnoreCase);

    public static bool CoversMonitor(Box window, Box monitor) =>
        monitor.Width > 0 && monitor.Height > 0 && window.Contains(monitor, tolerance: 0);

    public static AppFilterMode Evaluate(string? processName, string? executablePath, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(processName) && string.IsNullOrWhiteSpace(executablePath)) return AppFilterMode.Normal;

        var normalizedExe = NormalizePath(executablePath);
        var bareName = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(bareName) && !string.IsNullOrEmpty(normalizedExe))
            bareName = NormalizeProcessName(Path.GetFileName(normalizedExe));

        // Explicit app rules override broad library paths. Pause wins if a
        // process name and a different path rule both match the same app.
        if (Matches(settings.DisabledApps, bareName, normalizedExe)) return AppFilterMode.Pause;
        if (Matches(settings.ScanDisabledApps, bareName, normalizedExe) ||
            bareName.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
            bareName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))
            return AppFilterMode.SkipAppScan;

        if (!string.IsNullOrEmpty(normalizedExe))
        {
            if (IsUnderAnyFolder(normalizedExe, settings.GameFolders)) return AppFilterMode.Pause;
            // A custom Steam library may be mounted or added after startup.
            if (settings.AutoDetectGameFolders &&
                (normalizedExe.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
                 settings.DetectedGameFolders is { } folders && IsUnderAnyFolder(normalizedExe, folders))) return AppFilterMode.Pause;
        }
        return AppFilterMode.Normal;
    }

    private static bool IsPath(string entry) => entry.Contains('\\') || entry.Contains('/');

    private static bool Matches(List<string> entries, string bareName, string path)
    {
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (IsPath(entry)
                ? path.Length != 0 && path.Equals(NormalizePath(entry), StringComparison.OrdinalIgnoreCase)
                : bareName.Length != 0 && bareName.Equals(NormalizeProcessName(entry), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool SameEntry(string left, string right) =>
        IsPath(left) == IsPath(right) && (IsPath(left)
            ? NormalizePath(left).Equals(NormalizePath(right), StringComparison.OrdinalIgnoreCase)
            : NormalizeProcessName(left).Equals(NormalizeProcessName(right), StringComparison.OrdinalIgnoreCase));

    public static bool IsUnderAnyFolder(string normalizedExecutablePath, IReadOnlyList<string> folders)
    {
        for (var i = 0; i < folders.Count; i++)
        {
            var prefix = NormalizeFolderPrefix(folders[i]);
            if (prefix.Length > 0 && normalizedExecutablePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string NormalizeProcessName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var trimmed = value.Trim().Trim('"');
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    public static string NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return value.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
    }

    public static string NormalizeFolderPrefix(string? value)
    {
        var path = NormalizePath(value);
        return path.Length == 0 ? "" : path + "\\";
    }
}
