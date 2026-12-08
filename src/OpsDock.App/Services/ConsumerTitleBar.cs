using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shell;
using Button = System.Windows.Controls.Button;

namespace OpsDock.App.Services;

internal static class ConsumerTitleBar
{
    private const int DarkMode=20, RoundCorners=33, BorderColor=34, CaptionColor=35, CaptionText=36;
    private const uint DefaultColor=0xFFFFFFFFu;

    internal static void Attach(Window window)
    {
        if (!ConsumerBuild.Enabled) return;
        if (!SystemParameters.HighContrast) BuildChrome(window);
        window.SourceInitialized += (_, _) => Apply(window);
        window.Activated += (_, _) => Apply(window);
        window.Deactivated += (_, _) => Apply(window);
    }

    private static void BuildChrome(Window window)
    {
        if (window.Content is not FrameworkElement content) return;
        bool resizable = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        const double barHeight = 34;
        window.WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = resizable ? 29 : barHeight,
            ResizeBorderThickness = new Thickness(resizable ? 5 : 0),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        var stack = new Grid();
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(barHeight) });
        stack.RowDefinitions.Add(new RowDefinition());
        var bar = new Grid { Margin = new Thickness(0,0,0,0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var border = new Border { Child = bar, Padding = new Thickness(12,4,6,4), BorderThickness = new Thickness(0,0,0,1) };
        border.SetResourceReference(Border.BackgroundProperty, "ConsumerCaptionGlassBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ConsumerEdgeBrush");
        AutomationProperties.SetAutomationId(border, "ConsumerCustomCaption");

        var title = new DockPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.FontFamilyProperty, "ConsumerSmallFont");
        label.SetResourceReference(TextBlock.ForegroundProperty, "ConsumerCaptionInkBrush");
        label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Window.Title)) { Source = window });
        title.Children.Add(label);
        bar.Children.Add(title);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        Grid.SetColumn(actions, 1);
        bar.Children.Add(actions);
        if (window.ResizeMode != ResizeMode.NoResize)
            AddButton("ConsumerCaptionMinimize", "CCaptionMinimize", "M 3,8 L 11,8", () => SystemCommands.MinimizeWindow(window));
        if (resizable)
        {
            var maximize = AddButton("ConsumerCaptionMaximize", "CCaptionMaximize",
                "M 3,3 L 11,3 11,11 3,11 Z", () =>
                {
                    if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
                    else SystemCommands.MaximizeWindow(window);
                });
            window.StateChanged += (_, _) =>
            {
                bool full = window.WindowState == WindowState.Maximized;
                string resource = full ? "CCaptionRestore" : "CCaptionMaximize";
                maximize.SetResourceReference(AutomationProperties.NameProperty, resource);
                maximize.SetResourceReference(FrameworkElement.ToolTipProperty, resource);
                if (maximize.Content is System.Windows.Shapes.Path glyph)
                    glyph.Data = Geometry.Parse(full ? "M 5,4 L 5,2 12,2 12,9 10,9 M 3,4 L 10,4 10,11 3,11 Z" : "M 3,3 L 11,3 11,11 3,11 Z");
            };
        }
        AddButton("ConsumerCaptionClose", "CCaptionClose", "M 3,3 L 11,11 M 11,3 L 3,11", window.Close, close: true);

        window.Content = null;
        Grid.SetRow(content, 1);
        stack.Children.Add(border);
        stack.Children.Add(content);
        window.Content = stack;
        ConsumerMotion.AttachWindowEntrance(window, stack);

        Button AddButton(string id, string resource, string shape, Action action, bool close = false)
        {
            var glyph = new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Width = 11, Height = 11,
                Stretch = Stretch.Uniform, StrokeThickness = 1.25, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PrimaryTextBrush");
            var button = new Button { Content = glyph, Tag = close ? "close" : "normal" };
            button.SetResourceReference(AutomationProperties.NameProperty, resource);
            button.SetResourceReference(FrameworkElement.ToolTipProperty, resource);
            AutomationProperties.SetAutomationId(button, id);
            button.SetResourceReference(FrameworkElement.StyleProperty, "ConsumerCaptionButton");
            button.Click += (_, _) => action();
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            actions.Children.Add(button);
            return button;
        }
    }

    internal static void Apply(Window window)
    {
        if (!ConsumerBuild.Enabled || !OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        if (SystemParameters.HighContrast)
        {
            Set(hwnd,DarkMode,0);
            Set(hwnd,RoundCorners,0);
            Set(hwnd,BorderColor,DefaultColor);
            Set(hwnd,CaptionColor,DefaultColor);
            Set(hwnd,CaptionText,DefaultColor);
            return;
        }
        var surface = Brush("ConsumerCaptionBrush",Color.FromRgb(24,26,30));
        var title = Brush("PrimaryTextBrush",Color.FromRgb(240,240,240));
        var border = Brush("BorderBrush",Color.FromRgb(55,56,60));
        bool dark = ((int)surface.R + surface.G + surface.B)/3 < 110;
        Set(hwnd,DarkMode,dark?1u:0u);
        Set(hwnd,RoundCorners,2u);
        Set(hwnd,CaptionColor,ColorRef(surface));
        Set(hwnd,CaptionText,ColorRef(title));
        // Use the built-in active/inactive frame when the window does not have focus.
        Set(hwnd,BorderColor,window.IsActive?ColorRef(border):DefaultColor);
    }

    private static Color Brush(string key,Color fallback) =>
        System.Windows.Application.Current?.TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;
    private static uint ColorRef(Color c) => (uint)(c.R | c.G << 8 | c.B << 16);
    private static void Set(nint hwnd,int attribute,uint value) => DwmSetWindowAttribute(hwnd,attribute,in value,4);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd,int attribute,in uint value,uint size);
}
