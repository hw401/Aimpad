namespace MagicJoystick.Core;

// Window access is independent of snapping, including when minimized to the tray.
public sealed class WindowShortcut(Func<bool> hasFilteredFullscreen)
{
    private bool released;
    private int bindingMask;

    public void Reset() => released = false;

    public bool ShouldOpen(ControllerState state, ReadOnlySpan<GamepadButton> buttons, bool foregroundFiltered)
    {
        int mask = 0;
        bool pressed = false;
        foreach (var key in buttons)
        {
            if (key == GamepadButton.None) continue;
            mask |= 1 << (int)key;
            pressed |= state.IsPressed(key);
        }
        if (bindingMask != mask)
        {
            bindingMask = mask;
            Reset();
        }
        if (!pressed)
        {
            released = true;
            return false;
        }
        if (!released) return false;
        // Consume even a blocked press. Alt-Tab while holding Menu must not open the window.
        released = false;
        return !foregroundFiltered && !hasFilteredFullscreen();
    }
}
