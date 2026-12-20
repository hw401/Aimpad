using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aimpad.Core;
using Microsoft.Win32.SafeHandles;

namespace Aimpad.Scanning;

public static class NativeWindows
{
    public const uint GaRoot = 2;
    public const uint GwOwner = 4;
    public const int GwlExStyle = -20;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    public static Box? WindowBounds(nint handle) =>
        GetWindowRect(handle, out var r) && r.Right > r.Left && r.Bottom > r.Top
            ? new(r.Left, r.Top, (double)r.Right - r.Left, (double)r.Bottom - r.Top) : null;

    internal static nint WindowAtCenter(nint handle)
    {
        if (WindowBounds(handle) is not { } bounds) return 0;
        return WindowFromPoint(new Point { X = (int)bounds.Center.X, Y = (int)bounds.Center.Y });
    }
    public static bool NearWindow(nint handle, Vec origin, double radius) =>
        GetWindowRect(handle, out var rect) && origin.X >= rect.Left - radius && origin.X <= rect.Right + radius &&
        origin.Y >= rect.Top - radius && origin.Y <= rect.Bottom + radius;

    public delegate bool EnumWindowProc(nint window, nint parameter);

    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] public static extern nint GetShellWindow();
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool EnumWindows(EnumWindowProc callback, nint parameter);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint window, int index);

    public static nint RootAt(Vec point) => GetAncestor(WindowFromPoint(new Point { X = (int)point.X, Y = (int)point.Y }), GaRoot);

    public static string WindowClass(nint window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    public static SafeProcessHandle OpenForQuery(uint pid) => OpenProcess(ProcessQueryLimitedInformation, false, pid);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder buffer, ref int size);

    public static (string? ProcessName, string? ExecutablePath) TryGetProcessInfo(nint window)
    {
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0) return (null, null);
        using var handle = OpenForQuery(pid);
        if (!handle.IsInvalid)
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            if (QueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0)
            {
                var path = buffer.ToString(0, size);
                return (Path.GetFileNameWithoutExtension(path), path);
            }
        }
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return (process.ProcessName, null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return (null, null);
        }
    }

    public static string? TryGetProcessName(nint window) => TryGetProcessInfo(window).ProcessName;
}
