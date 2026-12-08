using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpsDock.App;

public partial class ShellWindow
{
    internal const string OpsDockProjectUrl = "https://github.com/Lumirae77/OpsDock";

    private void AttachConsumerGitHub()
    {
        var hint = new TranslateTransform(-9, 0);
        ConsumerGitHubHint.RenderTransform = hint;
        var turn = new RotateTransform();
        var zoom = new ScaleTransform();
        var fx = new TransformGroup { Children = new TransformCollection { zoom, turn } };
        ConsumerGitHubIcon.RenderTransform = fx;
        bool? showing = null;
        void Sync()
        {
            bool show = ConsumerGitHub.IsMouseOver || ConsumerGitHub.IsKeyboardFocused;
            if (show == showing) return;
            showing = show;
            bool animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            void Move(IAnimatable visual, DependencyProperty property, double value)
            {
                if (!animate)
                {
                    visual.BeginAnimation(property, null);
                    if (visual is DependencyObject element) element.SetValue(property, value);
                    return;
                }
                var span = TimeSpan.FromMilliseconds(show ? 245 : 210);
                visual.BeginAnimation(property, new DoubleAnimation(value, span)
                {
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            }

            Move(ConsumerGitHubHint, OpacityProperty, show ? .86 : 0);
            Move(hint, TranslateTransform.XProperty, show ? 0 : -9);
            Move(turn, RotateTransform.AngleProperty, show ? -9 : 0);
            Move(zoom, ScaleTransform.ScaleXProperty, show ? 1.055 : 1);
            Move(zoom, ScaleTransform.ScaleYProperty, show ? 1.055 : 1);
        }
        ConsumerGitHub.MouseEnter += (_, _) => Sync();
        ConsumerGitHub.MouseLeave += (_, _) => Sync();
        ConsumerGitHub.IsKeyboardFocusedChanged += (_, _) => Sync();
    }

    private void ConsumerGitHub_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            using var opened = Process.Start(new ProcessStartInfo(OpsDockProjectUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            System.Windows.MessageBox.Show(this, (string)FindResource("CGitHubOpenFailed") + "\n" + OpsDockProjectUrl,
                "OpsDock", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}