using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed record ScanRoot(nint Handle, nint HitWindow, ScanScope Scope);

public static class ScanRoots
{
    public static bool IsDesktopOrTaskbarClass(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    public static bool IsExplorerFileWindowClass(string className) =>
        className is "CabinetWClass" or "ExploreWClass";

    public static bool IsShellSurfaceProcess(string processName) =>
        processName is "StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "ShellExperienceHost" or "ShellHost";

    public static bool DesktopHasFocus(nint foreground) => foreground == 0 || foreground == NativeWindows.GetDesktopWindow() ||
        NativeWindows.WindowClass(NativeWindows.GetAncestor(foreground, NativeWindows.GaRoot)) is "Progman" or "WorkerW" or "SHELLDLL_DefView";

    public static ScanRoot[] DiscoverActive(nint foreground, nint attention)
    {
        var roots = new List<ScanRoot>();
        void Add(nint handle, ScanScope scope)
        {
            if (handle == 0 || handle == NativeWindows.GetDesktopWindow() || !NativeWindows.IsWindowVisible(handle)) return;
            if (IsDesktopOrTaskbarClass(NativeWindows.WindowClass(handle))) return;
            if (roots.Exists(root => root.Handle == handle)) return;
            roots.Add(new(handle, NativeWindows.GetAncestor(handle, NativeWindows.GaRoot), scope));
        }
        Add(foreground, ScanScope.Foreground);
        Add(attention, ScanScope.Attention);
        return roots.ToArray();
    }

    public static ScanRoot[] DiscoverShell()
    {
        var roots = new Dictionary<nint, ScanRoot>();
        void Add(nint handle, ScanScope scope)
        {
            if (handle == 0 || handle == NativeWindows.GetDesktopWindow() || !NativeWindows.IsWindowVisible(handle)) return;
            if (roots.TryGetValue(handle, out var existing)) roots[handle] = existing with { Scope = existing.Scope | scope };
            else roots[handle] = new(handle, NativeWindows.GetAncestor(handle, NativeWindows.GaRoot), scope);
        }

        // SHELLDLL_DefView contains desktop icons. Never traverse the UIA desktop root,
        // which would bring every application window into the scanning scope.
        var desktop = NativeWindows.FindWindowEx(NativeWindows.GetShellWindow(), 0, "SHELLDLL_DefView", null);
        if (desktop == 0)
        {
            nint worker = 0;
            while ((worker = NativeWindows.FindWindowEx(0, worker, "WorkerW", null)) != 0)
            {
                desktop = NativeWindows.FindWindowEx(worker, 0, "SHELLDLL_DefView", null);
                if (desktop != 0) break;
            }
        }
        // Give the taskbar the first slice when the desktop also needs rebuilding.
        Add(NativeWindows.FindWindow("Shell_TrayWnd", null), ScanScope.Taskbar);
        nint secondary = 0;
        while ((secondary = NativeWindows.FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null)) != 0)
            Add(secondary, ScanScope.Taskbar);
        Add(desktop, ScanScope.Desktop);
        return roots.Values.ToArray();
    }

    public static nint FindFocusedAttentionWindow(nint foreground)
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            for (var depth = 0; element is not null && depth < 24; depth++)
            {
                var hwnd = (nint)element.Current.NativeWindowHandle;
                if (hwnd != 0)
                {
                    var root = NativeWindows.GetAncestor(hwnd, NativeWindows.GaRoot);
                    if (root == 0 || root == foreground || root == NativeWindows.GetDesktopWindow()) return 0;
                    if (!NativeWindows.IsWindowVisible(root)) return 0;
                    // Include a focused owned popup of the foreground window.
                    var owner = root;
                    for (var i = 0; i < 12 && owner != 0; i++)
                    {
                        owner = NativeWindows.GetWindow(owner, NativeWindows.GwOwner);
                        if (owner == foreground) return root;
                    }
                    var processName = NativeWindows.TryGetProcessName(root);
                    if (processName is null) return 0;
                    // Start/Search/Task View can receive UIA focus before Windows reports
                    // a new foreground HWND. Only the currently focused shell surface qualifies.
                    if (IsShellSurfaceProcess(processName)) return root;
                    if (processName == "explorer")
                    {
                        var name = NativeWindows.WindowClass(root);
                        if (name.Length > 0 && !IsExplorerFileWindowClass(name) && !IsDesktopOrTaskbarClass(name)) return root;
                    }
                    return 0;
                }
                element = TreeWalker.RawViewWalker.GetParent(element);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException or Win32Exception) { }
        return 0;
    }
}
