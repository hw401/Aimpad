namespace MagicJoystick.Core;

public sealed class Settings
{
    public double DeadZone { get; set; } = 0.22;
    public double SnapRadius { get; set; } = 80;
    public double ConeDegrees { get; set; } = 30;
    public double CursorSpeed { get; set; } = 1050;
    public double ScrollSpeed { get; set; } = 9;
    public double LongPressMs { get; set; } = 480;
    public double RepeatMs { get; set; } = 230;
    public bool SnapEnabled { get; set; } = true;
    public bool InvertScroll { get; set; }
    public string PreferredController { get; set; } = "Auto";

    public void Clamp()
    {
        static double Limit(double value, double min, double max, double fallback) =>
            double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        DeadZone = Limit(DeadZone, 0.08, 0.45, 0.22);
        SnapRadius = Limit(SnapRadius, 20, 400, 80);
        ConeDegrees = Limit(ConeDegrees, 15, 70, 30);
        CursorSpeed = Limit(CursorSpeed, 150, 2400, 1050);
        ScrollSpeed = Limit(ScrollSpeed, 1, 24, 9);
        LongPressMs = Limit(LongPressMs, 250, 1200, 480);
        RepeatMs = Limit(RepeatMs, 120, 600, 230);
        if (PreferredController is not ("Auto" or "Xbox" or "DualSense")) PreferredController = "Auto";
    }
}
