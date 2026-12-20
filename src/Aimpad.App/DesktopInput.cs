using System;
using System.Runtime.InteropServices;
using Aimpad.Core;

namespace Aimpad.App;

internal sealed class DesktopInput : IDesktopInput
{
    internal Action? Changed { get; set; }
    internal bool Scrolled { get; set; }
    public string? Error { get; private set; }
    public Vec Cursor => Native.GetCursorPos(out var p) ? new(p.X, p.Y) : default;

    private readonly Native.Input[] dragMove = new Native.Input[1];

    private static System.Drawing.Point ClampToMonitor(Vec position)
    {
        // Clamp to an actual monitor, including virtual-desktop negative coordinates and gaps.
        var p = new System.Drawing.Point((int)Math.Round(position.X), (int)Math.Round(position.Y));
        var bounds = System.Windows.Forms.Screen.FromPoint(p).Bounds;
        return new(Math.Clamp(p.X, bounds.Left, bounds.Right - 1), Math.Clamp(p.Y, bounds.Top, bounds.Bottom - 1));
    }

    public void Move(Vec position)
    {
        var point = ClampToMonitor(position);
        Error = Native.SetCursorPos(point.X, point.Y) ? null : L.Format("CursorMoveError", Marshal.GetLastWin32Error());
    }

    public void DragTo(Vec position)
    {
        // SetCursorPos can move the cursor without generating WinUI PointerMoved
        // events. Keep down, move and up in the same injected mouse stream.
        const uint move = 0x0001, virtualDesk = 0x4000, absolute = 0x8000;
        var point = ClampToMonitor(position);
        var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
        dragMove[0] = Mouse(move | virtualDesk | absolute);
        dragMove[0].Data.Mouse.X = PointerCoordinates.Absolute(point.X, screen.Left, screen.Width);
        dragMove[0].Data.Mouse.Y = PointerCoordinates.Absolute(point.Y, screen.Top, screen.Height);
        Send(dragMove);
    }

    private void Send(params Native.Input[] inputs)
    {
        Error = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>()) == inputs.Length
            ? null : L.Get("SendInputDenied");
    }

    private static Native.Input Mouse(uint flags, int data = 0) => new()
    { Data = new Native.InputUnion { Mouse = new Native.MouseInput { Extra = DesktopActivity.OutputTag, Flags = flags, MouseData = unchecked((uint)data) } } };

    private static Native.Input Key(ushort key, bool up) => new()
    { Type = 1, Data = new Native.InputUnion { Key = new Native.KeyInput { Extra = DesktopActivity.OutputTag, Key = key, Flags = (up ? 2u : 0u) | (key is >= 0x25 and <= 0x28 or 0xA6 ? 1u : 0u) } } };

    public void Click(bool right)
    {
        Send(Mouse(right ? 0x0008u : 0x0002u), Mouse(right ? 0x0010u : 0x0004u));
        Changed?.Invoke();
    }

    public void MouseButton(bool right, bool down)
    {
        var flag = right ? (down ? 0x0008u : 0x0010u) : (down ? 0x0002u : 0x0004u);
        Send(Mouse(flag));
        if (!down) Changed?.Invoke();
    }

    public void Scroll(int vertical, int horizontal)
    {
        if (vertical != 0) Send(Mouse(0x0800, vertical));
        if (horizontal != 0) Send(Mouse(0x1000, horizontal));
        Scrolled = true;
    }

    public void NavigateBack()
    {
        Send(Key(0xA6, false), Key(0xA6, true)); // VK_BROWSER_BACK
        Changed?.Invoke();
    }

    internal void Tap(TextKey key)
    {
        // Don't turn a letter into an application shortcut or release a physical modifier.
        static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        if (Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C)) return;
        if (key == TextKey.Shift && Down(0x10) || key == TextKey.CapsLock && Down(0x14)) return;

        // Send the dedicated extended arrows, not numeric keypad keys.
        // A complete left Shift tap also works with IMEs that inspect scan codes.
        ushort scan = key switch
        {
            TextKey.Left => 0x4B, TextKey.Right => 0x4D, TextKey.Up => 0x48, TextKey.Down => 0x50,
            TextKey.Shift => 0x2A, TextKey.CapsLock => 0x3A,
            _ => 0
        };
        if (scan == 0)
        {
            Send(Key((ushort)key, false), Key((ushort)key, true));
            return;
        }
        const uint scanCode = 0x0008, extended = 0x0001, keyUp = 0x0002;
        var down = Key(0, false);
        down.Data.Key.Scan = scan;
        down.Data.Key.Flags = scanCode | (key is >= TextKey.Left and <= TextKey.Down ? extended : 0);
        var up = down;
        up.Data.Key.Flags |= keyUp;
        Send(down, up);
    }

    private void WinShortcut(ushort key)
    {
        // Never release a Windows key which the user is physically holding.
        var held = (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;
        if (held) Send(Key(key, false), Key(key, true));
        else Send(Key(0x5B, false), Key(key, false), Key(key, true), Key(0x5B, true));
    }

    public void TaskView()
    {
        WinShortcut(0x09);
        Changed?.Invoke();
    }

    public void VoiceTyping() => WinShortcut(0x48);
}
