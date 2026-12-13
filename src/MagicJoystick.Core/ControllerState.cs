namespace MagicJoystick.Core;

public readonly record struct ControllerState(Vec Left, Vec Right, double LeftTrigger, double RightTrigger,
    bool LeftShoulder, bool RightShoulder)
{
    public bool IsNeutral(double deadZone) => Left.Length <= deadZone && Right.Length <= deadZone &&
        LeftTrigger < 0.12 && RightTrigger < 0.12 && !LeftShoulder && !RightShoulder;
}

public static class DualSenseReport
{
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
        state = new(new(Stick(report[axis]), Stick(report[axis + 1])),
            new(Stick(report[axis + 2]), Stick(report[axis + 3])),
            report[triggers] / 255.0, report[triggers + 1] / 255.0,
            (report[buttons] & 1) != 0, (report[buttons] & 2) != 0);
        return true;
    }
}
