using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpsDock.App;
using OpsDock.ScreenView.Capture;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X,Y; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out Box box,int size);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Pt p);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Pt point);
    [STAThread] private static int Main(string[] args)
    {
        if(args is ["--fixture",string token] && Guid.TryParseExact(token,"N",out _))return Fixture(token);
        if(args.Length!=0)return 2;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int exit=1;
        app.Startup+=async (_,_)=>{
            try { await CheckAsync();exit=0; }
            catch(Exception e){Console.Error.WriteLine("FAIL synthetic pointer click: "+e.Message);}
            finally{app.Shutdown(exit);}
        };
        return app.Run();
    }
    private static string FileFor(string token)=>Path.Combine(Path.GetTempPath(),"OpsDock-PointerFixture-"+token+".txt");
    private static int Fixture(string token)
    {
        var app=new Application();
        var button=new Button{Content="Synthetic counter button",Width=180,Height=70};
        int count=0;button.Click+=(_,_)=>File.WriteAllText(FileFor(token),(++count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        var target=new Window{Title="OpsDock pointer fixture "+token,Width=320,Height=240,Left=80,Top=80,Content=new Grid{Children={button}}};
        // This distinct top-level synthetic window covers the target button,
        // without changing or touching any other application's state.
        var cover=new Window{Title="OpsDock pointer cover "+token,Width=320,Height=240,Left=80,Top=80,Topmost=true,Content=new TextBlock{Text="Synthetic cover"}};
        app.Startup+=(_,_)=>{target.Show();cover.Show();cover.Activate();};
        return app.Run();
    }
    private static async Task CheckAsync()
    {
        string token=Guid.NewGuid().ToString("N");string path=FileFor(token);
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
        if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--fixture");start.ArgumentList.Add(token);
        using var proc=Process.Start(start)??throw new InvalidOperationException("fixture launch");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        try
        {
            SemanticWindowBackend.Target? target=null;
            for(int i=0;i<80&&target is null;i++){
                target=SemanticWindowBackend.ListWindows().SingleOrDefault(t=>t.Identity.Pid==proc.Id&&t.Title=="OpsDock pointer fixture "+token);
                if(target is null)await Task.Delay(100,ct);
            }
            if(target is null)throw new InvalidOperationException("exact fixture target unavailable");
            var scope=new SemanticScopeBackend("window",[target],[]);
            bool authorized=true;
            var anchor=BackgroundCoordinateBackend.CreateAnchor(scope,()=>authorized&&!ct.IsCancellationRequested)
                ??throw new InvalidOperationException("fixture geometry anchor unavailable");
            var root=AutomationElement.FromHandle(target.Identity.Handle);
            var button=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button))
                ??throw new InvalidOperationException("fixture UIA button unavailable");
            var b=button.Current.BoundingRectangle;
            int x=(int)(b.Left+b.Width/2),y=(int)(b.Top+b.Height/2);
            var hit=GetAncestor(WindowFromPoint(new Pt{X=x,Y=y}),2);
            var cover=SemanticWindowBackend.ListWindows().SingleOrDefault(t=>t.Identity.Pid==proc.Id&&t.Title=="OpsDock pointer cover "+token);
            if(cover is null||hit!=cover.Identity.Handle)throw new InvalidOperationException("fixture cover is not covering exact button");
            if(DwmGetWindowAttribute(target.Identity.Handle,9,out var box,Marshal.SizeOf<Box>())!=0)
                throw new InvalidOperationException("fixture DWM bounds unavailable");
            BackgroundCoordinateBackend.Frame? witness;
            using(var capture=BoundWindowCapture.OpenAfterConsent(target.Identity,()=>authorized&&!ct.IsCancellationRequested,false))
            {
                var sample=await capture.PollAsync(ct);
                if(sample.Pixels is not { } pixels)throw new InvalidOperationException("synthetic capture unavailable");
                try{witness=BackgroundCoordinateBackend.Freeze(anchor,pixels,pixels.Width,pixels.Height,Stopwatch.GetTimestamp());}
                finally{CryptographicOperations.ZeroMemory(pixels.Bgra);}
            }
            if(witness is null)throw new InvalidOperationException("fixture witness not created");
            if(!GetCursorPos(out var cursor))throw new InvalidOperationException("cursor position unavailable");
            var request=new BackgroundCoordinateRequest(witness.Id,ScopedCoordinateInput.Kind.Click,x-box.Left,y-box.Top,0,0,0);
            string result=await BackgroundCoordinateBackend.DispatchAsync(witness,request,()=>authorized,ct,work=>Task.Run(work,ct));
            if(result!="dispatched_unverified")throw new InvalidOperationException("fixture dispatch: "+result);
            for(int i=0;i<30&&!File.Exists(path);i++)await Task.Delay(100,ct);
            if(!File.Exists(path)||File.ReadAllText(path)!="1")throw new InvalidOperationException("exact synthetic click count not one");
            if(!GetCursorPos(out var after)||cursor.X!=after.X||cursor.Y!=after.Y)throw new InvalidOperationException("physical cursor moved during fixture; keep it still for acceptance");
            authorized=false;
            if(await BackgroundCoordinateBackend.DispatchAsync(witness,request,()=>authorized,ct,work=>Task.Run(work,ct))!="not_dispatched:invalid_request")
                throw new InvalidOperationException("used witness was not rejected");
            Console.WriteLine("PASS actual selected synthetic WGC frame + covered Button Invoke count one; physical cursor unchanged; replay rejected");
        }
        finally
        {
            // Only our exact created fixture process and random temp file.
            if(!proc.HasExited){proc.Kill();await proc.WaitForExitAsync();}
            if(File.Exists(path))File.Delete(path);
        }
    }
}
