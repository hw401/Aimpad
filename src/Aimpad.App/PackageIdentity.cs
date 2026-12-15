using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Aimpad.App;

internal static class PackageIdentity
{
    private const int ErrorInsufficientBuffer = 122;

    internal static bool IsPackaged { get; } = DetectPackaged();

    internal static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aimpad");

    internal static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    // Preserve settings from the previous MagicJoystick release on first Aimpad launch.
    internal static void MigrateLegacySettingsIfNeeded()
    {
        try
        {
            if (File.Exists(SettingsPath)) return;
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagicJoystick", "settings.json");
            if (!File.Exists(legacy)) return;
            Directory.CreateDirectory(DataDirectory);
            File.Copy(legacy, SettingsPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool DetectPackaged()
    {
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, nint.Zero);
        return result == 0 || result == ErrorInsufficientBuffer;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, nint packageFullName);
}
