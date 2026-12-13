using System;
using System.IO;
using Microsoft.Win32;

namespace MagicJoystick.App;

// Only the current user's own startup entry. The Run value is the source
// of truth so deleting it outside the app does not silently re-enable it.
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "MagicJoystick";
    internal const string Argument = "--startup";
    private static string Command => $"\"{Environment.ProcessPath ?? throw new IOException("无法确定程序路径")}\" {Argument}";

    private static string? Read(RegistryKey? key)
    {
        var value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is string command && command.StartsWith('"') &&
            command.EndsWith($"\\MagicJoystick.exe\" {Argument}", StringComparison.OrdinalIgnoreCase)) return command;
        throw new IOException("同名启动项已被占用，请检查 Windows 启动设置。");
    }

    internal static bool Load()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        var current = Read(key);
        if (current is null) return false;
        // Preserve opt-in when the user launches a new versioned release folder.
        if (!string.Equals(current, Command, StringComparison.OrdinalIgnoreCase)) Set(true);
        return true;
    }

    internal static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        var previous = Read(key);
        if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
        else if (previous is not null) key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
