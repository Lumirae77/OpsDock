using System.Security.Cryptography;

namespace OpsDock.VideoPrototype;

// One explicitly selected, read-only view session owns this buffer. No files,
// network, audio, user input, or access beyond pixels supplied by its caller.
internal sealed class RecentVideoFrames(TimeProvider clock)
{
    internal const int Width = 320, Height = 180, Capacity = 8;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan History = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan LostAfter = TimeSpan.FromMilliseconds(850);
    private readonly object gate = new();
    private readonly Queue<Frame> frames = new();
    private long? lastTick;
    private bool stopped;
    private int sequence;

    internal bool Sample(int width, int height, ReadOnlySpan<byte> bgra)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 64_000_000 ||
            (long)width * height * 4 != bgra.Length) throw new ArgumentException("Expected dense BGRA32.");
        lock (gate)
        {
            long now = clock.GetTimestamp();
            if (stopped || lastTick is { } prev && clock.GetElapsedTime(prev, now) < Interval) return false;
            lastTick = now;
            Trim(now);
            var thumbnail = Reduce(width, height, bgra);
            if (frames.Count > 0 && thumbnail.AsSpan().SequenceEqual(frames.Last().Pixels))
            {
                CryptographicOperations.ZeroMemory(thumbnail);
                return false;
            }
            if (frames.Count == Capacity) ClearOldest();
            frames.Enqueue(new(++sequence, now, thumbnail));
            return true;
        }
    }

    internal void ObserveUnchanged()
    {
        lock (gate) if (!stopped && frames.Count > 0) lastTick = clock.GetTimestamp();
    }

    internal void Clear()
    {
        lock (gate)
        {
            lastTick = null;
            while (frames.Count > 0) ClearOldest();
        }
    }

    internal Snapshot Read()
    {
        lock (gate)
        {
            if (stopped) return new("stopped", null, []);
            if (lastTick is not { } last) return new("waiting", null, []);
            long now = clock.GetTimestamp();
            var age = clock.GetElapsedTime(last, now);
            if (age > LostAfter) return new("stale", age, []);
            Trim(now);
            return new(frames.Count == 1 ? "still" : "motion", age,
                frames.Select(frame => new SampledFrame(frame.Sequence,
                    clock.GetElapsedTime(frame.Taken, now), (byte[])frame.Pixels.Clone())).ToArray());
        }
    }

    internal void Stop()
    {
        lock (gate)
        {
            stopped = true;
            lastTick = null;
            while (frames.Count > 0) ClearOldest();
        }
    }

    private void Trim(long now)
    {
        while (frames.Count > 1 && clock.GetElapsedTime(frames.Peek().Taken, now) > History) ClearOldest();
    }

    private void ClearOldest() => CryptographicOperations.ZeroMemory(frames.Dequeue().Pixels);

    private static byte[] Reduce(int sourceW, int sourceH, ReadOnlySpan<byte> source)
    {
        var result = new byte[Width * Height * 4];
        int w = Math.Max(1, Math.Min(Width, (int)((long)sourceW * Height / sourceH)));
        int h = Math.Max(1, Math.Min(Height, (int)((long)sourceH * Width / sourceW)));
        int left = (Width - w) / 2, top = (Height - h) / 2;
        for (int y = 0; y < Height; ++y)
        for (int x = 0; x < Width; ++x)
        {
            int dest = (y * Width + x) * 4;
            if (x >= left && x < left + w && y >= top && y < top + h)
            {
                int sx = (int)(((long)(x-left) * sourceW + sourceW/2) / w);
                int sy = (int)(((long)(y-top) * sourceH + sourceH/2) / h);
                int src = (sy * sourceW + sx) * 4;
                source.Slice(src, 3).CopyTo(result.AsSpan(dest, 3));
            }
            result[dest + 3] = 255;
        }
        return result;
    }

    private sealed record Frame(int Sequence, long Taken, byte[] Pixels);
    internal sealed record SampledFrame(int Sequence, TimeSpan Age, byte[] Pixels);
    internal sealed record Snapshot(string State, TimeSpan? ObservationAge, SampledFrame[] Frames) : IDisposable
    {
        public void Dispose()
        {
            foreach (var frame in Frames) CryptographicOperations.ZeroMemory(frame.Pixels);
        }
    }
}