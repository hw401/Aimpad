using System.Buffers.Binary;

namespace Aimpad.Core;

public enum GamepadButton
{
    None = 0,
    South = 1,          // ✕ (DualSense) / A (Xbox)
    East = 2,           // ○ (DualSense) / B (Xbox)
    West = 3,           // □ (DualSense) / X (Xbox)
    North = 4,          // △ (DualSense) / Y (Xbox)
    LeftTrigger = 5,    // L2 / LT
    RightTrigger = 6,   // R2 / RT
    LeftShoulder = 7,   // L1 / LB
    RightShoulder = 8,  // R1 / RB
    LeftStickPress = 9, // L3 / LS
    RightStickPress = 10, // R3 / RS
    Back = 11,          // Create / View
    Start = 12          // Options / Menu
}

[Flags]
public enum GamepadButtons
{
    None = 0,
    South = 1 << 0,
    East = 1 << 1,
    West = 1 << 2,
    North = 1 << 3,
    LeftShoulder = 1 << 4,
    RightShoulder = 1 << 5,
    LeftStickPress = 1 << 6,
    RightStickPress = 1 << 7,
    Back = 1 << 8,
    Start = 1 << 9
}

public readonly record struct ControllerState(Vec Left, Vec Right, double LeftTrigger, double RightTrigger,
    GamepadButtons Buttons = GamepadButtons.None, Vec DPad = default)
{
    internal const double PressThreshold = 0.25;
    internal const double ReleaseThreshold = 0.12;

    internal static bool PressEdge(double pressure, ref bool held)
    {
        if (pressure <= ReleaseThreshold) held = false;
        if (held || pressure < PressThreshold) return false;
        held = true;
        return true;
    }

    public static Vec XInputDPad(ushort buttons)
    {
        const ushort up = 1, down = 2, left = 4, right = 8;
        int Pressed(ushort mask) => (buttons & mask) == 0 ? 0 : 1;
        return new(Pressed(right) - Pressed(left), Pressed(down) - Pressed(up));
    }

    public bool IsNeutral(double deadZone) => Left.Length <= deadZone && Right.Length <= deadZone &&
        LeftTrigger <= ReleaseThreshold && RightTrigger <= ReleaseThreshold && Buttons == GamepadButtons.None && DPad == default;

    public bool IsPressed(GamepadButton button) => button switch
    {
        GamepadButton.None => false,
        GamepadButton.South => (Buttons & GamepadButtons.South) != 0,
        GamepadButton.East => (Buttons & GamepadButtons.East) != 0,
        GamepadButton.West => (Buttons & GamepadButtons.West) != 0,
        GamepadButton.North => (Buttons & GamepadButtons.North) != 0,
        GamepadButton.LeftTrigger => LeftTrigger >= PressThreshold,
        GamepadButton.RightTrigger => RightTrigger >= PressThreshold,
        GamepadButton.LeftShoulder => (Buttons & GamepadButtons.LeftShoulder) != 0,
        GamepadButton.RightShoulder => (Buttons & GamepadButtons.RightShoulder) != 0,
        GamepadButton.LeftStickPress => (Buttons & GamepadButtons.LeftStickPress) != 0,
        GamepadButton.RightStickPress => (Buttons & GamepadButtons.RightStickPress) != 0,
        GamepadButton.Back => (Buttons & GamepadButtons.Back) != 0,
        GamepadButton.Start => (Buttons & GamepadButtons.Start) != 0,
        _ => false
    };

    public double Pressure(GamepadButton button) => button switch
    {
        GamepadButton.LeftTrigger => LeftTrigger,
        GamepadButton.RightTrigger => RightTrigger,
        _ => IsPressed(button) ? 1.0 : 0.0
    };
}

public static class DualSenseReport
{
    public static bool TryParseHidPacket(ReadOnlySpan<byte> packet, out ControllerState state)
    {
        state = default;
        if (packet.Length < 8) return false;
        var size = BinaryPrimitives.ReadInt32LittleEndian(packet);
        var count = BinaryPrimitives.ReadInt32LittleEndian(packet[4..]);
        var reports = packet[8..];
        if (size < 10 || count < 1 || count > reports.Length / size) return false;
        // Keep the newest valid report even if a later report is unsupported.
        for (var i = count - 1; i >= 0; i--)
            if (TryParse(reports.Slice(i * size, size), out state)) return true;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<byte> report, out ControllerState state)
    {
        state = default;
        if (report.Length < 10) return false;
        int axis, triggers, buttons;
        if (report[0] == 0x31 && report.Length >= 78)
        {
            axis = 2; triggers = 6; buttons = 10;
        }
        else if (report[0] == 0x01 && report.Length == 64)
        {
            axis = 1; triggers = 5; buttons = 9;
        }
        else if (report[0] == 0x01 && (report.Length == 10 || report.Length >= 78))
        {
            // Bluetooth's default compact report has a different button/trigger layout.
            axis = 1; triggers = 8; buttons = 6;
        }
        else return false;
        static double Stick(byte b) => b < 128 ? (b - 128) / 128.0 : (b - 128) / 127.0;
        var b0 = report[buttons - 1];
        var b1 = report[buttons];
        Vec pad = (b0 & 0x0F) switch
        {
            0 => new(0, -1), 1 => new(1, -1), 2 => new(1, 0), 3 => new(1, 1),
            4 => new(0, 1), 5 => new(-1, 1), 6 => new(-1, 0), 7 => new(-1, -1),
            _ => default
        };
        var flags = GamepadButtons.None;
        if ((b0 & 0x10) != 0) flags |= GamepadButtons.West;
        if ((b0 & 0x20) != 0) flags |= GamepadButtons.South;
        if ((b0 & 0x40) != 0) flags |= GamepadButtons.East;
        if ((b0 & 0x80) != 0) flags |= GamepadButtons.North;
        if ((b1 & 0x01) != 0) flags |= GamepadButtons.LeftShoulder;
        if ((b1 & 0x02) != 0) flags |= GamepadButtons.RightShoulder;
        if ((b1 & 0x10) != 0) flags |= GamepadButtons.Back;
        if ((b1 & 0x20) != 0) flags |= GamepadButtons.Start;
        if ((b1 & 0x40) != 0) flags |= GamepadButtons.LeftStickPress;
        if ((b1 & 0x80) != 0) flags |= GamepadButtons.RightStickPress;
        state = new(new(Stick(report[axis]), Stick(report[axis + 1])),
            new(Stick(report[axis + 2]), Stick(report[axis + 3])),
            report[triggers] / 255.0, report[triggers + 1] / 255.0, flags, pad);
        return true;
    }
}
