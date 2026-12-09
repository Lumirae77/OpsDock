using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpsDock.ScreenView.Capture;
using Windows.Graphics.Capture;

namespace OpsDock.ScreenView.CaptureChecks;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args.SequenceEqual(["--compare-native-pacing"])) return RunNativePacingComparison();
        if (args.SequenceEqual(["--picker-fixture"])) return RunPickerFixture();
        if (args.SequenceEqual(["--picker-crop-fixture"])) return RunPickerFixture(subregion: true);
        if (args.SequenceEqual(["--consented-hwnd-fixture"])) return RunConsentedHwndFixture();
        if (args.SequenceEqual(["--image-pipe-fixture"])) return RunImagePipeFixture();
        if (args.SequenceEqual(["--verify-window-loopback"])) return RunWindowLoopbackFixture();
        if (args.SequenceEqual(["--verify-bound-window"])) return VerifyBoundWindow();
        if (args.SequenceEqual(["--verify-window-control-grant"])) return VerifyWindowControlGrant();
        if (args.SequenceEqual(["--serve-window-loopback-fixture"])) return ServeWindowLoopbackFixture();
        if (args.SequenceEqual(["--serve-window-loopback-fixture-extended"])) return ServeWindowLoopbackFixture(extended: true);
        if (args.Length != 0) return 2;
        using var target = new Fixture("OpsDock • Тест захвата", Color.Lime);
        int result = 1;
        var firstScreen = Screen.PrimaryScreen ?? throw new InvalidOperationException("No display.");
        Position(target, firstScreen);
        target.Shown += async (_, _) =>
        {
            try { await CheckAsync(target); result = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { target.Close(); Application.ExitThread(); }
        };
        // Keep the dispatcher alive after the test closes the capture source.
        using var context = new ApplicationContext();
        target.Show();
        Application.Run(context);
        return result;
    }

    private static int RunPickerFixture(bool subregion = false)
    {
        string mode = subregion ? "Crop Demo" : "WGC Test";
        using var display = new Fixture($"OpsDock {mode} {Environment.ProcessId}", subregion ? Color.White : Color.Lime)
        {
            ShowInTaskbar = true,
            FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false
        };
        var screen = (subregion ? Screen.AllScreens.FirstOrDefault(x => !x.Primary) : null)
            ?? Screen.PrimaryScreen ?? throw new InvalidOperationException("No display.");
        Position(display, screen);
        int sequence = 0;
        var counter = new Label
        {
            Text = "000", Location = new Point(68, 28), Size = new Size(78, 42),
            TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Consolas", 16, FontStyle.Bold)
        };
        if (subregion) display.Controls.Add(counter);
        using var ticker = new System.Windows.Forms.Timer { Interval = subregion ? 1500 : 2500 };
        var deadline = DateTime.UtcNow.AddMinutes(6);
        ticker.Tick += (_, _) =>
        {
            if (DateTime.UtcNow >= deadline) { display.Close(); return; }
            if (subregion) counter.Text = (++sequence).ToString("000");
            else display.BackColor = display.BackColor == Color.Lime ? Color.Blue : Color.Lime;
        };
        ticker.Start();
        Application.Run(display);
        return 0;
    }

    // Focused, explicit consent diagnostic. Never examines another window.
    private static int RunConsentedHwndFixture()
    {
        using var owner = new Form
        {
            Text = $"OpsDock • Точная привязка {Environment.ProcessId}",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(480, 150),
            FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false
        };
        var allow = new Button { Text = "Разрешить один кадр этого тестового окна", Dock = DockStyle.Top, Height = 46 };
        var status = new Label { Text = "Захват не запущен. Чужие окна не проверяются.", Dock = DockStyle.Bottom, Height = 56 };
        owner.Controls.Add(status);
        owner.Controls.Add(allow);
        using var lifetime = new CancellationTokenSource();
        owner.FormClosed += (_, _) => lifetime.Cancel();
        using var expiry = new System.Windows.Forms.Timer { Interval = 360_000 };
        expiry.Tick += (_, _) => owner.Close();
        expiry.Start();
        allow.Click += async (_, _) =>
        {
            if (owner.Handle != GetForegroundWindow() || !owner.ContainsFocus)
            { status.Text = "Сначала активируйте это окно."; return; }
            allow.Enabled = false;
            string result;
            try
            {
                using var item = FixtureItem(owner);
                var pixels = await item.ReadAsync(lifetime.Token);
                if (pixels is null) result = "NO_FRAME";
                else
                {
                    try { result = $"FRAME_OK {pixels.Width}x{pixels.Height}"; }
                    finally { CryptographicOperations.ZeroMemory(pixels.Bgra); }
                }
            }
            catch (Exception ex) { result = $"WINDOWS_ERROR 0x{ex.HResult:X8}"; }
            if (owner.IsDisposed) return;
            status.Text = result;
            Console.WriteLine(result);
            allow.Enabled = true;
        };
        Application.Run(owner);
        return 0;
    }

    // This fixture is the only mode that emits an image to stdout. Never point it at user windows.
    private static int RunImagePipeFixture()
    {
        using var owner = new Form
        {
            Text = $"OpsDock Picture Test {Environment.ProcessId}",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(253, 132),
            FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false,
            BackColor = Color.White
        };
        var code = new Label
        {
            Text = RandomNumberGenerator.GetInt32(1000, 10000).ToString(),
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 29, FontStyle.Bold), ForeColor = Color.Black
        };
        var allow = new Button { Text = "Разрешить тестовый кадр", Dock = DockStyle.Bottom, Height = 32 };
        owner.Controls.Add(code); owner.Controls.Add(allow);
        using var lifetime = new CancellationTokenSource();
        owner.FormClosed += (_, _) => lifetime.Cancel();
        using var expiry = new System.Windows.Forms.Timer { Interval = 360_000 };
        expiry.Tick += (_, _) => owner.Close();
        expiry.Start();
        allow.Click += async (_, _) =>
        {
            if (owner.Handle != GetForegroundWindow() || !owner.ContainsFocus) return;
            allow.Enabled = false;
            try
            {
                var token = lifetime.Token;
                using var item = FixtureItem(owner);
                using var view = new ViewSession(TimeSpan.FromSeconds(20));
                await using var reader = await view.ConnectLocalReaderAsync(token);
                await Task.Delay(180, token); // let the disabled button finish painting
                var first = await item.ReadAsync(token) ?? throw new InvalidOperationException("No first frame");
                if (!view.Publish(first.Width, first.Height, first.Bgra))
                    throw new InvalidOperationException("First frame was not published");
                using var frame = await reader.ReadLatestAsync(0, token) ?? throw new InvalidOperationException("No image payload");
                var same = await item.ReadAsync(token) ?? throw new InvalidOperationException("No second sample");
                bool duplicateSent = view.Publish(same.Width, same.Height, same.Bgra);
                using var duplicate = await reader.ReadLatestAsync(frame.Version, token);
                Console.WriteLine($"DUPLICATE_SENT={duplicateSent || duplicate != null}");
                if (duplicateSent || duplicate != null) throw new InvalidOperationException("Static fixture changed");
                var payload = EncodeFixturePng(frame);
                try { Console.WriteLine("OPSDOCK_FIXTURE_IMAGE=" + Convert.ToBase64String(payload)); }
                finally { CryptographicOperations.ZeroMemory(payload); }
                view.Stop("fixture_test_stop");
                try
                {
                    using var unexpected = await reader.ReadLatestAsync(0, token);
                    throw new InvalidOperationException("Stopped channel still responded");
                }
                catch (IOException) { Console.WriteLine("AFTER_STOP=denied"); }
                allow.Text = "Тест завершён";
            }
            catch (Exception ex) { Console.WriteLine($"FIXTURE_FAILURE=0x{ex.HResult:X8} {ex.Message}"); allow.Text = "Тест остановлен"; }
        };
        Application.Run(owner);
        return 0;
    }

    private static byte[] EncodeFixturePng(ReceivedFrame frame)
    {
        if (frame.Width > 800 || frame.Height > 500) throw new InvalidOperationException("Unexpected fixture size");
        using var bitmap = new Bitmap(frame.Width, frame.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            int pitch = checked(frame.Width * 4);
            for (int y = 0; y < frame.Height; y++)
                Marshal.Copy(frame.Pixels, y * pitch, bits.Scan0 + y * bits.Stride, pitch);
        }
        finally { bitmap.UnlockBits(bits); }
        using var buffer = new MemoryStream();
        try { bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Png); return buffer.ToArray(); }
        finally { CryptographicOperations.ZeroMemory(buffer.GetBuffer()); }
    }

    private static async Task CheckAsync(Fixture target)
    {
        using var selection = FixtureItem(target);
        var revoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        selection.Closed += (_, _) => revoked.TrySetResult();
        var displays = Screen.AllScreens.OrderByDescending(s => s.Primary).ToArray();
        if (displays.Length < 2) throw new InvalidOperationException("Two screens required by this check.");
        foreach (var screen in displays.Take(2))
        {
            Position(target, screen);
            target.BackColor = Color.Lime;
            target.Refresh();
            await Task.Delay(280);
            if (Screen.FromHandle(target.Handle).DeviceName != screen.DeviceName)
                throw new InvalidOperationException("The test window did not move to the requested screen.");
            await RequireColor(selection, Color.Lime);
            target.BackColor = Color.Blue;
            target.Refresh();
            await RequireColor(selection, Color.Blue);
            Console.WriteLine($"PASS target pixels changed on {screen.DeviceName} ({screen.Bounds.Width}x{screen.Bounds.Height}).");
        }
        await CheckDelivery(target, selection);

        using (var cover = new Fixture("OpsDock • Перекрытие", Color.Red))
        {
            cover.Bounds = target.Bounds;
            cover.TopMost = true;
            cover.Show();
            await Task.Delay(220);
            if (WindowFromPoint(new Point(target.Left + target.Width / 2, target.Top + target.Height / 2)) != cover.Handle)
                throw new InvalidOperationException("Could not verify overlap with the synthetic covering window.");
            target.BackColor = Color.Yellow;
            target.Refresh();
            await RequireColor(selection, Color.Yellow);
            Console.WriteLine("PASS fully occluded synthetic target supplied its new yellow pixels.");
        }

        const int showMinimizedWithoutActivation = 7;
        ShowWindow(target.Handle, showMinimizedWithoutActivation);
        await Task.Delay(250);
        if (!IsIconic(target.Handle)) throw new InvalidOperationException("The synthetic target is not minimized.");
        target.BackColor = Color.Magenta;
        target.Refresh();
        var minimized = await selection.ReadAsync(CancellationToken.None);
        if (minimized == null) Console.WriteLine("MINIMIZED: no readable WGC frame.");
        else
        {
            try
            {
                var sample = Center(minimized);
                var result = sample.ToArgb() == Color.Magenta.ToArgb() ? "new target content" :
                    sample.ToArgb() == Color.Yellow.ToArgb() ? "previous rendered target content" : "placeholder";
                Console.WriteLine($"MINIMIZED: WGC returned {result} ({minimized.Width}x{minimized.Height}).");
            }
            finally { CryptographicOperations.ZeroMemory(minimized.Bgra); }
        }
        target.Close();
        await revoked.Task.WaitAsync(TimeSpan.FromSeconds(4));
        if (!selection.IsClosed) throw new InvalidOperationException("WGC item did not revoke.");
        try { await selection.ReadAsync(CancellationToken.None); throw new InvalidOperationException("Read accepted after close."); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS source close revoked capture.");
    }

    private static async Task CheckDelivery(Fixture target, CaptureSelection selection)
    {
        using var session = new ViewSession(TimeSpan.FromSeconds(30));
        await using var receiver = await session.ConnectLocalReaderAsync();
        long version = 0;
        foreach (var expected in new[] { Color.Lime, Color.Blue })
        {
            target.BackColor = expected;
            target.Refresh();
            await Task.Delay(150);
            var sample = await selection.ReadAsync(CancellationToken.None)
                ?? throw new InvalidOperationException("WGC did not supply the changed frame.");
            if (!session.Publish(sample.Width, sample.Height, sample.Bgra))
                throw new InvalidOperationException("Changed frame was discarded.");
            using (var received = await receiver.ReadLatestAsync(version)
                ?? throw new InvalidOperationException("The pipe returned no changed frame."))
            {
                if (received.Version <= version || Center(new CapturePixels(received.Width, received.Height, received.Pixels)) != Color.FromArgb(expected.R, expected.G, expected.B))
                    throw new InvalidOperationException("The receiver did not see the expected new color.");
                version = received.Version;
            }
            var unchanged = await selection.ReadAsync(CancellationToken.None)
                ?? throw new InvalidOperationException("WGC did not supply the static fixture.");
            if (session.Publish(unchanged.Width, unchanged.Height, unchanged.Bgra))
                throw new InvalidOperationException("A duplicate frame was published.");
            using var duplicate = await receiver.ReadLatestAsync(version);
            if (duplicate != null || !receiver.HasFrame)
                throw new InvalidOperationException("Unchanged pixels were delivered twice.");
        }
        session.Stop("test_stop");
        bool readable = false;
        session.WithLatest((_, _, _, _) => readable = true);
        if (readable) throw new InvalidOperationException("A source frame survived Stop.");
        try
        {
            using var stale = await receiver.ReadLatestAsync(0);
            throw new InvalidOperationException("The receiver retained access after Stop.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        Console.WriteLine("PASS authorized pipe client saw two changed WGC frames; static frames discarded; Stop cleared pixels and revoked the client.");
    }

    private static async Task RequireColor(CaptureSelection selection, Color color)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var before = GetForegroundWindow();
            var frame = await selection.ReadAsync(CancellationToken.None);
            if (frame is not null)
            {
                try
                {
                    if (Center(frame).ToArgb() == color.ToArgb())
                    {
                        if (before != GetForegroundWindow()) throw new InvalidOperationException("Foreground changed during pixel capture.");
                        return;
                    }
                }
                finally { CryptographicOperations.ZeroMemory(frame.Bgra); }
            }
            await Task.Delay(150);
        }
        throw new InvalidOperationException($"New {color.Name} test pixels were not observed.");
    }

    private static Color Center(CapturePixels frame)
    {
        var offset = frame.Width * 4 * (frame.Height / 2) + 4 * (frame.Width / 2);
        return Color.FromArgb(frame.Bgra[offset+2], frame.Bgra[offset+1], frame.Bgra[offset]);
    }

    private static void Position(Form fixture, Screen screen)
    {
        var area = screen.WorkingArea;
        fixture.Bounds = new Rectangle(area.Right - 260, area.Bottom - 170, 230, 130);
    }

    // Test-only interop. The only possible argument is a Fixture created in this process.
    private static CaptureSelection FixtureItem(Form fixture, bool preferNativePacing = true)
    {
        GetWindowThreadProcessId(fixture.Handle, out var pid);
        if (pid != Environment.ProcessId) throw new InvalidOperationException("Fixture belongs to another process.");
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        Guid iid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var abi = interop.CreateForWindow(fixture.Handle, in iid);
        try { return new CaptureSelection(GraphicsCaptureItem.FromAbi(abi), preferNativePacing: preferNativePacing); }
        finally { Marshal.Release(abi); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);

    private sealed class Fixture : Form
    {
        internal Fixture(string title, Color fill)
        {
            Text = title;
            BackColor = fill;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var options = base.CreateParams;
                options.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return options;
            }
        }
    }
}
