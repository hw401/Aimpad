namespace Aimpad.Core;

public sealed partial class InputEngine
{
    // Integrate exponential velocity over the tick so a variable poll interval does
    // not change the glide distance. A small immediate response keeps taps precise.
    internal static Vec Integrate(ref Vec velocity, Vec input, double dt, double rise, double decay)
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
        MoveBy(origin, travel * settings.CursorSpeed, drag: false);
    }

    private void MoveBy(Vec origin, Vec displacement, bool drag)
    {
        var step = displacement + remainder;
        var whole = new Vec(Math.Truncate(step.X), Math.Truncate(step.Y));
        remainder = step - whole;
        if (whole == default) return;
        if (drag) desktop.DragTo(origin + whole);
        else desktop.Move(origin + whole);
    }

    private void CancelSnap()
    {
        snapping = false;
        SnapTarget = null;
        snapPadDirection = default;
        SnapVisual = default;
    }

    private void StartSnap(Target target, Vec origin, Vec goal, double scale, double nowMs, double deltaSeconds, Vec padDirection = default)
    {
        cursorVelocity = remainder = default;
        var distance = (goal - origin).Length;
        if (distance < 1.0)
        {
            desktop.Move(goal);
            CancelSnap();
            return;
        }
        SnapTarget = target;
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
            CompleteSnapImmediately();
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

}
