namespace MagicJoystick.Core;

// Window access is independent of snapping, including when minimized to the tray.
public sealed class WindowShortcut(Func<bool> hasFilteredFullscreen)
{
    private bool released;
    private GamepadButton binding;

    public void Reset() => released = false;

    public bool ShouldOpen(ControllerState state, GamepadButton button, bool foregroundFiltered)
    {
        if (binding != button)
        {
            binding = button;
            Reset();
        }
        if (!state.IsPressed(button))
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
