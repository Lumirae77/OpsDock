#if OPSDOCK_CONSUMER_VALIDATION
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using OpsDock.Infrastructure;

namespace OpsDock.App;

public partial class App
{
    private static async Task VerifyConsumerPerformanceAsync(ShellWindow window)
    {
        var home = window.FindName("ConsumerHome") as System.Windows.FrameworkElement;
        for (int i = 0; i < 40 && home?.IsVisible != true; i++) await Task.Delay(100);
        if (home?.IsVisible != true) throw new InvalidOperationException("Consumer home is not visible.");
        await Task.Delay(350);
        using var process = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew();
        var startCpu = process.TotalProcessorTime;
        var samples = new List<double>();
        var lastFrame = TimeSpan.MinValue;
        var wave = (System.Windows.Shapes.Path)window.FindName("ConsumerNearShine");
                var shape = new List<(double Scale, double Angle, double Position, double Brightness)>();
        var drift = (System.Windows.FrameworkElement)window.FindName("ConsumerHaloNear");
        var movement = new List<System.Windows.Point>();
        var glow = (System.Windows.Controls.Canvas)window.FindName("ConsumerNearGlow");
        if (glow.Children.Count != 12) throw new InvalidOperationException("The glow is not attached to the wave.");
        var glowAnchor = (System.Windows.FrameworkElement)glow.Children[4];
        var glowSamples = new List<(double Y, double Opacity)>();
        var upper = (System.Windows.Shapes.Path)window.FindName("ConsumerFarShine");
        var independent = new List<(double First, double Second, double LowerGloss, double UpperGloss)>();
        void Observe(object? sender, EventArgs args)
        {
            if (args is not RenderingEventArgs frame || frame.RenderingTime == lastFrame) return;
            lastFrame = frame.RenderingTime;
            samples.Add(sw.Elapsed.TotalMilliseconds);
            var curve = (PathGeometry)wave.Data;
            var first = (BezierSegment)curve.Figures[0].Segments[0];
            var second = (BezierSegment)curve.Figures[0].Segments[1];
            var glint = (TranslateTransform)((LinearGradientBrush)wave.Stroke).RelativeTransform;
                        shape.Add((first.Point1.Y, second.Point1.Y - first.Point1.Y, glint.X, wave.Opacity));
            movement.Add(drift.RenderTransform.Transform(new System.Windows.Point()));
            glowSamples.Add((glowAnchor.RenderTransform.Value.OffsetY, glowAnchor.Opacity));
            var upperSegment = (BezierSegment)((PathGeometry)upper.Data).Figures[0].Segments[0];
            var upperGloss = (TranslateTransform)((LinearGradientBrush)upper.Stroke).RelativeTransform;
            independent.Add((first.Point1.Y, upperSegment.Point1.Y, glint.X, upperGloss.X));
        }
        CompositionTarget.Rendering += Observe;
        try { await Task.Delay(3600); }
        finally { CompositionTarget.Rendering -= Observe; }
        var elapsed = sw.Elapsed.TotalMilliseconds;
        var cpu = (process.TotalProcessorTime - startCpu).TotalMilliseconds;
        var deltas = samples.Zip(samples.Skip(1), (a, b) => b - a).Order().ToArray();
        if (deltas.Length < 4) throw new InvalidOperationException("Not enough frames.");
        double Spread(Func<(double Scale, double Angle, double Position, double Brightness), double> select)
            => shape.Max(select) - shape.Min(select);
        var scaleRange = Spread(x => x.Scale);
        var twistRange = Spread(x => x.Angle);
        var positionRange = Spread(x => x.Position);
        var brightnessRange = Spread(x => x.Brightness);
        var driftRange = Math.Max(movement.Max(x => x.X) - movement.Min(x => x.X),
            movement.Max(x => x.Y) - movement.Min(x => x.Y));
        if (scaleRange < 5 || twistRange < 4 || positionRange < .06 || brightnessRange < .12 || driftRange < 2)
            throw new InvalidOperationException("The background is not changing shape, position and brightness.");
        double haloTravel = glowSamples.Max(x => x.Y) - glowSamples.Min(x => x.Y);
        double haloLight = glowSamples.Max(x => x.Opacity) - glowSamples.Min(x => x.Opacity);
        if (haloTravel < 4 || haloLight < .04)
            throw new InvalidOperationException("The blurred glow did not move with the curve and highlight.");
        double opposite = independent.Zip(independent.Skip(1), (a, b) =>
            (b.First - a.First) * (b.Second - a.Second) < 0 ||
            (b.LowerGloss - a.LowerGloss) * (b.UpperGloss - a.UpperGloss) < 0).Count(x => x)
            / (double)(independent.Count - 1);
        if (opposite < .18)
            throw new InvalidOperationException("The upper and lower waves appear to be following the same motion.");
        var metrics = new
        {
            RenderMode = System.Windows.Media.RenderOptions.ProcessRenderMode.ToString(),
            Tier = RenderCapability.Tier >> 16,
            ShapeRange = Math.Round(scaleRange, 3),
            ReflectionTravel = Math.Round(positionRange, 3),
            DriftRange = Math.Round(driftRange, 1),
            HaloTravel = Math.Round(haloTravel, 1),
            DifferentDirectionsShare = Math.Round(opposite, 3),
            HaloLight = Math.Round(haloLight, 3),
            BrightnessRange = Math.Round(brightnessRange, 3),
            FramesPerSecond = Math.Round(1000d * samples.Count / elapsed, 1),
            P95FrameMs = Math.Round(deltas[(int)((deltas.Length - 1) * .95)], 1),
            CpuMsPerSecond = Math.Round(1000d * cpu / elapsed, 1)
        };
        File.WriteAllText(Path.Combine(AppPaths.DataDirectory, "performance-qa.json"), JsonSerializer.Serialize(metrics));
    }
}
#endif