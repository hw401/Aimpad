using System;
using MagicJoystick.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MagicJoystick.App;

public sealed partial class TutorialView : UserControl
{
    private readonly TutorialSession session = new();
    private TutorialStep? displayedStep;
    private bool left, right, pad, confirm;
    private bool showingMenu;

    public TutorialView()
    {
        InitializeComponent();
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        Render();
    }

    internal event Action? Finished;
    private void ExitClick(object sender, RoutedEventArgs args) => Finished?.Invoke();

    internal void Pause()
    {
        left = right = pad = confirm = false;
        session.Pause();
    }

    private void OnLessonKeyDown(object sender, KeyRoutedEventArgs e) => SetKey(e, true);
    private void OnLessonKeyUp(object sender, KeyRoutedEventArgs e) => SetKey(e, false);

    private void SetKey(KeyRoutedEventArgs e, bool down)
    {
        // The gamepad is polled by the input engine. Don't also let WinUI
        // turn an A press into a click on the skip button.
        if (e.Key is >= VirtualKey.GamepadA and <= VirtualKey.GamepadRightThumbstickLeft)
        {
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case VirtualKey.A: left = down; break;
            case VirtualKey.D: right = down; break;
            case VirtualKey.F: pad = down; break;
            case VirtualKey.J: confirm = down; break;
            case VirtualKey.Escape:
                if (down) Finished?.Invoke();
                break;
            default: return;
        }
        e.Handled = true;
    }

    internal void Tick(ControllerState input, double now, double dt)
    {
        if (left || right) input = input with { Left = new Vec(left ? -0.6 : 0.6, 0) };
        if (pad) input = input with { DPad = new Vec(1, 0) };
        if (confirm) input = input with { Buttons = input.Buttons | GamepadButtons.South };
        if (session.Tick(input, now, dt))
        {
            Finished?.Invoke();
            return;
        }
        if (session.HoldProgress > 0 || session.Dragging)
            showingMenu = false;
        Render();
    }

    private void Render()
    {
        var step = session.Step;
        if (displayedStep != step)
        {
            displayedStep = step;
            var (title, instruction, keyboard, x, hint) = step switch
            {
                TutorialStep.Stick => ("向右推左摇杆", "朝「桌面」移动。靠近图标后，光标会自动滑过去，圆圈随之收拢。", "D 模拟向右推", 112, "向右吸附  →"),
                TutorialStep.Pad => ("试试十字键", "按两次方向键 →，从「桌面」经过「文档」到达「照片」。也可以一直按住。", "F 模拟十字键 →", 464, "到这里"),
                TutorialStep.Click => ("轻按 ✕ / A", "按下后马上松开，模拟鼠标左键单击，选中「照片」。", "轻按 J", 464, "单击选中"),
                TutorialStep.ContextMenu => ("长按 ✕ / A", "保持摇杆回中，按住直到下方进度条填满，触发鼠标右键。", "按住 J", 464, "已选中"),
                TutorialStep.Drag => ("把照片拖到文档", "按住 ✕ / A，立即向左推摇杆。到「文档」后松开按键，就能放下照片。", "按住 J 并迅速按 A 向左拖动", 288, "拖到这里"),
                _ => ("练习完成", "✕ / A、左右扳机默认都能单击、长按和拖动。按 ✕ / A 结束练习。", "按 J 结束", 288, "已放入照片")
            };
            var done = step == TutorialStep.Complete;
            Heading.Text = title;
            Instruction.Text = instruction;
            Counter.Text = $"{Math.Min(5, (int)step + 1)} / 5";
            StepProgress.Value = (int)step;
            KeyboardHint.Text = "键盘练习　" + keyboard;
            MenuHint.Text = done ? "" : "Menu / Options 或 Esc 跳过";
            ExitButton.Content = done ? "完成" : "跳过练习";
            HintText.Text = hint;
            Canvas.SetLeft(Hint, x - 20);
            Canvas.SetLeft(Goal, x);
            PointerLayer.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
            OtherBindings.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            SelectedIcon.Visibility = step == TutorialStep.ContextMenu ? Visibility.Visible : Visibility.Collapsed;
            showingMenu = step == TutorialStep.Drag;
            HoldBar.Visibility = step is TutorialStep.ContextMenu or TutorialStep.Click ? Visibility.Visible : Visibility.Collapsed;
        }

        var feedback = session.Dragging ? "在「文档」上方松开 ✕ / A。" : session.Feedback;
        if (Feedback.Text != feedback) Feedback.Text = feedback;
        if (HoldBar.Value != session.HoldProgress) HoldBar.Value = session.HoldProgress;
        var cursor = session.Cursor;
        if (Canvas.GetLeft(PointerLayer) != cursor.X) Canvas.SetLeft(PointerLayer, cursor.X);
        var ring = session.Ring;
        if (ring.Active)
        {
            var radius = ring.RadiusDip + 3.5;
            Ring.Width = Ring.Height = 2 * radius;
            Canvas.SetLeft(Ring, -radius);
            Canvas.SetTop(Ring, -radius);
            Ring.Opacity = ring.Opacity;
        }
        Ring.Visibility = ring.Active ? Visibility.Visible : Visibility.Collapsed;
        PhotoMenu.Visibility = showingMenu ? Visibility.Visible : Visibility.Collapsed;
        DraggedPhoto.Visibility = session.Dragging ? Visibility.Visible : Visibility.Collapsed;
        Photos.Opacity = session.Dragging || step == TutorialStep.Complete ? .35 : 1;
    }
}
