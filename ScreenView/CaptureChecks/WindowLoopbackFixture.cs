using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows.Forms;
using OpsDock.ScreenView.Capture;

namespace OpsDock.ScreenView.CaptureChecks;

internal static partial class Program
{
    private static int ServeWindowLoopbackFixture(bool extended = false)
    {
        using var target = new Fixture("OpsDock • Тест передачи кадров", Color.Lime);
        var screen = Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? Screen.PrimaryScreen;
        if (screen is null) return 2;
        Position(target, screen);
        int result = 1;
        var duration = TimeSpan.FromMinutes(extended ? 30 : 8);
        using var lifetime = new CancellationTokenSource(duration);
        using var context = new ApplicationContext();
        target.FormClosed += (_, _) => lifetime.Cancel();
        target.Shown += async (_, _) =>
        {
            try
            {
                var token = lifetime.Token;
                using var selection = FixtureItem(target);
                selection.Closed += (_, _) => lifetime.Cancel();
                using var session = new ViewSession(duration);
                await using var reader = await session.ConnectLocalReaderAsync(token);
                await using var host = new LoopbackFrameHost(new FrameTool(reader), token);
                var colors = new[] { Color.Lime, Color.Blue, Color.Yellow };
                int tick = 0;
                bool announced = false;
                while (!token.IsCancellationRequested)
                {
                    var color = colors[(tick / 4) % colors.Length];
                    if (target.BackColor != color) { target.BackColor = color; target.Refresh(); }
                    await Task.Delay(500, token);
                    var sample = await selection.ReadAsync(token);
                    if (sample is not null)
                    {
                        bool firstOrChanged = session.Publish(sample.Width, sample.Height, sample.Bgra);
                        if (!announced && firstOrChanged)
                        {
                            Console.WriteLine("OPSDOCK_QA_FRAME_URI=" + new Uri(host.BaseUri, "0.png"));
                            announced = true;
                        }
                    }
                    tick++;
                }
                result = 0;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { result = 0; }
            catch (Exception ex) { Console.Error.WriteLine("WGC_QA_UNAVAILABLE " + ex.GetType().Name); }
            finally { if (!target.IsDisposed) target.Close(); Application.ExitThread(); }
        };
        target.Show();
        Application.Run(context);
        return result;
    }


    private static int VerifyBoundWindow()
    {
        using var target = new Fixture("OpsDock • Тест идентичности окна", Color.Lime);
        var screen = Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? Screen.PrimaryScreen;
        if (screen is null) return 2;
        Position(target, screen);
        int result = 1;
        using var context = new ApplicationContext();
        target.Shown += async (_, _) =>
        {
            try
            {
                var identity = BoundWindowIdentity.Read(target.Handle)
                    ?? throw new InvalidOperationException("Test window identity unavailable");
                if (identity.Pid != Environment.ProcessId) throw new InvalidOperationException("Not a fixture");
                try
                {
                    using var forbidden = BoundWindowCapture.OpenAfterConsent(identity, () => false);
                    throw new InvalidOperationException("Capture opened without consent");
                }
                catch (UnauthorizedAccessException) { }
                try
                {
                    using var stale = BoundWindowCapture.OpenAfterConsent(identity with { StartTimeUtcTicks = identity.StartTimeUtcTicks + 1 }, () => true);
                    throw new InvalidOperationException("Capture opened with wrong process birth");
                }
                catch (UnauthorizedAccessException) { }
                bool consent = true;
                using var capture = BoundWindowCapture.OpenAfterConsent(identity, () => consent);
                await RequireColor(capture, Color.Lime);
                if (capture.IssueControlGrant(false, () => true) is not null)
                    throw new InvalidOperationException("Screen sharing enabled control without separate consent");
                using var ordinaryPickerSelection = FixtureItem(target);
                if (ordinaryPickerSelection.IssueControlGrant(true, () => true) is not null)
                    throw new InvalidOperationException("An unbound picker item granted window control");
                bool currentSession = true;
                using var granted = capture.IssueControlGrant(true, () => currentSession)
                    ?? throw new InvalidOperationException("Bound capture could not grant control");
                if (!granted.Allows(identity)) throw new InvalidOperationException("Valid control was refused");
                currentSession = false;
                if (granted.Allows(identity) || capture.IssueControlGrant(true, () => currentSession) is not null)
                    throw new InvalidOperationException("Stopped sharing granted control");
                currentSession = true;
                if (granted.Allows(identity)) throw new InvalidOperationException("Revoked grant revived");
                using var secondGrant = capture.IssueControlGrant(true, () => currentSession)
                    ?? throw new InvalidOperationException("New explicit grant was refused");
                consent = false;
                if (secondGrant.Allows(identity)) throw new InvalidOperationException("Revoked capture left control active");
                Console.WriteLine("PASS separate control permission; unbound picker, closed session and revoked capture rejected.");
                if (await capture.ReadAsync(CancellationToken.None) is not null)
                    throw new InvalidOperationException("Frame emitted after consent revoked");
                Console.WriteLine("PASS exact HWND and process birth; absent or revoked consent refused.");
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("BOUND_FIXTURE_FAILED: " + ex.GetType().Name); }
            finally { target.Close(); Application.ExitThread(); }
        };
        target.Show();
        Application.Run(context);
        return result;
    }

    private static int RunWindowLoopbackFixture()
    {
        using var target = new Fixture("OpsDock • Тест потока", Color.Lime);
        var screen = Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? Screen.PrimaryScreen;
        if (screen is null) return 2;
        Position(target, screen);
        int result = 1;
        using var context = new ApplicationContext();
        target.Shown += async (_, _) =>
        {
            try
            {
                using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                var token = lifetime.Token;
                using var selection = FixtureItem(target);
                using var session = new ViewSession(TimeSpan.FromSeconds(18));
                await using var reader = await session.ConnectLocalReaderAsync(token);
                await using var host = new LoopbackFrameHost(new FrameTool(reader), token);
                using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
                long version = 0;
                foreach (var color in new[] { Color.Lime, Color.Blue, Color.Yellow })
                {
                    target.BackColor = color;
                    target.Refresh();
                    await Task.Delay(500, token);
                    var sample = await selection.ReadAsync(token) ?? throw new InvalidOperationException("No WGC fixture sample");
                    if (!session.Publish(sample.Width, sample.Height, sample.Bgra))
                        throw new InvalidOperationException("Changed WGC sample not published");
                    // Always request the full frame in this diagnostic, independent of cropped transport.
                    using var response = await http.GetAsync(new Uri(host.BaseUri, "0.png"), token);
                    response.EnsureSuccessStatusCode();
                    long received = long.Parse(response.Headers.GetValues("X-OpsDock-Frame").Single(), CultureInfo.InvariantCulture);
                    using var stream = await response.Content.ReadAsStreamAsync(token);
                    using var png = new Bitmap(stream);
                    if (received <= version || png.GetPixel(png.Width / 2, png.Height / 2).ToArgb() != color.ToArgb())
                        throw new InvalidOperationException("Wrong WGC fixture version or PNG center");
                    version = received;
                    var same = await selection.ReadAsync(token) ?? throw new InvalidOperationException("No static WGC fixture sample");
                    if (session.Publish(same.Width, same.Height, same.Bgra))
                        throw new InvalidOperationException("Duplicate sample was published");
                    using var duplicate = await http.GetAsync(new Uri(host.BaseUri,
                        version.ToString(CultureInfo.InvariantCulture) + ".png"), token);
                    if (duplicate.StatusCode != HttpStatusCode.NoContent)
                        throw new InvalidOperationException("Duplicate sample was sent");
                    Console.WriteLine($"PASS fixture {color.Name}: PNG {png.Width}x{png.Height}, version {version}; static sample skipped.");
                }
                session.Stop("fixture_test_stop");
                using var closed = await http.GetAsync(new Uri(host.BaseUri, "0.png"), token);
                if (closed.StatusCode != HttpStatusCode.Gone) throw new InvalidOperationException("Stopped session still accessible");
                Console.WriteLine("PASS Stop denied further access. No image bytes recorded by the fixture.");
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine($"WINDOW_LOOPBACK_FAILURE {ex.GetType().Name}: {ex.Message}"); }
            finally { target.Close(); Application.ExitThread(); }
        };
        target.Show();
        Application.Run(context);
        return result;
    }
}
