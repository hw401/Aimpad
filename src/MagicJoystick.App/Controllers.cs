using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using MagicJoystick.Core;

namespace MagicJoystick.App;

internal sealed class Controllers : IDisposable
{
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<Native.RawHeader>();
    private static readonly string[] XboxIds = ["Xbox:0", "Xbox:1", "Xbox:2", "Xbox:3"];
    private static readonly string[] XboxNames = ["Xbox / XInput · 玩家 1", "Xbox / XInput · 玩家 2", "Xbox / XInput · 玩家 3", "Xbox / XInput · 玩家 4"];
    private readonly Dictionary<nint, bool> devices = new();
    private byte[] rawBuffer = new byte[256];
    private readonly object hidGate = new();
    private string dualId = "";
    private ControllerState dualState;
    private nint dualDevice;
    private long lastDualReport;
    private bool disposed;

    internal Controllers(nint window)
    {
        var registrations = new[]
        {
            new Native.RawDevice { Page = 1, Usage = 5, Flags = 0x2100, Target = window },
            new Native.RawDevice { Page = 1, Usage = 4, Flags = 0x2100, Target = window }
        };
        if (!Native.RegisterRawInputDevices(registrations, 2, (uint)Marshal.SizeOf<Native.RawDevice>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法注册手柄 Raw Input");
    }

    internal void DeviceChanged(nint handle, bool removed)
    {
        devices.Remove(handle);
        lock (hidGate)
        {
            if (removed && handle == dualDevice) { dualDevice = 0; lastDualReport = 0; dualState = default; }
        }
    }

    private bool IsDualSense(nint handle)
    {
        if (devices.TryGetValue(handle, out var supported)) return supported;
        uint size = 32;
        var buffer = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(buffer, 32);
            var result = Native.GetRawInputDeviceInfo(handle, 0x2000000b, buffer, ref size);
            var vendor = Marshal.ReadInt32(buffer, 8);
            var product = Marshal.ReadInt32(buffer, 12);
            supported = result != uint.MaxValue && Marshal.ReadInt32(buffer, 4) == 2 && vendor == 0x054c && product is 0x0ce6 or 0x0df2;
            devices[handle] = supported;
            return supported;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal void ReadRaw(nint handle)
    {
        // WM_INPUT is dispatched on the window thread. A normal packet fits in the reusable buffer.
        var size = (uint)rawBuffer.Length;
        var read = Native.GetRawInputData(handle, 0x10000003, rawBuffer, ref size, HeaderSize);
        if (read == uint.MaxValue)
        {
            size = 0;
            if (Native.GetRawInputData(handle, 0x10000003, null, ref size, HeaderSize) == uint.MaxValue ||
                size <= rawBuffer.Length || size > 65536) return;
            rawBuffer = new byte[size];
            read = Native.GetRawInputData(handle, 0x10000003, rawBuffer, ref size, HeaderSize);
        }
        if (read < HeaderSize + 8 || read > rawBuffer.Length) return;
        var header = MemoryMarshal.Read<Native.RawHeader>(rawBuffer);
        if (header.Type != 2 || !IsDualSense(header.Device)) return;
        var now = Environment.TickCount64;
        if (dualDevice != 0 && dualDevice != header.Device && now - lastDualReport < 3000) return;
        if (!DualSenseReport.TryParseHidPacket(rawBuffer.AsSpan((int)HeaderSize, (int)(read - HeaderSize)), out var state)) return;
        lock (hidGate)
        {
            if (dualDevice != header.Device) dualId = "DualSense:" + header.Device;
            dualState = state; dualDevice = header.Device; lastDualReport = now;
        }
    }

    internal bool Poll(string preference, out ControllerState state, out string id, out string name)
    {
        lock (hidGate)
        {
            if (preference != "Xbox" && dualDevice != 0 && Environment.TickCount64 - lastDualReport < 3000)
            { state = dualState; id = dualId; name = "DualSense · 原生 HID"; return true; }
        }
        if (preference != "DualSense")
        {
            for (uint i = 0; i < 4; i++)
            {
                if (Native.XInputGetState(i, out var raw) != 0) continue;
                static double Axis(short value) => value < 0 ? value / 32768.0 : value / 32767.0;
                var p = raw.Pad;
                var flags = GamepadButtons.None;
                if ((p.Buttons & 0x1000) != 0) flags |= GamepadButtons.South;
                if ((p.Buttons & 0x2000) != 0) flags |= GamepadButtons.East;
                if ((p.Buttons & 0x4000) != 0) flags |= GamepadButtons.West;
                if ((p.Buttons & 0x8000) != 0) flags |= GamepadButtons.North;
                if ((p.Buttons & 0x0100) != 0) flags |= GamepadButtons.LeftShoulder;
                if ((p.Buttons & 0x0200) != 0) flags |= GamepadButtons.RightShoulder;
                if ((p.Buttons & 0x0040) != 0) flags |= GamepadButtons.LeftStickPress;
                if ((p.Buttons & 0x0080) != 0) flags |= GamepadButtons.RightStickPress;
                if ((p.Buttons & 0x0020) != 0) flags |= GamepadButtons.Back;
                if ((p.Buttons & 0x0010) != 0) flags |= GamepadButtons.Start;
                state = new(new(Axis(p.LeftX), -Axis(p.LeftY)), new(Axis(p.RightX), -Axis(p.RightY)),
                    p.LeftTrigger / 255.0, p.RightTrigger / 255.0, (p.Buttons & 0x0100) != 0, (p.Buttons & 0x0200) != 0,
                    flags, ControllerState.XInputDPad(p.Buttons));
                id = XboxIds[i]; name = XboxNames[i]; return true;
            }
        }
        state = default; id = ""; name = "等待连接 Xbox 或 DualSense"; return false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var devicesToRemove = new[] { new Native.RawDevice { Page = 1, Usage = 5, Flags = 1 }, new Native.RawDevice { Page = 1, Usage = 4, Flags = 1 } };
        Native.RegisterRawInputDevices(devicesToRemove, 2, (uint)Marshal.SizeOf<Native.RawDevice>());
    }
}
