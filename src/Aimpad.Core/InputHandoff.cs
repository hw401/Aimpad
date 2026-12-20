using System.Buffers.Binary;

namespace Aimpad.Core;

// Inspect only RAWINPUT activity flags and motion. Never retain key codes.
public static class DesktopActivity
{
    public const uint OutputTag = 0x41494D50;

    public static bool IsInput(uint type, ReadOnlySpan<byte> data)
    {
        static uint Read(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        // RAWKEYBOARD: ignore break events, including release after resuming with a pad.
        if (type == 1)
            return data.Length >= 16 && (data[2] & 1) == 0 && Read(data[12..]) != OutputTag;

        // RAWMOUSE: five button-down flags, vertical/horizontal wheel, or movement.
        if (type != 0 || data.Length < 24 || Read(data[20..]) == OutputTag) return false;
        return (Read(data[4..]) & 0x0D55) != 0 || Read(data[12..]) != 0 || Read(data[16..]) != 0;
    }
}

// A desktop input wins its polling interval. Mask each control already held
// at takeover until released, even if another control wakes the controller.
public sealed class InputHandoff
{
    private ControllerState held;
    public bool DesktopActive { get; private set; }

    public ControllerState Poll(ControllerState state, double deadZone, bool desktopInput, bool deviceChanged)
    {
        if (deviceChanged) held = default;
        if (desktopInput) DesktopActive = true;
        if (desktopInput || (DesktopActive && deviceChanged))
        {
            // A second desktop event can arrive while a held trigger is between thresholds.
            held = state with
            {
                LeftTrigger = MaskTrigger(held.LeftTrigger, state.LeftTrigger, capture: true),
                RightTrigger = MaskTrigger(held.RightTrigger, state.RightTrigger, capture: true)
            };
            return default;
        }
        if (held != default)
        {
            held = new ControllerState(
                held.Left.Length > deadZone && state.Left.Length > deadZone ? held.Left : default,
                held.Right.Length > deadZone && state.Right.Length > deadZone ? held.Right : default,
                MaskTrigger(held.LeftTrigger, state.LeftTrigger),
                MaskTrigger(held.RightTrigger, state.RightTrigger),
                held.Buttons & state.Buttons,
                new(held.DPad.X == state.DPad.X ? held.DPad.X : 0, held.DPad.Y == state.DPad.Y ? held.DPad.Y : 0));
            state = new ControllerState(
                held.Left == default ? state.Left : default, held.Right == default ? state.Right : default,
                held.LeftTrigger == 0 ? state.LeftTrigger : 0, held.RightTrigger == 0 ? state.RightTrigger : 0,
                state.Buttons & ~held.Buttons, state.DPad - held.DPad);
        }
        if (DesktopActive && (state.Buttons != 0 ||
            state.DPad != default || state.Left.Length > deadZone || state.Right.Length > deadZone ||
            state.LeftTrigger >= ControllerState.PressThreshold || state.RightTrigger >= ControllerState.PressThreshold))
            DesktopActive = false;
        return state;
    }

    private static double MaskTrigger(double held, double pressure, bool capture = false) =>
        pressure > ControllerState.ReleaseThreshold && (held != 0 || capture && pressure >= ControllerState.PressThreshold) ? 1 : 0;
}
