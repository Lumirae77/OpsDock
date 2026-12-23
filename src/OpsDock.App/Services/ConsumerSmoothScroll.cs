using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using MouseEventArgs = System.Windows.Input.MouseWheelEventArgs;
using Keyboard = System.Windows.Input.Keyboard;

namespace OpsDock.App.Services;

/// <summary>Smooth physical wheel motion; normal keyboard, drag, logical and nested scrolling are preserved.</summary>
public static class ConsumerSmoothScroll
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(ConsumerSmoothScroll), new PropertyMetadata(false, OnChanged));

    private static readonly DependencyProperty MotionProperty = DependencyProperty.RegisterAttached(
        "Motion", typeof(Motion), typeof(ConsumerSmoothScroll), new PropertyMetadata(null));

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    private static void OnChanged(DependencyObject target, DependencyPropertyChangedEventArgs change)
    {
        if (target is not ScrollViewer viewer) return;
        if (change.NewValue is true)
            viewer.SetValue(MotionProperty, new Motion(viewer));
        else if (viewer.GetValue(MotionProperty) is Motion previous)
        {
            previous.Dispose();
            viewer.ClearValue(MotionProperty);
        }
    }

    internal static double WheelTarget(double current, double max, double viewport, int lines, int delta)
    {
        var step = lines < 0 ? Math.Max(24, viewport * .86) : lines * 16;
        return Math.Clamp(current - step * (delta / 120d), 0, Math.Max(0, max));
    }

    internal static (double Offset, double Velocity) SpringStep(double current, double speed, double wanted, double elapsedMs)
    {
        const double pull = .026;
        var dt = Math.Clamp(elapsedMs, 0, 50);
        var distance = current - wanted;
        if (Math.Abs(distance) <= .24 && Math.Abs(speed) < .02) return (wanted, 0);
        var impulse = speed + distance * pull;
        var retain = Math.Exp(-pull * dt);
        var next = wanted + (distance + impulse * dt) * retain;
        if ((wanted - current) * (wanted - next) <= 0) return (wanted, 0);
        return (next, (speed - pull * impulse * dt) * retain);
    }

    private static bool UsesPixelOffsets(ScrollViewer viewer)
    {
        if (!viewer.CanContentScroll) return true;
        // Only pixel-mode item hosts: logical-item offsets must never be treated as DIPs.
        return viewer.TemplatedParent is ItemsControl items &&
               VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel;
    }

    private sealed class Motion : IDisposable
    {
        private readonly ScrollViewer viewer;
        private bool moving;
        private double target, shown, velocity;
        private double? requested;
        private TimeSpan? last;
        private FrameworkElement? surface;
        private TranslateTransform? slide;
        private bool hadLocalTransform;

        internal Motion(ScrollViewer viewer)
        {
            this.viewer = viewer;
            viewer.PreviewMouseWheel += Wheel;
            viewer.PreviewMouseDown += CancelPointer;
            viewer.ScrollChanged += Reconcile;
            viewer.PreviewKeyDown += CancelKeyboard;
            viewer.IsVisibleChanged += Visible;
            viewer.Unloaded += Unloaded;
        }

        private void Wheel(object sender, MouseEventArgs eventArgs)
        {
            int lines = SystemParameters.WheelScrollLines;
            if (eventArgs.Handled || eventArgs.Delta == 0 || lines == 0 || !viewer.IsVisible ||
                !UsesPixelOffsets(viewer) || viewer.ScrollableHeight < 1 ||
                !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast ||
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0 ||
                !IsNearest(viewer, eventArgs.OriginalSource as DependencyObject)) return;

            var current = moving ? Math.Clamp(target, 0, viewer.ScrollableHeight) : viewer.VerticalOffset;
            var next = WheelTarget(current, viewer.ScrollableHeight, viewer.ViewportHeight, lines, eventArgs.Delta);
            if (Math.Abs(next - current) < .01) return;

            target = next;
            eventArgs.Handled = true;
            if (moving) return;
            shown = viewer.VerticalOffset;
            moving = true;
            if (!viewer.CanContentScroll && viewer.Content is FrameworkElement element && element.RenderTransform.Value.IsIdentity)
            {
                surface = element;
                hadLocalTransform = element.ReadLocalValue(UIElement.RenderTransformProperty) != DependencyProperty.UnsetValue;
                slide = new TranslateTransform();
                element.SetCurrentValue(UIElement.RenderTransformProperty, slide);
            }
            CompositionTarget.Rendering += Step;
        }

        private void Step(object? sender, EventArgs args)
        {
            if (!viewer.IsVisible || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                Stop();
                return;
            }
            if (args is not RenderingEventArgs frame || frame.RenderingTime == last) return;
            var dt = last is { } time ? (frame.RenderingTime - time).TotalMilliseconds : 1000d / 60;
            last = frame.RenderingTime;
            target = Math.Clamp(target, 0, viewer.ScrollableHeight);
            (shown, velocity) = SpringStep(shown, velocity, target, dt);
            shown = Math.Clamp(shown, 0, viewer.ScrollableHeight);
            if (slide is not null)
            {
                // ScrollToVerticalOffset invalidates layout. Move the pixels between
                // occasional native commits, compensating as each commit is applied.
                slide.Y = viewer.VerticalOffset - shown;
                if (requested is null && (Math.Abs(viewer.VerticalOffset - shown) >= 24 || shown == target))
                    Commit(shown);
                if (shown == target && Math.Abs(viewer.VerticalOffset - shown) < .45) Stop();
            }
            else
            {
                if (Math.Abs(viewer.VerticalOffset - shown) >= .35 || shown == target)
                    viewer.ScrollToVerticalOffset(shown);
                if (shown == target) Stop();
            }
        }

        private void Commit(double value)
        {
            if (Math.Abs(viewer.VerticalOffset - value) < .35) return;
            requested = value;
            viewer.ScrollToVerticalOffset(value);
        }

        private void Reconcile(object sender, ScrollChangedEventArgs args)
        {
            if (!moving || slide is not { } transform || !ReferenceEquals(args.OriginalSource, viewer)) return;
            transform.Y = viewer.VerticalOffset - shown;
            if (requested is { } offset &&
                (Math.Abs(viewer.VerticalOffset - Math.Clamp(offset, 0, viewer.ScrollableHeight)) < .55 ||
                  Math.Abs(args.ExtentHeightChange) > .01))
                requested = null;
        }

        private static bool IsNearest(ScrollViewer viewer, DependencyObject? source)
        {
            for (var element = source; element is not null;)
            {
                if (element is ScrollViewer scroll) return ReferenceEquals(scroll, viewer);
                element = element switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(element),
                    FrameworkContentElement content => content.Parent,
                    _ => null
                };
            }
            return false;
        }

        private void CancelPointer(object sender, MouseButtonEventArgs e) => Stop();
        private void CancelKeyboard(object sender, System.Windows.Input.KeyEventArgs e) => Stop();
        private void Visible(object sender, DependencyPropertyChangedEventArgs e) { if (!viewer.IsVisible) Stop(); }
        private void Unloaded(object sender, RoutedEventArgs e) => Stop();

        private void Stop()
        {
            if (moving) CompositionTarget.Rendering -= Step;
            moving = false;
            last = null;
            velocity = 0;
            requested = null;
            if (surface is { } element && ReferenceEquals(element.RenderTransform, slide))
            {
                if (hadLocalTransform) element.SetCurrentValue(UIElement.RenderTransformProperty, Transform.Identity);
                else element.ClearValue(UIElement.RenderTransformProperty);
            }
            slide = null;
            surface = null;
            hadLocalTransform = false;
        }

        public void Dispose()
        {
            Stop();
            viewer.PreviewMouseWheel -= Wheel;
            viewer.PreviewMouseDown -= CancelPointer;
            viewer.ScrollChanged -= Reconcile;
            viewer.PreviewKeyDown -= CancelKeyboard;
            viewer.IsVisibleChanged -= Visible;
            viewer.Unloaded -= Unloaded;
        }
    }
}