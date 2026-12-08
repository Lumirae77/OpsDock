using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpsDock.ScreenView;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--verify-region-render"]) return ReceiverWindow.VerifyRegionRender();
        if (args is ["--verify-frame-tool"]) return FrameToolCheck.RunAsync().GetAwaiter().GetResult();
        if (args is ["--verify-loopback-frame-host"]) return LoopbackFrameCheck.RunAsync().GetAwaiter().GetResult();
        bool assistantView = args is ["--assistant-preview"];
        if ((!assistantView && args.Length != 0) || !Console.IsInputRedirected) return 2;
        var app = new Application();
        return app.Run(new ReceiverWindow(Console.OpenStandardInput(), assistantView));
    }
}

internal sealed class ReceiverWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock status = new() { Margin = new Thickness(8) };
    private WriteableBitmap? display;
    private readonly bool assistantView;

    public ReceiverWindow(Stream invitation, bool assistantView)
    {
        this.assistantView = assistantView;
        Title = assistantView ? "OpsDock | Кадр для ассистента" : "OpsDock — локальный получатель";
        Width = 480;
        Height = 330;
        ShowActivated = false;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20, noActivate = 0x08000000;
            SetWindowLongW(handle, extendedStyle, GetWindowLongW(handle, extendedStyle) | noActivate);
        };
        var body = new DockPanel();
        status.Text = "Ожидание кадра";
        DockPanel.SetDock(status, Dock.Bottom);
        body.Children.Add(status);
        body.Children.Add(preview);
        Content = body;
        Loaded += async (_, _) => await WatchAsync(invitation);
        Closed += (_, _) => { lifetime.Cancel(); ClearDisplay(); };
    }

    private async Task WatchAsync(Stream invitation)
    {
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(5));
            await using var reader = await FrameReader.FromInvitationAsync(invitation, handshake.Token);
            long last = 0;
            while (!lifetime.IsCancellationRequested)
            {
                using var frame = await reader.ReadLatestRegionAsync(last, lifetime.Token);
                if (frame != null && assistantView)
                {
                    // This pane exposes only the current tile (or overview), not the reconstructed desktop.
                    if (display == null || display.PixelWidth != frame.Width || display.PixelHeight != frame.Height)
                    {
                        ClearDisplay();
                        display = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                        preview.Source = display;
                    }
                    display.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels,
                        checked(frame.Width * 4), 0, 0);
                    last = frame.Version;
                    status.Text = $"Кадр {last} · {frame.Width} × {frame.Height} · смещение {frame.Region.X}, {frame.Region.Y}" +
                        $" · источник {frame.FrameWidth} × {frame.FrameHeight}";
                }
                else if (frame != null)
                {
                    bool needsCanvas = display == null || display.PixelWidth != frame.FrameWidth ||
                        display.PixelHeight != frame.FrameHeight;
                    if (needsCanvas)
                    {
                        ClearDisplay();
                        if (frame.IsCrop)
                        {
                            last = 0;
                            status.Text = "Запрашиваю полный кадр.";
                            continue;
                        }
                        display = new WriteableBitmap(frame.FrameWidth, frame.FrameHeight, 96, 96, PixelFormats.Bgra32, null);
                        preview.Source = display;
                    }
                    WriteUpdate(display!, frame);
                    last = frame.Version;
                    status.Text = frame.IsCrop
                        ? $"Кадр {last} · обновлена область {frame.Width} × {frame.Height}"
                        : $"Кадр {last} · полный {frame.FrameWidth} × {frame.FrameHeight}";
                }
                else if (!reader.HasFrame)
                {
                    ClearDisplay();
                    last = 0;
                    status.Text = "Кадр недоступен";
                }
                await Task.Delay(250, lifetime.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException
            or InvalidOperationException or UnauthorizedAccessException) { }
        finally
        {
            ClearDisplay();
            invitation.Dispose();
            if (IsVisible) Close();
        }
    }

    private static void WriteUpdate(WriteableBitmap canvas, ReceivedFrame frame) =>
        canvas.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels,
            checked(frame.Width * 4), frame.Region.X, frame.Region.Y);

    // Standalone Windows smoke test; the data is synthetic and no window or screenshot is opened.
    internal static int VerifyRegionRender()
    {
        var canvas = new WriteableBitmap(5, 4, 96, 96, PixelFormats.Bgra32, null);
        byte[] source = Enumerable.Repeat((byte)42, 5 * 4 * 4).ToArray();
        using var full = new ReceivedFrame(1, 5, 4, source);
        WriteUpdate(canvas, full);
        using var crop = new ReceivedFrame(2, 2, 2, Enumerable.Repeat((byte)77, 2 * 2 * 4).ToArray())
        {
            FrameWidth = 5, FrameHeight = 4, Region = new PixelRegion(2, 1, 2, 2)
        };
        WriteUpdate(canvas, crop);
        var actual = new byte[source.Length];
        canvas.CopyPixels(actual, 5 * 4, 0);
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 5; x++)
            {
                byte wanted = x >= 2 && x < 4 && y >= 1 && y < 3 ? (byte)77 : (byte)42;
                for (int channel = 0; channel < 4; channel++)
                    if (actual[(y * 5 + x) * 4 + channel] != wanted) return 1;
            }
        return 0;
    }

    private unsafe void ClearDisplay()
    {
        if (display == null) return;
        display.Lock();
        try
        {
            new Span<byte>((void*)display.BackBuffer, checked(display.BackBufferStride * display.PixelHeight)).Clear();
            display.AddDirtyRect(new Int32Rect(0, 0, display.PixelWidth, display.PixelHeight));
        }
        finally { display.Unlock(); }
        preview.Source = null;
        display = null;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint hwnd, int index, int value);
}
