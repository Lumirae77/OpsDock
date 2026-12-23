using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace OpsDock.App.Services;

internal static class ConsumerDialogs
{
    internal static Window Create(Window? owner, string title, FrameworkElement content, double width = 430)
    {
        var inset = new Grid();
        var reflection = new Border { IsHitTestVisible = false };
        inset.Children.Add(reflection);
        inset.Children.Add(new Border { Padding = new Thickness(20), Child = content });
        var card = new Border { Child = inset };
        var background = new Grid { ClipToBounds = true };
        background.Children.Add(card);
        var window = new Window
        {
            Title = title, Width = width, MaxHeight = SystemParameters.WorkArea.Height*.88,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = background
        };
        if(owner is not null)window.Owner=owner;
        ApplySurface(window, background, card, reflection);
        return window;
    }

    private const double SurfaceRadius = 18;

    internal static void ApplySurface(Window window, Grid background, Border card, Border reflection)
    {
        card.Margin = new Thickness(12);
        card.CornerRadius = reflection.CornerRadius = new CornerRadius(SurfaceRadius);
        card.BorderThickness = new Thickness(1);
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "ConsumerDialogSurface");
        card.SetResourceReference(Border.BackgroundProperty,"ConsumerHeroGlassBrush");
        if(card.Child is Grid interior)
        {
            var sheen=new Border{Margin=new Thickness(1),CornerRadius=new CornerRadius(SurfaceRadius-1),IsHitTestVisible=false};
            sheen.SetResourceReference(Border.BackgroundProperty,"ConsumerHeroSheenBrush");
            interior.Children.Insert(0,sheen);
            var rim=new Border{Margin=new Thickness(1),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(SurfaceRadius-1),IsHitTestVisible=false};
            rim.SetResourceReference(Border.BorderBrushProperty,"ConsumerHeroRimBrush");
            interior.Children.Add(rim);
        }
        card.SetResourceReference(Border.BorderBrushProperty,"ConsumerEdgeBrush");
        background.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "ConsumerBackdropBrush");
        Viewbox? ambient = null;
        System.Windows.Shapes.Path? shine = null, fringe = null;
        if (!SystemParameters.HighContrast)
        {
            var curve = Geometry.Parse("M 14,108 C 96,185 157,50 246,67 C 316,80 354,129 426,86");
            var glow = new System.Windows.Shapes.Path
            {
                Data = curve, StrokeThickness = 78, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Effect = new BlurEffect { Radius = 43, RenderingBias = RenderingBias.Performance }
            };
            glow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ConsumerRibbonNearBrush");
            var halo = new Canvas { Width = 440, Height = 190, CacheMode = new BitmapCache(1), ClipToBounds = true };
            halo.Children.Add(glow);
            var canvas = new Canvas { Width = 440, Height = 190, ClipToBounds = true };
            canvas.Children.Add(halo);
            fringe = new System.Windows.Shapes.Path { StrokeThickness = 9, Opacity = .11,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            shine = new System.Windows.Shapes.Path { Data = curve, StrokeThickness = 2.5, Opacity = .68,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            canvas.Children.Add(fringe);
            canvas.Children.Add(shine);
            ambient = new Viewbox { Child = canvas, Stretch = Stretch.Fill, Height = 186,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-18,-35,-18,0), IsHitTestVisible = false };
            background.Children.Insert(0, ambient);
        }
        ConsumerTitleBar.Attach(window);
        window.SetResourceReference(FrameworkElement.LanguageProperty, "ConsumerLanguage");
        window.SetResourceReference(Window.BackgroundProperty,"AppBackgroundBrush");
        window.SetResourceReference(Window.ForegroundProperty,"PrimaryTextBrush");
        window.SetResourceReference(Window.FontFamilyProperty, "ConsumerSmallFont");
        bool live = ConsumerAppearance.Read().LiveBackground;
        void AnimateBackground(bool visible)
        {
            if (ambient is not null && shine is not null && fringe is not null)
                ConsumerMotion.Ambient(ambient, shine, fringe, visible && live, 18.2, .51);
        }
        ConsumerMotion.FollowGlassCursor(window, card, reflection,
            () => window.IsVisible && window.WindowState != WindowState.Minimized && live, cornerRadius: SurfaceRadius);
        window.Loaded += (_, _) => AnimateBackground(true);
        window.IsVisibleChanged += (_, _) => AnimateBackground(window.IsVisible && window.WindowState != WindowState.Minimized);
        window.StateChanged += (_, _) => AnimateBackground(window.IsVisible && window.WindowState != WindowState.Minimized);
        window.Closed += (_, _) => AnimateBackground(false);
    }

    internal static StackPanel Header(string title, string subtitle, string icon)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var glyph = new TextBlock { Text = icon, FontSize = 20, Width = 24, Margin = new Thickness(0,5,11,0),
            VerticalAlignment = VerticalAlignment.Top, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var labels = new StackPanel();
        Grid.SetColumn(labels, 1);
        var heading = new TextBlock { Text = title, FontSize = 25,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "ConsumerSmallFont");
        var detail = new TextBlock { Text = subtitle, FontSize = 12, Margin = new Thickness(0,3,0,0), TextWrapping = TextWrapping.Wrap };
        detail.SetResourceReference(TextBlock.FontFamilyProperty, "ConsumerSmallFont");
        detail.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        labels.Children.Add(heading);
        labels.Children.Add(detail);
        row.Children.Add(glyph);
        row.Children.Add(labels);
        var stack = new StackPanel();
        stack.Children.Add(row);
        var divider = new Border { Height = 1, Opacity = .65, Margin = new Thickness(0,13,0,15) };
        divider.SetResourceReference(Border.BackgroundProperty, "ConsumerEdgeBrush");
        stack.Children.Add(divider);
        return stack;
    }

    internal static Border Section(UIElement child, double padding = 13)
    {
        var box = new Border { Child = child, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1),
            Padding = new Thickness(padding), Margin = new Thickness(0,0,0,10) };
        box.SetResourceReference(Border.BackgroundProperty, "PanelBackgroundBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "ConsumerEdgeBrush");
        return box;
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal static Action<Window>? ConfirmOpenedForQa { get; set; }
#endif
    internal static bool Confirm(Window? owner, string title, string message, string action, bool destructive = false, bool topmost=false)
    {
        var body = new StackPanel();
        var heading = new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryTextBrush");
        body.Children.Add(heading);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,7,0,18) };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "ConsumerSmallFont");
        text.SetResourceReference(TextBlock.ForegroundProperty,"SecondaryTextBrush");
        body.Children.Add(text);
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var cancel = new Button { Content = ConsumerAppearance.Tr("Отмена","Cancel"), IsCancel = true,
            IsDefault = true, Padding = new Thickness(12,7,12,7), Margin = new Thickness(0,0,7,0) };
        cancel.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
        var accept = new Button { Content = action, Padding = new Thickness(12,7,12,7) };
        if (destructive) accept.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"DangerBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(cancel,"ConsumerDialogCancel");
        System.Windows.Automation.AutomationProperties.SetAutomationId(accept,"ConsumerDialogAccept");
        row.Children.Add(cancel); row.Children.Add(accept); body.Children.Add(row);
        var dialog = Create(owner,title,body);
        dialog.Topmost=topmost;
        if(topmost&&owner is null){dialog.ShowInTaskbar=true;dialog.ShowActivated=true;}
        bool accepted = false;
        accept.Click += (_, _) =>
        {
            if (ConsumerMotion.IsExiting(dialog)) return;
            accepted = true;
            dialog.Close();
        };
        dialog.Loaded += (_, _) => cancel.Focus();
#if OPSDOCK_CONSUMER_VALIDATION
        if(ConfirmOpenedForQa is { } hook)
        {
            var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle)
                {Interval=TimeSpan.FromMilliseconds(100)};
            timer.Tick+=(_,_)=>{if(!dialog.IsVisible)return;timer.Stop();hook(dialog);};
            dialog.Closed+=(_,_)=>timer.Stop();
            timer.Start();
        }
#endif
        dialog.ShowDialog();
        return accepted;
    }
}
