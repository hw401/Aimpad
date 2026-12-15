using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MagicJoystick.App;

internal static class PackageIdentity
{
    private const int ErrorInsufficientBuffer = 122;

    internal static bool IsPackaged { get; } = DetectPackaged();

    internal static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagicJoystick");

    private static bool DetectPackaged()
    {
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, nint.Zero);
        return result == 0 || result == ErrorInsufficientBuffer;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, nint packageFullName);
}
