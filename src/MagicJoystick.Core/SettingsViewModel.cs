using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MagicJoystick.Core;

// The UI adapter shares persisted settings with the input engine.
public sealed class SettingsViewModel(Settings settings) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string>? SettingChanged;

    public double DeadZone { get => settings.DeadZone; set { if (value != DeadZone) Commit(() => settings.DeadZone = value, nameof(DeadZoneLabel)); } }
    public double SnapRadius { get => settings.SnapRadius; set { if (value != SnapRadius) Commit(() => settings.SnapRadius = value, nameof(SnapRadiusLabel)); } }
    public double ConeDegrees { get => settings.ConeDegrees; set { if (value != ConeDegrees) Commit(() => settings.ConeDegrees = value, nameof(ConeDegreesLabel)); } }
    public double CursorSpeed { get => settings.CursorSpeed; set { if (value != CursorSpeed) Commit(() => settings.CursorSpeed = value, nameof(CursorSpeedLabel)); } }
    public double ScrollSpeed { get => settings.ScrollSpeed; set { if (value != ScrollSpeed) Commit(() => settings.ScrollSpeed = value, nameof(ScrollSpeedLabel)); } }
    public double LongPressMs { get => settings.LongPressMs; set { if (value != LongPressMs) Commit(() => settings.LongPressMs = value, nameof(LongPressMsLabel)); } }
    public double RepeatMs { get => settings.RepeatMs; set { if (value != RepeatMs) Commit(() => settings.RepeatMs = value, nameof(RepeatMsLabel)); } }
    public bool SnapEnabled { get => settings.SnapEnabled; set { if (value != SnapEnabled) Commit(() => settings.SnapEnabled = value); } }
    public bool InvertScroll { get => settings.InvertScroll; set { if (value != InvertScroll) Commit(() => settings.InvertScroll = value); } }
    public int ControllerIndex
    {
        get => settings.PreferredController switch { "Xbox" => 1, "DualSense" => 2, _ => 0 };
        set
        {
            var preference = value switch { 1 => "Xbox", 2 => "DualSense", _ => "Auto" };
            if (preference != settings.PreferredController) Commit(() => settings.PreferredController = preference);
        }
    }
    public string DeadZoneLabel => DeadZone.ToString("P0", CultureInfo.CurrentCulture);
    public string SnapRadiusLabel => $"{SnapRadius:F0} px";
    public string ConeDegreesLabel => $"{ConeDegrees:F0}°";
    public string CursorSpeedLabel => $"{CursorSpeed:F0} px/s";
    public string ScrollSpeedLabel => $"{ScrollSpeed:F1} 格/s";
    public string LongPressMsLabel => $"{LongPressMs:F0} ms";
    public string RepeatMsLabel => $"{RepeatMs:F0} ms";

    private void Commit(Action change, string? label = null, [CallerMemberName] string property = "")
    {
        change(); settings.Clamp();
        PropertyChanged?.Invoke(this, new(property));
        if (label is not null) PropertyChanged?.Invoke(this, new(label));
        SettingChanged?.Invoke(property);
    }
}
