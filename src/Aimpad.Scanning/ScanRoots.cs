using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aimpad.Core;

namespace Aimpad.Scanning;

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

    // Probe metadata only. Chromium exposes plain contenteditable as Group.
    // A generic focusable group needs a writable text range to qualify.
    private static string? EditorId(AutomationElement element, out Box? bounds)
    {
        bounds = null;
        var current = element.Current;
        var type = current.ControlType;
        var webGroup = type == ControlType.Group && current.FrameworkId == "Chrome" && current.IsKeyboardFocusable;
        if ((!webGroup && type != ControlType.Edit && type != ControlType.Document && type != ControlType.ComboBox) ||
            !current.IsEnabled || current.IsPassword || current.IsOffscreen) return null;

        if (!webGroup && element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
        {
            if (((ValuePattern)value).Current.IsReadOnly) return null;
        }
        else if (element.TryGetCurrentPattern(TextPattern.Pattern, out var text))
        {
            var pattern = (TextPattern)text;
            var range = pattern.SupportedTextSelection == SupportedTextSelection.None
                ? null : pattern.GetSelection().FirstOrDefault();
            var readOnly = (range ?? pattern.DocumentRange).GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            if (readOnly is true || (type != ControlType.Edit && readOnly is not false)) return null;
        }
        else if (type != ControlType.Edit) return null;
        var rect = current.BoundingRectangle;
        var box = new Box(rect.X, rect.Y, rect.Width, rect.Height);
        if (ScanPolicy.IsValidBounds(box)) bounds = box;
        return string.Join(".", element.GetRuntimeId());
    }

    // Deep Chromium editors can be dozens of raw-view nodes below the HWND.
    // Let UIA find the nearest window in one call, still checking foreground ownership.
    private static class FocusWindows
    {
        internal static readonly TreeWalker Walker = new(new NotCondition(
            new PropertyCondition(AutomationElement.NativeWindowHandleProperty, 0)));
    }

    public static nint FindFocusedAttentionWindow(nint foreground, out string? editor, out Box? editorBounds)
    {
        editor = null;
        editorBounds = null;
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null) return 0;
            var element = FocusWindows.Walker.Normalize(focused);
            if (element is null) return 0;
            var hwnd = (nint)element.Current.NativeWindowHandle;
            if (hwnd == 0) return 0;
            var root = NativeWindows.GetAncestor(hwnd, NativeWindows.GaRoot);
            if (root == 0 || root == NativeWindows.GetDesktopWindow()) return 0;
            if (root == foreground)
            {
                editor = EditorId(focused, out editorBounds);
                return 0;
            }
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
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException or Win32Exception or NotSupportedException) { }
        return 0;
    }
}
