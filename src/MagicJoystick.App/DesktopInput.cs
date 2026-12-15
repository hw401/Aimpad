using System;
using System.Runtime.InteropServices;
using MagicJoystick.Core;

namespace MagicJoystick.App;

internal sealed class DesktopInput : IDesktopInput
{
    internal Action? Changed { get; set; }
    internal bool Scrolled { get; set; }
    public string? Error { get; private set; }
    public Vec Cursor => Native.GetCursorPos(out var p) ? new(p.X, p.Y) : default;

    public void Move(Vec position)
    {
        // Clamp to an actual monitor, including virtual-desktop negative coordinates and gaps.
        var p = new System.Drawing.Point((int)Math.Round(position.X), (int)Math.Round(position.Y));
        var bounds = System.Windows.Forms.Screen.FromPoint(p).Bounds;
        Error = Native.SetCursorPos(Math.Clamp(p.X, bounds.Left, bounds.Right - 1), Math.Clamp(p.Y, bounds.Top, bounds.Bottom - 1))
            ? null : "无法移动光标（" + Marshal.GetLastWin32Error() + "）";
    }

    private void Send(params Native.Input[] inputs)
    {
        Error = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>()) == inputs.Length
            ? null : "输入被 Windows 拒绝；目标程序可能以管理员权限运行";
    }

    private static Native.Input Mouse(uint flags, int data = 0) => new()
    { Data = new Native.InputUnion { Mouse = new Native.MouseInput { Flags = flags, MouseData = unchecked((uint)data) } } };

    private static Native.Input Key(ushort key, bool up) => new()
    { Type = 1, Data = new Native.InputUnion { Key = new Native.KeyInput { Key = key, Flags = up ? 2u : 0u } } };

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

    public void TaskView()
    {
        // Never release a Windows key which the user is physically holding.
        var held = (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;
        if (held) Send(Key(0x09, false), Key(0x09, true));
        else Send(Key(0x5B, false), Key(0x09, false), Key(0x09, true), Key(0x5B, true));
        Changed?.Invoke();
    }
}
