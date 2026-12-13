using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using MagicJoystick.Core;

namespace MagicJoystick.App;

internal sealed class Controllers : IDisposable
{
    private readonly Dictionary<nint, bool> devices = new();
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
        if (removed && handle == dualDevice) { dualDevice = 0; lastDualReport = 0; dualState = default; }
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
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<Native.RawHeader>();
        if (Native.GetRawInputData(handle, 0x10000003, 0, ref size, headerSize) == uint.MaxValue || size < headerSize + 8 || size > 65536) return;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Native.GetRawInputData(handle, 0x10000003, buffer, ref size, headerSize) == uint.MaxValue) return;
            var header = Marshal.PtrToStructure<Native.RawHeader>(buffer);
            if (header.Type != 2 || !IsDualSense(header.Device)) return;
            var reportSize = Marshal.ReadInt32(buffer, (int)headerSize);
            var count = Marshal.ReadInt32(buffer, (int)headerSize + 4);
            if (reportSize < 10 || count < 1 || (long)reportSize * count > size - headerSize - 8) return;
            // A WM_INPUT packet can contain multiple HID reports; retain the latest complete state.
            var report = new byte[reportSize];
            for (var i = 0; i < count; i++)
            {
                Marshal.Copy(buffer + (int)headerSize + 8 + i * reportSize, report, 0, reportSize);
                if (!DualSenseReport.TryParse(report, out var state)) continue;
                if (dualDevice != 0 && dualDevice != header.Device && Environment.TickCount64 - lastDualReport < 3000) continue;
                dualState = state; dualDevice = header.Device; lastDualReport = Environment.TickCount64;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal bool Poll(string preference, out ControllerState state, out string id, out string name)
    {
        if (preference != "Xbox" && dualDevice != 0 && Environment.TickCount64 - lastDualReport < 3000)
        { state = dualState; id = "DualSense:" + dualDevice; name = "DualSense · 原生 HID"; return true; }
        if (preference != "DualSense")
        {
            for (uint i = 0; i < 4; i++)
            {
                if (Native.XInputGetState(i, out var raw) != 0) continue;
                static double Axis(short value) => value < 0 ? value / 32768.0 : value / 32767.0;
                var p = raw.Pad;
                state = new(new(Axis(p.LeftX), -Axis(p.LeftY)), new(Axis(p.RightX), -Axis(p.RightY)),
                    p.LeftTrigger / 255.0, p.RightTrigger / 255.0, (p.Buttons & 0x100) != 0, (p.Buttons & 0x200) != 0);
                id = "Xbox:" + i; name = "Xbox / XInput · 玩家 " + (i + 1); return true;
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
