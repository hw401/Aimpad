using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using MagicJoystick.Scanning;
using Microsoft.Win32.SafeHandles;

namespace MagicJoystick.App;

internal static class InputAccess
{
    internal const string RestartArgument = "--restart-admin";
    internal static readonly bool Elevated = IsElevated((uint)Environment.ProcessId) == true;

    // Query only on foreground changes. The input APIs cannot distinguish a UIPI
    // restriction from other failures, and inaccessible tokens are not proof of elevation.
    internal static bool? IsWindowElevated(nint window)
    {
        NativeWindows.GetWindowThreadProcessId(window, out var pid);
        return pid == 0 ? null : IsElevated(pid);
    }

    private static bool? IsElevated(uint pid)
    {
        const uint queryLimitedInformation = 0x1000, tokenQuery = 8;
        const int tokenElevation = 20;
        using var process = OpenProcess(queryLimitedInformation, false, pid);
        if (process.IsInvalid || !OpenProcessToken(process, tokenQuery, out var token)) return null;
        using (token)
            return GetTokenInformation(token, tokenElevation, out var elevated, sizeof(int), out _) ? elevated != 0 : null;
    }

    internal static bool StartElevated()
    {
        var path = ResolveLaunchPath();
        if (path is null || Elevated) return false;
        using var next = Process.Start(new ProcessStartInfo(path, RestartArgument)
        {
            Verb = "runas", UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory
        });
        return next is not null;
    }

    private static string? ResolveLaunchPath()
    {
        if (PackageIdentity.IsPackaged)
        {
            var alias = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "MagicJoystick.exe");
            if (File.Exists(alias)) return alias;
        }
        return Environment.ProcessPath;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int length, out int returned);
}
