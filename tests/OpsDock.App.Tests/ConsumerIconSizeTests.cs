using System.Drawing;
using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerIconSizeTests
{
    [Fact]
    public void TaskbarUsesLargerMarkWhileTrayStaysAtThirtyTwo()
    {
        using var tray = ConsumerStatusIcon.Render(ConsumerIconState.Waiting, Color.FromArgb(8,9,11), Color.White, Color.MediumPurple);
        using var task = ConsumerStatusIcon.Render(ConsumerIconState.Waiting, Color.FromArgb(8,9,11), Color.White, Color.MediumPurple, taskbar: true);
        using var trayMap = tray.ToBitmap();
        using var taskMap = task.ToBitmap();
        Assert.Equal(32, trayMap.Width);
        Assert.Equal(64, taskMap.Width);
        Assert.True(Coverage(taskMap) > Coverage(trayMap) + .015);

        static double Coverage(Bitmap bitmap)
        {
            int occupied = 0;
            for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).A >= 96) occupied++;
            return occupied / (double)(bitmap.Width * bitmap.Height);
        }
    }
}