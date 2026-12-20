using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Aimpad.Core;
using Aimpad.Scanning;

namespace Aimpad.App;

// Native click-through, non-activating per-pixel alpha overlay that renders a
// dark ring with a contrasting outer edge during smooth snap glides.
internal sealed class SnapRingOverlay : IDisposable
{
    private const uint WsPopup = 0x80000000;
    private const uint WsExTopMost = 0x00000008;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoActivate = 0x08000000;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmMouseActivate = 0x0021;
    private const nint HtTransparent = -1;
    private const nint MaNoActivate = 3;
    private const nint HwndTopMost = -1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwHide = 0;
    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0;
    private const byte AcSrcAlpha = 1;

    private readonly string className;
    private readonly nint instance;
    private readonly WndProcDelegate wndProc;
    private nint hwnd, memDc, dib, oldBitmap, bits;
    private int bufferSize;
    private Bitmap? bitmap;
    private Graphics? graphics;
    private readonly SolidBrush fill = new(Color.Transparent);
    private readonly Pen halo = new(Color.Transparent);
    private readonly Pen outline = new(Color.Transparent);
    private readonly Pen ring = new(Color.Transparent);
    private bool visible, disposed;

    internal SnapRingOverlay(string name = "SnapRing")
    {
        className = "Aimpad." + name + "." + Environment.ProcessId;
        instance = GetModuleHandleW(null);
        wndProc = WindowProc;
        var wc = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
            Instance = instance,
            ClassName = className
        };
        RegisterClassExW(ref wc);
        hwnd = CreateWindowExW(
            WsExLayered | WsExTransparent | WsExTopMost | WsExToolWindow | WsExNoActivate,
            className, "", WsPopup, 0, 0, 1, 1, 0, 0, instance, 0);
    }

    internal void Update(SnapVisualState visual, double dpiScale)
    {
        if (disposed || hwnd == 0) return;
        if (!visual.Active || visual.Opacity <= 0.01)
        {
            Hide();
            return;
        }
        var size = DrawBuffer(visual, dpiScale);
        if (size == 0) return;

        Present((int)Math.Round(visual.Position.X) - size / 2, (int)Math.Round(visual.Position.Y) - size / 2, size, size);
    }

    internal void Draw(int x, int y, int width, int height, Action<Graphics> paint)
    {
        if (disposed || hwnd == 0 || !EnsureBuffer(Math.Max(width, height))) return;
        var g = graphics!;
        var saved = g.Save();
        try
        {
            g.Clear(Color.Transparent);
            paint(g);
            g.Flush();
        }
        finally { g.Restore(saved); }
        Present(x, y, width, height);
    }

    private void Present(int x, int y, int width, int height)
    {
        var screenDc = GetDC(0);
        try
        {
            var dstPos = new NativeWindows.Point
            {
                X = x, Y = y
            };
            var dstSize = new NativeSize { Width = width, Height = height };
            var srcPos = new NativeWindows.Point { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };
            UpdateLayeredWindow(hwnd, screenDc, ref dstPos, ref dstSize, memDc, ref srcPos, 0, ref blend, UlwAlpha);
        }
        finally { ReleaseDC(0, screenDc); }

        if (!visible)
        {
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize | SwpShowWindow);
            visible = true;
        }
    }

    // Draw independently of presentation so the smoke test can exercise
    // resizing and resource reuse without showing a desktop overlay.
    internal int DrawBuffer(SnapVisualState visual, double dpiScale)
    {
        if (disposed) return 0;
        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        var radiusPx = (float)(visual.RadiusDip * scale);
        var strokePx = (float)Math.Clamp(3.0 * scale, 2.0, 6.0);
        var haloPx = strokePx * 2.1f;
        var size = Math.Clamp((((int)Math.Ceiling((radiusPx + haloPx + 4f) * 2f) + 1) & ~1), 32, 360);
        if (!EnsureBuffer(size)) return 0;

        var g = graphics!;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.CompositingMode = CompositingMode.SourceOver;

        var alpha = Math.Clamp(visual.Opacity, 0.0, 1.0);
        var cx = size / 2f;
        var cy = size / 2f;
        var rect = new RectangleF(cx - radiusPx, cy - radiusPx, radiusPx * 2f, radiusPx * 2f);

        fill.Color = Color.FromArgb((int)Math.Round(18 * alpha), 0, 0, 0);
        g.FillEllipse(fill, rect);
        halo.Color = Color.FromArgb((int)Math.Round(48 * alpha), 0, 0, 0);
        halo.Width = haloPx;
        g.DrawEllipse(halo, rect);
        var outlinePx = strokePx * 0.55f;
        var outset = (strokePx + outlinePx) / 2f;
        outline.Color = Color.FromArgb((int)Math.Round(230 * alpha), Color.White);
        outline.Width = outlinePx;
        g.DrawEllipse(outline, RectangleF.Inflate(rect, outset, outset));
        ring.Color = Color.FromArgb((int)Math.Round(168 * alpha), 0, 0, 0);
        ring.Width = strokePx;
        g.DrawEllipse(ring, rect);
        g.Flush();
        return size;
    }

    internal void Hide()
    {
        if (disposed || !visible || hwnd == 0) return;
        ShowWindow(hwnd, SwHide);
        visible = false;
    }

    private bool EnsureBuffer(int requiredSize)
    {
        if (memDc != 0 && dib != 0 && bufferSize >= requiredSize) return true;
        ReleaseBuffer();
        var nextSize = Math.Max(requiredSize, 256);
        var screenDc = GetDC(0);
        try { memDc = CreateCompatibleDC(screenDc); }
        finally { ReleaseDC(0, screenDc); }
        if (memDc == 0) return false;

        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = nextSize,
                Height = -nextSize, // Top-down DIB matching System.Drawing coordinate layout.
                Planes = 1,
                BitCount = 32,
                Compression = 0
            }
        };
        dib = CreateDIBSection(memDc, ref info, 0, out bits, 0, 0);
        if (dib == 0 || bits == 0) { ReleaseBuffer(); return false; }
        oldBitmap = SelectObject(memDc, dib);
        bufferSize = nextSize;
        bitmap = new Bitmap(bufferSize, bufferSize, bufferSize * 4, PixelFormat.Format32bppPArgb, bits);
        graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        return true;
    }

    private void ReleaseBuffer()
    {
        graphics?.Dispose();
        graphics = null;
        bitmap?.Dispose();
        bitmap = null;
        if (memDc != 0 && oldBitmap != 0) { SelectObject(memDc, oldBitmap); oldBitmap = 0; }
        if (dib != 0) { DeleteObject(dib); dib = 0; }
        if (memDc != 0) { DeleteDC(memDc); memDc = 0; }
        bits = 0;
        bufferSize = 0;
    }

    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == WmNcHitTest) return HtTransparent;
        if (message == WmMouseActivate) return MaNoActivate;
        return DefWindowProcW(window, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        fill.Dispose();
        halo.Dispose();
        outline.Dispose();
        ring.Dispose();
        ReleaseBuffer();
        if (hwnd != 0) { DestroyWindow(hwnd); hwnd = 0; }
        UnregisterClassW(className, instance);
        GC.KeepAlive(wndProc);
    }

    private delegate nint WndProcDelegate(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public nint WndProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapInfoHeader Header; public uint Colors; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? moduleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string className, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint window, nint dstDc, ref NativeWindows.Point dstPos, ref NativeSize dstSize,
        nint srcDc, ref NativeWindows.Point srcPos, uint colorKey, ref BlendFunction blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
}
