namespace MagicJoystick.Core;

internal sealed class ScrollMotion
{
    private Vec scrollVelocity;
    private double scrollX, scrollY;

    internal void Reset()
    {
        scrollVelocity = default;
        scrollX = scrollY = 0;
    }

    internal (int Vertical, int Horizontal) Advance(Vec stick, Settings settings, double deltaSeconds)
    {
        if (!settings.ScrollInertia && scrollVelocity != default) Reset();
        var right = stick.WithDeadZone(settings.DeadZone);
        var sign = settings.InvertScroll ? -1 : 1;
        // Dominant-axis lock avoids an unintended horizontal scroll during vertical movement.
        var axis = Math.Abs(right.Y) >= Math.Abs(right.X) ? new Vec(0, -right.Y * sign) : new Vec(right.X * sign, 0);
        if (axis != default && axis.Dot(scrollVelocity) <= 0 && scrollVelocity != default) scrollX = scrollY = 0;
        var travel = settings.ScrollInertia
            ? InputEngine.Integrate(ref scrollVelocity, axis, deltaSeconds, 0.075, 0.095)
            : axis * deltaSeconds;
        if (travel.Y != 0) { scrollY += travel.Y * settings.ScrollSpeed * 120; scrollX = 0; }
        if (travel.X != 0) { scrollX += travel.X * settings.ScrollSpeed * 120; scrollY = 0; }
        var vertical = (int)scrollY; var horizontal = (int)scrollX;
        scrollY -= vertical; scrollX -= horizontal;
        if (axis == default && scrollVelocity == default) scrollY = scrollX = 0;
        return (vertical, horizontal);
    }
}
