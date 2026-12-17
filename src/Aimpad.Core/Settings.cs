using System.Text.Json;

namespace Aimpad.Core;

public sealed class Settings
{
    public int SchemaVersion => 3;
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
    public string Language { get; set; } = L.Auto;
    public ButtonBindings Bindings { get; set; } = new();
    public List<string> DisabledApps { get; set; } = new();
    public List<string> ScanDisabledApps { get; set; } = new();
    public List<string> GameFolders { get; set; } = new();
    public bool AutoDetectGameFolders { get; set; } = true;
    // Null means discovery has never run. An empty result is a valid cache.
    public List<string>? DetectedGameFolders { get; set; }
    public bool MinimizeOnClose { get; set; } = true;
    public bool StartupPrompted { get; set; }
    public bool TutorialCompleted { get; set; }

    public Settings Copy()
    {
        var copy = (Settings)MemberwiseClone();
        copy.Bindings = Bindings.Copy();
        copy.DisabledApps = [.. DisabledApps];
        copy.ScanDisabledApps = [.. ScanDisabledApps];
        copy.GameFolders = [.. GameFolders];
        copy.DetectedGameFolders = DetectedGameFolders is null ? null : [.. DetectedGameFolders];
        return copy;
    }

    public static Settings FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var settings = document.Deserialize<Settings>() ?? new Settings();
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty(nameof(TutorialCompleted), out _))
            settings.TutorialCompleted = true;
        // v0.8.2 added the D-pad angle. Versioned saves can explicitly select either old default.
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty(nameof(SchemaVersion), out _))
        {
            var previousDefault = root.TryGetProperty(nameof(DPadConeDegrees), out _) ? 20 : 30;
            if (settings.ConeDegrees == previousDefault) settings.ConeDegrees = DefaultConeDegrees;
        }
        // A v0.7 save always includes ShowWindow, including when explicitly set to None.
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            (!document.RootElement.TryGetProperty(nameof(Bindings), out var bindings) ||
             bindings.ValueKind != JsonValueKind.Object || !bindings.TryGetProperty(nameof(BindingAction.ShowWindow), out _)))
        {
            if (settings.ScrollSpeed == 9) settings.ScrollSpeed = DefaultScrollSpeed;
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
        if (!L.IsValidPreference(Language)) Language = L.Auto;
        Bindings ??= new();
        DisabledApps = NormalizeList(DisabledApps);
        ScanDisabledApps = NormalizeList(ScanDisabledApps);
        GameFolders = NormalizeList(GameFolders);
        if (DetectedGameFolders is not null) DetectedGameFolders = NormalizeList(DetectedGameFolders);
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
