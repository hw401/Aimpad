namespace MagicJoystick.Core;

public interface IDesktopInput
{
    Vec Cursor { get; }
    void Move(Vec position);
    void Click(bool right);
    void MouseButton(bool right, bool down);
    void Scroll(int vertical, int horizontal);
    void TaskView();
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

public enum TriggerEvent { None, LeftClick, RightClick, DragStarted, DragEnded }

public sealed class TriggerGesture
{
    private bool down, fired, dragging;
    private double started;
    public bool IsDragging => dragging;

    public bool? Update(double pressure, double nowMs, double longPressMs)
    {
        var ev = UpdateWithDrag(pressure, nowMs, longPressMs, false);
        return ev switch { TriggerEvent.LeftClick => false, TriggerEvent.RightClick => true, _ => null };
    }

    public TriggerEvent UpdateWithDrag(double pressure, double nowMs, double longPressMs, bool startDrag)
    {
        if (!down && pressure >= 0.25) { down = true; fired = false; dragging = false; started = nowMs; }
        if (!down) return TriggerEvent.None;

        if (dragging)
        {
            if (pressure <= 0.12)
            {
                down = false;
                dragging = false;
                return TriggerEvent.DragEnded;
            }
            return TriggerEvent.None;
        }

        if (!fired && startDrag && pressure >= 0.25)
        {
            dragging = true;
            fired = true;
            return TriggerEvent.DragStarted;
        }

        // Check duration before release, so a delayed polling tick cannot turn a long press into a left click.
        if (!fired && nowMs - started >= longPressMs)
        {
            fired = true;
            if (pressure <= 0.12) down = false;
            return TriggerEvent.RightClick;
        }
        if (pressure <= 0.12)
        {
            down = false;
            if (!fired) return TriggerEvent.LeftClick;
        }
        return TriggerEvent.None;
    }

    public void Reset() { down = false; fired = false; dragging = false; }
}

public sealed class InputEngine(IDesktopInput desktop, Settings settings, Func<Vec, nint>? rootAt = null)
{
    private readonly TriggerGesture primaryTrigger = new(), secondaryTrigger = new();
    private readonly List<SnapSelector.Candidate> candidates = new();
    private bool confirmHeld, rightClickHeld, taskViewHeld, toggleSnapHeld, armed, moving, snapping;
    private Vec lastDirection, remainder, snapStart, snapGoal;
    private Vec cursorVelocity, scrollVelocity;
    private Vec lastPad, snapPadDirection;
    private double nextPad;
    private double nextSnap, scrollX, scrollY, snapStartMs, snapDurationMs, snapDpiScale = 1.0;
    private string? capturedId;
    private Box capturedBounds;
    private bool escapingCapture;
    public bool IsDragging => primaryTrigger.IsDragging || secondaryTrigger.IsDragging;
    public string LastAction { get; private set; } = "等待手柄回中";
    public SnapVisualState SnapVisual { get; private set; }
    public event Action? SnapToggled;

    public void Reset()
    {
        if (IsDragging) desktop.MouseButton(false, false);
        primaryTrigger.Reset(); secondaryTrigger.Reset();
        confirmHeld = rightClickHeld = taskViewHeld = toggleSnapHeld = false;
        armed = false; moving = false;
        lastPad = default; nextPad = 0;
        StopMomentum();
        capturedId = null; capturedBounds = default; escapingCapture = false;
        CancelSnap();
        LastAction = "等待手柄回中";
    }

    public void StopMomentum()
    {
        cursorVelocity = scrollVelocity = remainder = default;
        scrollX = scrollY = 0;
    }

    // Integrate exponential velocity over the tick so a variable poll interval does
    // not change the glide distance. A small immediate response keeps taps precise.
    private static Vec Integrate(ref Vec velocity, Vec input, double dt, double rise, double decay)
    {
        var active = input != default;
        if (!active && velocity == default) return default;
        if (active && input.Dot(velocity) <= 0) velocity = input * 0.20;
        var tau = active ? rise : decay;
        var fraction = 1 - Math.Exp(-dt / tau);
        var travel = input * dt + (velocity - input) * (tau * fraction);
        velocity += (input - velocity) * fraction;
        if (!active && velocity.Length < 0.006) velocity = default;
        return travel;
    }

    private void MoveFreely(Vec origin, Vec left, double dt)
    {
        if (left != default && left.Dot(cursorVelocity) < 0) remainder = default;
        var travel = settings.CursorInertia
            ? Integrate(ref cursorVelocity, left, dt, 0.050, 0.038)
            : left * dt;
        var step = travel * settings.CursorSpeed + remainder;
        var whole = new Vec(Math.Truncate(step.X), Math.Truncate(step.Y));
        remainder = step - whole;
        if (whole != default) desktop.Move(origin + whole);
    }

    private void CancelSnap()
    {
        snapping = false;
        snapPadDirection = default;
        SnapVisual = default;
    }

    private void StartSnap(Vec origin, Vec goal, double scale, double nowMs, double deltaSeconds, Vec padDirection = default)
    {
        cursorVelocity = remainder = default;
        var distance = (goal - origin).Length;
        if (distance < 1.0)
        {
            desktop.Move(goal);
            CancelSnap();
            return;
        }
        snapStart = origin;
        snapGoal = goal;
        snapPadDirection = padDirection;
        snapDpiScale = scale;
        snapDurationMs = Math.Clamp(60.0 + distance / scale * 0.45, 70.0, 180.0);
        // Begin one frame into the shared glide so both inputs respond on the first tick.
        snapStartMs = nowMs - Math.Max(deltaSeconds * 1000.0, 8.0);
        snapping = true;
        AdvanceSnap(nowMs);
    }

    private void CompleteSnapImmediately()
    {
        if (!snapping) return;
        desktop.Move(snapGoal);
        CancelSnap();
    }

    private void AdvanceSnap(double nowMs)
    {
        if (!snapping) return;
        var t = snapDurationMs <= 0 ? 1.0 : Math.Clamp((nowMs - snapStartMs) / snapDurationMs, 0.0, 1.0);
        if (t >= 1.0)
        {
            desktop.Move(snapGoal);
            CancelSnap();
            return;
        }
        // Ease-out cubic: fast launch (large ring) smoothly decelerating into target (minimum radius).
        var oneMinusT = 1.0 - t;
        var eased = 1.0 - oneMinusT * oneMinusT * oneMinusT;
        var delta = snapGoal - snapStart;
        var position = snapStart + delta * eased;
        var speedPxPerSec = delta.Length / (snapDurationMs / 1000.0) * (3.0 * oneMinusT * oneMinusT);
        var speedDipPerSec = speedPxPerSec / snapDpiScale;
        var radiusDip = SnapVisualState.RadiusForSpeed(speedDipPerSec);
        var opacity = t < 0.85 ? 1.0 : Math.Clamp((1.0 - t) / 0.15, 0.0, 1.0);
        desktop.Move(position);
        SnapVisual = new(true, position, speedDipPerSec, radiusDip, opacity);
    }

    public void Tick(ControllerState state, IReadOnlyList<Target> targets, double nowMs, double deltaSeconds, double dpiScale = 1.0, bool snapAllowed = true)
        => TickCore(state, targets, null, nowMs, deltaSeconds, dpiScale, snapAllowed);

    public void Tick(ControllerState state, Func<Vec, double, IReadOnlyList<Target>> queryTargets, double nowMs, double deltaSeconds, double dpiScale = 1.0, bool snapAllowed = true)
        => TickCore(state, Array.Empty<Target>(), queryTargets, nowMs, deltaSeconds, dpiScale, snapAllowed);

    private void TickCore(ControllerState state, IReadOnlyList<Target> targets, Func<Vec, double, IReadOnlyList<Target>>? queryTargets,
        double nowMs, double deltaSeconds, double dpiScale, bool snapAllowed)
    {
        if (!armed)
        {
            // Reconnecting must never replay a trigger or button already being held.
            if (state.IsNeutral(settings.DeadZone)) { armed = true; LastAction = "就绪"; }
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
        if (!settings.ScrollInertia && scrollVelocity != default) { scrollVelocity = default; scrollX = scrollY = 0; }
        var confirmPressed = state.IsPressed(bindings.Confirm);
        var rightClickPressed = state.IsPressed(bindings.RightClick);
        var taskViewPressed = state.IsPressed(bindings.TaskView) || state.IsPressed(bindings.SecondaryTaskView);
        if ((confirmPressed && !confirmHeld) || (rightClickPressed && !rightClickHeld) || (taskViewPressed && !taskViewHeld))
            StopMomentum();

        // Handle triggers first so pressing trigger + deflecting left stick transitions directly into drag.
        HandleTrigger(primaryTrigger, state.Pressure(bindings.PrimaryTrigger), nowMs, stickDeflected && !secondaryTrigger.IsDragging);
        if (bindings.SecondaryTrigger != bindings.PrimaryTrigger)
            HandleTrigger(secondaryTrigger, state.Pressure(bindings.SecondaryTrigger), nowMs, stickDeflected && !primaryTrigger.IsDragging);

        var padChanged = state.DPad != lastPad;
        lastPad = state.DPad;
        var padEnabled = settings.SnapEnabled && snapAllowed && !IsDragging;
        if (!padEnabled) nextPad = double.PositiveInfinity;
        if (IsDragging)
        {
            if (stickDeflected)
            {
                var origin = desktop.Cursor;
                var step = left * (settings.CursorSpeed * deltaSeconds) + remainder;
                var whole = new Vec(Math.Truncate(step.X), Math.Truncate(step.Y));
                remainder = step - whole;
                desktop.Move(origin + whole);
                moving = true; lastDirection = left.Normalized;
            }
            else { moving = false; remainder = default; }
            LastAction = "拖动中";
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
                    StartSnap(origin, goal, scale, nowMs, deltaSeconds, lastPad);
                    LastAction = "十字键 · " + target.Name;
                }
                else LastAction = "该方向没有可吸附控件";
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
                    LastAction = "吸附 · " + target.Name;
                    StartSnap(origin, goal, scale, nowMs, deltaSeconds);
                }
                else
                {
                    if (capturedId is not null) escapingCapture = true;
                    MoveFreely(origin, left, deltaSeconds);
                    LastAction = "自由移动";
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

        var right = state.Right.WithDeadZone(settings.DeadZone);
        var sign = settings.InvertScroll ? -1 : 1;
        // Dominant-axis lock avoids an unintended horizontal scroll during vertical movement.
        var axis = Math.Abs(right.Y) >= Math.Abs(right.X) ? new Vec(0, -right.Y * sign) : new Vec(right.X * sign, 0);
        if (axis != default && axis.Dot(scrollVelocity) <= 0 && scrollVelocity != default) scrollX = scrollY = 0;
        var travel = settings.ScrollInertia
            ? Integrate(ref scrollVelocity, axis, deltaSeconds, 0.075, 0.095)
            : axis * deltaSeconds;
        if (travel.Y != 0) { scrollY += travel.Y * settings.ScrollSpeed * 120; scrollX = 0; }
        if (travel.X != 0) { scrollX += travel.X * settings.ScrollSpeed * 120; scrollY = 0; }
        var vertical = (int)scrollY; var horizontal = (int)scrollX;
        scrollY -= vertical; scrollX -= horizontal;
        if (axis == default && scrollVelocity == default) scrollY = scrollX = 0;
        if (vertical != 0 || horizontal != 0)
        {
            desktop.Scroll(vertical, horizontal);
            LastAction = vertical != 0 ? "纵向滚动" : "横向滚动";
        }

        // Custom digital button bindings (Confirm defaults to Cross/A).
        if (confirmPressed && !confirmHeld && !IsDragging)
        {
            if (snapping) CompleteSnapImmediately();
            desktop.Click(false);
            LastAction = "确定（左键）";
        }
        confirmHeld = confirmPressed;

        if (rightClickPressed && !rightClickHeld && !IsDragging)
        {
            if (snapping) CompleteSnapImmediately();
            desktop.Click(true);
            LastAction = "右键";
        }
        rightClickHeld = rightClickPressed;

        if (taskViewPressed && !taskViewHeld)
        {
            desktop.TaskView();
            LastAction = "任务视图";
        }
        taskViewHeld = taskViewPressed;

        var toggleSnapPressed = state.IsPressed(bindings.ToggleSnap);
        if (toggleSnapPressed && !toggleSnapHeld)
        {
            settings.SnapEnabled = !settings.SnapEnabled;
            SnapToggled?.Invoke();
            LastAction = settings.SnapEnabled ? "已开启吸附" : "已关闭吸附";
        }
        toggleSnapHeld = toggleSnapPressed;
    }

    private void HandleTrigger(TriggerGesture trigger, double pressure, double nowMs, bool canStartDrag)
    {
        var ev = trigger.UpdateWithDrag(pressure, nowMs, settings.LongPressMs, canStartDrag);
        if (ev != TriggerEvent.None || (pressure >= 0.25 && cursorVelocity != default)) StopMomentum();
        switch (ev)
        {
            case TriggerEvent.LeftClick:
                if (snapping) CompleteSnapImmediately();
                desktop.Click(false);
                LastAction = "左键";
                break;
            case TriggerEvent.RightClick:
                if (snapping) CompleteSnapImmediately();
                desktop.Click(true);
                LastAction = "右键";
                break;
            case TriggerEvent.DragStarted:
                if (snapping) CompleteSnapImmediately();
                remainder = default;
                desktop.MouseButton(false, true);
                LastAction = "拖动中";
                break;
            case TriggerEvent.DragEnded:
                desktop.MouseButton(false, false);
                LastAction = "释放拖动";
                break;
        }
    }
}
