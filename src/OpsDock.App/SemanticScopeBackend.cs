using System.Diagnostics;
using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;
using Rect = System.Windows.Rect;

namespace OpsDock.App;

internal sealed record SemanticMonitor(string Id, Rectangle Bounds)
{
    public override string ToString() => $"{Id} · {Bounds.Width}×{Bounds.Height} @ {Bounds.X},{Bounds.Y}";
}

internal sealed class SemanticScopeBackend
{
    internal string Mode { get; }
    internal bool ObservationLimited { get; private set; }
    internal string? ObservationDiagnostic { get; private set; }
    internal IReadOnlyList<SemanticWindowBackend.Target> Targets { get; }
    internal IReadOnlyList<SemanticMonitor> Monitors { get; }
    private readonly SemanticMonitor[] topology;
    private readonly object gate = new();
    private Dictionary<string, SemanticWindowBackend> references = new(StringComparer.Ordinal);

    internal SemanticScopeBackend(string mode, IReadOnlyList<SemanticWindowBackend.Target> targets, IReadOnlyList<SemanticMonitor> monitors)
    {
        Mode=mode;
        Targets=targets.ToArray();
        Monitors=monitors.ToArray();
        topology=ListMonitors().ToArray();
        if (mode is not ("window" or "windows" or "monitor" or "desktop") ||
            (mode=="window" && Targets.Count!=1) ||
            (mode=="windows" && Targets.Count<2) ||
            (mode=="monitor" && Monitors.Count!=1) ||
            (mode=="desktop" && (Monitors.Count==0 || !Monitors.SequenceEqual(topology))) ||
            Targets.Count>80 || !Monitors.All(topology.Contains))
            throw new ArgumentException("Invalid scope");
    }

    internal static IReadOnlyList<SemanticMonitor> ListMonitors()
    {
        var result=new List<SemanticMonitor>();
        MonitorEnum callback=(handle,_,_,_) =>
        {
            var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>(), Device="" };
            if (GetMonitorInfo(handle,ref info))
            {
                var b=info.Monitor;
                if(b.Right>b.Left && b.Bottom>b.Top)
                    result.Add(new(info.Device,Rectangle.FromLTRB(b.Left,b.Top,b.Right,b.Bottom)));
            }
            return true;
        };
        bool ok=EnumDisplayMonitors(0,0,callback,0);
        GC.KeepAlive(callback);
        return ok ? result.OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray() : [];
    }

    internal bool IsCurrent()
    {
        if (!SemanticWindowBackend.IsDefaultDesktop()) return false;
        if (Mode is "window" or "windows")
            return Targets.All(t=>new SemanticWindowBackend(t).IsCurrent());
        return topology.Length>0 && topology.SequenceEqual(ListMonitors());
    }

    private bool Allows(Rect bounds)
    {
        if (Mode is "window" or "windows") return true;
        if(bounds.IsEmpty || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
           !double.IsFinite(bounds.Right)||!double.IsFinite(bounds.Bottom)||
           bounds.X<int.MinValue+1 || bounds.Y<int.MinValue+1 ||
           bounds.Right>int.MaxValue-1 || bounds.Bottom>int.MaxValue-1)
            return false;
        var rect=Rectangle.FromLTRB((int)Math.Floor(bounds.Left),(int)Math.Floor(bounds.Top),
            (int)Math.Ceiling(bounds.Right),(int)Math.Ceiling(bounds.Bottom));
        return SemanticScopeGeometry.Contains(rect, Monitors.Select(m=>m.Bounds));
    }

    private bool Eligible(SemanticWindowBackend.Target target)
    {
        if (Mode is "window" or "windows") return Targets.Any(t=>t.Identity==target.Identity);
        return SemanticWindowBackend.TryWindowBounds(target.Identity.Handle,out var b) &&
            Monitors.Any(m=>b.IntersectsWith(new Rect(m.Bounds.X,m.Bounds.Y,m.Bounds.Width,m.Bounds.Height)));
    }

    internal IReadOnlyList<SemanticWindowBackend.Control> Observe(CancellationToken token)
    {
        lock(gate) references.Clear();
        ObservationLimited=false;
        ObservationDiagnostic=null;
        if(!IsCurrent()) { ObservationDiagnostic="target_unavailable"; return []; }
        var selected=Mode is "window" or "windows" ? Targets : SemanticWindowBackend.ListWindows().Where(Eligible).ToArray();
        var result=new List<SemanticWindowBackend.Control>();
        var mapped=new Dictionary<string,SemanticWindowBackend>();
        var watch=Stopwatch.StartNew();
        foreach(var target in selected)
        {
            token.ThrowIfCancellationRequested();
            if(watch.ElapsedMilliseconds>=11000 || result.Count>=256) { ObservationLimited=true; break; }
            if(!Eligible(target)) continue;
            var backend=new SemanticWindowBackend(target,Allows);
            int budget=Math.Min(2200,Math.Max(100,11000-(int)watch.ElapsedMilliseconds));
            foreach(var item in backend.Observe(token, budget))
            {
                if(result.Count>=256) { ObservationLimited=true; break; }
                mapped.Add(item.Ref,backend);
                result.Add(item with { Name=target.Title+" · "+item.Name });
            }
            ObservationLimited |= backend.ObservationLimited;
            ObservationDiagnostic ??= backend.ObservationDiagnostic;
        }
        token.ThrowIfCancellationRequested();
        if(!IsCurrent()) { ObservationDiagnostic="target_changed"; return []; }
        if(result.Count>0) ObservationDiagnostic=null;
        else ObservationDiagnostic ??= "uia_no_supported_controls";
        lock(gate) references=mapped;
        return result;
    }

    internal string Act(string reference,string kind,string? text,CancellationToken token,Func<bool> authorized)
    {
        SemanticWindowBackend? backend;
        lock(gate)
        {
            references.TryGetValue(reference,out backend);
            references.Clear();
        }
        if(backend is null) return "rejected";
        if(!IsCurrent()) return "target_changed";
        return backend.Act(reference,kind,text,token,()=>authorized() && !token.IsCancellationRequested && IsCurrent());
    }

    // Native sequences are deliberately confined to a single selected window;
    // all refs must come from the same observation backend.
    internal SemanticWindowBackend.SequenceResult InvokeSequence(IReadOnlyList<string> refs,CancellationToken token,Func<bool> authorized)
    {
        SemanticWindowBackend? backend=null;
        bool valid=Mode=="window" && Targets.Count==1 && refs.Count is >=1 and <=SemanticWindowBackend.MaximumSequenceSteps;
        lock(gate)
        {
            if(valid)
            foreach(string reference in refs)
            {
                if(!references.TryGetValue(reference,out var candidate) ||
                    (backend is not null && !ReferenceEquals(backend,candidate)))
                {valid=false;break;}
                backend=candidate;
            }
            references.Clear();
        }
        if(!valid || backend is null)
            return new("rejected",refs.Count,0,"unknown_or_expired_control");
        if(token.IsCancellationRequested || !authorized() || !IsCurrent())
            return new("rejected",refs.Count,0,"access_revoked");
        return backend.InvokeSequence(refs,token,()=>{
            using var timing=SemanticActionQaTrace.Measure(SemanticActionQaTrace.Stage.ScopeAuthority);
            return authorized()&&!token.IsCancellationRequested&&IsCurrent();
        });
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor,Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
    }
    private delegate bool MonitorEnum(nint monitor,nint dc,nint rect,nint data);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc,nint rect,MonitorEnum callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
}
