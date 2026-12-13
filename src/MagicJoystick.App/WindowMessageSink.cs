using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MagicJoystick.App;

// WinUI owns the HWND. Subclass it without replacing WinUI's window procedure.
internal sealed class WindowMessageSink : IDisposable
{
    private readonly nint window;
    private readonly SubclassProc procedure;
    private readonly Func<int, nint, nint, bool> onMessage;
    private bool disposed;
    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

    internal WindowMessageSink(nint window, Func<int, nint, nint, bool> onMessage)
    {
        this.window = window; this.onMessage = onMessage;
        procedure = Dispatch;
        if (!SetWindowSubclass(window, procedure, 1, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private nint Dispatch(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (onMessage((int)message, wParam, lParam)) return 0;
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        RemoveWindowSubclass(window, procedure, 1);
    }
    [DllImport("comctl32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
}
