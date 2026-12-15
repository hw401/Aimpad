using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Aimpad.Core;
using Microsoft.Win32;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel;

namespace Aimpad.App;

// Unpackaged builds use HKCU\...\Run so deleting the entry outside the app is respected.
// Packaged (MSIX) builds use the Windows StartupTask API declared in Package.appxmanifest.
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Aimpad";
    internal const string Argument = "--startup";
    internal const string TaskId = "AimpadStartup";
    private static string Command => $"\"{Environment.ProcessPath ?? throw new IOException(L.Get("StartupPathError"))}\" {Argument}";

    internal static bool IsStartupTaskActivation()
    {
        if (!PackageIdentity.IsPackaged) return false;
        try
        {
            return Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind == ExtendedActivationKind.StartupTask;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Read(RegistryKey? key)
    {
        var value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is string command && command.StartsWith('"') &&
            command.EndsWith($"\\Aimpad.exe\" {Argument}", StringComparison.OrdinalIgnoreCase)) return command;
        throw new IOException(L.Get("StartupOccupiedError"));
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

    internal static async Task<bool> LoadPackagedAsync()
    {
        var task = await StartupTask.GetAsync(TaskId);
        return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
    }

    internal static async Task SetPackagedAsync(bool enabled)
    {
        var task = await StartupTask.GetAsync(TaskId);
        if (enabled)
        {
            var state = await task.RequestEnableAsync();
            if (state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy) return;
            throw state switch
            {
                StartupTaskState.DisabledByUser => new UnauthorizedAccessException(L.Get("StartupDisabledByUser")),
                StartupTaskState.DisabledByPolicy => new UnauthorizedAccessException(L.Get("StartupDisabledByPolicy")),
                _ => new IOException(L.Format("StartupEnableFailed", state))
            };
        }
        if (task.State == StartupTaskState.EnabledByPolicy)
            throw new UnauthorizedAccessException(L.Get("StartupEnabledByPolicy"));
        task.Disable();
    }
}
