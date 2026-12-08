using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace OpsDock.App.Services;

internal static class ConsumerMotion
{
    internal readonly record struct WaveTiming(double Shape, double Drift, double Glint, double Brightness, int Direction);

    internal static WaveTiming HomeTiming(double shapeSeconds, bool far) => far
        ? new(shapeSeconds, 32.3, 19.1, 23.9, -1)
        : new(shapeSeconds, 19.7, 13.1, 16.7, 1);

    internal static void Ambient(FrameworkElement host, System.Windows.Shapes.Path shine,
        System.Windows.Shapes.Path fringe, bool on, double seconds, double phase,
        string brushKey = "ConsumerRibbonSheenBrush", System.Windows.Controls.Canvas? glow = null,
        string? glowBrushKey = null)
    {
        if (shine.Tag is not PathGeometry geometry)
        {
            geometry = PathGeometry.CreateFromGeometry(shine.Data).Clone();
            foreach (var figure in geometry.Figures)
            {
                var separated = new PathSegmentCollection();
                foreach (var segment in figure.Segments)
                {
                    if (segment is PolyBezierSegment grouped)
                    {
                        for (int i = 0; i + 2 < grouped.Points.Count; i += 3)
                            separated.Add(new BezierSegment(grouped.Points[i], grouped.Points[i + 1], grouped.Points[i + 2], grouped.IsStroked)
                            { IsSmoothJoin = grouped.IsSmoothJoin });
                    }
                    else separated.Add(segment);
                }
                figure.Segments = separated;
            }
            shine.Data = geometry;
            fringe.Data = geometry;
            shine.Tag = geometry;
        }

        const int steps = 80;
        var timing = glow is null ? new WaveTiming(seconds, seconds, seconds, seconds, 1) : HomeTiming(seconds, phase >= .5);
        bool animate = on && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var segments = geometry.Figures.SelectMany(x => x.Segments).OfType<BezierSegment>().ToArray();
        if (animate && segments.Any(segment => segment.HasAnimatedProperties)) return;
        var color = (host.TryFindResource(brushKey) as System.Windows.Media.Brush)?.Clone();
        if (color is LinearGradientBrush gradient)
        {
            var glint = new TranslateTransform();
            gradient.RelativeTransform = glint;
            shine.Stroke = fringe.Stroke = gradient;
            Cycle(glint, TranslateTransform.XProperty, Gloss, timing.Glint);
        }
        else
        {
            shine.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);
            fringe.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);
        }

        if (host.RenderTransform is not TranslateTransform drift)
        {
            drift = new TranslateTransform();
            host.RenderTransform = drift;
        }
        Cycle(drift, TranslateTransform.XProperty,
            t => (phase < .5 ? 13 : 10) * Wave(t * timing.Direction, phase + .11, .13), timing.Drift);
        Cycle(drift, TranslateTransform.YProperty,
            t => (phase < .5 ? 9 : 7) * Wave(t * timing.Direction, phase + .38, .11), timing.Drift);

        // Adjacent control points are phase-shifted so a bend travels through the outline.
        var properties = new[] { BezierSegment.Point1Property, BezierSegment.Point2Property, BezierSegment.Point3Property };
        foreach (var figure in geometry.Figures)
            Bend(figure, PathFigure.StartPointProperty, .50);
        foreach (var segment in segments)
        foreach (var property in properties)
            Bend(segment, property, 1);

        bool lightWaves = host.TryFindResource("ConsumerLightWaves") is true && !SystemParameters.HighContrast;
        Cycle(shine, UIElement.OpacityProperty, t => (lightWaves ? .74 : .53) + (lightWaves ? .15 : .24)
            * Wave(t, phase + .22, .19), timing.Brightness);
        Cycle(fringe, UIElement.OpacityProperty, t => (lightWaves ? .23 : .10) + (lightWaves ? .065 : .045)
            * Wave(t, phase + .22, .26), timing.Brightness);

        if (glow is not null)
        {
            glow.Children.Clear();
            if (!SystemParameters.HighContrast && glowBrushKey is not null &&
                host.TryFindResource(glowBrushKey) is LinearGradientBrush tint && segments.Length > 0)
                AddFollowingGlow(glow, tint.GradientStops[1].Color);
            Cycle(glow, UIElement.OpacityProperty,
                t => .87 + .11 * Wave(t, phase + .22, .19), timing.Brightness);
        }

        double Gloss(double time) => .06 + .24 * Wave(time * timing.Direction, phase - .18, .22);

        Point BendPoint(Point basis, double time, double strength) =>
            new(basis.X, basis.Y + (phase < .5 ? 25 : 21) * strength * Wave(time, phase - basis.X / 1030d, .22));

        void AddFollowingGlow(System.Windows.Controls.Canvas canvas, Color tint)
        {
            // Fixed, soft sprites follow samples of the exact animated path. The GPU only
            // moves/fades their cached bitmaps rather than blurring a whole path per frame.
            var brush = new RadialGradientBrush();
            if (lightWaves)
            {
                // Keep a bright colored refraction, with only a hint of depth in its core.
                tint = Color.FromRgb((byte)(tint.R * .93 + 91 * .07),
                    (byte)(tint.G * .93 + 113 * .07), (byte)(tint.B * .93 + 147 * .07));
            }
            brush.GradientStops.Add(new(Color.FromArgb(lightWaves ? (byte)134 : (byte)108, tint.R, tint.G, tint.B), 0));
            brush.GradientStops.Add(new(Color.FromArgb(lightWaves ? (byte)112 : (byte)84, tint.R, tint.G, tint.B), .30));
            brush.GradientStops.Add(new(Color.FromArgb(lightWaves ? (byte)61 : (byte)31, tint.R, tint.G, tint.B), .64));
            if (lightWaves) brush.GradientStops.Add(new(Color.FromArgb(24, tint.R, tint.G, tint.B), .82));
            brush.GradientStops.Add(new(Color.FromArgb(0, tint.R, tint.G, tint.B), 1));
            brush.Freeze();

            var first = (Point)geometry.Figures[0].GetAnimationBaseValue(PathFigure.StartPointProperty);
            var anchors = new (Point A, Point B, Point C, Point D)[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                var s = segments[i];
                var end = (Point)s.GetAnimationBaseValue(BezierSegment.Point3Property);
                anchors[i] = (i == 0 ? first : anchors[i - 1].D,
                    (Point)s.GetAnimationBaseValue(BezierSegment.Point1Property),
                    (Point)s.GetAnimationBaseValue(BezierSegment.Point2Property), end);
            }
            const int dots = 12;
            for (int i = 0; i < dots; i++)
            {
                double u = .035 + .93 * (i / (double)(dots - 1));
                var segment = Math.Min(anchors.Length - 1, (int)(u * anchors.Length));
                double f = u * anchors.Length - segment;
                var (a,b,c,d) = anchors[segment];
                Point Locate(double time)
                {
                    if (!animate) return Bezier(a,b,c,d,f);
                    return Bezier(BendPoint(a,time,segment == 0 ? .50 : 1),
                        BendPoint(b,time,1), BendPoint(c,time,1), BendPoint(d,time,1), f);
                }
                var rest = Locate(0);
                double taper = .42 + .58 * Math.Sin(Math.PI * u);
                double width = (phase < .5 ? 242 : 232) * taper * (lightWaves ? 1.06 : 1);
                double height = (phase < .5 ? 189 : 209) * taper * (lightWaves ? 1.15 : 1);
                var motion = new TranslateTransform(rest.X - width / 2, rest.Y - height / 2);
                var light = new System.Windows.Shapes.Ellipse
                {
                    Width = width, Height = height, Fill = brush, IsHitTestVisible = false,
                    RenderTransform = motion, CacheMode = new BitmapCache(.55),
                    Opacity = Alpha(0)
                };
                canvas.Children.Add(light);
                Cycle(motion, TranslateTransform.YProperty, t => Locate(t).Y - height / 2, timing.Shape);
                Cycle(light, UIElement.OpacityProperty, Alpha, timing.Glint);

                double Alpha(double time)
                {
                    double center = .50 + (animate ? Gloss(time) : .03);
                    double distance = (rest.X / 1100d - center) / (lightWaves ? .245 : .205);
                    return taper * (lightWaves ? .23 + .49 * Math.Exp(-.5 * distance * distance)
                        : .14 + .48 * Math.Exp(-.5 * distance * distance));
                }
            }
        }

        void Bend(Animatable target, DependencyProperty property, double strength)
        {
            if (!animate) { target.BeginAnimation(property, null); return; }
            var basis = (Point)target.GetAnimationBaseValue(property);
            var frames = new PointAnimationUsingKeyFrames
            {
                Duration = new Duration(TimeSpan.FromSeconds(timing.Shape)),
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(frames, 72);
            for (int i = 0; i <= steps; i++)
            {
                double time = i == steps ? 0 : i / (double)steps;
                frames.KeyFrames.Add(new LinearPointKeyFrame(BendPoint(basis,time,strength), KeyTime.FromPercent(i / (double)steps)));
            }
            target.BeginAnimation(property, frames);
        }

        void Cycle(IAnimatable target, DependencyProperty property, Func<double,double> sample, double period)
        {
            if (!animate) { target.BeginAnimation(property, null); return; }
            var frames = new DoubleAnimationUsingKeyFrames
            {
                Duration = new Duration(TimeSpan.FromSeconds(period)),
                RepeatBehavior = RepeatBehavior.Forever
            };
            for (int i = 0; i <= steps; i++)
            {
                double time = i == steps ? 0 : i / (double)steps;
                frames.KeyFrames.Add(new LinearDoubleKeyFrame(sample(time), KeyTime.FromPercent(i / (double)steps)));
            }
            target.BeginAnimation(property, frames);
        }
    }

    internal static Point Bezier(Point a, Point b, Point c, Point d, double t)
    {
        var inv = 1 - t;
        return new Point(
            inv * inv * inv * a.X + 3 * inv * inv * t * b.X + 3 * inv * t * t * c.X + t * t * t * d.X,
            inv * inv * inv * a.Y + 3 * inv * inv * t * b.Y + 3 * inv * t * t * c.Y + t * t * t * d.Y);
    }

    internal static double Wave(double phase, double shift, double harmonic)
    {
        double theta = 2 * Math.PI * (phase + shift);
        return (Math.Sin(theta) + harmonic * Math.Sin(2 * theta + .58)) / (1 + harmonic);
    }

    // Keep the brush static and move its small cached visual instead of animating
    // two brush properties over the entire card on every mouse event.
    internal static void FollowGlassCursor(Window owner, FrameworkElement hitArea,
        System.Windows.Controls.Border clipHost, Func<bool> enabled, double cornerRadius = 26)
    {
        const double halfWidth = 112, halfHeight = 83;
        var glowBrush = new RadialGradientBrush();
        glowBrush.GradientStops.Add(new(Color.FromArgb(32,255,255,255), 0));
        glowBrush.GradientStops.Add(new(Color.FromArgb(27,255,255,255), .22));
        glowBrush.GradientStops.Add(new(Color.FromArgb(17,255,255,255), .43));
        glowBrush.GradientStops.Add(new(Color.FromArgb(7,255,255,255), .64));
        glowBrush.GradientStops.Add(new(Color.FromArgb(2,255,255,255), .83));
        glowBrush.GradientStops.Add(new(Color.FromArgb(0,255,255,255), 1));
        glowBrush.Freeze();
        var motion = new TranslateTransform();
        var glow = new System.Windows.Controls.Border
        {
            Width = halfWidth * 2, Height = halfHeight * 2, Background = glowBrush,
            CacheMode = new BitmapCache(.75), RenderTransform = motion, Opacity = 0,
            IsHitTestVisible = false
        };
        var layer = new System.Windows.Controls.Canvas { IsHitTestVisible = false };
        layer.Children.Add(glow);
        clipHost.Child = layer;
        var rounded = new RectangleGeometry { RadiusX = cornerRadius, RadiusY = cornerRadius };
        clipHost.Clip = rounded;

        var tracking = new ConsumerGlowState();
        bool rendering = false, initialized = false;
        TimeSpan? last = null;
        bool MayAnimate() => enabled() && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        void Sync()
        {
            double x = tracking.Position.X - halfWidth, y = tracking.Position.Y - halfHeight;
            if (motion.X != x) motion.X = x;
            if (motion.Y != y) motion.Y = y;
            if (glow.Opacity != tracking.Opacity) glow.Opacity = tracking.Opacity;
        }
        void Stop()
        {
            if (rendering) CompositionTarget.Rendering -= Tick;
            rendering = false;
            last = null;
        }
        void Start()
        {
            if (rendering) return;
            rendering = true;
            CompositionTarget.Rendering += Tick;
        }
        void Resize()
        {
            rounded.Rect = new Rect(0, 0, clipHost.ActualWidth, clipHost.ActualHeight);
            initialized = clipHost.ActualWidth > 0 && clipHost.ActualHeight > 0;
        }
        void Tick(object? sender, EventArgs args)
        {
            if (!MayAnimate())
            {
                tracking.Reset();
                Sync();
                Stop();
                return;
            }
            if (args is not RenderingEventArgs frame || frame.RenderingTime == last) return;
            var dt = last is { } time
                ? Math.Clamp((frame.RenderingTime - time).TotalMilliseconds, 0, 50)
                : 1000d / 60;
            last = frame.RenderingTime;
            bool pending = tracking.Advance(dt);
            Sync();
            if (!pending) Stop();
        }
        void Track(Point at)
        {
            if (!initialized || !MayAnimate()) return;
            tracking.MoveTo(new Point(Math.Clamp(at.X, 0, clipHost.ActualWidth),
                Math.Clamp(at.Y, 0, clipHost.ActualHeight)));
            Start();
        }
        clipHost.SizeChanged += (_, _) => Resize();
        clipHost.Loaded += (_, _) => Resize();
        hitArea.MouseEnter += (_, e) => Track(e.GetPosition(layer));
        hitArea.MouseMove += (_, e) => Track(e.GetPosition(layer));
        hitArea.MouseLeave += (_, _) =>
        {
            tracking.Leave();
            if (MayAnimate()) Start(); else { tracking.Reset(); Sync(); Stop(); }
        };
        owner.IsVisibleChanged += (_, _) =>
        {
            if (owner.IsVisible) return;
            tracking.Reset();
            Sync();
            Stop();
        };
        owner.Closed += (_, _) => Stop();
    }

    private sealed class SoftSpring : EasingFunctionBase
    {
        private static double Shape(double t) => 1 - Math.Exp(-7.7*t) *
            (Math.Cos(9.2*t) + (7.7/9.2)*Math.Sin(9.2*t));
        protected override double EaseInCore(double normalizedTime) => Shape(normalizedTime)/Shape(1);
        protected override Freezable CreateInstanceCore() => new SoftSpring();
    }

    internal static IEasingFunction Spring() => new SoftSpring { EasingMode = EasingMode.EaseIn };

    private static readonly ConditionalWeakTable<Window, WindowMotion> WindowTransitions = new();

    internal static void AttachWindowEntrance(Window window, FrameworkElement frame)
    {
        if (SystemParameters.HighContrast) return;
        var motion = new WindowMotion(window, frame);
        WindowTransitions.Add(window, motion);
    }

    internal static void ExitWindow(Window window, Action exit)
    {
        if (WindowTransitions.TryGetValue(window, out var motion) && motion.FadeOut(exit)) return;
        if (window.Dispatcher.HasShutdownStarted) exit();
        else window.Dispatcher.BeginInvoke(exit, DispatcherPriority.Normal);
    }

    internal static bool IsExiting(Window window) =>
        WindowTransitions.TryGetValue(window, out var motion) && motion.IsExiting;

    private sealed class WindowMotion
    {
        private readonly Window window;
        private readonly FrameworkElement frame;
        private readonly TranslateTransform position = new();
        private bool shown, exiting, commitClose;
        internal bool IsExiting => exiting;

        internal WindowMotion(Window window, FrameworkElement frame)
        {
            this.window = window;
            this.frame = frame;
            frame.RenderTransform = position;
            frame.Opacity = CanAnimate() ? 0 : 1;
            window.Loaded += (_, _) => Sync();
            window.IsVisibleChanged += (_, _) => Sync();
            window.StateChanged += (_, _) => Sync();
            if (window is not ShellWindow)
                window.Closing += (_, e) =>
                {
                    if (e.Cancel || commitClose || !CanAnimate() || !window.IsLoaded || !window.IsVisible) return;
                    e.Cancel = true;
                    FadeOut(() =>
                    {
                        commitClose = true;
                        try { window.Close(); }
                        finally { commitClose = false; }
                    });
                };
        }

        private bool CanAnimate() => SystemParameters.ClientAreaAnimation &&
            !SystemParameters.HighContrast && !window.Dispatcher.HasShutdownStarted;

        private void Sync()
        {
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
            {
                shown = false;
                return;
            }
            if (!window.IsLoaded || shown || exiting) return;
            shown = true;
            frame.IsHitTestVisible = true;
            frame.Opacity = 1;
            if (!CanAnimate()) return;
            var duration = TimeSpan.FromMilliseconds(225);
            frame.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration)
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop
            });
            position.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
        }

        internal bool FadeOut(Action exit)
        {
            if (exiting) return true;
            if (!CanAnimate() || !window.IsLoaded || !window.IsVisible ||
                window.WindowState == WindowState.Minimized) return false;

            exiting = true;
            frame.IsHitTestVisible = false;
            var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(300) };
            void Finish()
            {
                if (!exiting) return;
                timer.Stop();
                frame.BeginAnimation(UIElement.OpacityProperty, null);
                position.BeginAnimation(TranslateTransform.YProperty, null);
                frame.Opacity = 0;
                try { exit(); }
                finally
                {
                    exiting = false;
                    if (window.IsVisible)
                    {
                        frame.Opacity = 1;
                        frame.IsHitTestVisible = true;
                    }
                }
            }

            var duration = TimeSpan.FromMilliseconds(165);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var opacity = new DoubleAnimation(frame.Opacity, 0, duration) { EasingFunction = ease };
            opacity.Completed += (_, _) => Finish();
            timer.Tick += (_, _) => Finish();
            timer.Start();
            frame.BeginAnimation(UIElement.OpacityProperty, opacity, HandoffBehavior.SnapshotAndReplace);
            position.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(position.Y, 4, duration) { EasingFunction = ease },
                HandoffBehavior.SnapshotAndReplace);
            return true;
        }
    }

    internal static void Enter(FrameworkElement element)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        var motion = new TranslateTransform();
        element.RenderTransform = motion;
        var ease = Spring();
        var duration = TimeSpan.FromMilliseconds(230);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        motion.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }
}
