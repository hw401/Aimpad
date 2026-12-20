using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Aimpad.Core;
using Windows.UI.ViewManagement;

namespace Aimpad.App;

internal sealed class WheelOverlay : IDisposable
{
    private readonly SnapRingOverlay surface = new("TextWheel");
    private readonly UISettings colors = new();
    private (WheelVisual, Rectangle, bool, string, bool, Color) last;

    internal static Color Accent(UISettings colors, bool dark)
    {
        var c = colors.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        return Color.FromArgb(c.R, c.G, c.B);
    }

    internal void Update(WheelVisual wheel, nint foreground, Box? editor, bool dual, bool dark)
    {
        if (!wheel.Active)
        {
            surface.Hide();
            last = default;
            return;
        }
        var work = Screen.FromHandle(foreground).WorkingArea;
        Box? validEditor = null;
        if (!wheel.Tutorial && editor is { IsValid: true } b)
        {
            validEditor = b;
            var editorWork = Screen.FromPoint(new Point(
                (int)Math.Clamp(Math.Round(b.Center.X), -1_000_000, 1_000_000),
                (int)Math.Clamp(Math.Round(b.Center.Y), -1_000_000, 1_000_000))).WorkingArea;
            if (b.X < editorWork.Right && b.X + b.Width > editorWork.Left &&
                b.Y < editorWork.Bottom && b.Y + b.Height > editorWork.Top)
                work = editorWork;
        }
        var (width, height) = Dimensions(wheel);
        var scale = Math.Min(Native.DpiScaleAt(new(work.Left + work.Width / 2, work.Top + work.Height / 2)),
            Math.Min((work.Width - 16.0) / width, (work.Height - 16.0) / height));
        if (scale <= 0) return;
        var w = (int)Math.Ceiling(width * scale);
        var h = (int)Math.Ceiling(height * scale);
        int x, y;
        if (wheel.Tutorial)
        {
            x = work.Left + (work.Width - w) / 2;
            y = work.Top + (work.Height - h) / 2;
        }
        else
        {
            // Match the painted disk/footer inset inside the 264x318 bitmap so
            // the gap and edge margin apply to the visible wheel, not its shadow.
            const double padLeft = 16, padTop = 12, padRight = 16, padBottom = 16;
            const double gapDip = 16, marginDip = 16;
            var pos = WheelVisual.Place(
                new(work.Left, work.Top, work.Width, work.Height),
                (width - padLeft - padRight) * scale,
                (height - padTop - padBottom) * scale,
                validEditor, gapDip * scale, marginDip * scale);
            x = (int)Math.Round(pos.X - padLeft * scale);
            y = (int)Math.Round(pos.Y - padTop * scale);
            x = work.Width <= w ? work.Left + (work.Width - w) / 2 : Math.Clamp(x, work.Left, work.Right - w);
            y = work.Height <= h ? work.Top + (work.Height - h) / 2 : Math.Clamp(y, work.Top, work.Bottom - h);
            if (last.Item1.Active && !last.Item1.Tutorial && last.Item2.Width == w && last.Item2.Height == h &&
                Math.Abs(x - last.Item2.X) <= 2 && Math.Abs(y - last.Item2.Y) <= 2)
            {
                x = last.Item2.X;
                y = last.Item2.Y;
            }
        }
        var accent = Accent(colors, dark);
        var key = (wheel, new Rectangle(x, y, w, h), dual, L.CurrentLanguage, dark, accent);
        if (key == last) return;
        last = key;
        surface.Draw(x, y, w, h, g =>
        {
            g.ScaleTransform((float)scale, (float)scale);
            Paint(g, wheel, dual, dark, accent);
        });
    }

    internal static (int Width, int Height) Dimensions(WheelVisual wheel) =>
        wheel.Tutorial ? (704, 500) : (264, 318);

    internal static void Paint(Graphics g, WheelVisual wheel, bool dual, bool dark, Color accent)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var text = dark ? Color.White : Color.FromArgb(26, 26, 26);
        var secondary = dark ? Color.FromArgb(209, 209, 209) : Color.FromArgb(85, 85, 85);
        var surface = dark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(249, 249, 249);
        var raised = dark ? Color.FromArgb(59, 59, 59) : Color.White;
        var footer = dark ? Color.FromArgb(36, 36, 36) : Color.FromArgb(241, 241, 241);
        var contrast = (accent.R * 299 + accent.G * 587 + accent.B * 114) > 145000 ? Color.Black : Color.White;
        using var ink = new SolidBrush(text);
        using var edge = new Pen(Color.FromArgb(dark ? 28 : 32, text));
        using var format = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        void Label(string text, float x, float y, float size, Color color, bool bold = false, bool center = true, float limit = 400)
        {
            using var font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
            format.Alignment = center ? StringAlignment.Center : StringAlignment.Near;
            var width = g.MeasureString(text, font).Width;
            var saved = g.Save();
            g.TranslateTransform(x, y);
            if (width > limit) g.ScaleTransform(limit / width, limit / width);
            ink.Color = color;
            g.DrawString(text, font, ink, PointF.Empty, format);
            g.Restore(saved);
        }
        void Panel(float x, float y, float w, float h, float radius, Color color, bool outline = true)
        {
            using var path = new GraphicsPath();
            var d = radius * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            ink.Color = color;
            g.FillPath(ink, path);
            if (outline) g.DrawPath(edge, path);
        }

        // Per-pixel, non-activating surfaces need their own elevation and edge.
        void Shadow(float x, float y, float w, float h, float r)
        {
            for (var i = 9; i >= 1; i--)
                Panel(x - i, y - i + 3, w + i * 2, h + i * 2, r + i,
                    Color.FromArgb((10 - i) * (dark ? 2 : 1), Color.Black), false);
        }

        var lb = dual ? "L1" : "LB";
        var rb = dual ? "R1" : "RB";
        var confirm = dual ? "✕" : "A";
        if (wheel.Tutorial)
        {
            Shadow(14, 12, 676, 472, 9);
            Panel(14, 12, 676, 472, 9, footer);
            Panel(14, 12, 676, 405, 9, surface, false);
            ink.Color = surface;
            g.FillRectangle(ink, 14, 405, 676, 12);
            g.DrawLine(edge, 14, 417, 690, 417);

            Label(L.Get("WheelTitle"), 42, 50, 22, text, true, false, 342);
            Label(L.Format("WheelAim", dual ? "R3" : "RS"), 42, 85, 15, secondary, false, false, 350);
            void Row(int index, string buttons, string action)
            {
                int y = 126 + 37 * index;
                Panel(42, y - 13, 84, 26, 4, raised);
                Label(buttons, 84, y, dual && index is 2 or 4 or 5 or 7 ? 18 : 14, text, true);
                Label(L.Get(action), 142, y, 14, text, false, false, 247);
            }
            Row(0, lb + " / " + rb, "WheelPage");
            Row(1, dual ? "L  /  ✚" : "LS  /  ✚", "WheelCaret");
            Row(2, dual ? "□" : "X", "WheelErase");
            Row(3, dual ? "L2 / R2" : "LT / RT", "WheelCandidate");
            Row(4, confirm, "WheelConfirm");
            Row(5, dual ? "△" : "Y", "WheelShift");
            Row(6, dual ? "L3" : "LS", "WheelCaps");
            Row(7, dual ? "○" : "B", "WheelClose");
            Label(L.Get("WheelMove"), 42, 450, 14, secondary, false, false, 424);
            Panel(498, 433, 166, 34, 5, accent);
            Label(confirm + "    " + L.Get("WheelStart"), 581, 450, 14, contrast, true, true, 150);
            g.TranslateTransform(400, 57);
        }

        g.TranslateTransform(132, 128);
        Shadow(-116, -116, 232, 232, 116);
        // A lightly tinted base separates the floating wheel from the desktop.
        using var disk = new LinearGradientBrush(new Rectangle(-116, -116, 232, 232),
            Color.FromArgb(249, raised), Color.FromArgb(245, surface), 90f);
        g.FillEllipse(disk, -116, -116, 232, 232);
        g.DrawEllipse(edge, -116, -116, 232, 232);
        using var indicator = new Pen(accent, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (int i = 0; i < WheelVisual.Sectors; i++)
        {
            var start = i * 60 - 120;
            var selected = wheel.Sector == i;
            if (selected)
            {
                ink.Color = Color.FromArgb(dark ? 37 : 26, accent);
                g.FillPie(ink, -115, -115, 230, 230, start, 60);
                g.DrawArc(indicator, -112, -112, 224, 224, start + 3, 54);
            }
            var a = start * MathF.PI / 180;
            var dx = MathF.Cos(a);
            var dy = MathF.Sin(a);
            g.DrawLine(edge, 40 * dx, 40 * dy, 109 * dx, 109 * dy);
            a += MathF.PI / 6;
            var symbol = wheel.Symbol(i);
            Label(symbol == ' ' ? "␣" : symbol.ToString(), 77 * MathF.Cos(a), 77 * MathF.Sin(a) - 1,
                27, selected ? accent : text, true);
        }

        ink.Color = footer;
        g.FillEllipse(ink, -36, -36, 72, 72);
        g.DrawEllipse(edge, -36, -36, 72, 72);
        var aimed = wheel.Sector >= 0;
        var angle = (wheel.Sector * 60 - 90) * MathF.PI / 180;
        var x = aimed ? 8 * MathF.Cos(angle) : 0;
        var y = aimed ? 8 * MathF.Sin(angle) : 0;
        ink.Color = aimed ? accent : raised;
        g.FillEllipse(ink, x - 23, y - 23, 46, 46);
        g.DrawEllipse(edge, x - 23, y - 23, 46, 46);
        Label(dual ? "R3" : "RS", x, y, 15, aimed ? contrast : secondary, true);

        Shadow(-108, 132, 216, 42, 8);
        Panel(-108, 132, 216, 42, 8, Color.FromArgb(248, surface));
        Panel(-99, 141, 38, 24, 4, raised);
        Panel(61, 141, 38, 24, 4, raised);
        Label(lb, -80, 153, 13, text, true);
        Label(rb, 80, 153, 13, text, true);
        for (int i = 0; i < WheelVisual.PageCount; i++)
        {
            var cx = (i - 2) * 19;
            if (i == wheel.Page) Panel(cx - 7, 150, 14, 6, 3, accent, false);
            else
            {
                ink.Color = Color.FromArgb(145, secondary);
                g.FillEllipse(ink, cx - 3, 150, 6, 6);
            }
        }
    }

    public void Dispose() => surface.Dispose();
}
