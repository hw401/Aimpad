using System.Runtime.InteropServices;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

// Watches native top-level application lifetime, without enumerating UIA trees.
// Out-of-context WinEvents require a message loop on the registration thread.
public sealed class ApplicationWindowMonitor : IDisposable
{
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectHide = 0x8003;
    private const uint WmQuit = 0x0012;
    private const long WsExNoActivateOrToolWindow = 0x08000080L;
    private const long WsExAppWindow = 0x00040000L;

    private readonly Thread thread;
    private readonly Action changed;
    private readonly Action layoutChanged;
    private readonly HashSet<nint> taskbars = new();
    private readonly WindowLifecycleTracker windows = new();
    private volatile bool stop;
    private uint threadId;
    private volatile bool registered;
    public bool Registered => registered;

    public ApplicationWindowMonitor(Action changed, Action? layoutChanged = null)
    {
        this.changed = changed;
        this.layoutChanged = layoutChanged ?? changed;
        thread = new Thread(Work) { IsBackground = true, Name = "Application window lifetime" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    private static bool Eligible(nint handle)
    {
        if (handle == 0 || !NativeWindows.IsWindowVisible(handle) || NativeWindows.GetAncestor(handle, NativeWindows.GaRoot) != handle) return false;
        var style = NativeWindows.GetWindowLongPtr(handle, NativeWindows.GwlExStyle).ToInt64();
        if ((style & WsExNoActivateOrToolWindow) != 0) return false;
        if (NativeWindows.GetWindow(handle, NativeWindows.GwOwner) != 0 && (style & WsExAppWindow) == 0) return false;
        var className = NativeWindows.WindowClass(handle);
        if (ScanRoots.IsDesktopOrTaskbarClass(className)) return false;
        var processName = NativeWindows.TryGetProcessName(handle);
        if (processName is null || ScanRoots.IsShellSurfaceProcess(processName) || processName == "dwm") return false;
        return processName != "explorer" || ScanRoots.IsExplorerFileWindowClass(className);
    }

    private void Work()
    {
        WinEvent callback = (_, eventId, handle, objectId, childId, _, _) =>
        {
            if (stop || objectId != 0 || childId != 0) return;
            try
            {
                if (eventId == EventObjectDestroy)
                {
                    if (taskbars.Remove(handle)) layoutChanged();
                    else if (windows.Close(handle)) changed();
                }
                else if (eventId == EventObjectHide)
                {
                    if (taskbars.Contains(handle) || windows.Hide(handle)) layoutChanged();
                }
                else if (NativeWindows.GetAncestor(handle, NativeWindows.GaRoot) == handle &&
                    NativeWindows.WindowClass(handle) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    if (taskbars.Add(handle) || eventId == EventObjectShow) layoutChanged();
                }
                else if (Eligible(handle))
                {
                    if (windows.Restore(handle)) layoutChanged();
                    else if (windows.Open(handle, true)) changed();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        };
        nint hook = 0;
        try
        {
            Volatile.Write(ref threadId, GetCurrentThreadId());
            PeekMessage(out _, 0, 0, 0, 0); // Create queue before Dispose can post WM_QUIT.
            if (stop) return;
            hook = SetWinEventHook(EventObjectCreate, EventObjectHide, 0, callback, 0, 0, 0);
            if (hook == 0) return;
            // Establish existing handles once so restoring an existing app does not
            // look like an app launch. This reads HWND metadata, never UIA controls.
            NativeWindows.EnumWindows((handle, _) =>
            {
                if (NativeWindows.WindowClass(handle) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") taskbars.Add(handle);
                else if (Eligible(handle)) windows.Seed(handle);
                return true;
            }, 0);
            registered = true;
            while (!stop && GetMessage(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            registered = false;
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(callback);
        }
    }

    public void Dispose()
    {
        stop = true;
        var id = Volatile.Read(ref threadId);
        if (id != 0) PostThreadMessage(id, WmQuit, 0, 0);
        thread.Join(250);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window; public uint Id; public nuint WParam; public nint LParam;
        public uint Time; public NativeWindows.Point Position; public uint Private;
    }

    private delegate void WinEvent(nint hook, uint eventId, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
}
