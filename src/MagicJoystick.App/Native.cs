using System;
using System.Runtime.InteropServices;
using MagicJoystick.Core;
using MagicJoystick.Scanning;

namespace MagicJoystick.App;

internal static class Native
{
    internal const int WmSize = 0x0005;
    internal const int WmGetMinMaxInfo = 0x0024;
    internal const int WmInputDeviceChange = 0x00FE;
    internal const int WmInput = 0x00FF;

    [StructLayout(LayoutKind.Sequential)] internal struct MinMaxInfo
    { public NativeWindows.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] internal struct RawDevice { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)] internal struct RawHeader { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)] internal struct XGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct XState { public uint Packet; public XGamepad Pad; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseInput
    { public int X, Y; public uint MouseData, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyInput
    { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] internal struct InputUnion
    { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] internal struct Input { public uint Type; public InputUnion Data; }

    [DllImport("xinput1_4.dll")] internal static extern uint XInputGetState(uint index, out XState state);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out NativeWindows.Point point);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, uint size);

    internal static bool IsFullscreen(nint window)
    {
        const int styleIndex = -16;
        const long caption = 0x00C00000;
        const uint cloaked = 14;
        if (!NativeWindows.IsWindowVisible(window) || NativeWindows.IsIconic(window) ||
            !GetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        // A maximized framed window can extend beyond monitor bounds with an auto-hidden taskbar.
        if ((NativeWindows.GetWindowLongPtr(window, styleIndex).ToInt64() & caption) == caption) return false;
        var screen = System.Windows.Forms.Screen.FromHandle(window).Bounds;
        if (!AppFilterPolicy.CoversMonitor(new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
            new(screen.Left, screen.Top, screen.Width, screen.Height))) return false;
        if (DwmGetWindowAttribute(window, cloaked, out var hidden, sizeof(uint)) == 0 && hidden != 0) return false;
        return !ScanRoots.IsDesktopOrTaskbarClass(NativeWindows.WindowClass(window));
    }
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativeWindows.Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    internal static double DpiScaleAt(MagicJoystick.Core.Vec point)
    {
        var monitor = MonitorFromPoint(new NativeWindows.Point { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) }, 2);
        if (monitor != 0 && GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX >= 96)
            return dpiX / 96.0;
        return 1.0;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int MessageBox(nint window, string text, string caption, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetRawInputData(nint raw, uint command, [Out] byte[]? data, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    internal static extern uint GetRawInputDeviceInfo(nint device, uint command, nint data, ref uint size);
}
