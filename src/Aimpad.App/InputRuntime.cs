using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Aimpad.Core;
using Aimpad.Scanning;

namespace Aimpad.App;

internal readonly record struct InputFrame(bool Connected, string Name, string Action, string? Error,
    nint Foreground, string? Process, string? BlockingApp, bool Practicing, int ResetVersion,
    ControllerState State, SnapVisualState Visual, double Scale)
{
    internal bool Filtered => BlockingApp is not null;
}

// The UI only publishes settings and consumes frames. Raw input remains on the
// HWND thread. All engine transitions and desktop output have one owner.
internal sealed class InputRuntime : IDisposable
{
    private readonly TargetScanner scanner;
    private readonly Controllers? controllers;
    private readonly nint window;
    private readonly bool observeOnly;
    private readonly AppFilterMonitor filter;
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
    private bool lesson, practicing, desktopHasFocus, reset;
    private nint foreground = -1;
    private ScanSnapshot? lastQuery;
    private volatile bool stopping;
    private int resetVersion;
    private InputFrame latest;
    private int queued;

    internal InputRuntime(TargetScanner scanner, Controllers? controllers, Settings initial, nint window,
        bool observeOnly, Func<nint, (AppFilterMode, string?)> filter, Func<string?> fullscreen,
        Action toggle, Action show, Action present)
    {
        this.scanner = scanner;
        this.controllers = controllers;
        this.window = window;
        this.observeOnly = observeOnly;
        this.filter = new(filter, fullscreen);
        this.present = present;
        this.show = show;
        settings = initial.Copy();
        engine = new(desktop, settings, NativeWindows.RootAt);
        engine.SnapToggled += toggle;
        shortcut = new(() => fullscreen() is not null);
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
            if (refilter) filter.Invalidate();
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
                timer.Wait(!frame.Filtered && (frame.Connected || frame.Practicing), clock.Elapsed.TotalMilliseconds - now);
            }
        }
        finally { engine.Reset(); }
    }

    private InputFrame Tick(double now, double dt)
    {
        var state = default(ControllerState);
        var id = "";
        var name = L.Get("ControllerNotInit");
        var connected = controllers is not null && controllers.Poll(settings.PreferredController, out state, out id, out name);
        var current = NativeWindows.GetForegroundWindow();
        filter.Poll(current, (long)now);
        scanner.SetPaused(filter.Paused);
        var inLesson = lesson && current == window && !filter.Paused;
        if (reset || controllerId != id || practicing != inLesson || engine.Paused != filter.Paused)
        {
            engine.Reset(filter.Paused);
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
            scanner.NotifyForegroundWindow(current);
        }
        var scale = 1.0;
        if (connected && !observeOnly && !practicing && !filter.Paused)
        {
            if (shortcut.ShouldOpen(state, settings.Bindings[BindingAction.ShowWindow], false)) show();
            var searching = settings.SnapEnabled && !engine.IsDragging &&
                (state.DPad != default || state.Left.Length > settings.DeadZone);
            if (searching || engine.SnapVisual.Active) scale = Native.DpiScaleAt(desktop.Cursor);
            var snapshot = scanner.Snapshot;
            if (engine.SnapTarget is { } target && !ReferenceEquals(lastQuery, snapshot))
            {
                if (!snapshot.ContainsTarget(target, foreground, desktopHasFocus)) engine.CancelInvalidTarget();
                lastQuery = snapshot;
            }
            engine.Tick(state, queryTargets, now, dt, scale);
            if (engine.SnapTarget is null) lastQuery = null;
            nearby.Clear();
        }
        if (scrollGate.Poll((long)now, desktop.Scrolled)) scanner.RequestRefresh(ScanRefreshReason.Input);
        desktop.Scrolled = false;
        return new(connected, name, engine.LastAction, desktop.Error, foreground, filter.ForegroundName, filter.BlockingApp,
            practicing, resetVersion, state, engine.SnapVisual, scale);
    }

    private IReadOnlyList<Target> QueryTargets(Vec origin, double radius)
    {
        scanner.CheckNearbyTaskbar(origin, radius);
        lastQuery = scanner.Snapshot;
        if (double.IsPositiveInfinity(radius))
        {
            // D-pad searches rank cached controls before testing visibility.
            nearby.Clear();
            foreach (var root in lastQuery.Roots)
                if (ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus))
                    nearby.AddRange(root.Targets);
            return nearby;
        }
        lastQuery.CollectNearby(foreground, desktopHasFocus, origin, radius, NativeWindows.RootAt, nearby);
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
