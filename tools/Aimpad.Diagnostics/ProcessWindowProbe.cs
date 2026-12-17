using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aimpad.Core;
using Aimpad.Scanning;

internal static class ProcessWindowProbe
{
    internal static int Run(string processName, string output)
    {
        var processes = Process.GetProcessesByName(processName);
        var pids = processes.Select(process => (uint)process.Id).ToHashSet();
        foreach (var process in processes) process.Dispose();
        var windows = new List<nint>();
        NativeWindows.EnumWindows((window, _) => { NativeWindows.GetWindowThreadProcessId(window, out var pid); if (pids.Contains(pid)) windows.Add(window); return true; }, 0);
        var results = new List<object>();
        var probes = 0;
        foreach (var window in windows)
        {
            var visible = NativeWindows.IsWindowVisible(window);
            var minimized = NativeWindows.IsIconic(window);
            object? uia = null;
            if (visible && !minimized && probes++ < 3)
            {
                var phase = "Initialize";
                var visited = 0;
                var timer = Stopwatch.StartNew();
                long phaseStart = 0;
                var slowest = (Phase: "", Milliseconds: 0L, Node: 0);
                void Begin(string operation)
                {
                    var elapsed = timer.ElapsedMilliseconds;
                    var duration = elapsed - phaseStart;
                    if (duration > slowest.Milliseconds) slowest = (phase, duration, visited);
                    phase = operation;
                    Volatile.Write(ref phaseStart, elapsed);
                }
                var worker = new Thread(() =>
                {
                    try
                    {
                        var errors = 0; var offscreen = 0; var disabled = 0; var geometry = 0; var hit = 0;
                        var types = new Dictionary<string, int>();
                        var cache = new CacheRequest { TreeScope = TreeScope.Element };
                        foreach (var property in new[] { AutomationElement.ControlTypeProperty, AutomationElement.IsOffscreenProperty,
                            AutomationElement.IsEnabledProperty, AutomationElement.BoundingRectangleProperty }) cache.Add(property);
                        Begin("ElementFromHandle");
                        var walk = new IncrementalTreeWalk<AutomationElement>(AutomationElement.FromHandle(window));
                        AutomationElement? Navigate(Func<AutomationElement?> action)
                        {
                            try { return action(); }
                            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException) { errors++; return null; }
                        }
                        while (!walk.Complete && timer.ElapsedMilliseconds < 3000)
                            walk.Step(element =>
                            {
                                Begin("ReadProperties"); Interlocked.Increment(ref visited);
                                try
                                {
                                    var info = element.GetUpdatedCache(cache).Cached;
                                    var type = info.ControlType?.ProgrammaticName ?? "Undefined";
                                    types[type] = types.GetValueOrDefault(type) + 1;
                                    if (info.IsOffscreen) offscreen++;
                                    if (!info.IsEnabled) disabled++;
                                    var rect = info.BoundingRectangle;
                                    if (!rect.IsEmpty && rect.Width >= 4 && rect.Height >= 4)
                                    {
                                        geometry++;
                                        if (NativeWindows.RootAt(new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2)) == NativeWindows.GetAncestor(window, NativeWindows.GaRoot)) hit++;
                                    }
                                }
                                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException) { errors++; }
                            }, element => { Begin("GetFirstChild"); return Navigate(() => TreeWalker.ControlViewWalker.GetFirstChild(element)); },
                            element => { Begin("GetNextSibling"); return Navigate(() => TreeWalker.ControlViewWalker.GetNextSibling(element)); });
                        Begin("Complete");
                        uia = new { walk.Complete, Visited = visited, Errors = errors, Offscreen = offscreen, Disabled = disabled,
                            SlowestCall = new { slowest.Phase, slowest.Milliseconds, slowest.Node },
                            ValidRectangles = geometry, CenterHitsWindow = hit, Types = types, ElapsedMs = timer.ElapsedMilliseconds };
                    }
                    catch (Exception ex) { uia = new { Failure = ex.GetType().Name, ex.HResult }; }
                }) { IsBackground = true };
                worker.SetApartmentState(ApartmentState.MTA); worker.Start();
                if (!worker.Join(5000))
                {
                    uia = new { TimedOut = true, Phase = phase, Visited = Volatile.Read(ref visited),
                        BlockedMs = timer.ElapsedMilliseconds - Volatile.Read(ref phaseStart) };
                    results.Add(new { Handle = $"0x{window:X}", Class = NativeWindows.WindowClass(window), Visible = visible, Minimized = minimized, Uia = uia });
                    break; // Exit this diagnostic process instead of accumulating blocked UIA threads.
                }
            }
            results.Add(new { Handle = $"0x{window:X}", Class = NativeWindows.WindowClass(window), Visible = visible, Minimized = minimized,
                IsForeground = NativeWindows.GetAncestor(window, NativeWindows.GaRoot) == NativeWindows.GetForegroundWindow(), Uia = uia });
        }
        DiagnosticHelpers.WriteJson(output, new { Process = processName, ProcessCount = pids.Count, Windows = results,
            ReadNamesOrText = false, InjectedInput = false });
        return 0;
    }
}
