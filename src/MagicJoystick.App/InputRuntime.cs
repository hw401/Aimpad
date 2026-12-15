using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using MagicJoystick.Core;
using MagicJoystick.Scanning;

namespace MagicJoystick.App;

internal readonly record struct InputFrame(bool Connected, string Name, string Action, string? Error,
    nint Foreground, string? Process, bool Filtered, bool Practicing, int ResetVersion,
    ControllerState State, SnapVisualState Visual, double Scale);

// The UI only publishes settings and consumes frames. Raw input remains on the
// HWND thread. All engine transitions and desktop output have one owner.
internal sealed class InputRuntime : IDisposable
{
    private readonly TargetScanner scanner;
    private readonly Controllers? controllers;
    private readonly nint window;
    private readonly bool observeOnly;
    private readonly Func<nint, (bool Filtered, string? Name)> filter;
    private readonly Action present, show;
    private readonly DesktopInput desktop = new();
    private readonly InputEngine engine;
    private readonly WindowShortcut shortcut;
    private readonly ScrollRefreshGate scrollGate = new();
    private readonly List<Target> nearby = new();
    private readonly Func<Vec, double, IReadOnlyList<Target>> queryTargets;
    private readonly Thread thread;
    private readonly AutoResetEvent wake = new(false);
    private readonly object gate = new();
    private readonly object frameGate = new();
    private Settings settings;
    private string controllerId = "";
    private bool lesson, practicing, filtered, desktopHasFocus, reset;
    private string? processName;
    private nint foreground = -1;
    private volatile bool stopping;
    private int resetVersion;
    private InputFrame latest;
    private int queued;

    internal InputRuntime(TargetScanner scanner, Controllers? controllers, Settings initial, nint window,
        bool observeOnly, Func<nint, (bool, string?)> filter, Func<bool> fullscreen,
        Action toggle, Action show, Action present)
    {
        this.scanner = scanner;
        this.controllers = controllers;
        this.window = window;
        this.observeOnly = observeOnly;
        this.filter = filter;
        this.present = present;
        this.show = show;
        settings = initial.Copy();
        engine = new(desktop, settings, NativeWindows.RootAt);
        engine.SnapToggled += toggle;
        shortcut = new(fullscreen);
        queryTargets = QueryTargets;
        desktop.Changed = () => scanner.RequestRefresh(ScanRefreshReason.Input);
        thread = new Thread(Run) { IsBackground = true, Name = "Gamepad input" };
        thread.Start();
    }

    internal void Configure(Settings source, bool resetControls, bool refilter)
    {
        var copy = source.Copy();
        lock (gate)
        {
            settings = copy;
            engine.ApplySettings(copy);
            reset |= resetControls;
            if (refilter) foreground = -1;
        }
        wake.Set();
    }

    internal void SetLesson(bool active)
    {
        lock (gate) { lesson = active; reset = true; }
        wake.Set();
    }

    internal void DeviceChanged() => wake.Set();

    internal InputFrame ReadFrame()
    {
        Interlocked.Exchange(ref queued, 0);
        lock (frameGate) return latest;
    }

    private void Run()
    {
        using var timer = new InputTimer(wake);
        var clock = Stopwatch.StartNew();
        double previous = 0;
        try
        {
            while (!stopping)
            {
                var now = clock.Elapsed.TotalMilliseconds;
                InputFrame frame;
                lock (gate) frame = Tick(now, (now - previous) / 1000);
                previous = now;
                bool render;
                lock (frameGate)
                {
                    render = latest.Visual.Active || frame.Visual.Active || frame.Practicing ||
                        latest.Practicing || frame.Foreground != latest.Foreground || frame.ResetVersion != latest.ResetVersion;
                    latest = frame;
                }
                if (render && Interlocked.Exchange(ref queued, 1) == 0) present();
                timer.Wait(frame.Connected || frame.Practicing, clock.Elapsed.TotalMilliseconds - now);
            }
        }
        finally { engine.Reset(); }
    }

    private InputFrame Tick(double now, double dt)
    {
        var state = default(ControllerState);
        var id = "";
        var name = "手柄输入未初始化";
        var connected = controllers is not null && controllers.Poll(settings.PreferredController, out state, out id, out name);
        var current = NativeWindows.GetForegroundWindow();
        var inLesson = lesson && current == window;
        if (reset || controllerId != id || practicing != inLesson)
        {
            engine.Reset();
            shortcut.Reset();
            resetVersion++;
            controllerId = id;
            practicing = inLesson;
            reset = false;
        }
        if (current != foreground)
        {
            engine.ForegroundChanged();
            foreground = current;
            desktopHasFocus = ScanRoots.DesktopHasFocus(current);
            (filtered, processName) = filter(current);
            scanner.NotifyForegroundWindow(current);
        }
        var scale = 1.0;
        if (connected && !observeOnly && !practicing)
        {
            if (shortcut.ShouldOpen(state, settings.Bindings[BindingAction.ShowWindow], filtered)) show();
            var searching = settings.SnapEnabled && !filtered && !engine.IsDragging &&
                (state.DPad != default || state.Left.Length > settings.DeadZone);
            if (searching || engine.SnapVisual.Active) scale = Native.DpiScaleAt(desktop.Cursor);
            engine.Tick(state, queryTargets, now, dt, scale, !filtered);
            nearby.Clear();
        }
        if (scrollGate.Poll((long)now, desktop.Scrolled)) scanner.RequestRefresh(ScanRefreshReason.Input);
        desktop.Scrolled = false;
        return new(connected, name, engine.LastAction, desktop.Error, foreground, processName, filtered,
            practicing, resetVersion, state, engine.SnapVisual, scale);
    }

    private IReadOnlyList<Target> QueryTargets(Vec origin, double radius)
    {
        scanner.CheckNearbyTaskbar(origin, radius);
        if (double.IsPositiveInfinity(radius))
        {
            // D-pad searches rank cached controls before testing visibility.
            nearby.Clear();
            foreach (var root in scanner.Snapshot.Roots)
                if (ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus))
                    nearby.AddRange(root.Targets);
            return nearby;
        }
        scanner.Snapshot.CollectNearby(foreground, desktopHasFocus, origin, radius, NativeWindows.RootAt, nearby);
        return nearby;
    }

    public void Dispose()
    {
        stopping = true;
        wake.Set();
        thread.Join();
        wake.Dispose();
    }
}
