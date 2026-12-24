using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;
using OpsDock.ScreenView.Capture;
namespace OpsDock.App;

// No global enumeration, arbitrary selector or user content. A single pinned
// Calculator package's selected window, under existing explicit visual consent.
internal static class KnownCalculatorReadback
{
    internal static bool IsSupported(SemanticScopeBackend scope,CancellationToken token=default)
    {
        if(scope.Mode!="window"||scope.Targets.Count!=1||!scope.IsCurrent())return false;
        var target=scope.Targets[0];var identity=target.HostedChild??target.Identity;
        bool supported=identity.IsCurrent()&&Package(identity.Pid)&&scope.IsCurrent();
#if OPSDOCK_CONSUMER_VALIDATION
        if(supported&&!token.IsCancellationRequested)
            DiagnoseRoot(scope,token);
#endif
        return supported;
    }
#if OPSDOCK_CONSUMER_VALIDATION
    // Explicit QA visual-window selection only. No children, Name, Value, Text,
    // frame, action or network content. Arming decision above remains unchanged.
    private static void DiagnoseRoot(SemanticScopeBackend scope,CancellationToken token)
    {
        var target=scope.Targets[0];var identity=target.HostedChild??target.Identity;
        bool Current()=>!token.IsCancellationRequested&&scope.IsCurrent()&&identity.IsCurrent();
        try
        {
            if(!Current()||!Package(identity.Pid)){SemanticActionQaTrace.Numeric("root_preflight_revoked");return;}
            if(!Geometry(target.Identity.Handle,out var outer,out _)){SemanticActionQaTrace.Numeric("root_preflight_geometry");return;}
            var root=AutomationElement.FromHandle(identity.Handle);
            if(root is null||root.Current.ProcessId!=identity.Pid){SemanticActionQaTrace.Numeric("root_preflight_uia");return;}
            string rootId=VisibleNumericUiaAdapter.Identity(root);
            var adapter=new VisibleNumericUiaAdapter(root);
            if(!Current()){SemanticActionQaTrace.Numeric("root_preflight_revoked");return;}
            var metadata=adapter.ReadMetadata();
            // Clarify whether the provider used the exact unsupported sentinel
            // (never interpret it as false) or a different unknown status.
            var supplemental=adapter.RootPropertyDiagnostics();
            if(!Current()||!Package(identity.Pid)){SemanticActionQaTrace.Numeric("root_preflight_revoked");return;}
            SemanticActionQaTrace.Numeric("root_preflight_begin");
            foreach(var reason in VisibleNumericReadback.RootIssueCodes(metadata,identity.Pid,rootId,outer))SemanticActionQaTrace.Numeric(reason);
            foreach(var reason in supplemental)SemanticActionQaTrace.Numeric(reason);
            SemanticActionQaTrace.Numeric("root_preflight_end");
        }
        catch(Exception){SemanticActionQaTrace.Numeric("root_preflight_failed");}
    }
#endif
    internal static NumericFrameAgreement.Observation? Read(SemanticScopeBackend scope,Func<bool> leaseCurrent,CancellationToken token)
    {
        bool Lease()=>!token.IsCancellationRequested&&leaseCurrent();
        if(!Lease()||scope.Mode!="window"||scope.Targets.Count!=1){SemanticActionQaTrace.Numeric("read_scope");return null;}
        var target=scope.Targets[0];var identity=target.HostedChild??target.Identity;
        bool Current()=>Lease()&&scope.IsCurrent()&&identity.IsCurrent();
        try
        {
            // Validate package once before accessing any UIA properties and
            // again on the checked identity before return. No process elevation.
            if(!Current()){SemanticActionQaTrace.Numeric("read_identity");return null;}
            if(!Package(identity.Pid)){SemanticActionQaTrace.Numeric("read_package");return null;}
            if(!Geometry(target.Identity.Handle,out var outer,out var extended)){SemanticActionQaTrace.Numeric("read_geometry");return null;}
            var root=AutomationElement.FromHandle(identity.Handle);
            if(root is null||root.Current.ProcessId!=identity.Pid){SemanticActionQaTrace.Numeric("read_uia_root");return null;}
            string rootId=VisibleNumericUiaAdapter.Identity(root);
            bool parseFailed=false;
            string? Normalize(string value){var normalized=NumericFrameAgreement.ParseCalculatorDisplay(value);parseFailed=normalized is null;return normalized;}
            var adapter=new VisibleNumericUiaAdapter(root);
            VisibleNumericReadback.RootEvidence? ProveRoot(VisibleNumericReadback.Metadata metadata)
            {
                // Only exact selected Calculator HWND, never generic UIA ancestors.
                // Never read a Name/Value/Text pattern here. The selected native
                // frame and root HWND must remain visible and unminimized.
                if(!Current()||!Package(identity.Pid)||!NativeRootVisible(target.Identity.Handle,identity.Handle)||
                    !Geometry(target.Identity.Handle,out var newOuter,out var newExtended)||newOuter!=outer||newExtended!=extended)return null;
                var proof=adapter.StructuralRootProof(identity.Handle,metadata);
                if(!Current()||!NativeRootVisible(target.Identity.Handle,identity.Handle))return null;
                return proof;
            }
            var result=VisibleNumericReadback.Read(adapter,identity.Pid,rootId,outer,
                NumericFrameAgreement.ResultAutomationId,Normalize,Lease,Current,token,rootProof:ProveRoot);
            if(result.status!="visible_static_numeric_label"){SemanticActionQaTrace.Numeric(result.status switch{ "unverified_root"=>"read_root_unverified","revoked"=>"read_revoked","incomplete"=>"read_incomplete","ambiguous"=>"read_ambiguous","provider_failed"=>"read_provider_failed",_=>parseFailed?"read_label_parse":"read_slot_unavailable"});return null;}
            if(!Current()||!Package(identity.Pid)||
                !Geometry(target.Identity.Handle,out var outerAfter,out var extendedAfter)||outerAfter!=outer||extendedAfter!=extended){SemanticActionQaTrace.Numeric("read_postproof");return null;}
            SemanticActionQaTrace.Numeric("read_ok");
            return new(result,rootId,outer,extended,Stopwatch.GetTimestamp(),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        catch(Exception){SemanticActionQaTrace.Numeric("read_exception");return null;} // No exception content or labels.
    }
    private static bool NativeRootVisible(nint selected,nint root)=>selected!=0&&root!=0&&
        GetAncestor(selected,2)==selected&&GetAncestor(root,2)==selected&&
        IsWindowVisible(selected)&&IsWindowVisible(root)&&!IsIconic(selected)&&!IsIconic(root)&&
        MonitorFromWindow(root,0)!=0&&SemanticWindowBackend.TryWindowBounds(root,out _);
    private static bool Geometry(nint hwnd,out VisibleNumericReadback.Rect outer,out VisibleNumericReadback.Rect extended)
    {
        outer=extended=default;
        if(!SemanticWindowBackend.TryWindowBounds(hwnd,out var rect)||
            DwmGetWindowAttribute(hwnd,9,out var raw,Marshal.SizeOf<NativeRect>())!=0)return false;
        outer=new(rect.X,rect.Y,rect.Width,rect.Height);
        extended=new(raw.Left,raw.Top,(long)raw.Right-raw.Left,(long)raw.Bottom-raw.Top);
        return outer.Valid&&extended.Valid&&outer.Contains(extended);
    }
    private static bool Package(int pid)
    {
        using var process=OpenProcess(0x1000,false,pid);
        if(process.IsInvalid)return false;
        uint length=256;var family=new StringBuilder((int)length);
        return GetPackageFamilyName(process,ref length,family)==0&&length is >1 and <=256&&
            string.Equals(family.ToString(),NumericFrameAgreement.PackageFamily,StringComparison.Ordinal);
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out NativeRect value,int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int GetPackageFamilyName(SafeProcessHandle process,ref uint length,StringBuilder family);
}
