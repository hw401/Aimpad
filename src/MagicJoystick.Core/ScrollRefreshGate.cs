namespace MagicJoystick.Core;

// A leading refresh, bounded work while scrolling, then a final refresh
// even for providers that never send scroll events.
public sealed class ScrollRefreshGate
{
    private long next, trailing;
    public bool Poll(long now, bool scrolled)
    {
        if (scrolled)
        {
            trailing = now + 80;
            if (now < next) return false;
            next = now + 240;
            return true;
        }
        if (trailing == 0 || now < trailing) return false;
        next = trailing = 0;
        return true;
    }
}
