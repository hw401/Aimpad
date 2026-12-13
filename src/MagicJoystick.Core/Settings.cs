using System.Text.Json;

namespace MagicJoystick.Core;

public sealed class ButtonBindings
{
    public GamepadButton Confirm { get; set; } = GamepadButton.South;
    public GamepadButton PrimaryTrigger { get; set; } = GamepadButton.LeftTrigger;
    public GamepadButton SecondaryTrigger { get; set; } = GamepadButton.RightTrigger;
    public GamepadButton RightClick { get; set; } = GamepadButton.East;
    public GamepadButton TaskView { get; set; } = GamepadButton.LeftShoulder;
    public GamepadButton SecondaryTaskView { get; set; } = GamepadButton.RightShoulder;
    public GamepadButton ToggleSnap { get; set; } = GamepadButton.North;
    public GamepadButton ShowWindow { get; set; } = GamepadButton.Start;

    public void Clamp()
    {
        static GamepadButton Valid(GamepadButton value, GamepadButton fallback) =>
            Enum.IsDefined(value) ? value : fallback;
        Confirm = Valid(Confirm, GamepadButton.South);
        PrimaryTrigger = Valid(PrimaryTrigger, GamepadButton.LeftTrigger);
        SecondaryTrigger = Valid(SecondaryTrigger, GamepadButton.RightTrigger);
        RightClick = Valid(RightClick, GamepadButton.East);
        TaskView = Valid(TaskView, GamepadButton.LeftShoulder);
        SecondaryTaskView = Valid(SecondaryTaskView, GamepadButton.RightShoulder);
        ToggleSnap = Valid(ToggleSnap, GamepadButton.North);
        ShowWindow = Valid(ShowWindow, GamepadButton.Start);
    }

    public void ResetDefaults()
    {
        Confirm = GamepadButton.South;
        PrimaryTrigger = GamepadButton.LeftTrigger;
        SecondaryTrigger = GamepadButton.RightTrigger;
        RightClick = GamepadButton.East;
        TaskView = GamepadButton.LeftShoulder;
        SecondaryTaskView = GamepadButton.RightShoulder;
        ToggleSnap = GamepadButton.North;
        ShowWindow = GamepadButton.Start;
    }

    internal void UpgradeLegacyDefaults(JsonElement bindings)
    {
        // Before v0.7 these actions were unbound. Do not reuse an existing custom shortcut.
        if (bindings.ValueKind == JsonValueKind.Object)
        {
            if (!bindings.TryGetProperty(nameof(RightClick), out _)) RightClick = GamepadButton.None;
            if (!bindings.TryGetProperty(nameof(ToggleSnap), out _)) ToggleSnap = GamepadButton.None;
        }
        bool InUse(GamepadButton key) => Confirm == key || PrimaryTrigger == key || SecondaryTrigger == key ||
            TaskView == key || SecondaryTaskView == key || RightClick == key || ToggleSnap == key;
        if (RightClick == GamepadButton.None && !InUse(GamepadButton.East)) RightClick = GamepadButton.East;
        if (ToggleSnap == GamepadButton.None && !InUse(GamepadButton.North)) ToggleSnap = GamepadButton.North;
        if (InUse(GamepadButton.Start)) ShowWindow = GamepadButton.None;
    }
}

public sealed class Settings
{
    public int SchemaVersion => 1;
    public double DeadZone { get; set; } = 0.22;
    public double SnapRadius { get; set; } = 80;
    public const double DefaultConeDegrees = 25;
    public const double DefaultDPadConeDegrees = 15;
    public double ConeDegrees { get; set; } = DefaultConeDegrees;
    public double DPadConeDegrees { get; set; } = DefaultDPadConeDegrees;
    public double CursorSpeed { get; set; } = 1050;
    public const double DefaultScrollSpeed = 13.5;
    public double ScrollSpeed { get; set; } = DefaultScrollSpeed;
    public double LongPressMs { get; set; } = 480;
    public double RepeatMs { get; set; } = 230;
    public bool SnapEnabled { get; set; } = true;
    public bool CursorInertia { get; set; } = true;
    public bool ScrollInertia { get; set; } = true;
    public bool InvertScroll { get; set; }
    public string PreferredController { get; set; } = "Auto";
    public ButtonBindings Bindings { get; set; } = new();
    public List<string> DisabledApps { get; set; } = new();
    public List<string> GameFolders { get; set; } = new();
    public bool AutoDetectGameFolders { get; set; } = true;
    public bool MinimizeOnClose { get; set; } = true;
    public bool StartupPrompted { get; set; }

    public static Settings FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var settings = document.Deserialize<Settings>() ?? new Settings();
        // v0.8.2 added the D-pad angle. Versioned saves can explicitly select either old default.
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty(nameof(SchemaVersion), out _))
        {
            var previousDefault = root.TryGetProperty(nameof(DPadConeDegrees), out _) ? 20 : 30;
            if (settings.ConeDegrees == previousDefault) settings.ConeDegrees = DefaultConeDegrees;
        }
        // A v0.7 save always includes ShowWindow, including when explicitly set to None.
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            (!document.RootElement.TryGetProperty(nameof(Bindings), out var bindings) ||
             bindings.ValueKind != JsonValueKind.Object || !bindings.TryGetProperty(nameof(ButtonBindings.ShowWindow), out _)))
        {
            if (settings.ScrollSpeed == 9) settings.ScrollSpeed = DefaultScrollSpeed;
            settings.Bindings?.UpgradeLegacyDefaults(bindings);
        }
        settings.Clamp();
        return settings;
    }

    public void Clamp()
    {
        static double Limit(double value, double min, double max, double fallback) =>
            double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        DeadZone = Limit(DeadZone, 0.08, 0.45, 0.22);
        SnapRadius = Limit(SnapRadius, 20, 400, 80);
        ConeDegrees = Limit(ConeDegrees, 15, 70, DefaultConeDegrees);
        DPadConeDegrees = Limit(DPadConeDegrees, 5, 45, DefaultDPadConeDegrees);
        CursorSpeed = Limit(CursorSpeed, 150, 2400, 1050);
        ScrollSpeed = Limit(ScrollSpeed, 1, 36, DefaultScrollSpeed);
        LongPressMs = Limit(LongPressMs, 250, 1200, 480);
        RepeatMs = Limit(RepeatMs, 120, 600, 230);
        if (PreferredController is not ("Auto" or "Xbox" or "DualSense")) PreferredController = "Auto";
        Bindings ??= new();
        Bindings.Clamp();
        DisabledApps = NormalizeList(DisabledApps);
        GameFolders = NormalizeList(GameFolders);
    }

    private static List<string> NormalizeList(List<string>? items)
    {
        var result = new List<string>();
        if (items is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in items)
        {
            var trimmed = raw?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            if (seen.Add(trimmed)) result.Add(trimmed);
        }
        return result;
    }
}
