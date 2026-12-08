using System.Security.Cryptography;

namespace OpsDock.ScreenView.CaptureChecks;

internal static partial class Program
{
    private static int RunNativePacingComparison()
    {
        using var target = new Fixture("OpsDock Capture Comparison", Color.Red);
        var screen = Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? Screen.PrimaryScreen;
        if (screen is null) return 4;
        Position(target, screen);
        int outcome = 1;
        using var context = new ApplicationContext();
        target.Shown += async (_, _) =>
        {
            try
            {
                foreach (bool modern in new[] { false, true })
                {
                    string mode = modern ? "MODERN" : "BASELINE";
                    target.BackColor = Color.Red;
                    await Task.Delay(180);
                    using var cap = FixtureItem(target, preferNativePacing: modern);
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var token = deadline.Token;
                    await Read();
                    if (modern && !cap.NativePacingActive) throw new InvalidOperationException("Modern pacing is unavailable.");
                    int previousArrivals = cap.NativeArrivals, previousReads = cap.Readbacks;
                    for (int i = 0; i < 6; i++) { await Task.Delay(500, token); await Read(); }
                    Console.WriteLine($"{mode} STILL native={cap.NativeArrivals-previousArrivals} copies={cap.Readbacks-previousReads}");
                    previousArrivals = cap.NativeArrivals;
                    previousReads = cap.Readbacks;
                    int tick = 0;
                    using var paint = new System.Windows.Forms.Timer { Interval = 30 };
                    paint.Tick += (_, _) => target.BackColor = Color.FromArgb(255, ++tick % 255, 24, 180);
                    paint.Start();
                    for (int i = 0; i < 8; i++) { await Task.Delay(500, token); await Read(); }
                    paint.Stop();
                    Console.WriteLine($"{mode} MOTION native={cap.NativeArrivals-previousArrivals} copies={cap.Readbacks-previousReads}");
                    target.BackColor = Color.Lime;
                    bool finalSeen = false;
                    for (int i = 0; i < 4 && !finalSeen; i++) { await Task.Delay(500, token); finalSeen = await Read(); }
                    Console.WriteLine($"{mode} FINAL_CHANGE={finalSeen}");
                    if (!finalSeen) throw new InvalidOperationException("Final visual change missing.");

                    async Task<bool> Read()
                    {
                        var sample = await cap.PollAsync(token);
                        if (sample.Pixels is not { } pixels) return false;
                        try
                        {
                            var at = ((pixels.Height / 2) * pixels.Width + pixels.Width / 2) * 4;
                            return pixels.Bgra[at+1] > 230 && pixels.Bgra[at] < 30 && pixels.Bgra[at+2] < 30;
                        }
                        finally { CryptographicOperations.ZeroMemory(pixels.Bgra); }
                    }
                }
                outcome = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            finally { target.Close(); Application.ExitThread(); }
        };
        target.Show();
        Application.Run(context);
        return outcome;
    }
}
