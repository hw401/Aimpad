using MagicJoystick.Core;
using MagicJoystick.Scanning;

internal static class ScannerIsolationCheck
{
    internal static async Task<int> Run(string output)
    {
        using var shellBlocked = new ManualResetEventSlim();
        using var releaseShell = new ManualResetEventSlim();
        var blockOnce = 0;
        using var scanner = new TargetScanner(scope =>
        {
            if (scope == ScanScope.Desktop && Interlocked.Exchange(ref blockOnce, 1) == 0)
            {
                shellBlocked.Set();
                releaseShell.Wait(TimeSpan.FromSeconds(15));
            }
        });
        bool blocked, appReadyWhileShellBlocked;
        try
        {
            blocked = await DiagnosticHelpers.WaitUntilAsync(() => shellBlocked.IsSet);
            appReadyWhileShellBlocked = await DiagnosticHelpers.WaitUntilAsync(() => scanner.Snapshot.Roots.Any(root =>
                root.Root.Scope == ScanScope.Foreground && root.Complete && root.Targets.Length > 0));
            appReadyWhileShellBlocked &= !releaseShell.IsSet && scanner.Diagnostics.DesktopScanPasses == 0;
        }
        finally { releaseShell.Set(); }
        var shellReady = await DiagnosticHelpers.WaitUntilAsync(() => scanner.Diagnostics.DesktopScanPasses > 0 && scanner.Diagnostics.TaskbarScanPasses > 0);
        await Task.Delay(1000); // Let any launch follow-up finish before taking the baseline.
        var before = scanner.Diagnostics;
        var beforeRoots = scanner.Snapshot.Roots.Where(root => ScanPolicy.IsShellScope(root.Root.Scope))
            .ToDictionary(root => root.Root.Handle, root => root.Updated);
        for (var i = 0; i < 6; i++)
        {
            scanner.RequestRefresh(ScanRefreshReason.Focus | ScanRefreshReason.Foreground | ScanRefreshReason.Input | ScanRefreshReason.Explicit);
            await Task.Delay(500);
        }
        var after = scanner.Diagnostics;
        var unchanged = before.DesktopScanPasses == after.DesktopScanPasses && before.TaskbarScanPasses == after.TaskbarScanPasses &&
            scanner.Snapshot.Roots.Where(root => ScanPolicy.IsShellScope(root.Root.Scope))
                .All(root => beforeRoots.TryGetValue(root.Root.Handle, out var updated) && updated == root.Updated);
        var appKeptRefreshing = after.AppScanPasses > before.AppScanPasses;
        var separateThreads = after.AppWorkerThreadId != 0 && after.ShellWorkerThreadId != 0 && after.AppWorkerThreadId != after.ShellWorkerThreadId;
        var shellCacheStillUsable = scanner.Snapshot.UsableTargets(NativeWindows.GetForegroundWindow(), Environment.TickCount64)
            .Any(target => scanner.Snapshot.Roots.Any(root => ScanPolicy.IsShellScope(root.Root.Scope) && root.Targets.Contains(target)));
        var desktopFocusRecognized = scanner.Snapshot.Roots.Any(root => root.Root.Scope == ScanScope.Desktop && ScanRoots.DesktopHasFocus(root.Root.HitWindow));
        var taskbarFocusExcludesDesktop = scanner.Snapshot.Roots.Any(root => root.Root.Scope == ScanScope.Taskbar && !ScanRoots.DesktopHasFocus(root.Root.HitWindow));
        var passed = blocked && appReadyWhileShellBlocked && shellReady && unchanged && appKeptRefreshing && separateThreads &&
            shellCacheStillUsable && after.LifecycleHookRegistered && desktopFocusRecognized && taskbarFocusExcludesDesktop;
        var result = new
        {
            Passed = passed, BlockedDesktopScan = blocked, AppReadyWhileShellBlocked = appReadyWhileShellBlocked,
            ShellReady = shellReady, ShellUnchangedAfterFocusAndTaskViewRefreshRequests = unchanged,
            AppKeptRefreshing = appKeptRefreshing, SeparateWorkerThreads = separateThreads,
            ShellCacheUsableAfter2500Ms = shellCacheStillUsable,
            DesktopWindowFocusRecognized = desktopFocusRecognized, TaskbarFocusExcludesDesktop = taskbarFocusExcludesDesktop,
            Before = before, After = after, InjectedInput = false
        };
        DiagnosticHelpers.WriteJson(output, result);
        return passed ? 0 : 1;
    }
}
