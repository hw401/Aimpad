using System.Diagnostics;
using System.Text.Json;
using Aimpad.Core;
using Aimpad.Scanning;

internal static class RetryCheck
{
    internal static async Task<int> Run(string path)
    {
        var checks = new List<object>(); var failed = 0;
        var foreground = 11L; var attention = 0L;
        var pids = new HashSet<int>();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<ScanFailureDiagnostic>();
        TargetScanner Create(string behavior, int timeout = 1500, Func<ScanRoot, int, string>? dynamic = null,
            Func<nint, bool>? skipApp = null, string? focusBehavior = null, bool startPaused = false) => new(test: new(
            () => (nint)Interlocked.Read(ref foreground),
            (shell, fg, extra) => shell ? new[] { new ScanRoot(22, 22, ScanScope.Desktop), new ScanRoot(33, 33, ScanScope.Taskbar) } :
                extra == 0 || extra == fg ? new[] { new ScanRoot(fg, fg, ScanScope.Foreground) } :
                new[] { new ScanRoot(fg, fg, ScanScope.Foreground), new ScanRoot(extra, extra, ScanScope.Attention) },
            (root, start) => dynamic?.Invoke(root, start) ?? (ScanPolicy.IsShellScope(root.Scope) || root.Scope == ScanScope.Attention ? "success" : behavior),
            timeout, failures.Enqueue, () => (nint)Interlocked.Read(ref attention), focusBehavior),
            skipApplication: skipApp, startPaused: startPaused);
        void Track(TargetScanner scanner)
        {
            var d = scanner.Diagnostics;
            foreach (var id in new[] { d.AppHostProcessId, d.ShellHostProcessId, d.FocusHostProcessId }) if (id != 0) pids.Add(id);
        }
        async Task Until(TargetScanner scanner, Func<bool> condition, int timeout = 16000)
        {
            var timer = Stopwatch.StartNew();
            while (!condition())
            {
                Track(scanner);
                if (timer.ElapsedMilliseconds > timeout) throw new Exception("Deadline: " + scanner.Snapshot.Status + " " + JsonSerializer.Serialize(scanner.Diagnostics));
                await Task.Delay(20);
            }
            Track(scanner);
        }
        static RootScanSnapshot? App(TargetScanner scanner) => scanner.Snapshot.Roots.FirstOrDefault(root => root.Root.Scope == ScanScope.Foreground);
        async Task Check(string name, Func<Task> action)
        {
            Interlocked.Exchange(ref foreground, 11); Interlocked.Exchange(ref attention, 0); failures.Clear();
            try { await action(); checks.Add(new { Name = name, Passed = true }); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; checks.Add(new { Name = name, Passed = false, Error = ex.Message }); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
        }
        static void Require(bool value, string message) { if (!value) throw new Exception(message); }
        static bool Stopped(TargetScanner scanner) => scanner.Snapshot.Roots.Length == 0 &&
            scanner.Diagnostics is { AppHostProcessId: 0, FocusHostProcessId: 0, ShellHostProcessId: 0,
                FocusSubscribed: false, SubscribedRoots: 0 };
        static bool Running(TargetScanner scanner) => scanner.Snapshot.Roots.Count(root => root.Complete) == 3 &&
            scanner.Diagnostics.FocusSubscribed;
        await Check("启动即命中白名单，前台与副屏全屏都解除后才恢复全部扫描", async () =>
        {
            string? fullscreen = "game";
            var filter = new AppFilterMonitor(hwnd => hwnd == 12 ? (AppFilterMode.Pause, "game") :
                (AppFilterMode.Normal, "editor"), () => fullscreen);
            using var scanner = Create("success", skipApp: hwnd => hwnd == 12, startPaused: true);
            void Poll(int hwnd, long now)
            {
                Interlocked.Exchange(ref foreground, hwnd);
                filter.Poll(hwnd, now);
                scanner.SetPaused(filter.Paused);
                scanner.NotifyForegroundWindow(hwnd);
            }
            Poll(11, 0);
            await Task.Delay(200);
            Require(Stopped(scanner) && scanner.Diagnostics.FocusQueries == 0, "Started a host before filtering");
            fullscreen = null;
            Poll(11, 200);
            await Until(scanner, () => Running(scanner));
            Poll(12, 201);
            await Until(scanner, () => Stopped(scanner));
            var before = scanner.Diagnostics;
            fullscreen = "game";
            Poll(11, 202);
            scanner.RequestRefresh(ScanRefreshReason.Input | ScanRefreshReason.Focus | ScanRefreshReason.TaskbarLayout);
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure));
            await Task.Delay(250);
            var after = scanner.Diagnostics;
            Require(Stopped(scanner) && after.FocusQueries == before.FocusQueries && after.AppScanPasses == before.AppScanPasses &&
                after.DesktopScanPasses == before.DesktopScanPasses && after.TaskbarScanPasses == before.TaskbarScanPasses,
                "Refresh restarted a paused scan");
            fullscreen = null;
            Poll(11, 500);
            await Until(scanner, () => Running(scanner) && App(scanner)?.Foreground == 11);
        });
        await Check("键鼠接管释放扫描进程，忽略漂移，手柄唤醒后重新查询同一窗口的焦点", async () =>
        {
            using var scanner = Create("success");
            var handoff = new InputHandoff();
            void Poll(bool mouse, ControllerState pad = default)
            {
                handoff.Poll(pad, .22, mouse, false);
                scanner.SetPaused(handoff.DesktopActive);
                scanner.MonitorEditors(!handoff.DesktopActive);
            }
            Poll(false);
            await Until(scanner, () => Running(scanner) && scanner.TryGetEditor(11, out _));
            Poll(true);
            Require(!scanner.TryGetEditor(11, out _), "Old focus survived pause");
            await Until(scanner, () => Stopped(scanner));
            var before = scanner.Diagnostics;
            Poll(false, new() { Left = new(.1, 0) });
            scanner.RequestRefresh(ScanRefreshReason.Input | ScanRefreshReason.Focus | ScanRefreshReason.WindowLifecycle);
            await Task.Delay(550);
            Require(Stopped(scanner) && scanner.Diagnostics.FocusQueries == before.FocusQueries, "Drift resumed scans");
            Poll(false, new() { DPad = new(0, -1) });
            await Until(scanner, () => Running(scanner) && scanner.TryGetEditor(11, out _));
            Require(scanner.Diagnostics.FocusQueries > before.FocusQueries, "Reused cached focus");
        });
        await Check("Steam 兼容模式保留任务栏，输入不触发页面扫描，游戏退出后回到 Steam", async () =>
        {
            var compatibility = true;
            bool Skip(nint hwnd) => hwnd == 12 && Volatile.Read(ref compatibility);
            using var scanner = Create("success", skipApp: Skip);
            await Until(scanner, () => Running(scanner));
            var shell = scanner.Diagnostics.ShellHostProcessId;
            Interlocked.Exchange(ref foreground, 12);
            scanner.NotifyForegroundWindow(12);
            bool SteamReady() => scanner.Snapshot is { Foreground: 12, Roots.Length: 2 } &&
                App(scanner) is null && scanner.Diagnostics is { AppHostProcessId: 0, FocusHostProcessId: 0, ShellHostProcessId: > 0 };
            await Until(scanner, SteamReady);
            var before = scanner.Diagnostics;
            for (int i = 0; i < 20; i++) scanner.RequestRefresh(ScanRefreshReason.Input | ScanRefreshReason.Focus);
            await Task.Delay(250);
            var after = scanner.Diagnostics;
            Require(SteamReady() && after.FocusQueries == before.FocusQueries && after.InputRequests == before.InputRequests &&
                after.AppScanPasses == before.AppScanPasses && after.ShellHostProcessId == shell, "Steam refreshed UIA");
            scanner.SetPaused(true);
            await Until(scanner, () => Stopped(scanner));
            scanner.SetPaused(false);
            await Until(scanner, SteamReady);
            Volatile.Write(ref compatibility, false);
            scanner.RequestRefresh(ScanRefreshReason.ContextChanged);
            await Until(scanner, () => Running(scanner));
            Volatile.Write(ref compatibility, true);
            scanner.RequestRefresh(ScanRefreshReason.ContextChanged);
            await Until(scanner, SteamReady);
            Interlocked.Exchange(ref foreground, 11);
            scanner.NotifyForegroundWindow(11);
            await Until(scanner, () => Running(scanner) && App(scanner)?.Foreground == 11);
        });
        await Check("前台不变时暂停立即取消阻塞的 App、焦点和 Shell 请求，快速切换不复用旧缓存", async () =>
        {
            var hang = true;
            using var scanner = Create("success", 5000, (_, _) => Volatile.Read(ref hang) ? "hang" : "success",
                focusBehavior: "slow-focus");
            await Until(scanner, () => scanner.Diagnostics is { AppHostProcessId: > 0, FocusHostProcessId: > 0, ShellHostProcessId: > 0 });
            await Task.Delay(300);
            scanner.SetPaused(true);
            await Until(scanner, () => Stopped(scanner), 1500);
            Require(scanner.Diagnostics.TransportFailures == 0, "Cancellation reported as transport failure");
            Volatile.Write(ref hang, false);
            scanner.SetPaused(false);
            await Until(scanner, () => Running(scanner));
            var old = App(scanner)!.Targets;
            scanner.SetPaused(true);
            Require(scanner.Snapshot.Roots.Length == 0, "Stale targets while paused");
            scanner.SetPaused(false);
            await Until(scanner, () => Running(scanner));
            Require(!ReferenceEquals(old, App(scanner)!.Targets), "Resumed with previous targets");
        });
        await Check("未知类型与空名称使用 Undefined，仍返回可用目标", async () =>
        {
            using var scanner = Create("undefined"); await Until(scanner, () => App(scanner)?.Complete == true);
            var root = App(scanner)!;
            Require(root.Targets.Length == 4 && root.UndefinedTargets == 1 && root.Targets.Any(target => target.Name == "Undefined"), "Undefined fallback lost");
            Require(scanner.Diagnostics.NodeFailures == 0, "Unknown type caused failure");
        });
        await Check("节点第一次异常、重试一次成功，不重启 App", async () =>
        {
            using var scanner = Create("throw-once"); await Until(scanner, () => App(scanner)?.Complete == true);
            Require(App(scanner)!.Targets.Length == 4 && scanner.Diagnostics.NodeFailures == 1 && scanner.Diagnostics.NodeRetries == 1 && scanner.Diagnostics.NodeSkips == 0,
                "Transient node retry incorrect");
            Require(scanner.Diagnostics.TransportFailures == 0, "Returning exception killed host");
        });
        await Check("节点连续异常只尝试两次，跳过候选后继续子节点和兄弟", async () =>
        {
            using var scanner = Create("throw"); await Until(scanner, () => App(scanner)?.Complete == true);
            var root = App(scanner)!;
            Require(root.Targets.Length == 3 && root.Targets.Any(target => target.Id == "fixture-100") && root.Targets.Any(target => target.Id == "fixture-2"), "Traversal stopped at bad node");
            Require(scanner.Diagnostics.NodeFailures == 2 && scanner.Diagnostics.NodeRetries == 1 && root.SkippedNodes == 1 && scanner.Diagnostics.TransportFailures == 0,
                "Node retry bound incorrect");
        });
        await Check("永久不返回节点最多调用两次，回收进程后跳过并完成 App", async () =>
        {
            using var scanner = Create("hang");
            await Until(scanner, () => scanner.Diagnostics.FocusHostProcessId != 0);
            var watcher = scanner.Diagnostics.FocusHostProcessId;
            await Until(scanner, () => App(scanner)?.Complete == true);
            Require(App(scanner)!.Targets.Length == 3 && scanner.Diagnostics.TransportFailures == 2 && scanner.Diagnostics.NodeFailures == 2 && scanner.Diagnostics.NodeRetries == 1,
                "Timed-out node exceeded bound or lost other controls");
            Require(scanner.Diagnostics.FocusSubscribed && scanner.Diagnostics.FocusHostProcessId == watcher, "Node timeout destroyed focus watcher");
            Require(scanner.Diagnostics.DesktopScanPasses == 1 && scanner.Diagnostics.TaskbarScanPasses == 1, "App hang blocked or rescanned Shell");
            Require(failures.Count(entry => entry.NodeKey == "fixture:1|Read") == 2 && failures.Any(entry => entry.NodeKey == "fixture:1|Read" && entry.NodeSkipped),
                "Node failure trace missing");
        });
        await Check("进程恢复期间树结构变化，按节点标识跳过故障并清理已删除目标", async () =>
        {
            using var scanner = Create("shift-after-hang"); await Until(scanner, () => App(scanner)?.Complete == true);
            var root = App(scanner)!;
            Require(root.Targets.Length == 2 && root.Targets.Any(target => target.Id == "fixture-100") &&
                root.Targets.Any(target => target.Id == "fixture-2") && !root.Targets.Any(target => target.Id == "fixture-0"),
                "Structural recovery confused node identities or retained deleted controls");
            Require(scanner.Diagnostics.TransportFailures == 2 && root.SkippedNodes == 1, "Structural recovery exceeded per-node retry limit");
        });
        await Check("节点首次卡死、重试成功，恢复所有控件", async () =>
        {
            using var scanner = Create("hang-once"); await Until(scanner, () => App(scanner)?.Complete == true);
            Require(App(scanner)!.Targets.Length == 4 && scanner.Diagnostics.TransportFailures == 1 && scanner.Diagnostics.NodeSkips == 0, "Node timeout did not recover");
        });
        await Check("执行器在节点中崩溃仍按该节点两次上限处理", async () =>
        {
            using var scanner = Create("crash"); await Until(scanner, () => App(scanner)?.Complete == true);
            Require(App(scanner)!.Targets.Length == 3 && scanner.Diagnostics.TransportFailures == 2 && scanner.Diagnostics.NodeSkips == 1, "Crash recovery abandoned App");
        });
        await Check("子节点枚举卡死时跳过不可读取分支，仍能扫描后续兄弟", async () =>
        {
            using var scanner = Create("first-child-hang"); await Until(scanner, () => App(scanner)?.Complete == true);
            var root = App(scanner)!;
            Require(root.Targets.Any(target => target.Id == "fixture-2") && !root.Targets.Any(target => target.Id == "fixture-100") && root.SkippedBranches == 1,
                "Failed child enumeration swallowed later sibling");
            Require(scanner.Diagnostics.TransportFailures == 2, "Navigation retry limit wrong");
        });
        await Check("下一兄弟不可枚举时记录分支缺失，不伪报找到了剩余节点", async () =>
        {
            using var scanner = Create("next-sibling-hang"); await Until(scanner, () => App(scanner)?.Complete == true);
            var root = App(scanner)!;
            Require(root.Targets.Length == 3 && root.SkippedBranches == 1 && !root.Targets.Any(target => target.Id == "fixture-2"), "Unreachable sibling incorrectly reported");
        });
        await Check("持续有进展且总耗时超过三秒的扫描正常完成", async () =>
        {
            using var scanner = Create("slow-progress", 1200); var timer = Stopwatch.StartNew();
            await Until(scanner, () => App(scanner)?.Complete == true);
            Require(timer.ElapsedMilliseconds > 3000 && App(scanner)!.Targets.Length == 19 && scanner.Diagnostics.TransportFailures == 0, "Healthy slow scan timed out");
        });
        await Check("同一时间片内的第二次节点调用有独立超时时间", async () =>
        {
            using var scanner = Create("slow-retry", 1200); await Until(scanner, () => App(scanner)?.Complete == true);
            Require(App(scanner)!.Targets.Length == 4 && scanner.Diagnostics.NodeFailures == 1 && scanner.Diagnostics.TransportFailures == 0, "Timeout was applied to whole batch");
        });
        await Check("完整空结果正常完成，后续事件可重新扫描且不回收焦点进程", async () =>
        {
            var ready = false;
            using var scanner = Create("zero", dynamic: (root, _) => ScanPolicy.IsShellScope(root.Scope) || ready ? "success" : "zero");
            await Until(scanner, () => App(scanner)?.Complete == true);
            var watcher = scanner.Diagnostics.FocusHostProcessId;
            Require(App(scanner)!.Targets.Length == 0 && scanner.Diagnostics.NodeFailures == 0 && scanner.Diagnostics.EmptyScans == 1, "Empty scan treated as node failure");
            ready = true; scanner.RequestRefresh(ScanRefreshReason.Focus);
            await Until(scanner, () => App(scanner)?.Targets.Length == 4);
            Require(scanner.Diagnostics.FocusHostProcessId == watcher && scanner.Diagnostics.FocusSubscribed, "Empty result killed subscriptions");
        });
        await Check("同一前台 HWND 下，空结果后仍能发现新的注意力窗口", async () =>
        {
            using var scanner = Create("zero"); await Until(scanner, () => App(scanner)?.Complete == true);
            var before = scanner.Diagnostics;
            Interlocked.Exchange(ref attention, 44); scanner.RequestRefresh(ScanRefreshReason.Input);
            await Until(scanner, () => scanner.Snapshot.Roots.Any(root => root.Root.Scope == ScanScope.Attention && root.Targets.Length == 4));
            Require(scanner.Diagnostics.FocusQueries > before.FocusQueries && scanner.Snapshot.Foreground == 11, "Focus discovery still depends on scan success");
            Require(scanner.Diagnostics.DesktopScanPasses == before.DesktopScanPasses && scanner.Diagnostics.TaskbarScanPasses == before.TaskbarScanPasses,
                "Attention discovery refreshed Shell");
        });
        await Check("扫描节点卡死时焦点监听保留，新注意力窗口仍可扫描", async () =>
        {
            using var scanner = Create("hang"); await Until(scanner, () => scanner.Diagnostics.AppHostProcessId != 0 && scanner.Diagnostics.FocusHostProcessId != 0);
            var watcher = scanner.Diagnostics.FocusHostProcessId;
            Interlocked.Exchange(ref attention, 44); scanner.RequestRefresh(ScanRefreshReason.Input);
            await Until(scanner, () => scanner.Snapshot.Roots.Any(root => root.Root.Scope == ScanScope.Attention && root.Complete && root.Targets.Length == 4));
            Require(scanner.Diagnostics.FocusSubscribed && scanner.Diagnostics.FocusHostProcessId == watcher, "Watcher was tied to blocked node");
        });
        await Check("焦点查询阻塞时前台扫描仍可提交新一轮结果", async () =>
        {
            using var scanner = Create("success", 3500, focusBehavior: "slow-focus");
            await Until(scanner, () => scanner.Diagnostics.FocusQueries > 0 && App(scanner)?.Complete == true);
            var before = scanner.Diagnostics.AppScanPasses;
            scanner.RequestRefresh(ScanRefreshReason.Input);
            await Until(scanner, () => scanner.Diagnostics.AppScanPasses > before, 1200);
            Require(scanner.Diagnostics.TransportFailures == 0, "Focus blocked traversal");
        });
        await Check("前台切换立即取消卡死节点，旧回复不污染新窗口", async () =>
        {
            using var scanner = Create("success", 4000, (root, _) => root.Handle == 11 ? "hang" : "success");
            await Until(scanner, () => scanner.Diagnostics.AppHostProcessId != 0); await Task.Delay(300);
            var timer = Stopwatch.StartNew(); Interlocked.Exchange(ref foreground, 44);
            await Until(scanner, () => App(scanner) is { Complete: true, Root.Handle: 44 }, 2500);
            Require(timer.ElapsedMilliseconds < 2500 && !scanner.Snapshot.Roots.Any(root => root.Root.Handle == 11) && scanner.Diagnostics.TransportFailures == 0,
                "Stale window timeout was charged to new window");
        });
        await Check("桌面节点卡死时 App 仍可立即完成，Shell 后续独立恢复", async () =>
        {
            using var scanner = Create("success", dynamic: (root, _) => root.Scope == ScanScope.Desktop ? "hang" : "success");
            await Until(scanner, () => App(scanner)?.Complete == true, 2500);
            Require(scanner.Diagnostics.DesktopScanPasses == 0, "App waited for Shell recovery");
            await Until(scanner, () => scanner.Diagnostics.DesktopScanPasses > 0 && scanner.Diagnostics.TaskbarScanPasses > 0);
        });
        await Check("连续刷新允许慢扫描提交，真实上下文变化仍丢弃旧批次", async () =>
        {
            using var scanner = Create("slow-rescan");
            await Until(scanner, () => App(scanner)?.Complete == true);
            scanner.RequestRefresh();
            await Until(scanner, () => App(scanner)?.Complete == false);
            scanner.RequestRefresh(ScanRefreshReason.ContextChanged);
            await Until(scanner, () => scanner.Diagnostics.SupersededScans > 0);
            for (var i = 0; i < 12; i++)
            {
                scanner.RequestRefresh(ScanRefreshReason.Explicit | ScanRefreshReason.Input);
                await Task.Delay(125);
            }
            Require(scanner.Diagnostics.AppScanPasses >= 2, "Repeated hints starved the slow refresh");
        });
        await Check("无失效提示的刷新逐片替换，保留未访问的目标且不修改历史快照", async () =>
        {
            var mode = "success";
            using var scanner = Create("success", 2000, (root, _) => ScanPolicy.IsShellScope(root.Scope) ? "success" : mode);
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            var original = App(scanner)!.Targets;
            mode = "slow-rescan";
            scanner.RequestRefresh(ScanRefreshReason.Explicit);
            await Until(scanner, () => App(scanner) is { Complete: false } part &&
                part.Targets.Any(t => t.Name == "rescan-0"));
            var mid = App(scanner)!;
            Require(original.All(t => t.Name == "fixture") && mid.Targets.Length == 4 && mid.Targets.Any(t => t.Name == "fixture"),
                "Partial update mutated a snapshot or lost an untouched target");
            await Until(scanner, () => App(scanner) is { Complete: true } snap && snap.Targets.Any(t => t.Name == "rescan-0"));
            Require(App(scanner)!.Targets.Length == 4 && App(scanner)!.Targets.All(t => t.Name.StartsWith("rescan-", StringComparison.Ordinal)),
                "Completed rescan retained stale targets");
        });
        foreach (var subtree in new[] { false, true })
        await Check((subtree ? "局部" : "整窗") + "慢扫描不能覆盖更新的坐标，无需废弃无关进度", async () =>
        {
            using var scanner = Create("success", dynamic: (root, start) => root.Handle != 11 || start == 1
                ? "success" : start == 2 ? "slow-rescan" : "shifted");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            if (subtree) scanner.NotifyChange(11, new(ScanRefreshReason.Structure, RuntimeId: "fixture:1", StructureChangeType: 2));
            else scanner.RequestRefresh();
            await Until(scanner, () => App(scanner) is { Complete: false } part &&
                part.Targets.Any(t => t.Name == (subtree ? "rescan-1" : "rescan-0")));
            scanner.NotifyChange(11, new(ScanRefreshReason.Property, RuntimeId: "fixture:100",
                PropertyId: AutomationEventSink.BoundingRectanglePropertyId, X: 3022, Y: 10, Width: 20, Height: 20));
            await Until(scanner, () => App(scanner) is { Complete: true } snap &&
                snap.Targets.Any(t => t.Id == "fixture-100" && t.Bounds.X == 3022));
            var result = App(scanner)!;
            Require(scanner.Diagnostics.SupersededScans == 0 && result.Targets.Single(t => t.Id == "fixture-100").Bounds.X == 3022 &&
                scanner.Diagnostics.SubtreeScanPasses == (subtree ? 2 : 0) && scanner.Diagnostics.AppScanPasses == (subtree ? 1 : 2),
                "Older completion won or original scan scope was lost");
        });
        await Check("兄弟子树交替推进，撤销旧坐标，重启其中一个不影响另一个", async () =>
        {
            using var scanner = Create("branches", dynamic: (root, start) => root.Handle != 11 ? "success" :
                start == 1 ? "branches" : "branches-slow" + start);
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 7 });
            var old = App(scanner)!;
            void Change(string id) => scanner.NotifyChange(11, new(ScanRefreshReason.Structure, id, StructureChangeType: 2));
            Change("fixture:0");
            Change("fixture:1");
            await Until(scanner, () => App(scanner) is { Complete: false, Targets.Length: 1 });
            Require(App(scanner)!.Targets.Single().Id == "fixture-2", "Sibling was removed or stale descendants survived");
            await Until(scanner, () => App(scanner) is { Complete: false } part &&
                part.Targets.Any(t => t.Name == "branches-slow2-0") && part.Targets.Any(t => t.Name == "branches-slow3-1"));
            Require(scanner.Diagnostics.SubtreeScanPasses == 0, "Walks ran serially");
            Change("fixture:0");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 7 });
            var settled = App(scanner)!;
            Require(old.Targets.All(t => t.Name.StartsWith("branches-") && !t.Name.Contains("slow")) &&
                settled.Targets.Any(t => t.Name == "branches-slow4-11") &&
                settled.Targets.Any(t => t.Name == "branches-slow3-101") &&
                !settled.Targets.Any(t => t.Name.StartsWith("branches-slow2-")) &&
                scanner.Diagnostics is { AppScanPasses: 1, SubtreeScanPasses: 2, SupersededScans: 1, TransportFailures: 0 },
                "Cancelled work reappeared or a sibling lost its progress");
        });
        await Check("父级删除撤销正在扫描的分支，迟到的结果不能回流", async () =>
        {
            using var scanner = Create("success", dynamic: (root, start) =>
                root.Handle == 11 && start > 1 ? "branches-slow" : "branches");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 7 });
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, "fixture:1", StructureChangeType: 2));
            await Until(scanner, () => App(scanner) is { Complete: false } part && part.Targets.Any(t => t.Name == "branches-slow-1"));
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, "fixture:-1", "fixture:1", StructureChangeType: 1));
            await Until(scanner, () => scanner.Diagnostics.SupersededScans == 1);
            await Task.Delay(350);
            Require(App(scanner) is { Complete: true, Targets.Length: 4 } result &&
                !result.Entries.Any(e => e.Ancestors.Contains("fixture:1")) && scanner.Diagnostics.SubtreeScanPasses == 0,
                "An old slice restored removed entries");
        });
        await Check("慢整窗扫描与新子树交替发布，旧整窗完成不能覆盖较新的子树", async () =>
        {
            using var scanner = Create("success", dynamic: (root, start) => root.Handle != 11 || start == 1
                ? "success" : start == 2 ? "slow-rescan" : "shifted");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            scanner.RequestRefresh();
            await Until(scanner, () => App(scanner)!.Targets.Any(t => t.Name == "rescan-0"));
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, "fixture:1", StructureChangeType: 2));
            await Until(scanner, () => scanner.Diagnostics.SubtreeScanPasses == 1);
            await Until(scanner, () => scanner.Diagnostics.AppScanPasses == 2 && App(scanner)?.Complete == true);
            var result = App(scanner)!;
            Require(result.Targets.Length == 4 && result.Targets.Single(t => t.Id == "fixture-1").Bounds.X == 52 &&
                result.Targets.Single(t => t.Id == "fixture-100").Bounds.X == 3022 &&
                result.Targets.Any(t => t.Name == "rescan-2") && scanner.Diagnostics.SupersededScans == 0,
                "Ancestor replayed stale results or lost unrelated progress");
        });
        await Check("宿主卡在单个节点时仍能及时撤销坐标", async () =>
        {
            using var scanner = Create("success", 3000, (root, start) =>
                root.Handle == 11 && start == 2 ? "hang" : "success");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            scanner.RequestRefresh();
            await Task.Delay(300);
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, "fixture:-1", "fixture:1", StructureChangeType: 1));
            await Until(scanner, () => App(scanner) is { Targets.Length: 2 }, 900);
            Require(scanner.Diagnostics.TransportFailures == 0, "Removal waited for host timeout");
        });
        await Check("任务栏失效丢弃旧批次，等量图标延迟移动后收敛，桌面保持不变", async () =>
        {
            var clock = new Stopwatch();
            using var scanner = Create("success", dynamic: (root, start) => root.Handle != 33 ? "success" :
                start == 2 ? "slow-rescan" : clock.ElapsedMilliseconds >= 850 ? "shifted" : "success");
            RootScanSnapshot? Bar() => scanner.Snapshot.Roots.FirstOrDefault(r => r.Root.Handle == 33);
            await Until(scanner, () => Bar()?.Complete == true);
            scanner.RequestRefresh(ScanRefreshReason.TaskbarLayout);
            await Until(scanner, () => Bar()?.Complete == false);
            await Task.Delay(100);
            clock.Start();
            scanner.RequestRefresh(ScanRefreshReason.TaskbarLayout);
            await Until(scanner, () => Bar()?.Targets.Any(t => t.Bounds.X == 22) == true, 4000);
            await Task.Delay(800);
            var d = scanner.Diagnostics;
            await Task.Delay(450);
            Require(d.SupersededScans >= 1 && d.DesktopScanPasses == 1 && d.TaskbarScanPasses >= 4 &&
                d.TaskbarScanPasses == scanner.Diagnostics.TaskbarScanPasses && Bar()!.Targets.Length == 4,
                "Missed supersession, repeated desktop traversal or taskbar polling after convergence");
        });
        await Check("任务栏按需校验布局未变时只扫描一次，不打扰应用与桌面", async () =>
        {
            using var scanner = Create("success");
            await Until(scanner, () => scanner.Diagnostics.TaskbarScanPasses == 1 && scanner.Diagnostics.AppScanPasses == 1);
            scanner.RequestRefresh(ScanRefreshReason.TaskbarProbe);
            await Until(scanner, () => scanner.Diagnostics.TaskbarScanPasses == 2);
            await Task.Delay(550);
            var d = scanner.Diagnostics;
            Require(d.TaskbarScanPasses == 2 && d.DesktopScanPasses == 1 && d.AppScanPasses == 1,
                "Unchanged taskbar probe caused extra scans");
        });
        await Check("单节点属性变更与子节点移除零遍历原地修补缓存，不触发全窗重扫", async () =>
        {
            using var scanner = Create("success");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            var passesBefore = scanner.Diagnostics.AppScanPasses;
            scanner.NotifyChange(11, new(ScanRefreshReason.Property, RuntimeId: "fixture:2",
                PropertyId: AutomationEventSink.NamePropertyId, Name: "patched-2"));
            await Until(scanner, () => App(scanner)!.Targets.Any(t => t.Id == "fixture-2" && t.Name == "patched-2"));
            Require(scanner.Diagnostics.LeafPatches >= 1 && scanner.Diagnostics.AppScanPasses == passesBefore, "Leaf name patch triggered full scan");
            scanner.NotifyChange(11, new(ScanRefreshReason.Property, RuntimeId: "fixture:2",
                PropertyId: AutomationEventSink.IsEnabledPropertyId, IsEnabled: false));
            await Until(scanner, () => !App(scanner)!.Targets.Any(t => t.Id == "fixture-2"));
            Require(App(scanner)!.Targets.Length == 3 && scanner.Diagnostics.AppScanPasses == passesBefore, "Leaf disable patch triggered full scan");
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, RuntimeId: "fixture:-1",
                RemovedRuntimeId: "fixture:1", StructureChangeType: 1));
            await Until(scanner, () => !App(scanner)!.Targets.Any(t => t.Id is "fixture-1" or "fixture-100"));
            Require(App(scanner)!.Targets.Length == 1 && App(scanner)!.Targets.Single().Id == "fixture-0" && scanner.Diagnostics.AppScanPasses == passesBefore,
                "ChildRemoved did not prune subtree in-place");
        });
        await Check("密集属性变更只更新新快照，结构删除保持顺序", async () =>
        {
            using var scanner = Create("success");
            await Until(scanner, () => App(scanner)?.Complete == true);
            var old = App(scanner)!;
            for (var i = 0; i < 500; ++i)
                scanner.NotifyChange(11, new(ScanRefreshReason.Property, "fixture:2",
                    PropertyId: AutomationEventSink.NamePropertyId, Name: $"patch-{i}"));
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, "fixture:-1", "fixture:1", StructureChangeType: 1));
            await Until(scanner, () => App(scanner) is { Targets.Length: 2 } root && root.Targets.Any(t => t.Name == "patch-499"));
            Require(old.Targets.Length == 4 && old.Entries.All(e => e.Target.Name == "fixture") &&
                scanner.Diagnostics.AppScanPasses == 1, "Mutated a published snapshot or rescanned");
        });
        foreach (var enabledAgain in new[] { true, false })
        await Check(enabledAgain ? "缺少重新启用通知时按原标识找回控件" : "持续禁用控件仅复查一次，保持不可吸附", async () =>
        {
            using var scanner = Create("success", dynamic: (root, start) =>
                root.Handle == 11 && (start == 2 || !enabledAgain && start > 2) ? "disabled" : "success");
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            scanner.RequestRefresh();
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 3 });
            await Until(scanner, () => scanner.Diagnostics.SubtreeScanPasses == 1, 2500);
            await Task.Delay(500);
            Require(App(scanner)!.Targets.Any(t => t.Id == "fixture-2") == enabledAgain &&
                scanner.Diagnostics.AppScanPasses == 2 && scanner.Diagnostics.SubtreeScanPasses == 1,
                "Disabled button was not rechecked exactly once");
        });
        await Check("容器变更仅定向重扫受影响子树，保留未变更兄弟并在节点缺失时自动全量兜底", async () =>
        {
            var mode = "success";
            using var scanner = Create("success", dynamic: (root, _) => ScanPolicy.IsShellScope(root.Scope) ? "success" : mode);
            await Until(scanner, () => App(scanner) is { Complete: true, Targets.Length: 4 });
            var passesBefore = scanner.Diagnostics.AppScanPasses;
            mode = "subtree-v2";
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, RuntimeId: "fixture:1", StructureChangeType: 2));
            await Until(scanner, () => scanner.Diagnostics.SubtreeScanPasses >= 1 && App(scanner)!.Targets.Any(t => t.Id == "fixture-101"));
            var afterSubtree = App(scanner)!;
            Require(scanner.Diagnostics.AppScanPasses == passesBefore, "Subtree update triggered unnecessary full scan");
            Require(afterSubtree.Targets.Length == 5 &&
                afterSubtree.Targets.Any(t => t.Id == "fixture-100" && t.Name == "fixture-100-v2") &&
                afterSubtree.Targets.Any(t => t.Id == "fixture-0") && afterSubtree.Targets.Any(t => t.Id == "fixture-2"),
                "Subtree merge corrupted sibling or updated nodes");
            mode = "missing-subtree";
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, RuntimeId: "fixture:1", StructureChangeType: 2));
            await Until(scanner, () => scanner.Diagnostics.AppScanPasses > passesBefore && App(scanner)!.Complete);
            Require(App(scanner)!.Targets.Length == 4, "Missing subtree did not fall back to full scan");
        });
        await Check("嵌套过滤抑制含子控件容器并去重套壳，移除最后子控件后恢复空容器", async () =>
        {
            using var scanner = Create("nested");
            await Until(scanner, () => App(scanner) is { Complete: true });
            var names = App(scanner)!.Targets.Select(t => t.Name).Order().ToArray();
            Require(names.SequenceEqual(["empty-doc", "inner-btn"]), "Nested filter unexpected: " + string.Join(",", names));
            var passesBefore = scanner.Diagnostics.AppScanPasses;
            // Removing the wrapper/button inside doc-with-children makes it an empty container again, restoring it automatically.
            scanner.NotifyChange(11, new(ScanRefreshReason.Structure, RuntimeId: "fixture:10",
                RemovedRuntimeId: "fixture:20", StructureChangeType: 1));
            await Until(scanner, () => App(scanner)!.Targets.Any(t => t.Name == "doc-with-children"));
            var restored = App(scanner)!.Targets.Select(t => t.Name).Order().ToArray();
            Require(restored.SequenceEqual(["doc-with-children", "empty-doc"]) && scanner.Diagnostics.AppScanPasses == passesBefore,
                "Empty container was not restored after last child removal");
        });
        await Check("故障日志记录节点键与跳过状态并有界轮换", async () =>
        {
            var log = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "node-failure-log-fixture.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!); File.WriteAllText(log, new string(' ', 256 * 1024));
            var entry = new ScanFailureDiagnostic(DateTimeOffset.UtcNow, "0xB", "Foreground", 2, "Timeout", "node", "GetUpdatedCache", 1, 7, 2, true, null, "fixture:1|Read");
            await ScanFailureLog.AppendAsync(entry, log);
            Require(File.Exists(log + ".previous") && JsonSerializer.Deserialize<ScanFailureDiagnostic>(File.ReadAllText(log)) == entry, "Node log lost context");
        });
        await Task.Delay(300);
        await Check("释放扫描器后本轮三个执行器均退出", () =>
        {
            foreach (var id in pids)
            {
                try { using var process = Process.GetProcessById(id); Require(process.HasExited || process.ProcessName != "Aimpad.UiaHost", "Orphan host " + id); }
                catch (ArgumentException) { }
            }
            return Task.CompletedTask;
        });
        DiagnosticHelpers.WriteJson(path, new { GeneratedUtc = DateTimeOffset.UtcNow, Passed = failed == 0,
            FixtureProviders = true, RealOwnedProcesses = true, SharedProductionNodeEngine = true, InjectedInput = false, Checks = checks }, echo: false);
        return failed == 0 ? 0 : 1;
    }
}
