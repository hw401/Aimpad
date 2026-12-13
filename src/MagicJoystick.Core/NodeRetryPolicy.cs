namespace MagicJoystick.Core;

// Per node operation: initial attempt plus one retry. Navigation failures have
// their own keys because a failed property must not hide a node's children.
public static class NodeRetryPolicy
{
    public const int MaximumAttempts = 2;
    public const int TimeoutMs = 3000;
    public const int RecoveryDelayMs = 200;
    public static string Label(string? name, string? typeName) => !string.IsNullOrWhiteSpace(name) ? name :
        !string.IsNullOrWhiteSpace(typeName) ? typeName.Replace("ControlType.", "", StringComparison.Ordinal) : "Undefined";
    public static bool IsActionable(bool unknownType, bool isWindow, bool isContainer, bool action, bool value, bool focusable, bool typical) =>
        unknownType || ScanPolicy.IsActionable(isWindow, isContainer, action, value, focusable, typical);
}
