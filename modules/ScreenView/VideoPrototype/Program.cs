using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpsDock.VideoPrototype;

static void Require(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("Pass an absolute path for the synthetic contact sheet.");
var clock = new TestClock();
var input = new byte[RecentVideoFrames.Width * RecentVideoFrames.Height * 4];
var buffer = new RecentVideoFrames(clock);
using(var waiting = buffer.Read()) Require(waiting.State == "waiting", "no capture before first sample");
for (int i = 0; i < 12; ++i)
{
    for (int y = 0; y < 180; ++y)
    for (int x = 0; x < 320; ++x)
    {
        int p = (y * 320 + x) * 4;
        bool car = x >= 18 + i * 22 && x < 48 + i * 22 && y >= 92 && y < 132;
        input[p] = car ? (byte)83 : (byte)(y / 5 + 56);
        input[p+1] = car ? (byte)226 : (byte)(y / 6 + 37);
        input[p+2] = car ? (byte)255 : (byte)(x / 10 + 20);
        input[p+3] = 255;
    }
    clock.Advance(250);
    if (!buffer.Sample(320,180,input)) throw new InvalidOperationException("Motion sample missing.");
    if (buffer.Sample(320,180,input)) throw new InvalidOperationException("Rate limit failed.");
}
clock.Advance(125);
using (var fresh = buffer.Read())
{
    Require(fresh.State == "motion" && fresh.Frames.Length == 8, "eight samples, no backlog");
    Require(fresh.Frames.First().Sequence == 5 && fresh.Frames.Last().Sequence == 12, "latest samples replace old ones");
    Require(fresh.ObservationAge?.TotalMilliseconds == 125 && fresh.Frames.Last().Age.TotalMilliseconds == 125 &&
        fresh.Frames.First().Age.TotalMilliseconds == 1875, "freshness and 1.75 second motion span");
    Require(fresh.Frames.Zip(fresh.Frames.Skip(1)).All(pair => pair.First.Age > pair.Second.Age),
        "ordered timestamps");
    WriteSyntheticSheet(args[0], fresh);
}
clock.Advance(850);
using (var stale = buffer.Read())
    Require(stale.State == "stale" && stale.Frames.Length == 0, "disconnected source returns no old images");
for (int i = 0; i < 12; ++i)
{
    clock.Advance(250);
    if (buffer.Sample(320,180,input)) throw new InvalidOperationException("Duplicate was retained.");
}
using (var still = buffer.Read())
    Require(still.State == "still" && still.Frames.Length == 1 && still.ObservationAge?.TotalMilliseconds == 0,
        "paused image not duplicated, source still live");
buffer.Stop();
Require(!buffer.Sample(320,180,input), "Stop refuses further samples");
using (var stopped = buffer.Read())
    Require(stopped.State == "stopped" && stopped.Frames.Length == 0, "Stop clears archive-free buffer");
Console.WriteLine("VIDEO_PROTOTYPE_PASS");

static void WriteSyntheticSheet(string path, RecentVideoFrames.Snapshot fresh)
{
    const int stepW=336,stepH=219;
    using var sheet = new Bitmap(4 * stepW + 16, 2 * stepH + 58);
    using var graphics = Graphics.FromImage(sheet);
    graphics.Clear(Color.FromArgb(21,27,42));
    using var title = new Font("Segoe UI", 18, FontStyle.Bold);
    using var label = new Font("Consolas", 12);
    graphics.DrawString("OpsDock · video preview · newest observation 125 ms", title, Brushes.White, 16, 10);
    for (int i = 0; i < fresh.Frames.Length; ++i)
    {
        var frame = fresh.Frames[i];
        using var bitmap = new Bitmap(320,180,PixelFormat.Format32bppArgb);
        var data=bitmap.LockBits(new Rectangle(0,0,320,180), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(frame.Pixels, 0, data.Scan0, frame.Pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        int x=16+(i%4)*stepW,y=52+(i/4)*stepH;
        graphics.DrawImageUnscaled(bitmap,x,y);
        graphics.DrawString($"#{frame.Sequence:00}  ·  -{frame.Age.TotalMilliseconds:0} ms",label, Brushes.White,x,y+184);
    }
    sheet.Save(path,ImageFormat.Png);
}

internal sealed class TestClock : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => ticks;
    public void Advance(long milliseconds) => ticks += milliseconds;
}