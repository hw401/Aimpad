namespace MagicJoystick.Core;

public static class AppFilterPolicy
{
    public static bool IsTaskManager(string? processName) =>
        string.Equals(NormalizeProcessName(processName), "Taskmgr", StringComparison.OrdinalIgnoreCase);

    public static bool CoversMonitor(Box window, Box monitor) =>
        monitor.Width > 0 && monitor.Height > 0 && window.Contains(monitor, tolerance: 0);

    public static bool IsSnapDisabled(string? processName, string? executablePath, Settings settings,
        IReadOnlyList<string>? detectedGameFolders = null)
    {
        if (string.IsNullOrWhiteSpace(processName) && string.IsNullOrWhiteSpace(executablePath)) return false;

        var normalizedExe = NormalizePath(executablePath);
        var bareName = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(bareName) && !string.IsNullOrEmpty(normalizedExe))
            bareName = NormalizeProcessName(Path.GetFileName(normalizedExe));

        if (settings.FilterSteam && (bareName.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
            bareName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))) return true;

        foreach (var entry in settings.DisabledApps)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (entry.Contains('\\') || entry.Contains('/'))
            {
                if (!string.IsNullOrEmpty(normalizedExe) &&
                    string.Equals(normalizedExe, NormalizePath(entry), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (!string.IsNullOrEmpty(bareName) &&
                string.Equals(bareName, NormalizeProcessName(entry), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrEmpty(normalizedExe))
        {
            if (IsUnderAnyFolder(normalizedExe, settings.GameFolders)) return true;
            if (settings.AutoDetectGameFolders && detectedGameFolders is not null &&
                IsUnderAnyFolder(normalizedExe, detectedGameFolders))
                return true;
        }
        return false;
    }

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
