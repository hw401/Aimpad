using MagicJoystick.Core;

internal static class TutorialTests
{
    public static void Run()
    {
        var session = new TutorialSession();
        var push = default(ControllerState) with { Left = new(1, 0) };
        var pad = default(ControllerState) with { DPad = new(1, 0) };
        var confirm = default(ControllerState) with { Buttons = GamepadButtons.South };
        var menu = default(ControllerState) with { Buttons = GamepadButtons.Start };
        var now = 0;
        bool Tick(ControllerState input = default) => session.Tick(input, now += 10, 0.01);
        void Expect(bool condition)
        {
            if (!condition) throw new InvalidOperationException($"教程在 {session.Step} 第 {now} 毫秒不符合预期");
        }
        void Hold(ControllerState input, int count)
        {
            for (var i = 0; i < count; i++) Expect(!Tick(input));
        }
        Expect(!new Settings().TutorialCompleted);
        Expect(Settings.FromJson("{}").TutorialCompleted);
        Expect(!Settings.FromJson("""{"TutorialCompleted":false}""").TutorialCompleted);
        Hold(push, 12);
        Expect(session.Cursor.X == 24);
        Tick();
        Hold(pad, 3);
        Expect(session.Cursor.X == 24);
        Hold(push, 5);
        Expect(session.Ring.Active);
        session.Pause();
        Expect(!session.Ring.Active && session.Cursor.X == 24);
        Tick();
        Hold(push, 22);
        Expect(session.Step == TutorialStep.Pad);
        Tick();
        Hold(pad, 60);
        Expect(session.Step == TutorialStep.Click);
        Tick();
        Hold(confirm, 50);
        Tick();
        Expect(session.Step == TutorialStep.Click);
        Tick(confirm);
        Tick();
        Expect(session.Step == TutorialStep.ContextMenu);
        Tick();
        Hold(confirm, 24);
        Expect(session.HoldProgress > .40 && session.HoldProgress < .6);
        session.Pause();
        Hold(confirm, 55);
        Expect(session.Step == TutorialStep.ContextMenu);
        Tick();
        Hold(confirm, 55);
        Expect(session.Step == TutorialStep.Drag);
        Tick();
        Tick(confirm);
        Hold(confirm with { Left = new(-1, 0) }, 25);
        Expect(session.Dragging);
        Tick();
        Expect(session.Step == TutorialStep.Complete);
        Tick();
        Expect(Tick(confirm));
        session = new();
        Tick();
        Expect(Tick(menu));
    }
}
