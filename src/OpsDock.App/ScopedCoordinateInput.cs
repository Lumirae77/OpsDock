using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace OpsDock.App;
// Scoped background coordinate input, selected-window WGC witness only. Handles resolved
// locally from a trusted capture witness; the request contains only frame ID + pixels.
internal static class ScopedCoordinateInput
{
    internal readonly record struct Point(int X,int Y);
    internal enum Kind { Click, DoubleClick, Scroll, Drag }
    internal readonly record struct Request(Guid FrameId, Kind Kind, Point Start, Point End, int Wheel=0);
    internal sealed class Witness(Guid id,int width,int height,long created)
    {
        internal Guid Id {get;}=id;
        internal int Width {get;}=width;
        internal int Height {get;}=height;
        internal long Created {get;}=created;
        private int taken;
        internal bool Take()=>Interlocked.Exchange(ref taken,1)==0;
        internal bool Fresh=>Stopwatch.GetElapsedTime(Created)<TimeSpan.FromSeconds(15);
        internal bool Contains(Point p)=>p.X>=0&&p.Y>=0&&p.X<Width&&p.Y<Height;
    }
    internal readonly record struct Route(string Identity,nint Handle,Point Client,Point Screen,bool DoubleClick,string? UiaIdentity=null);
    internal readonly record struct Message(uint Id,nint W,nint L);
    internal interface IEndpoint
    {
        bool IsCurrent();
        Route? Resolve(Point framePoint); // must reject off-root/obscured/non-client
        bool Deliver(Route expected,Message message); // sync; failure is uncertain
        bool Cancel(Route original); // exact endpoint only; WM_CANCELMODE, never synthetic UP
    }
    private const uint Move=0x200,Down=0x201,Up=0x202,Double=0x203,Wheel=0x20a,CancelMode=0x1f;
    internal static string Run(Witness witness,Request request,IEndpoint endpoint,Func<bool> frameCurrent,
        Func<bool> grantCurrent,CancellationToken cancel,Func<Point,Func<bool>,string?>? semanticClick=null,
        Func<string?>? renewProof=null)
    {
        // Every attempt consumes one local witness. No stale/replay path.
        if(!witness.Take()||request.FrameId!=witness.Id||!witness.Contains(request.Start)||
           !Enum.IsDefined(request.Kind)) return "not_dispatched:invalid_request";
        if(!witness.Fresh)return "not_dispatched:frame_expired";
        if(cancel.IsCancellationRequested||!grantCurrent())return "not_dispatched:access_revoked";
        if(!endpoint.IsCurrent())return "not_dispatched:scope_changed";
        if(request.Kind==Kind.Scroll?(request.Wheel is < -3 or > 3 or 0):request.Wheel!=0)return "not_dispatched:invalid_request";
        if(request.Kind==Kind.Drag&&(!witness.Contains(request.End)||request.End==request.Start))return "not_dispatched:invalid_request";
        if(renewProof is null&&!frameCurrent())return "not_dispatched:frame_expired";
        // A production recapture is intentionally deferred until after read-only preflight.
        // Legacy test callers with no renewal retain their original initial proof gate.
        // The optional selected-root semantic route is considered only for Click.
        // Null explicitly means no dispatch attempt; any other receipt is terminal.
        // Never retry using native messages after a provider call or uncertain error.
        if(request.Kind==Kind.Click&&semanticClick is not null)
        {
            string? semantic;
            try { semantic=semanticClick(request.Start,()=>Gate()&&(renewProof is not null||frameCurrent())); }
            catch(Exception) {
#if OPSDOCK_CONSUMER_VALIDATION
                CoordinateQaTrace.Record("semantic_route_exception");
#endif
                return "outcome_unknown";
            }
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record(semantic is null?"semantic_route_denied":"semantic_route_terminal");
#endif
            if(semantic is not null)return semantic;
            if(cancel.IsCancellationRequested||!grantCurrent())return "not_dispatched:access_revoked";
            if(!endpoint.IsCurrent())return "not_dispatched:scope_changed";
            if(!witness.Fresh||renewProof is null&&!frameCurrent())return "not_dispatched:frame_expired";
        }
#if OPSDOCK_CONSUMER_VALIDATION
        CoordinateQaTrace.Record("legacy_route");
#endif
        var first=endpoint.Resolve(request.Start);
        if(first is null)return "not_dispatched:input_blocked";
        var initial=first.Value;
        if(request.Kind==Kind.DoubleClick&&!initial.DoubleClick)return "not_dispatched:unsupported_gesture";
        // Preflight every drag point. Same exact child endpoint throughout.
        // No OLE / cross-child / cross-window / physical mouse capture fallback.
        List<(Point Point,uint Msg,nint W)> sequence=[];
        switch(request.Kind)
        {
            case Kind.Click:
                sequence.Add((request.Start,Down,1));sequence.Add((request.Start,Up,0));break;
            case Kind.DoubleClick:
                sequence.Add((request.Start,Down,1));sequence.Add((request.Start,Up,0));
                sequence.Add((request.Start,Double,1));sequence.Add((request.Start,Up,0));break;
            case Kind.Scroll:
                sequence.Add((request.Start,Wheel,(nint)(uint)((ushort)(short)(request.Wheel*120)<<16)));break;
            case Kind.Drag:
                sequence.Add((request.Start,Down,1));
                for(int i=1;i<=8;i++)
                {
                    var p=new Point((int)(request.Start.X+((long)request.End.X-request.Start.X)*i/8),
                        (int)(request.Start.Y+((long)request.End.Y-request.Start.Y)*i/8));
                    sequence.Add((p,Move,1));
                }
                sequence.Add((request.End,Up,0));break;
        }
        var planned=new List<(Point Point,Route Route,Message Message)>();
        foreach(var step in sequence)
        {
            var route=endpoint.Resolve(step.Point);
            if(!Gate()||route is not { } exact||exact.Identity!=initial.Identity||exact.Handle!=initial.Handle||exact.UiaIdentity!=initial.UiaIdentity||
               !Pack(step.Msg==Wheel?exact.Screen:exact.Client,out nint packed))return "not_dispatched:input_blocked";
            planned.Add((step.Point,exact,new(step.Msg,step.W,packed)));
        }
        if(!Gate())return "not_dispatched:scope_changed";
        // Preflight routes and packing may be slow. Only now reacquire the exact
        // original WGC hash, then re-resolve the first endpoint before dispatch.
        if(renewProof is not null)
        {
            string? refusal;
            try { refusal=renewProof(); }
            catch(OperationCanceledException) { return "not_dispatched:access_revoked"; }
            catch(Exception) { return "not_dispatched:target_unavailable"; }
            if(refusal is not null)return refusal;
            if(cancel.IsCancellationRequested||!grantCurrent())return "not_dispatched:access_revoked";
            if(!endpoint.IsCurrent())return "not_dispatched:scope_changed";
        }
        if(!frameCurrent())return "not_dispatched:frame_expired";
        bool started=false,pressed=false,cancelled=false;
        string Abort(string reason)
        {
            if(pressed&&!cancelled)
            {
                cancelled=true;
                // Cleanup only against originally bound endpoint; no left-up
                // (which could finish click after Stop), no global input.
                if(!endpoint.Cancel(initial))return "outcome_unknown";
            }
            return reason;
        }
        foreach(var item in planned)
        {
            if(!Gate()||endpoint.Resolve(item.Point)!=item.Route||!Gate())
                return started?Abort("partial_cancelled"):"not_dispatched:input_blocked";
            // Resolve can invoke a slow UIA provider. Revalidate proof AFTER the last resolution.
            if(!started&&!frameCurrent())return "not_dispatched:frame_expired";
            started=true;
            if(item.Message.Id is Down or Double)pressed=true;
            // A timeout may already have dispatched this message. Never retry.
            if(!endpoint.Deliver(item.Route,item.Message))return Abort("outcome_unknown");
            if(item.Message.Id==Up)pressed=false;
        }
        if(!Gate())return "dispatched_unverified_scope_changed";
        return "dispatched_unverified"; // WndProc return is NOT observed application effect.
        bool Gate()=>!cancel.IsCancellationRequested&&witness.Fresh&&grantCurrent()&&endpoint.IsCurrent();
    }
    internal static bool Pack(Point p,out nint packed)
    {
        packed=0;if(p.X is < short.MinValue or > short.MaxValue||p.Y is < short.MinValue or > short.MaxValue)return false;
        packed=(nint)(uint)((ushort)(short)p.X|((uint)(ushort)(short)p.Y<<16));return true;
    }
    // Native implementation requires a locally-created endpoint with a fixed
    // selected root and process creation stamp. It cannot resolve foreign windows.
    internal sealed class NativeEndpoint : IEndpoint
    {
        private readonly nint root;
        private readonly int pid;
        private readonly long birth;
        private readonly Box capture,rootClient,monitorBounds;
        private readonly nint monitor;
        private readonly uint dpi;
        private readonly Func<bool> scopeCurrent;
        private readonly string rootStamp;
        private readonly Func<Point,string?> uiaPoint;
        private NativeEndpoint(nint root,int pid,long birth,Box capture,Box client,nint monitor,Box monitorBounds,uint dpi,string stamp,Func<bool> scopeCurrent,Func<Point,string?> uiaPoint)
        {this.root=root;this.pid=pid;this.birth=birth;this.capture=capture;rootClient=client;this.monitor=monitor;this.monitorBounds=monitorBounds;this.dpi=dpi;rootStamp=stamp;this.scopeCurrent=scopeCurrent;this.uiaPoint=uiaPoint;}
        internal int Width=>capture.Right-capture.Left;
        internal int Height=>capture.Bottom-capture.Top;
        internal static NativeEndpoint? CreateForWindow(nint root,int selectedPid,long birth,Func<bool> scopeCurrent,Func<Point,string?> uiaPoint)
        {
            // Native selected-window controller supplies PID/creation stamp, never RPC.
            using var context=PhysicalDpi.TryEnter();
            if(context is null||root==0||selectedPid==Environment.ProcessId||!RootOk(root,selectedPid,birth)||
                !Client(root,out var box)||!GetWindowRect(root,out var entire)||
                DwmGetWindowAttribute(root,9,out var capture,Marshal.SizeOf<Box>())!=0||!entire.Contains(capture)||!capture.Contains(box)||
                !Stamp(root,selectedPid,root,out string stamp))return null;
            uint dpi=GetDpiForWindow(root);
            if(dpi==0||!MonitorGeometry(root,out nint monitor,out var monitorBounds)||!monitorBounds.Contains(capture))return null;
            // WGC frame must match DWM extended-frame geometry exactly.
            // No source cropping or inferred origin.
            return new NativeEndpoint(root,selectedPid,birth,capture,box,monitor,monitorBounds,dpi,stamp,scopeCurrent,uiaPoint);
        }
        public bool IsCurrent()
        {
            using var context=PhysicalDpi.TryEnter();
            return context is not null&&scopeCurrent()&&RootOk(root,pid,birth)&&
                Stamp(root,pid,root,out var now)&&now==rootStamp&&GetDpiForWindow(root)==dpi&&
                Client(root,out var box)&&box==rootClient&&
                DwmGetWindowAttribute(root,9,out var currentCapture,Marshal.SizeOf<Box>())==0&&currentCapture==capture&&MonitorGeometry(root,out nint currentMonitor,out var currentBounds)&&
                currentMonitor==monitor&&currentBounds==monitorBounds&&NoPhysicalButton();
        }
        // Geometry-only mapping for root-local UIA; does not query the global hit-test
        // or use/reposition the physical cursor. Same captured client and DPI checks.
        internal Point? SemanticPoint(Point framePoint)
        {
            using var context=PhysicalDpi.TryEnter();
            if(context is null||!IsCurrent()||framePoint.X<0||framePoint.Y<0||framePoint.X>=Width||framePoint.Y>=Height)return null;
            var p=new NativePoint{X=checked(capture.Left+framePoint.X),Y=checked(capture.Top+framePoint.Y)};
            return rootClient.Contains(p)?new Point(p.X,p.Y):null;
        }
        public Route? Resolve(Point framePoint)
        {
            using var context=PhysicalDpi.TryEnter();
            if(context is null||!IsCurrent()||framePoint.X<0||framePoint.Y<0||framePoint.X>=Width||framePoint.Y>=Height)return null;
            var p=new NativePoint{X=checked(capture.Left+framePoint.X),Y=checked(capture.Top+framePoint.Y)};
            if(!rootClient.Contains(p))return null;
            // A covered root/child is not safe to route by visual coordinates.
            // WindowFromPoint is a pure query; never click the returned foreign HWND.
            nint child=WindowFromPoint(p);
            if(child==0||!Stamp(child,pid,root,out var id)||!Client(child,out var childBox)||!childBox.Contains(p)||
                !IsWindowVisible(child)||!IsWindowEnabled(child)||GetDpiForWindow(child)!=dpi||
                !PerMonitorAware(child))return null;
            var client=p;
            if((GetWindowLongW(child,-20)&0x00400000)!=0||!ScreenToClient(child,ref client))return null; // RTL not yet supported
            if(!Pack(new(client.X,client.Y),out _)||!Pack(new(p.X,p.Y),out _))return null;
            uint style=GetClassLongW(child,-26);
            string? semantic=uiaPoint(new Point(p.X,p.Y));
            return semantic is null?null:new Route(id,child,new(client.X,client.Y),new(p.X,p.Y),(style&8)!=0,semantic);
        }
        public bool Deliver(Route expected,Message message)
        {
            using var context=PhysicalDpi.TryEnter();
            if(context is null||!IsCurrent()||!Stamp(expected.Handle,pid,root,out var id)||id!=expected.Identity||
                WindowFromPoint(new NativePoint{X=expected.Screen.X,Y=expected.Screen.Y})!=expected.Handle)return false;
            // Only fixed integer-only mouse messages (no WM_USER, pointers, arbitrary messages).
            if(message.Id is not (Move or Down or Up or Double or Wheel))return false;
            if(!Pack(message.Id==Wheel?expected.Screen:expected.Client,out nint packed)||message.L!=packed)return false;
            if(message.Id==Wheel)
            {
                long w=message.W.ToInt64();
                int delta=(short)(w>>16);
                if((w&0xffff)!=0||delta is < -360 or > 360 or 0||delta%120!=0)return false;
            }
            else if(message.W!=(nint)(message.Id==Up?0:1))return false;
            if(message.Id==Double&&!expected.DoubleClick)return false;
            // Enforce actual same point/child/client mapping at native boundary.
            if(Resolve(new Point(expected.Screen.X-capture.Left,expected.Screen.Y-capture.Top))!=expected||!IsCurrent())return false;
            return Send(expected.Handle,message);
        }
        public bool Cancel(Route original)
        {
            using var context=PhysicalDpi.TryEnter();
            // Revocation intentionally does not block this one cleanup. Check same
            // root, PID, birth and full ancestor chain; never cancel another HWND.
            return context is not null&&RootOk(root,pid,birth)&&Stamp(original.Handle,pid,root,out var id)&&
                id==original.Identity&&Send(original.Handle,new(CancelMode,0,0));
        }
        private static bool Send(nint hwnd,Message m)=>hwnd!=0&&hwnd!=(nint)0xffff&&
            SendMessageTimeout(hwnd,m.Id,m.W,m.L,0x1|0x2|0x20,200,out _)!=0;
        private static bool NoPhysicalButton()=> (GetAsyncKeyState(1)&0x8000)==0&&(GetAsyncKeyState(2)&0x8000)==0&&(GetAsyncKeyState(4)&0x8000)==0;
        private static bool RootOk(nint hwnd,int pid,long birth)
        {
            if(!IsWindow(hwnd)||GetAncestor(hwnd,2)!=hwnd||!IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd)||IsIconic(hwnd)||!PerMonitorAware(hwnd))return false;
            if(GetWindowThreadProcessId(hwnd,out uint current)==0||current!=(uint)pid)return false;
            try{using var p=Process.GetProcessById(pid);return p.StartTime.ToUniversalTime().Ticks==birth;}
            catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}catch(System.ComponentModel.Win32Exception){return false;}
        }
        private static bool PerMonitorAware(nint hwnd)=>GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd))==2;
        private static bool Stamp(nint child,int pid,nint root,out string identity)
        {
            identity="";if(child==0||GetAncestor(child,2)!=root)return false;
            var chain=new StringBuilder();
            nint node=child;
            for(int i=0;i<32&&node!=0;i++)
            {
                uint tid=GetWindowThreadProcessId(node,out uint current);
                var name=new StringBuilder(256);
                if(tid==0||current!=(uint)pid||GetClassNameW(node,name,name.Capacity)==0||!GetWindowRect(node,out var r))return false;
                chain.Append(node.ToInt64()).Append(':').Append(tid).Append(':').Append(name).Append(':').Append(r).Append(';');
                if(node==root){identity=chain.ToString();return true;}
                node=GetAncestor(node,1);
            }
            return false;
        }
        private static bool MonitorGeometry(nint root,out nint handle,out Box bounds)
        {
            handle=MonitorFromWindow(root,0);bounds=default;
            if(handle==0)return false;
            var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
            if(!GetMonitorInfoW(handle,ref info))return false;
            bounds=info.Monitor;return true;
        }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo {public uint Size;public Box Monitor,Work;public uint Flags;}
        [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);
        private static bool Client(nint hwnd,out Box box)
        {
            box=default;if(!GetClientRect(hwnd,out var r)||r.Right<=r.Left||r.Bottom<=r.Top)return false;
            var a=new NativePoint{X=r.Left,Y=r.Top};var b=new NativePoint{X=r.Right,Y=r.Bottom};
            if(!ClientToScreen(hwnd,ref a)||!ClientToScreen(hwnd,ref b))return false;
            box=new Box(a.X,a.Y,b.X,b.Y);return box.Right>box.Left&&box.Bottom>box.Top;
        }
        [StructLayout(LayoutKind.Sequential)] private struct NativePoint{public int X,Y;}
        [StructLayout(LayoutKind.Sequential)] private readonly record struct Box(int Left,int Top,int Right,int Bottom)
        { internal bool Contains(NativePoint p)=>p.X>=Left&&p.X<Right&&p.Y>=Top&&p.Y<Bottom;
          internal bool Contains(Box b)=>b.Left>=Left&&b.Right<=Right&&b.Top>=Top&&b.Bottom<=Bottom; }
        private sealed class PhysicalDpi(nint previous):IDisposable
        { public void Dispose()=>SetThreadDpiAwarenessContext(previous);
          internal static PhysicalDpi? TryEnter(){nint p=SetThreadDpiAwarenessContext((nint)(-4));return p==0?null:new PhysicalDpi(p);} }
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out Box box,int size);
        [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint c);
        [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
        [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint c);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
        [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flag);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd,StringBuilder c,int n);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(nint hwnd);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
        [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint p);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd,out Box r);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd,out Box r);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd,ref NativePoint p);
        [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ScreenToClient(nint hwnd,ref NativePoint p);
        [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd,int index);
        [DllImport("user32.dll")] private static extern uint GetClassLongW(nint hwnd,int index);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW")] private static extern nint SendMessageTimeout(nint hwnd,uint msg,nint w,nint l,uint flags,uint timeout,out nint result);
    }
}
