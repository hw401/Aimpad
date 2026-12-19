using Aimpad.Core;

namespace Aimpad.Scanning;

// Win11 文件资源管理器专用机制。后台标签页的整个控件树可能仍报告可见，
// 而且所有标签共用顶层 HWND。Win10 和其他应用继续使用普通的扫描路径。
internal static class ExplorerTabs
{
    private const string TabClass = "ShellTabWindowClass";
    private const uint GaParent = 1;

    internal static bool AppliesTo(ScanRoot root) =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        !ScanPolicy.IsShellScope(root.Scope) &&
        ScanRoots.IsExplorerFileWindowClass(NativeWindows.WindowClass(root.Handle)) &&
        NativeWindows.TryGetProcessName(root.Handle) == "explorer";

    internal static nint Active(nint window)
    {
        var first = NativeWindows.FindWindowEx(window, 0, TabClass, null);
        if (first == 0 || NativeWindows.FindWindowEx(window, first, TabClass, null) == 0) return first;

        // Walk up from the actual content hit. IsWindowVisible alone is true
        // even for inactive tabs. If another window covers the sample, use
        // the topmost tab child in native Z order.
        var hit = NativeWindows.WindowAtCenter(window);
        for (var depth = 0; hit != 0 && hit != window && depth < 32; depth++)
        {
            var parent = NativeWindows.GetAncestor(hit, GaParent);
            if (parent == window && NativeWindows.WindowClass(hit) == TabClass) return hit;
            hit = parent;
        }
        return first;
    }

    internal static bool IsBackground(nint window, nint active, nint candidate) =>
        candidate != 0 && candidate != active && NativeWindows.GetAncestor(candidate, GaParent) == window &&
        NativeWindows.WindowClass(candidate) == TabClass;
}
