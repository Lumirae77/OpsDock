using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpsDock.App.Tests;

public sealed class PultOverviewVisualTests
{
    public sealed class SampleDashboard { public string AgentStatusText {get;set;}="Starting"; }
    public sealed class SampleModel { public SampleDashboard Dashboard {get;}=new(); }

    [Fact]
    public void RendersNormalOverviewAt100And125PercentInBothThemes()
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try
            {
                var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                try
                {
                    var mode=typeof(OpsDock.App.App).Assembly.GetType("OpsDock.App.PultOverview",true)!;
                    var build=mode.GetMethod("Build",BindingFlags.Static|BindingFlags.NonPublic)!;
                    static IEnumerable<FrameworkElement> Children(FrameworkElement node)
                    {
                        yield return node;
                        for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                            if(VisualTreeHelper.GetChild(node,i) is FrameworkElement next)
                                foreach(var sub in Children(next))yield return sub;
                    }
                    static double Bright(Color c)
                    {
                        static double L(byte b){double s=b/255d;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
                        return .2126*L(c.R)+.7152*L(c.G)+.0722*L(c.B);
                    }
                    foreach(string theme in new[]{"Dark","Light"})
                    foreach(double dpi in new[]{96d,120d})
                    {
                        var dictionary=new ResourceDictionary{Source=new Uri($"pack://application:,,,/OpsDock.App;component/Themes/{theme}.xaml")};
                        app.Resources.MergedDictionaries.Clear();
                        app.Resources.MergedDictionaries.Add(dictionary);
                        double Contrast(string foreground,string background)
                        {
                            double a=Bright(((SolidColorBrush)dictionary[foreground]).Color),b=Bright(((SolidColorBrush)dictionary[background]).Color);
                            return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
                        }
                        Assert.True(Contrast("PrimaryTextBrush","PanelBackgroundBrush")>=4.5,theme);
                        Assert.True(Contrast("SecondaryTextBrush","PanelBackgroundBrush")>=4.5,theme);
                        Assert.True(Contrast("SecondaryTextBrush","AppBackgroundBrush")>=4.5,theme);
                        var model=new SampleModel();
                        model.Dashboard.AgentStatusText="Unable to connect. Check the connection and try again.";
                        var args=new object?[]{model,"Screen one protected. Work is routed to screen two.",false,null,null};
                        var panel=(StackPanel)build.Invoke(null,args)!;
                        var root=new Border{Child=panel,Background=(SolidColorBrush)dictionary["AppBackgroundBrush"]};
                        root.Measure(new Size(360,650));
                        var h=root.DesiredSize.Height;
                        Assert.InRange(h,180,405);
                        root.Arrange(new Rect(0,0,360,h));
                        root.UpdateLayout();
                        var nodes=Children(root).ToArray();
                        var status=Assert.IsType<TextBlock>(Assert.Single(nodes,x=>AutomationProperties.GetAutomationId(x)=="PultConnectionState"));
                        Assert.Equal(model.Dashboard.AgentStatusText,status.Text);
                        Assert.Single(nodes,x=>AutomationProperties.GetAutomationId(x)=="PultViewingProtection");
                        Assert.Single(nodes,x=>AutomationProperties.GetAutomationId(x)=="PultLastAction");
                        Assert.DoesNotContain(nodes,x=>AutomationProperties.GetAutomationId(x)=="PultDeveloperInputLab");
                        double scale=dpi/96;
                        var rendered=new RenderTargetBitmap((int)Math.Ceiling(360*scale),(int)Math.Ceiling(h*scale),dpi,dpi,PixelFormats.Pbgra32);
                        rendered.Render(root);
                        var bytes=new byte[rendered.PixelWidth*rendered.PixelHeight*4];rendered.CopyPixels(bytes,rendered.PixelWidth*4,0);
                        Assert.Contains(bytes,(byte b)=>b!=0);
                        // Settings is also rendered offscreen at the same theme and width.
                        var settings=new global::OpsDock.App.Views.SettingsView();
                        settings.Measure(new Size(450,650));
                        settings.Arrange(new Rect(0,0,450,650));
                        settings.UpdateLayout();
                        var controls=Children(settings).ToArray();
                        Assert.Single(controls,x=>AutomationProperties.GetAutomationId(x)=="SettingsTheme");
                        Assert.Single(controls,x=>AutomationProperties.GetAutomationId(x)=="SettingsAccent");
                        Assert.Single(controls,x=>AutomationProperties.GetAutomationId(x)=="SettingsSave");
                        Assert.False(Assert.Single(controls.OfType<Expander>()).IsExpanded);
                        var settingsRender=new RenderTargetBitmap((int)Math.Ceiling(450*scale),(int)Math.Ceiling(650*scale),dpi,dpi,PixelFormats.Pbgra32);
                        settingsRender.Render(settings);
                    }
                }
                finally{app.Shutdown();}
            }
            catch(Exception e){error=e;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)),"WPF dispatcher test did not stop");
        if(error is not null)ExceptionDispatchInfo.Capture(error).Throw();
    }
}