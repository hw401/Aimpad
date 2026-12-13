namespace MagicJoystick.Core;

public interface IDesktopInput
{
    Vec Cursor { get; }
    void Move(Vec position);
    void Click(bool right);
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

public sealed class TriggerGesture
{
    private bool down, fired;
    private double started;
    public bool? Update(double pressure, double nowMs, double longPressMs)
    {
        if (!down && pressure >= 0.25) { down = true; fired = false; started = nowMs; }
        if (!down) return null;
        // Check duration before release, so a delayed polling tick cannot turn a long press into a left click.
        if (!fired && nowMs - started >= longPressMs)
        {
            fired = true;
            if (pressure <= 0.12) down = false;
            return true;
        }
        if (pressure <= 0.12)
        {
            down = false;
            if (!fired) return false;
        }
        return null;
    }
    public void Reset() { down = false; fired = false; }
}

public sealed class InputEngine(IDesktopInput desktop, Settings settings)
{
    private readonly TriggerGesture leftTrigger = new(), rightTrigger = new();
    private bool shoulders, armed, moving, snapping;
    private Vec lastDirection, remainder, snapStart, snapGoal;
    private double nextSnap, scrollX, scrollY, snapStartMs, snapDurationMs, snapDpiScale = 1.0;
    private string? capturedId;
    private Box capturedBounds;
    private bool escapingCapture;
    public string LastAction { get; private set; } = "等待手柄回中";
    public SnapVisualState SnapVisual { get; private set; }

    public void Reset()
    {
        leftTrigger.Reset(); rightTrigger.Reset();
        shoulders = false; armed = false; moving = false;
        remainder = default; scrollX = scrollY = 0;
        capturedId = null; capturedBounds = default; escapingCapture = false;
        CancelSnap();
        LastAction = "等待手柄回中";
    }

    private void CancelSnap()
    {
        snapping = false;
        SnapVisual = default;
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

    public void Tick(ControllerState state, IReadOnlyList<Target> targets, double nowMs, double deltaSeconds, double dpiScale = 1.0)
    {
        if (!armed)
        {
            // Reconnect/resume must never replay a trigger already being held.
            if (state.IsNeutral(settings.DeadZone)) { armed = true; LastAction = "就绪"; }
            return;
        }
        deltaSeconds = Math.Clamp(deltaSeconds, 0, 0.05);
        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        var effectiveRadius = settings.SnapRadius * scale;
        var left = state.Left.WithDeadZone(settings.DeadZone);
        if (left.Length > 0)
        {
            var direction = left.Normalized;
            if (snapping)
            {
                if (!moving)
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
            else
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
                var target = settings.SnapEnabled
                    ? SnapSelector.Find(origin, direction, targets, effectiveRadius, settings.ConeDegrees, excluded, 16.0 * scale, 6.0 * scale)
                    : null;
                if (target is not null)
                {
                    if (nowMs >= nextSnap)
                    {
                        var goal = SnapSelector.LandingPoint(origin, target, targets, scale);
                        capturedId = target.Id;
                        capturedBounds = target.Bounds;
                        escapingCapture = false;
                        nextSnap = nowMs + (moving ? settings.RepeatMs : Math.Max(330, settings.RepeatMs));
                        remainder = default;
                        LastAction = "吸附 · " + target.Name;
                        var distance = (goal - origin).Length;
                        if (distance < 1.0)
                        {
                            desktop.Move(goal);
                            CancelSnap();
                        }
                        else
                        {
                            snapStart = origin;
                            snapGoal = goal;
                            snapDpiScale = scale;
                            snapDurationMs = Math.Clamp(60.0 + (distance / scale) * 0.45, 70.0, 180.0);
                            // Start one frame into the curve so the first tick already glides visibly with zero lag.
                            snapStartMs = nowMs - Math.Max(deltaSeconds * 1000.0, 8.0);
                            snapping = true;
                            AdvanceSnap(nowMs);
                        }
                    }
                }
                else if (nowMs >= nextSnap)
                {
                    if (capturedId is not null) escapingCapture = true;
                    var step = left * (settings.CursorSpeed * deltaSeconds) + remainder;
                    var whole = new Vec(Math.Truncate(step.X), Math.Truncate(step.Y));
                    remainder = step - whole;
                    desktop.Move(origin + whole);
                    LastAction = "自由移动";
                }
            }
            moving = true; lastDirection = direction;
        }
        else
        {
            moving = false; remainder = default;
            if (escapingCapture) { capturedId = null; escapingCapture = false; }
            if (snapping) AdvanceSnap(nowMs);
        }

        var right = state.Right.WithDeadZone(settings.DeadZone);
        var sign = settings.InvertScroll ? -1 : 1;
        // Dominant-axis lock avoids an unintended horizontal scroll during vertical movement.
        if (Math.Abs(right.Y) >= Math.Abs(right.X))
        {
            scrollY += -right.Y * sign * settings.ScrollSpeed * 120 * deltaSeconds;
            scrollX = 0;
        }
        else
        {
            scrollX += right.X * sign * settings.ScrollSpeed * 120 * deltaSeconds;
            scrollY = 0;
        }
        var vertical = (int)scrollY; var horizontal = (int)scrollX;
        scrollY -= vertical; scrollX -= horizontal;
        if (right.Length == 0) scrollY = scrollX = 0;
        if (vertical != 0 || horizontal != 0)
        {
            desktop.Scroll(vertical, horizontal);
            LastAction = vertical != 0 ? "纵向滚动" : "横向滚动";
        }
        HandleTrigger(leftTrigger, state.LeftTrigger, nowMs);
        HandleTrigger(rightTrigger, state.RightTrigger, nowMs);
        var shoulder = state.LeftShoulder || state.RightShoulder;
        if (shoulder && !shoulders) { desktop.TaskView(); LastAction = "任务视图"; }
        shoulders = shoulder;
    }

    private void HandleTrigger(TriggerGesture trigger, double pressure, double nowMs)
    {
        var click = trigger.Update(pressure, nowMs, settings.LongPressMs);
        if (!click.HasValue) return;
        // If user clicks mid-glide, settle onto the target immediately before clicking.
        if (snapping) CompleteSnapImmediately();
        desktop.Click(click.Value);
        LastAction = click.Value ? "右键" : "左键";
    }
}
