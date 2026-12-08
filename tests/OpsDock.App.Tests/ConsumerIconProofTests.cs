using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerIconProofTests
{
    [Fact]
    public void SmallStatusBadgesRemainDistinctInBothThemes()
    {
        const int stride = 110;
        const int rowHeight = 99;
        var states = Enum.GetValues<ConsumerIconState>();
        var themes = new[] { Color.FromArgb(22,25,30), Color.FromArgb(244,245,245) };
        using var sheet = new Bitmap(states.Length * stride, rowHeight * 2);
        using var painter = Graphics.FromImage(sheet);
        using var labels = new Font("Segoe UI", 9);
        painter.InterpolationMode = InterpolationMode.HighQualityBicubic;
        for (int row = 0; row < themes.Length; row++)
        {
            var back = themes[row];
            var ink = row == 0 ? Color.WhiteSmoke : Color.FromArgb(31,35,42);
            var accent = row == 0 ? Color.FromArgb(251,113,133) : Color.FromArgb(129,105,234);
            using var shade = new SolidBrush(back);
            using var inkBrush = new SolidBrush(ink);
            painter.FillRectangle(shade, 0, row * rowHeight, sheet.Width, rowHeight);
            var signatures = new HashSet<string>();
            for (int i = 0; i < states.Length; i++)
            {
                using var tray = ConsumerStatusIcon.Render(states[i], back, ink, accent);
                using var task = ConsumerStatusIcon.Render(states[i], back, ink, accent, taskbar: true);
                using var trayBitmap = tray.ToBitmap();
                using var taskBitmap = task.ToBitmap();
                using var tiny = new Bitmap(18,18);
                using (var resize = Graphics.FromImage(tiny))
                {
                    resize.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    resize.DrawImage(trayBitmap, new Rectangle(0,0,tiny.Width,tiny.Height));
                }
                using (var mem = new MemoryStream())
                {
                    tiny.Save(mem, ImageFormat.Png);
                    Assert.True(signatures.Add(Convert.ToHexString(SHA256.HashData(mem.ToArray()))));
                }
                int left = i * stride, top = row * rowHeight;
                painter.DrawString(states[i].ToString(), labels, inkBrush, left + 9, top + 8);
                painter.DrawImage(tiny, left + 10, top + 47, 18, 18);
                painter.DrawImage(taskBitmap, left + 42, top + 28, 54, 54);
            }
        }

        if (Environment.GetEnvironmentVariable("OPSDOCK_ICON_TEST_SHEET") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            sheet.Save(path, ImageFormat.Png);
        }
    }
}