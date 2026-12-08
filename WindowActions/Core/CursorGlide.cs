namespace OpsDock.WindowActions;

public static class CursorGlide
{
    public readonly record struct Sample(FramePoint Point, int OffsetMilliseconds);

    // Bounded easing in physical pixels; the input adapter still validates every actual point.
    public static FramePoint At(FramePoint start, FramePoint target, int step, int steps)
    {
        if (steps < 1 || step < 0 || step > steps) throw new ArgumentOutOfRangeException(nameof(step));
        if (step == 0) return start;
        if (step == steps) return target;
        double t = (double)step / steps;
        // Minimum-jerk motion: velocity and acceleration are zero at both ends.
        double e = t * t * t * (10 + t * (-15 + 6 * t));
        return new((int)Math.Round(start.X + ((long)target.X - start.X) * e),
                   (int)Math.Round(start.Y + ((long)target.Y - start.Y) * e));
    }

    public static Sample[] TimedPlan(FramePoint from, FramePoint to)
    {
        if (from == to) return [new(to, 0)];
        double dx = (long)to.X - from.X, dy = (long)to.Y - from.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double longTravelEase = Math.Clamp((distance - 64) * .065, 0, 48);
        int duration = (int)Math.Round(Math.Clamp(45 + 5.2 * Math.Sqrt(distance) + longTravelEase, 60, 293));
        int steps = (duration + 5) / 6;
        var result = new List<Sample>(steps);
        FramePoint previous = from;
        for (int i = 1; i <= steps; i++)
        {
            FramePoint next = At(from, to, i, steps);
            if (next != previous)
                result.Add(new(next, (int)Math.Round((double)i * duration / steps)));
            previous = next;
        }
        // Keep the intended finish time if pixel rounding reaches the target one sample early.
        if (result.Count > 0) result[^1] = new(to, duration);
        return result.ToArray();
    }

    public static FramePoint[] Plan(FramePoint from, FramePoint to, int steps = 8)
    {
        if (steps is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(steps));
        if (from == to) return [to];
        var result = new List<FramePoint>(steps);
        FramePoint previous = from;
        for (int i = 1; i <= steps; i++)
        {
            var next = At(from,to,i,steps);
            if (next != previous) result.Add(next);
            previous = next;
        }
        return result.ToArray();
    }
}
