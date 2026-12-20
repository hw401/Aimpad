using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aimpad.Core;

public enum BindingAction { LeftClick, RightClick, TaskView, ToggleSnap, ShowWindow, NavigateBack, VoiceTyping }

[JsonConverter(typeof(ButtonBindingsConverter))]
public sealed class ButtonBindings
{
    public const int SlotCount = 4;
    private readonly GamepadButton[][] slots =
    [
        [GamepadButton.South, GamepadButton.LeftTrigger, GamepadButton.RightTrigger, GamepadButton.None],
        new GamepadButton[SlotCount],
        [GamepadButton.LeftShoulder, GamepadButton.RightShoulder, GamepadButton.None, GamepadButton.None],
        [GamepadButton.North, GamepadButton.None, GamepadButton.None, GamepadButton.None],
        [GamepadButton.Start, GamepadButton.None, GamepadButton.None, GamepadButton.None],
        [GamepadButton.East, GamepadButton.None, GamepadButton.None, GamepadButton.None],
        [GamepadButton.Back, GamepadButton.None, GamepadButton.None, GamepadButton.None]
    ];

    internal ButtonBindings Copy()
    {
        var copy = new ButtonBindings();
        for (var i = 0; i < slots.Length; i++) slots[i].CopyTo(copy.slots[i], 0);
        return copy;
    }

    public ReadOnlySpan<GamepadButton> this[BindingAction action] => slots[(int)action];

    public BindingAction? OwnerOf(GamepadButton button)
    {
        if (button == GamepadButton.None) return null;
        for (var i = 0; i < slots.Length; i++)
            if (Array.IndexOf(slots[i], button) >= 0) return (BindingAction)i;
        return null;
    }

    public bool TryAssign(BindingAction action, int slot, GamepadButton button, bool replace = false)
    {
        if ((uint)slot >= SlotCount || !Enum.IsDefined(action) || !Enum.IsDefined(button)) return false;
        var row = slots[(int)action];
        if (row[slot] == button) return true;
        if (OwnerOf(button) is { } owner)
        {
            if (owner == action || !replace) return false;
            var other = slots[(int)owner];
            other[Array.IndexOf(other, button)] = GamepadButton.None;
        }
        row[slot] = button;
        return true;
    }

    public double Pressure(BindingAction action, ControllerState state)
    {
        double peak = 0;
        foreach (var key in this[action]) peak = Math.Max(peak, state.Pressure(key));
        return peak;
    }

    internal bool PressEdge(BindingAction action, ControllerState state, ref bool held) =>
        ControllerState.PressEdge(Pressure(action, state), ref held);
}

// Keep explicit empty slots on disk. Read the old scalar bindings, including both
// trigger and shoulder fields, into the same four-slot rows as the new format.
public sealed class ButtonBindingsConverter : JsonConverter<ButtonBindings>
{
    internal static bool IsLegacy(JsonElement data) => !data.TryGetProperty(nameof(BindingAction.ShowWindow), out _);

    public override ButtonBindings Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object) throw new JsonException(L.Get("InvalidBindingsFormat"));
        var actions = Enum.GetValues<BindingAction>();
        var defaults = new ButtonBindings();
        var result = new ButtonBindings();
        foreach (var action in actions)
            for (int i = 0; i < ButtonBindings.SlotCount; i++)
                result.TryAssign(action, i, GamepadButton.None);

        var missing = new List<(BindingAction Action, int Slot)>();
        var legacy = IsLegacy(data);
        foreach (var action in actions)
        {
            if (data.TryGetProperty(action.ToString(), out var row) && row.ValueKind == JsonValueKind.Array)
            {
                int slot = 0;
                foreach (var value in row.EnumerateArray())
                {
                    if (slot >= ButtonBindings.SlotCount) break;
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                        result.TryAssign(action, slot, (GamepadButton)number);
                    slot++;
                }
                continue;
            }
            string[] names = action switch
            {
                BindingAction.LeftClick => ["Confirm", "PrimaryTrigger", "SecondaryTrigger"],
                BindingAction.TaskView => ["TaskView", "SecondaryTaskView"],
                _ => [action.ToString()]
            };
            for (int i = 0; i < names.Length; i++)
            {
                if (!data.TryGetProperty(names[i], out var raw) || raw.ValueKind != JsonValueKind.Number ||
                    !raw.TryGetInt32(out var number) || !Enum.IsDefined((GamepadButton)number) ||
                    (legacy && number == 0 && action is BindingAction.RightClick or BindingAction.ToggleSnap))
                    missing.Add((action, i));
                else
                    result.TryAssign(action, i, (GamepadButton)number);
            }
        }
        // Only move the old stock right-click row. Preserve custom rows and explicit unbindings.
        if (!data.TryGetProperty(nameof(BindingAction.NavigateBack), out _) &&
            data.TryGetProperty(nameof(BindingAction.RightClick), out var oldRight))
        {
            if (result[BindingAction.RightClick].SequenceEqual(defaults[BindingAction.NavigateBack]))
                result.TryAssign(BindingAction.RightClick, 0, GamepadButton.None);
            else if (!(legacy && oldRight.ValueKind == JsonValueKind.Number && oldRight.TryGetInt32(out var key) && key == 0))
                missing.RemoveAll(item => item.Action == BindingAction.NavigateBack);
        }
        // User choices win over omitted defaults. In old conflicting saves the
        // first explicit assignment wins, so one press can never run two actions.
        foreach (var (action, slot) in missing) result.TryAssign(action, slot, defaults[action][slot]);
        return result;
    }

    public override void Write(Utf8JsonWriter writer, ButtonBindings bindings, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var action in Enum.GetValues<BindingAction>())
        {
            writer.WriteStartArray(action.ToString());
            foreach (var key in bindings[action]) writer.WriteNumberValue((int)key);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }
}
