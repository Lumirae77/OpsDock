using System.Diagnostics;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;
using Draw = System.Drawing;
using Media = System.Windows.Media;

namespace OpsDock.App.Services;

internal sealed class ConsumerTrayRenderer : Forms.ToolStripProfessionalRenderer
{
    private readonly Dictionary<Forms.ToolStripItem,double> hover = new();
    private Action? wake;
    internal double Highlight(Forms.ToolStripItem item) => hover.TryGetValue(item, out var value) ? value : 0;
    internal Draw.Color TextColor => Brush("PrimaryTextBrush", Draw.Color.WhiteSmoke);
    internal Draw.Color SurfaceColor => Brush("PanelBackgroundBrush", Draw.Color.FromArgb(20,25,32));

    private static Draw.Color Brush(string key, Draw.Color otherwise)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is not Media.SolidColorBrush brush) return otherwise;
        return Draw.Color.FromArgb(brush.Color.R, brush.Color.G, brush.Color.B);
    }

    private static bool MotionAllowed() => System.Windows.SystemParameters.ClientAreaAnimation &&
        !System.Windows.SystemParameters.HighContrast;

    internal static void AttachMotion(Forms.ContextMenuStrip menu)
    {
        var clock = new Forms.Timer { Interval = 16 };
        long opened = 0, sampled = 0;
        bool fading = false;
        menu.Opening += (_, _) =>
        {
            clock.Stop();
            fading = MotionAllowed() && menu.Renderer is ConsumerTrayRenderer;
            menu.AllowTransparency = fading;
            if (fading) menu.Opacity = .74;
        };
        menu.Opened += (_, _) =>
        {
            UpdateShape();
            if (menu.Renderer is ConsumerTrayRenderer renderer)
            {
                renderer.hover.Clear();
                renderer.wake = Wake;
            }
            opened = sampled = Stopwatch.GetTimestamp();
            if (fading) clock.Start();
        };
        menu.SizeChanged += (_, _) => UpdateShape();
        menu.MouseMove += (_, _) => Wake();
        menu.MouseEnter += (_, _) => Wake();
        menu.MouseLeave += (_, _) => Wake();
        menu.KeyDown += (_, _) => Wake();
        menu.Closed += (_, _) =>
        {
            clock.Stop();
            fading = false;
            if (menu.AllowTransparency) menu.Opacity = 1;
        };
        menu.Disposed += (_, _) => clock.Dispose();
        clock.Tick += (_, _) =>
        {
            if (!menu.Visible || menu.Renderer is not ConsumerTrayRenderer renderer)
            {
                clock.Stop();
                return;
            }
            if (!MotionAllowed())
            {
                if (menu.AllowTransparency) menu.Opacity = 1;
                renderer.hover.Clear();
                menu.Invalidate();
                clock.Stop();
                return;
            }
            var now = Stopwatch.GetTimestamp();
            var dt = Math.Clamp(Stopwatch.GetElapsedTime(sampled, now).TotalMilliseconds, 0, 60);
            sampled = now;
            if (fading)
            {
                var t = Math.Clamp(Stopwatch.GetElapsedTime(opened, now).TotalMilliseconds / 175, 0, 1);
                menu.Opacity = .74 + .26 * (.5 - .5 * Math.Cos(Math.PI * t));
                fading = t < 1;
            }

            bool animating = false;
            foreach (Forms.ToolStripItem item in menu.Items)
            {
                if (item is not Forms.ToolStripMenuItem) continue;
                renderer.hover.TryGetValue(item, out var shown);
                double desired = item.Selected && item.Enabled ? 1 : 0;
                if (Math.Abs(desired - shown) < .02)
                {
                    if (shown != desired) { renderer.hover[item] = desired; menu.Invalidate(item.Bounds); }
                    continue;
                }
                renderer.hover[item] = shown + (desired - shown) * (1 - Math.Exp(-dt / 39));
                menu.Invalidate(item.Bounds);
                animating = true;
            }
            if (!fading && !animating) clock.Stop();
        };

        void Wake()
        {
            if (!menu.Visible || !MotionAllowed() || clock.Enabled) return;
            sampled = Stopwatch.GetTimestamp();
            clock.Start();
        }

        void UpdateShape()
        {
            var rect = menu.ClientRectangle;
            if (!menu.IsHandleCreated || rect.Width < 2 || rect.Height < 2) return;
            var old = menu.Region;
            if (System.Windows.SystemParameters.HighContrast || menu.Renderer is not ConsumerTrayRenderer)
                menu.Region = null;
            else
            {
                using var shape = Rounded(rect, 16f * menu.DeviceDpi / 96f);
                menu.Region = new Draw.Region(shape);
            }
            if (!ReferenceEquals(old, menu.Region)) old?.Dispose();
        }
    }

    internal static Draw.Bitmap FluentGlyph(string glyph, Draw.Color color)
    {
        var bitmap = new Draw.Bitmap(20,20,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var graphics = Draw.Graphics.FromImage(bitmap);
        using var font = new Draw.Font(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)
            ? "Segoe Fluent Icons" : "Segoe MDL2 Assets",15,Draw.GraphicsUnit.Pixel);
        using var brush = new Draw.SolidBrush(color);
        using var layout = new Draw.StringFormat { Alignment = Draw.StringAlignment.Center,
            LineAlignment = Draw.StringAlignment.Center };
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(glyph,font,brush,new Draw.RectangleF(0,0,20,20),layout);
        return bitmap;
    }

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        var box = e.ToolStrip.ClientRectangle;
        if (box.Width < 1 || box.Height < 1) return;
        var back = SurfaceColor;
        var light = back.GetBrightness() > .52f;
        var accent = Brush("AccentBrush", Draw.Color.DeepSkyBlue);
        var reflected = Mix(Mix(back, light ? Draw.Color.White : Draw.Color.FromArgb(110,119,135),
            light ? .64 : .21), accent, .058);
        var lower = Mix(back, light ? Draw.Color.FromArgb(211,219,229) : Draw.Color.FromArgb(8,10,15), .22);
        using var tint = new LinearGradientBrush(box, reflected, lower, 114f);
        tint.InterpolationColors = new ColorBlend
        {
            Positions = new[] { 0f, .52f, 1f },
            Colors = new[] { reflected, back, lower }
        };
        e.Graphics.FillRectangle(tint, box);
    }
    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        var rect = e.ToolStrip.ClientRectangle;
        if (rect.Width < 2 || rect.Height < 2) return;
        rect.Inflate(-1,-1);
        using var path = Rounded(rect, 15f * (e.ToolStrip?.DeviceDpi ?? 96) / 96f);
        using var pen = new Draw.Pen(Mix(SurfaceColor, Brush("BorderBrush", Draw.Color.FromArgb(58,79,103)), .78));
        var previous = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(pen, path);
        var inner = rect;
        inner.Inflate(-1,-1);
        using var rim = Rounded(inner, 14f * (e.ToolStrip?.DeviceDpi ?? 96) / 96f);
        using var shine = new LinearGradientBrush(rect, Draw.Color.FromArgb(68, Draw.Color.White),
            Draw.Color.FromArgb(5, Draw.Color.White), 93f);
        using var rimPen = new Draw.Pen(shine);
        e.Graphics.DrawPath(rimPen, rim);
        e.Graphics.SmoothingMode = previous;
    }

    protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        int pad = Math.Max(5, 6 * (e.ToolStrip?.DeviceDpi ?? 96) / 96);
        using var line = new Draw.Pen(Brush("BorderBrush", Draw.Color.FromArgb(58,79,103)));
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(line, pad + 6, y, Math.Max(pad + 6, e.Item.Width - pad - 6), y);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled) return;
        double strength = MotionAllowed() ? (hover.TryGetValue(e.Item, out var opacity) ? opacity : 0) : (e.Item.Selected ? 1 : 0);
        if (MotionAllowed() && Math.Abs((e.Item.Selected ? 1 : 0) - strength) > .04) wake?.Invoke();
        if (e.Item.Selected) strength = Math.Max(.18, strength);
        if (strength < .01) return;
        var rect = new Draw.Rectangle(1,1,e.Item.Width - 2,e.Item.Height - 2);
        if (rect.Width < 14 || rect.Height < 12) return;
        var accent = Brush("AccentBrush", Draw.Color.DeepSkyBlue);
        var color = Mix(SurfaceColor, e.Item.Name == "TrayQuit" ? Draw.Color.IndianRed : accent, .23);
        if (e.Item.Pressed) color = Mix(color, accent, .13);
        using var fill = new Draw.SolidBrush(Draw.Color.FromArgb((int)(226 * strength), color));
        using var shape = Rounded(rect, 8f * (e.ToolStrip?.DeviceDpi ?? 96) / 96f);
        var previous = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(fill, shape);
        using var gloss = new LinearGradientBrush(rect, Draw.Color.FromArgb((int)(49 * strength), Draw.Color.White),
            Draw.Color.FromArgb(0, Draw.Color.White), 90f);
        using var outline = new Draw.Pen(gloss);
        e.Graphics.DrawPath(outline, shape);
        e.Graphics.SmoothingMode = previous;
    }

    internal static (Draw.Rectangle Icon, Draw.Rectangle Text) RowLayout(Draw.Size size, int dpi, bool heading)
    {
        int Dips(double n) => (int)Math.Round(n * dpi / 96d);
        int iconSize = Dips(17);
        var icon = new Draw.Rectangle(Dips(13), (size.Height - iconSize) / 2, iconSize, iconSize);
        int left = heading ? Dips(15) : Dips(40);
        return (icon, new Draw.Rectangle(left, 0, Math.Max(1, size.Width - left - Dips(13)), size.Height));
    }

    protected override void OnRenderItemImage(Forms.ToolStripItemImageRenderEventArgs e)
    {
        if (e.Image is not { } image) return;
        var (icon, _) = RowLayout(e.Item.Size, e.ToolStrip?.DeviceDpi ?? 96, false);
        var old = e.Graphics.InterpolationMode;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(image, icon);
        e.Graphics.InterpolationMode = old;
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        bool heading = e.Item.Name == "TrayHeading";
        var (_, text) = RowLayout(e.Item.Size, e.ToolStrip?.DeviceDpi ?? 96, heading);
        using var headingFont = heading ? new Draw.Font(e.TextFont ?? Forms.Control.DefaultFont, Draw.FontStyle.Bold) : null;
        var color = heading ? Brush("SecondaryTextBrush", Draw.Color.Gray)
            : e.Item.Enabled ? TextColor : Brush("MutedTextBrush", Draw.Color.Gray);
        var flags = Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter |
            Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.EndEllipsis | Forms.TextFormatFlags.NoPadding;
        flags |= Forms.TextFormatFlags.NoPrefix;
        Forms.TextRenderer.DrawText(e.Graphics, e.Text, headingFont ?? e.TextFont, text, color, flags);
    }
    private static GraphicsPath Rounded(Draw.Rectangle bounds, float radius)
    {
        float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(bounds.Width,bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left,bounds.Top,d,d,180,90);
        path.AddArc(bounds.Right-d,bounds.Top,d,d,270,90);
        path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
        path.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }

    private static Draw.Color Mix(Draw.Color a, Draw.Color b, double weight) =>
        Draw.Color.FromArgb((int)(a.R+(b.R-a.R)*weight),(int)(a.G+(b.G-a.G)*weight),(int)(a.B+(b.B-a.B)*weight));
}