namespace MagicJoystick.Core;

public enum TutorialStep { Stick, Pad, Click, ContextMenu, Drag, Complete }

// A private, one-dimensional desktop. Practice uses the same selector, glide,
// gesture thresholds and neutral interlock as normal input, never SendInput.
public sealed class TutorialSession : IDesktopInput
{
    private static readonly Target[] Targets =
    [
        new("1", "桌面", new Box(112, 42, 112, 80), 0),
        new("2", "文档", new Box(288, 42, 112, 80), 0),
        new("3", "照片", new Box(464, 42, 112, 80), 0)
    ];
    private readonly Settings defaults = new();
    private readonly InputEngine engine;
    private double? pressStart;
    private bool? click;
    private bool dropped;
    private bool ready;

    public TutorialSession() => engine = new InputEngine(this, defaults);

    public Vec Cursor { get; private set; } = new(24, 82);
    public TutorialStep Step { get; private set; }
    public bool Dragging => engine.IsDragging;
    public SnapVisualState Ring => engine.SnapVisual;
    public double HoldProgress { get; private set; }
    public string Feedback { get; private set; } = "练习只在此区域内生效，不会操作真实文件。";

    public void Pause()
    {
        engine.Reset();
        ready = false;
        pressStart = null;
        HoldProgress = 0;
        // An interrupted glide may leave the cursor inside the next target,
        // where the selector correctly refuses to "snap" to the same item.
        Cursor = Step switch
        {
            TutorialStep.Stick => new Vec(24, 82),
            TutorialStep.Pad => Targets[0].Bounds.Center,
            TutorialStep.Complete => Targets[1].Bounds.Center,
            _ => Targets[2].Bounds.Center
        };
    }

    // Returns true on skip or confirmation of the completed exercise.
    public bool Tick(ControllerState input, double now, double dt)
    {
        if (!ready)
        {
            if (input.IsNeutral(defaults.DeadZone))
            {
                engine.Tick(default, Targets, now, dt);
                ready = true;
            }
            return false;
        }
        if (input.IsPressed(GamepadButton.Start)) return true;
        var pressed = input.IsPressed(GamepadButton.South);
        if (Step == TutorialStep.Complete) return pressed;

        var allowClick = Step is TutorialStep.Click or TutorialStep.ContextMenu or TutorialStep.Drag;
        var horizontal = Step switch
        {
            TutorialStep.Stick => input.Left.X,
            TutorialStep.Drag when pressed => input.Left.X,
            _ => 0
        };
        // Keep the lesson on one axis and isolate the control being taught.
        var practice = default(ControllerState) with
        {
            Left = new(horizontal, 0),
            DPad = Step == TutorialStep.Pad ? new(input.DPad.X, 0) : default,
            Buttons = pressed && allowClick ? GamepadButtons.South : GamepadButtons.None
        };
        click = null;
        dropped = false;
        engine.Tick(practice, Targets, now, dt, snapAllowed: Step is TutorialStep.Stick or TutorialStep.Pad);
        if (allowClick && pressed && !Dragging) pressStart ??= now;
        else pressStart = null;
        HoldProgress = pressStart is { } start ? Math.Clamp((now - start) / defaults.LongPressMs, 0, 1) : 0;

        switch (Step)
        {
            case TutorialStep.Stick when !Ring.Active && Cursor == Targets[0].Bounds.Center:
                Advance("已吸附到桌面。松开摇杆，试试十字键。");
                break;
            case TutorialStep.Pad when !Ring.Active && Cursor == Targets[2].Bounds.Center:
                Advance("已到达照片。松开十字键，准备点击。");
                break;
            case TutorialStep.Click when click == false:
                Advance("已用左键选中照片。再试试同一个按键。");
                break;
            case TutorialStep.Click when click == true:
                Feedback = "刚才触发了右键。松开后再轻按一次，别等进度条填满。";
                break;
            case TutorialStep.ContextMenu when click == true:
                Advance("已用右键打开菜单。先松开按键，再开始拖动。");
                break;
            case TutorialStep.ContextMenu when click == false:
                Feedback = "刚才是左键单击。这次按住，直到进度条填满。";
                break;
            case TutorialStep.Drag when dropped && Targets[1].Bounds.Contains(Cursor):
                Advance("照片已移到文档。可随时从「概览」重新练习。");
                break;
            case TutorialStep.Drag when dropped || click.HasValue:
                Feedback = "再试一次。按下后立即向左推摇杆，到文档上方松开按键。";
                Pause();
                break;
        }
        return false;
    }

    private void Advance(string feedback)
    {
        Step++;
        Feedback = feedback;
        Pause();
    }

    void IDesktopInput.Move(Vec position) => Cursor = new(Math.Clamp(position.X, Step == TutorialStep.Drag ? Targets[1].Bounds.Center.X : 24, 604), 82);
    void IDesktopInput.Click(bool right) => click = right;
    void IDesktopInput.MouseButton(bool right, bool down) => dropped = !down;
    void IDesktopInput.Scroll(int vertical, int horizontal) { }
    void IDesktopInput.TaskView() { }
}

