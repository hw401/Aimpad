using MagicJoystick.Core;
using MagicJoystick.Scanning;

internal static class CachePolicyCheck
{
    internal static int Run(string output)
    {
        const long capturedAt = 100;
        var now = Environment.TickCount64 + 600000;
        static RootScanSnapshot Root(ScanScope scope, nint window, string name) => new(
            new(window, window, scope), [new(name, name, new Box((int)window, 0, 20, 20), window)],
            capturedAt, 10, true, 1, 0, 0, 0, 0, 0, 0);
        var snapshot = new ScanSnapshot([
            Root(ScanScope.Foreground, 10, "app"), Root(ScanScope.Desktop, 20, "desktop"), Root(ScanScope.Taskbar, 30, "taskbar")
        ], capturedAt, 10, "Fixture");
        string[] Names(nint foreground, bool desktopFocused) => snapshot.UsableTargets(foreground, now, desktopFocused)
            .Select(target => target.Name).Order().ToArray();
        var app = Names(10, false);
        var desktop = Names(20, true);
        var switched = Names(40, false);
        var taskbar = Names(30, false);
        var appDoesNotExpire = app.Contains("app");
        var desktopDisabledWhileAppFocused = app.SequenceEqual(new[] { "app", "taskbar" });
        var desktopRestoredOnFocus = desktop.SequenceEqual(new[] { "desktop", "taskbar" });
        var taskbarAlwaysAvailable = switched.SequenceEqual(new[] { "taskbar" }) && taskbar.SequenceEqual(new[] { "taskbar" });
        var desktopCacheNotDeleted = snapshot.Roots.Single(root => root.Root.Scope == ScanScope.Desktop).Targets.Single().Name == "desktop";
        var passed = appDoesNotExpire && desktopDisabledWhileAppFocused && desktopRestoredOnFocus && taskbarAlwaysAvailable && desktopCacheNotDeleted;
        var result = new
        {
            Passed = passed, AppCacheDoesNotExpire = appDoesNotExpire,
            DesktopDisabledWhileAppFocused = desktopDisabledWhileAppFocused, DesktopRestoredOnDesktopFocus = desktopRestoredOnFocus,
            TaskbarAlwaysAvailable = taskbarAlwaysAvailable, DesktopCacheNotDeleted = desktopCacheNotDeleted,
            AppForegroundCandidates = app, DesktopForegroundCandidates = desktop, SwitchedAppCandidates = switched, InjectedInput = false
        };
        DiagnosticHelpers.WriteJson(output, result);
        return passed ? 0 : 1;
    }
}
