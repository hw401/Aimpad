namespace Aimpad.Core;

// Win32 virtual keys. Letters go through the user's current keyboard layout and IME.
public enum TextKey : ushort
{
    Backspace = 0x08, Shift = 0x10, CapsLock = 0x14, Space = 0x20, Left = 0x25, Up, Right, Down,
    Comma = 0xBC, Period = 0xBE, Slash = 0xBF
}

public readonly record struct WheelVisual(bool Active, bool Tutorial, int Page, int Sector)
{
    public const int PageCount = 5;
    public const int Sectors = 6;
    private const string Layout = "ABCDEFGHIJKLMNOPQRSTUVWXYZ ,./";
    public char Symbol(int sector) => Layout[Page * Sectors + sector];

    // Place the visible wheel bounds (excluding drop-shadow padding) above and
    // to the right of the editor, clamped inside the monitor working area and
    // avoiding overlapping the editor whenever another side fits.
    public static Vec Place(Box work, double width, double height, Box? editor, double gap, double margin)
    {
        static double Clamp(double value, double start, double size, double extent, double pad) =>
            size <= extent + 2 * pad ? start + (size - extent) / 2
                : Math.Clamp(value, start + pad, start + size - pad - extent);
        static bool Overlaps(double x, double y, double w, double h, Box box) =>
            x < box.X + box.Width && x + w > box.X && y < box.Y + box.Height && y + h > box.Y;

        var fallback = new Vec(
            Clamp(work.X + work.Width - width - margin, work.X, work.Width, width, margin),
            Clamp(work.Y + (work.Height - height) / 2, work.Y, work.Height, height, margin));
        if (editor is not { IsValid: true } target ||
            !Overlaps(work.X, work.Y, work.Width, work.Height, target))
            return fallback;

        var rightX = Clamp(target.X + target.Width + gap, work.X, work.Width, width, margin);
        var leftX = Clamp(target.X - gap - width, work.X, work.Width, width, margin);
        var topY = Clamp(target.Y - gap - height, work.Y, work.Height, height, margin);
        var bottomY = Clamp(target.Y + target.Height + gap, work.Y, work.Height, height, margin);

        if (!Overlaps(rightX, topY, width, height, target)) return new(rightX, topY);
        if (!Overlaps(leftX, topY, width, height, target)) return new(leftX, topY);
        if (!Overlaps(rightX, bottomY, width, height, target)) return new(rightX, bottomY);
        if (!Overlaps(leftX, bottomY, width, height, target)) return new(leftX, bottomY);

        var innerRight = Math.Min(target.X + target.Width, work.X + work.Width - margin);
        var innerTop = Math.Max(target.Y, work.Y + margin);
        return new(
            Clamp(innerRight - gap - width, work.X, work.Width, width, margin),
            Clamp(innerTop + gap, work.Y, work.Height, height, margin));
    }
}

// Own the controls shared with desktop gestures until they have been released.
// Focus identity changes also cancel a pending character within the same window.
public sealed class TextWheel(Action<TextKey> tap)
{
    // IME candidate windows can briefly invalidate UIA focus without changing
    // the foreground editor. Never send keys while its identity is unconfirmed.
    private const int FocusGraceMs = 240;
    private readonly Queue<TextKey> deferred = new(4);
    private double? missingSince;
    private string? focus;
    private bool dismissed, waiting, leftTrigger, rightTrigger;
    private ControllerState previous;
    public WheelVisual Visual { get; private set; }
    public bool TutorialCompleted { get; private set; }

    public void Reset()
    {
        focus = null;
        dismissed = waiting = false;
        ClearGesture();
        Visual = default;
    }

    public void ReopenAfterClick() => dismissed = false;

    private void ClearGesture()
    {
        missingSince = null;
        deferred.Clear();
        previous = default;
        leftTrigger = rightTrigger = false;
    }

    private void Emit(TextKey key)
    {
        if (missingSince is null) tap(key);
        else if (deferred.Count < 4) deferred.Enqueue(key);
    }

    public ControllerState Route(string? editor, ControllerState state, Settings settings, double? timestamp = null)
    {
        TutorialCompleted |= settings.WheelTutorialCompleted;
        if (!settings.WheelEnabled)
        {
            var suppress = Visual.Active || waiting;
            if (Visual.Active || focus is not null || dismissed) Reset();
            waiting = suppress && !state.IsNeutral(settings.DeadZone);
            return suppress ? default : state;
        }
        var now = timestamp ?? Environment.TickCount64;
        if (editor is null && Visual.Active) missingSince ??= now;
        if (missingSince is { } since && now - since >= FocusGraceMs)
        {
            // Even if the next sample returns to the old editor after a stall,
            // don't replay inputs made while the target was unknown.
            ClearGesture();
            focus = null;
            Visual = default;
            waiting = true;
        }
        if (editor is not null) missingSince = null;
        var focusChanged = missingSince is null && editor != focus;
        if (focusChanged)
        {
            focus = editor;
            dismissed = false;
        }
        var active = focus is not null && !dismissed;
        if (active != Visual.Active || (active && focusChanged))
        {
            waiting = true;
            ClearGesture();
            Visual = active ? new(true, !TutorialCompleted, 0, -1) : default;
        }
        if (waiting)
        {
            waiting = !state.IsNeutral(settings.DeadZone);
            return default;
        }
        if (!active) return state;

        bool Edge(GamepadButton button) => state.IsPressed(button) && !previous.IsPressed(button);
        if (Edge(GamepadButton.East))
        {
            dismissed = waiting = true;
            ClearGesture();
            Visual = default;
            return default;
        }
        if (Visual.Tutorial && Edge(GamepadButton.South))
        {
            TutorialCompleted = waiting = true;
            Visual = new(true, false, 0, -1);
            ClearGesture();
            return default;
        }

        if (missingSince is null)
            while (deferred.TryDequeue(out var key)) tap(key);

        var pageDelta = (Edge(GamepadButton.RightShoulder) ? 1 : 0) - (Edge(GamepadButton.LeftShoulder) ? 1 : 0);
        var page = (Visual.Page + pageDelta + WheelVisual.PageCount) % WheelVisual.PageCount;
        var stick = state.Right.WithDeadZone(settings.DeadZone);
        var sector = -1;
        if (stick != default)
        {
            // Clockwise from twelve o'clock, matching the screen-space Y axis.
            var turns = Math.Atan2(stick.X, -stick.Y) / Math.Tau;
            sector = ((int)Math.Floor(turns * WheelVisual.Sectors + 0.5) + WheelVisual.Sectors) % WheelVisual.Sectors;
        }
        Visual = Visual with { Page = page, Sector = sector };

        if (Visual.Tutorial)
        {
            // Let the player try aiming and paging without typing in the real field.
            previous = state;
            return default;
        }

        // Resolve the current page and aim before accepting a fresh R3 press.
        // Releasing either the stick or the button never types anything.
        if (sector >= 0 && Edge(GamepadButton.RightStickPress))
            Emit(Visual.Symbol(sector) switch
            {
                ' ' => TextKey.Space, ',' => TextKey.Comma, '.' => TextKey.Period, '/' => TextKey.Slash,
                var letter => (TextKey)letter
            });

        // Each push advances one step. Prefer the D-pad over simultaneous
        // stick input, and ignore incidental stick movement while clicking L3.
        if (state.DPad != default)
        {
            if (previous.DPad == default || state.DPad.Dot(previous.DPad) <= 0)
                Emit(Direction(state.DPad));
        }
        else if (!state.IsPressed(GamepadButton.LeftStickPress) && !previous.IsPressed(GamepadButton.LeftStickPress) &&
            state.Left.Length > settings.DeadZone && previous.Left.Length <= settings.DeadZone)
            Emit(Direction(state.Left));

        // Microsoft Pinyin uses vertical arrows to select candidates.
        if (ControllerState.PressEdge(state.LeftTrigger, ref leftTrigger)) Emit(TextKey.Up);
        if (ControllerState.PressEdge(state.RightTrigger, ref rightTrigger)) Emit(TextKey.Down);
        if (Edge(GamepadButton.North)) Emit(TextKey.Shift);
        if (Edge(GamepadButton.LeftStickPress)) Emit(TextKey.CapsLock);
        if (Edge(GamepadButton.West)) Emit(TextKey.Backspace);
        if (Edge(GamepadButton.South)) Emit(TextKey.Space);
        previous = state;
        var passthrough = GamepadButtons.None;
        if (settings.Bindings.OwnerOf(GamepadButton.Start) is BindingAction.ShowWindow or BindingAction.VoiceTyping)
            passthrough |= GamepadButtons.Start;
        if (settings.Bindings.OwnerOf(GamepadButton.Back) is BindingAction.ShowWindow or BindingAction.VoiceTyping)
            passthrough |= GamepadButtons.Back;
        return new ControllerState { Buttons = state.Buttons & passthrough };
    }

    private static TextKey Direction(Vec direction) => Math.Abs(direction.X) > Math.Abs(direction.Y)
        ? (direction.X < 0 ? TextKey.Left : TextKey.Right)
        : (direction.Y < 0 ? TextKey.Up : TextKey.Down);
}
