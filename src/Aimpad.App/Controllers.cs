using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Aimpad.Core;

namespace Aimpad.App;

internal sealed class Controllers : IDisposable
{
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<Native.RawHeader>();
    private static readonly string[] XboxIds = ["Xbox:0", "Xbox:1", "Xbox:2", "Xbox:3"];
    private readonly Dictionary<nint, bool> devices = new();
    private byte[] rawBuffer = new byte[256];
    private readonly object hidGate = new();
    private string dualId = "";
    private ControllerState dualState;
    private nint dualDevice;
    private long lastDualReport;
    private int desktopInput;
    private bool disposed;

    private static Native.RawDevice[] Registrations(nint window)
    {
        const uint remove = 1, inputSink = 0x100, notify = 0x2000;
        Native.RawDevice Device(ushort usage, uint flags) =>
            new() { Page = 1, Usage = usage, Flags = window == 0 ? remove : flags, Target = window };
        return [Device(5, inputSink | notify), Device(4, inputSink | notify), Device(2, inputSink), Device(6, inputSink)];
    }

    internal Controllers(nint window)
    {
        var registrations = Registrations(window);
        if (!Native.RegisterRawInputDevices(registrations, (uint)registrations.Length, (uint)Marshal.SizeOf<Native.RawDevice>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), L.Get("RawInputRegFailed"));
    }

    internal bool TakeDesktopInput() => Interlocked.Exchange(ref desktopInput, 0) != 0;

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
        var data = rawBuffer.AsSpan((int)HeaderSize, (int)(read - HeaderSize));
        if (header.Type is 0 or 1)
        {
            if (DesktopActivity.IsInput(header.Type, data)) Interlocked.Exchange(ref desktopInput, 1);
            data.Clear();
            return;
        }
        if (header.Type != 2 || !IsDualSense(header.Device)) return;
        var now = Environment.TickCount64;
        if (dualDevice != 0 && dualDevice != header.Device && now - lastDualReport < 3000) return;
        if (!DualSenseReport.TryParseHidPacket(data, out var state)) return;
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
            { state = dualState; id = dualId; name = L.Get("DualSenseHid"); return true; }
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
                    p.LeftTrigger / 255.0, p.RightTrigger / 255.0,
                    flags, ControllerState.XInputDPad(p.Buttons));
                id = XboxIds[i]; name = L.Format("XboxPlayer", i + 1); return true;
            }
        }
        state = default; id = ""; name = L.Get("ControllerWaiting"); return false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var devicesToRemove = Registrations(0);
        Native.RegisterRawInputDevices(devicesToRemove, (uint)devicesToRemove.Length, (uint)Marshal.SizeOf<Native.RawDevice>());
    }
}
