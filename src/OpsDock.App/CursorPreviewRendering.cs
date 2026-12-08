using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpsDock.Infrastructure;

namespace OpsDock.App;

// Narrow preview-only mitigation. Does not change Windows compatibility, driver or display settings.
internal static class CursorPreviewRendering
{
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint first,nint second);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

    private static RenderMode mode;

    internal static void BeforeStartup(string[] args)
    {
        mode = !ConsumerBuild.Enabled || args.Contains("--safe-rendering", StringComparer.Ordinal) ||
            Environment.GetEnvironmentVariable("OPSDOCK_SOFTWARE_RENDERING") == "1"
            ? RenderMode.SoftwareOnly : RenderMode.Default;
        RenderOptions.ProcessRenderMode = mode;
        Write($"startup: WPF {mode}");
    }
    internal static void Trace(Window window)
    {
        window.SourceInitialized+=(_,_) =>
        {
            if(PresentationSource.FromVisual(window) is HwndSource source && source.CompositionTarget is { } target)
                target.RenderMode = mode;
            Describe("source",window);
        };
        window.Loaded+=(_,_)=>Describe("loaded",window);
        window.ContentRendered+=(_,_)=>Describe("content-rendered",window);
        var timer=new DispatcherTimer(DispatcherPriority.Background,window.Dispatcher){Interval=TimeSpan.FromSeconds(2)};
        timer.Tick+=(_,_)=>{timer.Stop();Describe("after-2s",window);};
        timer.Start();
        window.Closed+=(_,_)=>timer.Stop();
    }
    private static void Describe(string phase,Window window)
    {
        var source=PresentationSource.FromVisual(window) as HwndSource;
        nint hwnd=source?.Handle??0;
        var mode=source?.CompositionTarget?.RenderMode.ToString()??"no-target";
        var pm=hwnd!=0&&AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(hwnd),new nint(-4));
        var dpi=hwnd==0?0:GetDpiForWindow(hwnd);
        var count=window.Content is DependencyObject content?VisualTreeHelper.GetChildrenCount(content):0;
        Write(FormattableString.Invariant($"{phase}: pmv2={pm}, dpi={dpi}, render={mode}, visible={window.IsVisible}, size={window.ActualWidth:F0}x{window.ActualHeight:F0}, children={count}, tier={RenderCapability.Tier>>16}"));
    }
    internal static void Milestone(string name) => Write(name);

    private static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(Path.Combine(AppPaths.LogDirectory,"startup-render.log"),
                DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" "+line+Environment.NewLine);
        }
        catch(IOException){} catch(UnauthorizedAccessException){}
    }
}