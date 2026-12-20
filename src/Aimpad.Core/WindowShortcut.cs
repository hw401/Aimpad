namespace Aimpad.Core;

// Window access is independent of snapping, including when minimized to the tray.
public sealed class WindowShortcut(Func<bool> hasFilteredFullscreen)
{
    private bool held = true;
    private int bindingMask;

    public void Reset() => held = true;

    public bool ShouldOpen(ControllerState state, ReadOnlySpan<GamepadButton> buttons, bool foregroundFiltered)
    {
        int mask = 0;
        double pressure = 0;
        foreach (var key in buttons)
        {
            if (key == GamepadButton.None) continue;
            mask |= 1 << (int)key;
            pressure = Math.Max(pressure, state.Pressure(key));
        }
        if (bindingMask != mask)
        {
            bindingMask = mask;
            Reset();
        }
        // Consume even a blocked press. Alt-Tab while holding Menu must not open the window.
        return ControllerState.PressEdge(pressure, ref held) && !foregroundFiltered && !hasFilteredFullscreen();
    }
}
