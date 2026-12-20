namespace Aimpad.Core;

public interface IDesktopInput
{
    Vec Cursor { get; }
    void Move(Vec position);
    void DragTo(Vec position) => Move(position);
    void Click(bool right);
    void MouseButton(bool right, bool down);
    void Scroll(int vertical, int horizontal);
    void TaskView();
    void VoiceTyping();
    void NavigateBack();
}

public readonly record struct SnapVisualState(bool Active, Vec Position, double SpeedDipPerSec, double RadiusDip, double Opacity)
{
    public const double MinRadiusDip = 18.0;
    public const double MaxRadiusDip = 56.0;
    public const double LowSpeedDipPerSec = 150.0;
    public const double HighSpeedDipPerSec = 2600.0;

    public static double RadiusForSpeed(double speedDipPerSec)
    {
        if (!double.IsFinite(speedDipPerSec) || speedDipPerSec <= LowSpeedDipPerSec) return MinRadiusDip;
        var ratio = Math.Clamp((speedDipPerSec - LowSpeedDipPerSec) / (HighSpeedDipPerSec - LowSpeedDipPerSec), 0.0, 1.0);
        return MinRadiusDip + (MaxRadiusDip - MinRadiusDip) * ratio;
    }
}

public sealed partial class InputEngine
{
    private readonly IDesktopInput desktop;
    private readonly Func<Vec, nint>? rootAt;
    private Settings settings;

    public InputEngine(IDesktopInput desktop, Settings settings, Func<Vec, nint>? rootAt = null)
    {
        this.desktop = desktop;
        this.settings = settings;
        this.rootAt = rootAt;
    }

    private readonly TriggerGesture leftClick = new();
    private readonly List<SnapSelector.Candidate> candidates = new();
    private bool backHeld, rightClickHeld, taskViewHeld, voiceTypingHeld, toggleSnapHeld, armed, moving, snapping;
    private Vec lastDirection, remainder, snapStart, snapGoal;
    private Vec cursorVelocity;
    private readonly ScrollMotion scrolling = new();
    private Vec lastPad, snapPadDirection;
    private double nextPad;
    private double nextSnap, snapStartMs, snapDurationMs, snapDpiScale = 1.0;
    private string? capturedId;
    private Box capturedBounds;
    private bool escapingCapture;
    public Target? SnapTarget { get; private set; }

    public void CancelInvalidTarget()
    {
        CancelSnap();
        capturedId = null;
        escapingCapture = false;
        nextSnap = 0;
    }

    public bool IsDragging => leftClick.IsDragging;
    public bool Paused { get; private set; }
    public string LastAction { get; private set; } = L.Get("ActionWaitNeutral");
    public SnapVisualState SnapVisual { get; private set; }
    public event Action<bool>? SnapToggled;

    public void ApplySettings(Settings snapshot) => settings = snapshot;

    public void Reset() => Reset(Paused);

    // Release an active drag once. On resume, wait for neutral before
    // accepting any buttons or stick motion left over from the game.
    public void Reset(bool paused)
    {
        Paused = paused;
        if (IsDragging) desktop.MouseButton(false, false);
        leftClick.Reset();
        backHeld = rightClickHeld = taskViewHeld = voiceTypingHeld = toggleSnapHeld = false;
        armed = false;
        ForegroundChanged();
        LastAction = L.Get(Paused ? "ActionPaused" : "ActionWaitNeutral");
    }

    // The wheel gates held controls across mode changes. Preserve the
    // reconnect interlock while cancelling pending desktop gestures.
    public void SwitchInputMode()
    {
        var wasArmed = armed;
        Reset();
        armed = wasArmed;
        if (armed) LastAction = L.Get("ActionReady");
    }

    private void StopMomentum()
    {
        cursorVelocity = remainder = default;
        scrolling.Reset();
    }

    public void ForegroundChanged()
    {
        StopMomentum();
        CancelInvalidTarget();
        moving = false;
        lastPad = default;
        nextPad = 0;
    }

    public void Tick(ControllerState state, IReadOnlyList<Target> targets, double nowMs, double deltaSeconds, double dpiScale = 1.0, bool snapAllowed = true)
        => TickCore(state, targets, null, nowMs, deltaSeconds, dpiScale, snapAllowed);

    public void Tick(ControllerState state, Func<Vec, double, IReadOnlyList<Target>> queryTargets, double nowMs, double deltaSeconds, double dpiScale = 1.0, bool snapAllowed = true)
        => TickCore(state, Array.Empty<Target>(), queryTargets, nowMs, deltaSeconds, dpiScale, snapAllowed);

    private void TickCore(ControllerState state, IReadOnlyList<Target> targets, Func<Vec, double, IReadOnlyList<Target>>? queryTargets,
        double nowMs, double deltaSeconds, double dpiScale, bool snapAllowed)
    {
        if (Paused) return;
        if (!armed)
        {
            // Reconnecting must never replay a trigger or button already being held.
            if (state.IsNeutral(settings.DeadZone)) { armed = true; LastAction = L.Get("ActionReady"); }
            return;
        }
        deltaSeconds = Math.Clamp(deltaSeconds, 0, 0.05);
        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        var effectiveRadius = settings.SnapRadius * scale;
        var bindings = settings.Bindings;
        var left = state.Left.WithDeadZone(settings.DeadZone);
        var stickDeflected = left.Length > 0;
        if ((!snapAllowed || !settings.SnapEnabled) && snapping)
        {
            CancelSnap();
            nextSnap = nowMs;
        }
        if (!settings.CursorInertia && cursorVelocity != default) cursorVelocity = remainder = default;
        var backPressed = bindings.PressEdge(BindingAction.NavigateBack, state, ref backHeld);
        if (backPressed && !IsDragging)
        {
            StopMomentum();
            CancelSnap();
            desktop.NavigateBack();
            LastAction = L.Get("BindingBack");
        }
        var rightClickPressed = bindings.PressEdge(BindingAction.RightClick, state, ref rightClickHeld);
        var taskViewPressed = bindings.PressEdge(BindingAction.TaskView, state, ref taskViewHeld);
        var voiceTypingPressed = bindings.PressEdge(BindingAction.VoiceTyping, state, ref voiceTypingHeld);
        if (rightClickPressed || taskViewPressed || voiceTypingPressed)
            StopMomentum();

        // All left-click buttons act as one held mouse button, even during handoff.
        HandleLeftClick(bindings.Pressure(BindingAction.LeftClick, state), nowMs, stickDeflected);

        var padChanged = state.DPad != lastPad;
        lastPad = state.DPad;
        var padEnabled = settings.SnapEnabled && snapAllowed && !IsDragging;
        if (!padEnabled) nextPad = double.PositiveInfinity;
        if (IsDragging)
        {
            if (stickDeflected)
            {
                var origin = desktop.Cursor;
                MoveBy(origin, left * (settings.CursorSpeed * deltaSeconds), drag: true);
                moving = true; lastDirection = left.Normalized;
            }
            else { moving = false; remainder = default; }
            LastAction = L.Get("ActionDragging");
        }
        else if (lastPad != default && padEnabled)
        {
            // A second tap in the same direction chains from the intended landing.
            // A change of direction starts at the current cursor, without a jump.
            if (snapping && padChanged)
            {
                if (snapPadDirection == lastPad) CompleteSnapImmediately();
                else CancelSnap();
            }
            else if (snapping) AdvanceSnap(nowMs);
            moving = escapingCapture = false;
            capturedId = null;
            cursorVelocity = remainder = default;
            if (!snapping && (padChanged || nowMs >= nextPad))
            {
                nextPad = nowMs + (padChanged ? Math.Max(330, settings.RepeatMs) : settings.RepeatMs);
                var origin = desktop.Cursor;
                if (queryTargets is not null) targets = queryTargets(origin, double.PositiveInfinity);
                var target = SnapSelector.FindDirectional(origin, lastPad, targets, settings.DPadConeDegrees,
                    scale, rootAt, candidates, out var goal);
                candidates.Clear();
                if (target is not null)
                {
                    StartSnap(target, origin, goal, scale, nowMs, deltaSeconds, lastPad);
                    LastAction = L.Format("ActionDPadSnap", target.Name);
                }
                else LastAction = L.Get("ActionNoTarget");
            }
        }
        else if (stickDeflected)
        {
            var direction = left.Normalized;
            if (snapping)
            {
                if (snapPadDirection != default && direction.Dot(snapPadDirection.Normalized) < 0.65)
                {
                    CancelSnap();
                    nextSnap = nowMs;
                }
                else if (!moving)
                {
                    // Quick release-and-repush: settle current snap immediately so the new push chains cleanly.
                    CompleteSnapImmediately();
                    nextSnap = nowMs;
                }
                else if (direction.Dot(lastDirection) < 0.65)
                {
                    // Sharp direction change cancels the current glide immediately.
                    CancelSnap();
                    nextSnap = nowMs;
                }
            }
            else if (!moving || direction.Dot(lastDirection) < 0.65)
            {
                nextSnap = nowMs;
            }

            if (snapping)
            {
                AdvanceSnap(nowMs);
            }
            else if (nowMs >= nextSnap)
            {
                var origin = desktop.Cursor;
                if (escapingCapture && capturedId is not null && capturedBounds.EdgeDistance(origin) > effectiveRadius)
                {
                    capturedId = null;
                    escapingCapture = false;
                }
                // Free movement is primary; magnetically capture a control once cursor approaches
                // within the edge-proximity radius along the stick direction.
                var excluded = escapingCapture ? capturedId : null;
                Target? target = null;
                if (settings.SnapEnabled && snapAllowed)
                {
                    // Resolve against the actual cursor after any chained glide has settled.
                    if (queryTargets is not null) targets = queryTargets(origin, effectiveRadius);
                    target = SnapSelector.Find(origin, direction, targets, effectiveRadius, settings.ConeDegrees, excluded,
                        16.0 * scale, 6.0 * scale, candidates);
                    candidates.Clear();
                }
                if (target is not null)
                {
                    var goal = SnapSelector.LandingPoint(origin, target, targets, scale);
                    capturedId = target.Id;
                    capturedBounds = target.Bounds;
                    escapingCapture = false;
                    nextSnap = nowMs + (moving ? settings.RepeatMs : Math.Max(330, settings.RepeatMs));
                    LastAction = L.Format("ActionStickSnap", target.Name);
                    StartSnap(target, origin, goal, scale, nowMs, deltaSeconds);
                }
                else
                {
                    if (capturedId is not null) escapingCapture = true;
                    MoveFreely(origin, left, deltaSeconds);
                    LastAction = L.Get("ActionFreeMove");
                }
            }
            moving = true; lastDirection = direction;
        }
        else
        {
            moving = false;
            if (escapingCapture) { capturedId = null; escapingCapture = false; }
            if (snapping) AdvanceSnap(nowMs);
            else if (cursorVelocity != default) MoveFreely(desktop.Cursor, default, deltaSeconds);
            if (cursorVelocity == default) remainder = default;
        }

        var wheel = scrolling.Advance(state.Right, settings, deltaSeconds);
        if (wheel != default)
        {
            desktop.Scroll(wheel.Vertical, wheel.Horizontal);
            LastAction = wheel.Vertical != 0 ? L.Get("ActionVerticalScroll") : L.Get("ActionHorizontalScroll");
        }

        if (rightClickPressed && !IsDragging)
        {
            CompleteSnapImmediately();
            desktop.Click(true);
            LastAction = L.Get("ActionRightClick");
        }

        if (taskViewPressed)
        {
            desktop.TaskView();
            LastAction = L.Get("ActionTaskView");
        }

        if (voiceTypingPressed && !IsDragging)
        {
            CancelSnap();
            desktop.VoiceTyping();
            LastAction = L.Get("ActionVoiceTyping");
        }

        var toggleSnapPressed = bindings.PressEdge(BindingAction.ToggleSnap, state, ref toggleSnapHeld);
        if (toggleSnapPressed)
        {
            settings.SnapEnabled = !settings.SnapEnabled;
            SnapToggled?.Invoke(settings.SnapEnabled);
            LastAction = settings.SnapEnabled ? L.Get("ActionSnapEnabled") : L.Get("ActionSnapDisabled");
        }
    }

    private void HandleLeftClick(double pressure, double nowMs, bool canStartDrag)
    {
        var ev = leftClick.Update(pressure, nowMs, settings.LongPressMs, canStartDrag);
        var pressed = pressure >= ControllerState.PressThreshold;
        if (ev != TriggerEvent.None || (pressed && !IsDragging)) StopMomentum();
        if (pressed || ev is TriggerEvent.LeftClick or TriggerEvent.RightClick) CompleteSnapImmediately();
        switch (ev)
        {
            case TriggerEvent.LeftClick:
                desktop.Click(false);
                LastAction = L.Get("ActionLeftClick");
                break;
            case TriggerEvent.RightClick:
                desktop.Click(true);
                LastAction = L.Get("ActionRightClick");
                break;
            case TriggerEvent.DragStarted:
                remainder = default;
                desktop.MouseButton(false, true);
                LastAction = L.Get("ActionDragging");
                break;
            case TriggerEvent.DragEnded:
                desktop.MouseButton(false, false);
                LastAction = L.Get("ActionDragEnded");
                break;
        }
    }
}
