using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MagicJoystick.Core;

// The UI adapter shares persisted settings with the input engine.
public sealed class SettingsViewModel(Settings settings) : INotifyPropertyChanged
{
    public static readonly GamepadButton[] ButtonOptions =
    [
        GamepadButton.None,
        GamepadButton.South,
        GamepadButton.East,
        GamepadButton.West,
        GamepadButton.North,
        GamepadButton.LeftTrigger,
        GamepadButton.RightTrigger,
        GamepadButton.LeftShoulder,
        GamepadButton.RightShoulder,
        GamepadButton.LeftStickPress,
        GamepadButton.RightStickPress,
        GamepadButton.Back,
        GamepadButton.Start
    ];

    public static readonly string[] ButtonLabels =
    [
        "未绑定",
        "✕ / A",
        "○ / B",
        "□ / X",
        "△ / Y",
        "LT / L2",
        "RT / R2",
        "LB / L1",
        "RB / R1",
        "LS / L3",
        "RS / R3",
        "View / Create",
        "Menu / Options"
    ];

    public static string LabelOf(GamepadButton button)
    {
        var idx = Array.IndexOf(ButtonOptions, button);
        return idx >= 0 ? ButtonLabels[idx] : ButtonLabels[0];
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string>? SettingChanged;

    public double DeadZone { get => settings.DeadZone; set { if (value != DeadZone) Commit(() => settings.DeadZone = value, nameof(DeadZoneLabel)); } }
    public double SnapRadius { get => settings.SnapRadius; set { if (value != SnapRadius) Commit(() => settings.SnapRadius = value, nameof(SnapRadiusLabel)); } }
    public double ConeDegrees { get => settings.ConeDegrees; set { if (value != ConeDegrees) Commit(() => settings.ConeDegrees = value, nameof(ConeDegreesLabel)); } }
    public double DPadConeDegrees { get => settings.DPadConeDegrees; set { if (value != DPadConeDegrees) Commit(() => settings.DPadConeDegrees = value, nameof(DPadConeDegreesLabel)); } }
    public double CursorSpeed { get => settings.CursorSpeed; set { if (value != CursorSpeed) Commit(() => settings.CursorSpeed = value, nameof(CursorSpeedLabel)); } }
    public double ScrollSpeed { get => settings.ScrollSpeed; set { if (value != ScrollSpeed) Commit(() => settings.ScrollSpeed = value, nameof(ScrollSpeedLabel)); } }
    public double LongPressMs { get => settings.LongPressMs; set { if (value != LongPressMs) Commit(() => settings.LongPressMs = value, nameof(LongPressMsLabel)); } }
    public double RepeatMs { get => settings.RepeatMs; set { if (value != RepeatMs) Commit(() => settings.RepeatMs = value, nameof(RepeatMsLabel)); } }
    public bool SnapEnabled { get => settings.SnapEnabled; set { if (value != SnapEnabled) Commit(() => settings.SnapEnabled = value); } }
    public bool CursorInertia { get => settings.CursorInertia; set { if (value != CursorInertia) Commit(() => settings.CursorInertia = value); } }
    public bool ScrollInertia { get => settings.ScrollInertia; set { if (value != ScrollInertia) Commit(() => settings.ScrollInertia = value); } }
    public bool InvertScroll { get => settings.InvertScroll; set { if (value != InvertScroll) Commit(() => settings.InvertScroll = value); } }
    public bool AutoDetectGameFolders { get => settings.AutoDetectGameFolders; set { if (value != AutoDetectGameFolders) Commit(() => settings.AutoDetectGameFolders = value); } }
    public bool MinimizeOnClose { get => settings.MinimizeOnClose; set { if (value != MinimizeOnClose) Commit(() => settings.MinimizeOnClose = value); } }

    public int ControllerIndex
    {
        get => settings.PreferredController switch { "Xbox" => 1, "DualSense" => 2, _ => 0 };
        set
        {
            var preference = value switch { 1 => "Xbox", 2 => "DualSense", _ => "Auto" };
            if (preference != settings.PreferredController) Commit(() => settings.PreferredController = preference);
        }
    }

    private static int ToIndex(GamepadButton button) => Math.Max(0, Array.IndexOf(ButtonOptions, button));
    private static GamepadButton FromIndex(int index) => index >= 0 && index < ButtonOptions.Length ? ButtonOptions[index] : GamepadButton.None;

    public int ConfirmIndex { get => ToIndex(settings.Bindings.Confirm); set { var b = FromIndex(value); if (b != settings.Bindings.Confirm) Commit(() => settings.Bindings.Confirm = b); } }
    public int PrimaryTriggerIndex { get => ToIndex(settings.Bindings.PrimaryTrigger); set { var b = FromIndex(value); if (b != settings.Bindings.PrimaryTrigger) Commit(() => settings.Bindings.PrimaryTrigger = b); } }
    public int SecondaryTriggerIndex { get => ToIndex(settings.Bindings.SecondaryTrigger); set { var b = FromIndex(value); if (b != settings.Bindings.SecondaryTrigger) Commit(() => settings.Bindings.SecondaryTrigger = b); } }
    public int RightClickIndex { get => ToIndex(settings.Bindings.RightClick); set { var b = FromIndex(value); if (b != settings.Bindings.RightClick) Commit(() => settings.Bindings.RightClick = b); } }
    public int TaskViewIndex { get => ToIndex(settings.Bindings.TaskView); set { var b = FromIndex(value); if (b != settings.Bindings.TaskView) Commit(() => settings.Bindings.TaskView = b); } }
    public int SecondaryTaskViewIndex { get => ToIndex(settings.Bindings.SecondaryTaskView); set { var b = FromIndex(value); if (b != settings.Bindings.SecondaryTaskView) Commit(() => settings.Bindings.SecondaryTaskView = b); } }
    public int ToggleSnapIndex { get => ToIndex(settings.Bindings.ToggleSnap); set { var b = FromIndex(value); if (b != settings.Bindings.ToggleSnap) Commit(() => settings.Bindings.ToggleSnap = b); } }
    public int ShowWindowIndex { get => ToIndex(settings.Bindings.ShowWindow); set { var b = FromIndex(value); if (b != settings.Bindings.ShowWindow) Commit(() => settings.Bindings.ShowWindow = b); } }

    public void ResetBindings()
    {
        settings.Bindings.ResetDefaults();
        foreach (var name in new[]
        {
            nameof(ConfirmIndex), nameof(PrimaryTriggerIndex), nameof(SecondaryTriggerIndex),
            nameof(RightClickIndex), nameof(TaskViewIndex), nameof(SecondaryTaskViewIndex), nameof(ToggleSnapIndex), nameof(ShowWindowIndex)
        }) PropertyChanged?.Invoke(this, new(name));
        SettingChanged?.Invoke("Bindings");
    }

    public void NotifySnapEnabledChanged()
    {
        PropertyChanged?.Invoke(this, new(nameof(SnapEnabled)));
        SettingChanged?.Invoke(nameof(SnapEnabled));
    }
    public void NotifyWhitelistChanged() => SettingChanged?.Invoke("Whitelist");

    public string DeadZoneLabel => DeadZone.ToString("P0", CultureInfo.CurrentCulture);
    public string SnapRadiusLabel => $"{SnapRadius:F0} px";
    public string ConeDegreesLabel => $"{ConeDegrees:F0}°";
    public string DPadConeDegreesLabel => $"{DPadConeDegrees:F0}°";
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
