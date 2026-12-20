using System;
using Aimpad.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Aimpad.App;

public sealed partial class TutorialView : UserControl
{
    private readonly TutorialSession session = new();
    private TutorialStep? displayedStep;
    private bool left, right, pad, confirm;
    private bool showingMenu;

    public TutorialView()
    {
        InitializeComponent();
        ApplyLocalization();
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        Render();
    }

    internal event Action? Finished;
    private void ExitClick(object sender, RoutedEventArgs args) => Finished?.Invoke();

    internal void ApplyLocalization()
    {
        TutorialHeaderText.Text = L.Get("TutorialHeader");
        AutomationProperties.SetName(StepProgress, L.Get("TutorialProgressAutomation"));
        AutomationProperties.SetName(HoldBar, L.Get("LongPressMs"));
        DesktopLabel.Text = L.Get("TutorialDesktop");
        DocumentsLabel.Text = L.Get("TutorialDocuments");
        PhotosLabel.Text = L.Get("TutorialPhotos");
        OpenPhotoLabel.Text = L.Get("TutorialOpenPhoto");
        CopyLabel.Text = L.Get("TutorialCopy");
        OtherBindings.Text = L.Get("TutorialOtherBindings");
        displayedStep = null;
        Render();
    }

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
                TutorialStep.Stick => (L.Get("TutorialStep1Title"), L.Get("TutorialStep1Instruction"), L.Get("TutorialStep1Keyboard"), 112, L.Get("TutorialStep1Hint")),
                TutorialStep.Pad => (L.Get("TutorialStep2Title"), L.Get("TutorialStep2Instruction"), L.Get("TutorialStep2Keyboard"), 464, L.Get("TutorialStep2Hint")),
                TutorialStep.Click => (L.Get("TutorialStep3Title"), L.Get("TutorialStep3Instruction"), L.Get("TutorialStep3Keyboard"), 464, L.Get("TutorialStep3Hint")),
                TutorialStep.ContextMenu => (L.Get("TutorialStep4Title"), L.Get("TutorialStep4Instruction"), L.Get("TutorialStep4Keyboard"), 464, L.Get("TutorialStep4Hint")),
                TutorialStep.Drag => (L.Get("TutorialStep5Title"), L.Get("TutorialStep5Instruction"), L.Get("TutorialStep5Keyboard"), 288, L.Get("TutorialStep5Hint")),
                _ => (L.Get("TutorialCompleteTitle"), L.Get("TutorialCompleteInstruction"), L.Get("TutorialCompleteKeyboard"), 288, L.Get("TutorialCompleteHint"))
            };
            var done = step == TutorialStep.Complete;
            Heading.Text = step == TutorialStep.ContextMenu ? "✕ / A   " + title : title;
            Instruction.Text = instruction;
            Counter.Text = $"{Math.Min(5, (int)step + 1)} / 5";
            StepProgress.Value = (int)step;
            KeyboardHint.Text = L.Format("TutorialKeyboardPrefix", keyboard);
            MenuHint.Text = done ? "" : L.Get("TutorialSkipHint");
            ExitButton.Content = done ? L.Get("TutorialDoneButton") : L.Get("TutorialSkip");
            HintText.Text = hint;
            Canvas.SetLeft(Hint, x - 20);
            Canvas.SetLeft(Goal, x);
            PointerLayer.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
            OtherBindings.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            SelectedIcon.Visibility = step == TutorialStep.ContextMenu ? Visibility.Visible : Visibility.Collapsed;
            showingMenu = step == TutorialStep.Drag;
            HoldBar.Visibility = step is TutorialStep.ContextMenu or TutorialStep.Click ? Visibility.Visible : Visibility.Collapsed;
        }

        var feedback = session.Dragging ? L.Get("TutorialDragRelease") : session.Feedback;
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
