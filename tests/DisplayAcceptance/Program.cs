using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using WBorder=System.Windows.Controls.Border;
using WSize=System.Windows.Size;

internal static class CheckDisplays
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [STAThread] public static int Main(string[] args)
    {
        if(args.Length!=1)return 2;
        _=SetProcessDpiAwarenessContext(new nint(-4));_=SetThreadDpiAwarenessContext(new nint(-4));
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try
        {
            var binary=typeof(global::OpsDock.App.App).Assembly;
            var expected=Path.Combine(args[0],"OpsDock.App.dll");
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(binary.Location)));
            if(hash!=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(expected))))
                throw new InvalidOperationException("Not the exact packaged app assembly");
            Console.WriteLine("EXACT_RELEASE_ASSEMBLY=True");
            var screens=Forms.Screen.AllScreens;
            if(screens.Length!=2)throw new InvalidOperationException("Expected two physical screens");
            var fg=GetForegroundWindow();
            var build=binary.GetType("OpsDock.App.PultOverview",true)!.GetMethod("Build",BindingFlags.Static|BindingFlags.NonPublic)!;
            foreach(var screen in screens.OrderByDescending(s=>s.Primary))
            {
                var coords=screen.WorkingArea;
                var hp=new HwndSourceParameters("OpsDock acceptance (offscreen)")
                {
                    PositionX=coords.Left+20,PositionY=coords.Top+20,Width=Math.Min(700,coords.Width-40),Height=Math.Min(750,coords.Height-40),
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000080
                };
                using var host=new HwndSource(hp);
                uint dpi=GetDpiForWindow(host.Handle);
                if(dpi==0||Forms.Screen.FromHandle(host.Handle).DeviceName!=screen.DeviceName)
                    throw new InvalidOperationException("Wrong physical screen");
                foreach(var theme in new[]{"Dark","Light"})
                {
                    var dict=new ResourceDictionary{Source=new Uri($"pack://application:,,,/OpsDock.App;component/Themes/{theme}.xaml")};
                    app.Resources.MergedDictionaries.Clear();app.Resources.MergedDictionaries.Add(dict);
                    var panel=(StackPanel)build.Invoke(null,new object?[]{new Model(),"Display protection test",false,null,null})!;
                    var settings=new global::OpsDock.App.Views.SettingsView();
                    var stack=new StackPanel();stack.Children.Add(panel);stack.Children.Add(settings);
                    var root=new WBorder{Child=stack,Background=(SolidColorBrush)dict["AppBackgroundBrush"]};
                    host.RootVisual=root;
                    root.Measure(new WSize(450,850));
                    root.Arrange(new Rect(0,0,450,850));
                    root.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Render);
                    if(Math.Abs(VisualTreeHelper.GetDpi(root).PixelsPerInchX-dpi)>1)
                        throw new InvalidOperationException("WPF did not use physical monitor DPI");
                    int Count(FrameworkElement node,string id)
                    {
                        int n=AutomationProperties.GetAutomationId(node)==id?1:0;
                        for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                            if(VisualTreeHelper.GetChild(node,i) is FrameworkElement next)n+=Count(next,id);
                        return n;
                    }
                    if(Count(root,"PultConnectionState")!=1||Count(root,"PultViewingProtection")!=1||Count(root,"PultLastAction")!=1||
                       Count(root,"SettingsTheme")!=1||Count(root,"SettingsAccent")!=1||Count(root,"SettingsSave")!=1||
                       Count(root,"PultDeveloperInputLab")!=0)
                        throw new InvalidOperationException("Expected controls are not correctly present");
                    var output=new RenderTargetBitmap((int)Math.Ceiling(450*dpi/96d),(int)Math.Ceiling(850*dpi/96d),dpi,dpi,PixelFormats.Pbgra32);
                    output.Render(root);
                    var raw=new byte[output.PixelWidth*output.PixelHeight*4];output.CopyPixels(raw,output.PixelWidth*4,0);
                    if(!raw.Any(b=>b!=0))throw new InvalidOperationException("Empty render");
                    Array.Clear(raw);
                    Console.WriteLine($"SCREEN={(screen.Primary?"primary":"secondary")};DPI={dpi};THEME={theme};CONTROLS_OK=True;RENDER_OK=True");
                    host.RootVisual=null;
                }
            }
            Console.WriteLine($"FOREGROUND_UNCHANGED={GetForegroundWindow()==fg}");
            return GetForegroundWindow()==fg?0:1;
        }
        finally{app.Shutdown();}
    }
    public sealed class Model { public DashboardData Dashboard {get;}=new(); }
    public sealed class DashboardData { public string AgentStatusText {get;}="Connected"; }
}