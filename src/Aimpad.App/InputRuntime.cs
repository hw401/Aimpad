using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Aimpad.Core;
using Aimpad.Scanning;

namespace Aimpad.App;

internal readonly record struct InputFrame(bool Connected, string Name, string Action, string? Error,
    nint Foreground, string? Process, string? BlockingApp, bool DesktopActive, bool Practicing, int ResetVersion,
    ControllerState State, SnapVisualState Visual, double Scale, WheelVisual Wheel, Box? EditorBounds, bool DualSense, bool WheelTutorialCompleted)
{
    internal bool Paused => DesktopActive || BlockingApp is not null;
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
    private readonly TextWheel wheel;
    private readonly InputHandoff handoff = new();
    private (double Deadline, Vec Pad, Vec Left)? resume;
    private string? editor;
    private Box? editorBounds;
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
        Action<bool> toggle, Action show, Action present)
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
        wheel = new(key =>
        {
            if (settings.WheelEnabled && editor is not null && NativeWindows.GetForegroundWindow() == foreground &&
                scanner.FocusedEditor(foreground) == editor) desktop.Tap(key);
        });
        desktop.Changed = () =>
        {
            wheel.ReopenAfterClick();
            scanner.RequestRefresh(ScanRefreshReason.Input);
        };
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
                    render = latest.Wheel != frame.Wheel || (frame.Wheel.Active && latest.EditorBounds != frame.EditorBounds) ||
                        latest.Visual.Active || frame.Visual.Active || frame.Practicing ||
                        latest.Practicing || frame.Foreground != latest.Foreground || frame.ResetVersion != latest.ResetVersion;
                    latest = frame;
                }
                if (render && Interlocked.Exchange(ref queued, 1) == 0) present();
                // Keep normal polling for short controller taps during keyboard/mouse use.
                timer.Wait(frame.BlockingApp is null && (frame.Connected || frame.Practicing), clock.Elapsed.TotalMilliseconds - now);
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
        var desktopInput = controllers?.TakeDesktopInput() == true && !observeOnly;
        var wasDesktop = handoff.DesktopActive;
        state = handoff.Poll(state, settings.DeadZone, desktopInput, controllerId != id);
        var paused = filter.Paused || handoff.DesktopActive;
        scanner.SetPaused(paused);
        // The isolated practice surface also accepts keyboard controls.
        var inLesson = lesson && current == window && !filter.Paused;
        scanner.MonitorEditors(settings.WheelEnabled && connected && !observeOnly && !inLesson && !paused);
        var resetControls = reset || controllerId != id || practicing != inLesson;
        if (resetControls || engine.Paused != paused)
        {
            engine.Reset(paused);
            wheel.Reset();
            shortcut.Reset();
            editor = null;
            editorBounds = null;
            lastQuery = null;
            resume = wasDesktop && !paused && !resetControls && !inLesson
                ? (now + 500, state.DPad, state.IsPressed(GamepadButton.LeftStickPress) ? default : state.Left) : null;
            if (resetControls || !inLesson) resetVersion++;
            controllerId = id;
            practicing = inLesson;
            reset = false;
        }
        if (current != foreground)
        {
            resume = null;
            engine.ForegroundChanged();
            if (wheel.Visual.Active) engine.Reset();
            wheel.Reset();
            editorBounds = null;
            foreground = current;
            desktopHasFocus = ScanRoots.DesktopHasFocus(current);
            scanner.NotifyForegroundWindow(current);
        }
        var scale = 1.0;
        if (connected && !observeOnly && !practicing && !paused)
        {
            var known = true;
            if (settings.WheelEnabled)
            {
                known = scanner.TryGetEditor(foreground, out editor, out var bounds);
                if (engine.IsDragging) editor = null;
                if (editor is not null) editorBounds = bounds;
            }
            else
            {
                editor = null;
                editorBounds = null;
            }
            if (resume is not null) state = ResumeInput(state, known, now);
            var wasActive = wheel.Visual.Active;
            state = wheel.Route(editor, state, settings, now);
            if (!wheel.Visual.Active) editorBounds = null;
            if (wasActive != wheel.Visual.Active)
            {
                engine.SwitchInputMode();
                shortcut.Reset();
            }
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
            handoff.DesktopActive, practicing, resetVersion, state, engine.SnapVisual, scale, wheel.Visual, editorBounds,
            id.StartsWith("DualSense:", StringComparison.Ordinal), wheel.TutorialCompleted);
    }

    private ControllerState ResumeInput(ControllerState state, bool known, double now)
    {
        // Avoid scrolling an editor while the focus host starts. Wait for a
        // target list as well if the first action was directional navigation.
        if (resume is not { } first) return state;
        var waitingForTargets = first.Pad != default && editor is null && settings.SnapEnabled &&
            !Array.Exists(scanner.Snapshot.Roots, root => root.Targets.Length > 0 &&
                root.IsUsable(foreground, desktopHasFocus));
        if (now < first.Deadline && (!known || waitingForTargets)) return default;
        resume = null;
        if (!known) return state;

        // Held controls from before takeover have already been removed. Prime
        // the current mode and preserve one short navigation tap, never a click.
        if (settings.WheelEnabled) wheel.Route(editor, default, settings, now);
        engine.Tick(default, queryTargets, now, 0);
        shortcut.ShouldOpen(default, settings.Bindings[BindingAction.ShowWindow], false);
        if (now >= first.Deadline || !state.IsNeutral(settings.DeadZone)) return state;
        if (first.Pad != default) return new() { DPad = first.Pad };
        if (editor is not null && first.Left.Length > settings.DeadZone) return new() { Left = first.Left };
        return state;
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
                if (root.IsUsable(foreground, desktopHasFocus))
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
