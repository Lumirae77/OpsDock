using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpsDock.Core.Agent;
using Draw = System.Drawing;
using Media = System.Windows.Media;

namespace OpsDock.App.Services;

internal enum ConsumerIconState { Waiting, Starting, Sharing, Working, Disconnected, Fault }

internal static class ConsumerStatusIcon
{
    internal static ConsumerIconState Resolve(ConsumerIconState share, bool working, AgentStatus agent) =>
        share is ConsumerIconState.Fault or ConsumerIconState.Sharing or ConsumerIconState.Starting ? share :
        working || agent is AgentStatus.Starting or AgentStatus.Stopping ? ConsumerIconState.Working :
        agent == AgentStatus.Faulted ? ConsumerIconState.Fault :
        agent == AgentStatus.Stopped ? ConsumerIconState.Disconnected : ConsumerIconState.Waiting;

    internal static string Describe(ConsumerIconState state) => state switch
    {
        ConsumerIconState.Sharing => ConsumerAppearance.Tr("показ экрана", "sharing screen"),
        ConsumerIconState.Starting => ConsumerAppearance.Tr("подключение", "connecting"),
        ConsumerIconState.Working => ConsumerAppearance.Tr("выполнение операции", "working"),
        ConsumerIconState.Disconnected => ConsumerAppearance.Tr("Desktop Commander выключен", "Desktop Commander off"),
        ConsumerIconState.Fault => ConsumerAppearance.Tr("ошибка", "error"),
        _ => ConsumerAppearance.Tr("ожидание", "waiting")
    };

    internal static Draw.Color Resource(string key, Draw.Color otherwise)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is not Media.SolidColorBrush brush) return otherwise;
        return Draw.Color.FromArgb(brush.Color.R,brush.Color.G,brush.Color.B);
    }

    internal static Draw.Icon Render(ConsumerIconState state, Draw.Color background, Draw.Color ink,
        Draw.Color accent, bool taskbar = false)
    {
        int size = taskbar ? 64 : 32;
        using var tile = new Draw.Bitmap(size,size,PixelFormat.Format32bppArgb);
        using var draw = Draw.Graphics.FromImage(tile);
        draw.SmoothingMode = SmoothingMode.AntiAlias;
        draw.Clear(Draw.Color.Transparent);
        draw.ScaleTransform(size / 32f, size / 32f);
        var beforeOrbit = draw.Save();
        if (taskbar)
        {
            draw.TranslateTransform(16, 16);
            draw.ScaleTransform(1.115f, 1.115f);
            draw.TranslateTransform(-16, -16);
        }
        OpsDock.Brand.GlassOrbit.Paint(draw,32,ink,accent,background,rich: true);
        draw.Restore(beforeOrbit);
        draw.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var swatch = state switch
        {
            ConsumerIconState.Sharing => Mix(accent, Draw.Color.FromArgb(17,143,113), .86),
            ConsumerIconState.Fault => Draw.Color.FromArgb(191,42,74),
            ConsumerIconState.Starting => Draw.Color.FromArgb(105,79,171),
            ConsumerIconState.Working => Draw.Color.FromArgb(160,105,19),
            ConsumerIconState.Disconnected => Draw.Color.FromArgb(76,88,108),
            _ => Mix(accent, Draw.Color.FromArgb(33,67,113), .56)
        };
        var cut = draw.Save();
        draw.CompositingMode = CompositingMode.SourceCopy;
        using (var clear = new Draw.SolidBrush(Draw.Color.Transparent))
            draw.FillEllipse(clear, 18.9f,18.9f,13.1f,13.1f);
        draw.Restore(cut);
        var bounds = new Draw.RectangleF(19.8f,19.8f,11.3f,11.3f);
        using var fill = new LinearGradientBrush(bounds,
            Mix(swatch,Draw.Color.White,.15),Mix(swatch,Draw.Color.FromArgb(9,15,32),.34),66f);
        using var edge = new Draw.Pen(Mix(swatch,Draw.Color.FromArgb(18,25,40),.44),.7f);
        using var pen = new Draw.Pen(Draw.Color.White,1.23f) { StartCap=LineCap.Round, EndCap=LineCap.Round };
        draw.FillEllipse(fill,bounds);
        draw.DrawEllipse(edge,bounds);
        switch (state)
        {
            case ConsumerIconState.Sharing:
                draw.DrawRectangle(pen,22.9f,23.1f,5.1f,3.8f);
                break;
            case ConsumerIconState.Fault:
                draw.DrawLine(pen,23.5f,23.5f,27.5f,27.5f);
                draw.DrawLine(pen,27.5f,23.5f,23.5f,27.5f);
                break;
            case ConsumerIconState.Disconnected:
                draw.DrawLine(pen,23,25.5f,28,25.5f);
                break;
            case ConsumerIconState.Starting:
                draw.DrawArc(pen,23,23,5,5,35,255);
                break;
            case ConsumerIconState.Working:
                draw.DrawLines(pen, [new Draw.PointF(25.8f,22.9f), new Draw.PointF(23.7f,25.8f),
                    new Draw.PointF(26.9f,25.8f), new Draw.PointF(25.1f,28.1f)]);
                break;
            default:
                using (var dot = new Draw.SolidBrush(Draw.Color.White)) draw.FillEllipse(dot,24.3f,24.3f,2.4f,2.4f);
                break;
        }
        nint handle = tile.GetHicon();
        try { using var image = Draw.Icon.FromHandle(handle); return (Draw.Icon)image.Clone(); }
        finally { DestroyIcon(handle); }
    }

    private static GraphicsPath Rounded(float x,float y,float width,float height,float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(x,y,d,d,180,90); path.AddArc(x+width-d,y,d,d,270,90);
        path.AddArc(x+width-d,y+height-d,d,d,0,90); path.AddArc(x,y+height-d,d,d,90,90);
        path.CloseFigure(); return path;
    }
    private static Draw.Color Mix(Draw.Color a, Draw.Color b, double t) =>
        Draw.Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
}
