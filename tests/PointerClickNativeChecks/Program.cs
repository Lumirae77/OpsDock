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
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public Box Monitor,Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Box box);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Box box);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd,ref Pt point);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
    private static bool Contains(Box outer,Box inner)=>inner.Left>=outer.Left&&inner.Top>=outer.Top&&inner.Right<=outer.Right&&inner.Bottom<=outer.Bottom;
    // Test-only finite reason categories; never read/log title, control contents or HWND values.
    private static string InspectAnchor(SemanticWindowBackend.Target target,SemanticScopeBackend scope)
    {
        nint h=target.Identity.Handle,previous=SetThreadDpiAwarenessContext((nint)(-4));
        if(previous==0)return "thread_physical_dpi_context_failed";
        try
        {
            if(!scope.IsCurrent()||!target.Identity.IsCurrent())return "scope_or_target_identity";
            if(GetAncestor(h,2)!=h||!IsWindowVisible(h)||!IsWindowEnabled(h)||IsIconic(h))return "root_visibility_or_state";
            if(GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(h))!=2)return "root_not_per_monitor_aware";
            if(GetDpiForWindow(h)==0)return "root_dpi_unavailable";
            if((GetAsyncKeyState(1)&0x8000)!=0||(GetAsyncKeyState(2)&0x8000)!=0||(GetAsyncKeyState(4)&0x8000)!=0)return "physical_mouse_button_pressed";
            var root=AutomationElement.FromHandle(h);
            if(root is null||root.Current.ProcessId!=target.Identity.Pid||root.GetRuntimeId().Length==0)return "uia_root_identity_unavailable";
            object password=root.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty,true);
            if(password is not false)
            {
                var role=root.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty,true) as ControlType;
                if(!ReferenceEquals(password,AutomationElement.NotSupported)||role is null||
                    (role!=ControlType.Window&&role!=ControlType.Pane&&role!=ControlType.Group)||
                    root.TryGetCurrentPattern(ValuePattern.Pattern,out _)||root.TryGetCurrentPattern(TextPattern.Pattern,out _))
                    return "uia_root_password_unverified";
            }
            if(!GetWindowRect(h,out var entire)||!GetClientRect(h,out var client)||client.Right<=client.Left||client.Bottom<=client.Top)return "window_client_rect_unavailable";
            var a=new Pt{X=client.Left,Y=client.Top};var b=new Pt{X=client.Right,Y=client.Bottom};
            if(!ClientToScreen(h,ref a)||!ClientToScreen(h,ref b))return "client_to_screen_failed";
            client=new Box{Left=a.X,Top=a.Y,Right=b.X,Bottom=b.Y};
            if(DwmGetWindowAttribute(h,9,out var capture,Marshal.SizeOf<Box>())!=0)return "dwm_capture_bounds_unavailable";
            if(!Contains(entire,capture))return "dwm_outside_window_rect";
            if(!Contains(capture,client))return "client_outside_dwm_capture";
            var m=MonitorFromWindow(h,0);var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
            if(m==0||!GetMonitorInfoW(m,ref info))return "monitor_geometry_unavailable";
            if(!Contains(info.Monitor,capture))return "capture_outside_single_monitor";
            return "visible_root_dpi_uia_and_geometry_pass__stamp_or_race";
        }
        catch(Exception){return "uia_or_native_query_failed";}
        finally{SetThreadDpiAwarenessContext(previous);}
    }
    [STAThread] private static int Main(string[] args)
    {
        // Only our QA process; apphost manifest also declares per-monitor V2.
        // On dotnet-hosted execution this explicitly supplies the same awareness before WPF starts.
        _=SetProcessDpiAwarenessContext((nint)(-4));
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
        var target=new Window{Title="OpsDock pointer fixture "+token,Width=320,Height=240,Left=80,Top=80,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=false,Content=new Grid{Children={button}}};
        // This distinct top-level synthetic window covers the target button,
        // without changing or touching any other application's state.
        var cover=new Window{Title="OpsDock pointer cover "+token,Width=190,Height=90,Left=145,Top=155,Topmost=true,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=false,Content=new TextBlock{Text="Synthetic cover"}};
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
            // Wait for synthetic WPF layout and DWM geometry to settle; do not retry an action.
            await Task.Delay(350,ct);
            var anchor=BackgroundCoordinateBackend.CreateAnchor(scope,()=>authorized&&!ct.IsCancellationRequested)
                ??throw new InvalidOperationException("fixture geometry anchor unavailable: "+InspectAnchor(target,scope));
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
            // Force a native scheduler delay longer than the old 2s proof.
            // V11 captured before queuing work and failed without dispatch.
            // V12 replans before exactly one original-hash recapture on this WPF
            // dispatcher. The original 15s witness is NOT extended.
            string result=await BackgroundCoordinateBackend.DispatchAsync(witness,request,()=>authorized,ct,
                work=>Task.Run(async()=>{await Task.Delay(2300,ct);return work();},ct));
            if(result!="dispatched_unverified")throw new InvalidOperationException("fixture dispatch: "+result);
            for(int i=0;i<30&&!File.Exists(path);i++)await Task.Delay(100,ct);
            if(!File.Exists(path)||File.ReadAllText(path)!="1")throw new InvalidOperationException("exact synthetic click count not one");
            if(!GetCursorPos(out var after)||cursor.X!=after.X||cursor.Y!=after.Y)throw new InvalidOperationException("physical cursor moved during fixture; keep it still for acceptance");
            authorized=false;
            if(await BackgroundCoordinateBackend.DispatchAsync(witness,request,()=>authorized,ct,work=>Task.Run(work,ct))!="not_dispatched:invalid_request")
                throw new InvalidOperationException("used witness was not rejected");
            Console.WriteLine("PASS delayed native worker (>2s) + fresh exact selected synthetic WGC proof + covered Button Invoke count one; physical cursor unchanged; replay rejected");
        }
        finally
        {
            // Only our exact created fixture process and random temp file.
            if(!proc.HasExited){proc.Kill();await proc.WaitForExitAsync();}
            if(File.Exists(path))File.Delete(path);
        }
    }
}
