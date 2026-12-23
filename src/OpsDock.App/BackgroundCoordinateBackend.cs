using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using System.Windows.Threading;
using OpsDock.ScreenView.Capture;

namespace OpsDock.App;
// One local opaque witness is created from the same raw WGC pixels encoded for
// the model; the share owns its lifetime and consumes it before awaiting action.
internal static class BackgroundCoordinateBackend
{
    internal sealed class Anchor(SemanticWindowBackend.Target target,ScopedCoordinateInput.NativeEndpoint endpoint,Func<bool> current,int[] rootId)
    {
        internal SemanticWindowBackend.Target Target {get;}=target;
        internal ScopedCoordinateInput.NativeEndpoint Endpoint {get;}=endpoint;
        internal int[] RootId {get;}=rootId;
        internal bool Current()=>current()&&Endpoint.IsCurrent();
    }
    internal sealed class Frame(Anchor anchor,Guid id,int sourceWidth,int sourceHeight,int width,int height,long capturedAt,string sha)
    {
        internal Anchor Anchor {get;}=anchor;
        internal Guid Id {get;}=id;
        internal int SourceWidth {get;}=sourceWidth;
        internal int SourceHeight {get;}=sourceHeight;
        internal int Width {get;}=width;
        internal int Height {get;}=height;
        internal string Sha {get;}=sha;
        internal ScopedCoordinateInput.Witness DispatchWitness {get;}=new(id,sourceWidth,sourceHeight,capturedAt);
        private int taken;
        internal bool Take()=>Interlocked.Exchange(ref taken,1)==0;
        internal bool Fresh=>DispatchWitness.Fresh;
    }
    internal static Anchor? CreateAnchor(SemanticScopeBackend scope,Func<bool> authorized)
    {
        if(scope.Mode!="window"||scope.Targets.Count!=1||!authorized()||!scope.IsCurrent())return null;
        var target=scope.Targets[0];
        var identity=target.Identity;
        int[]? rootId=RootId(target);
        if(rootId is null)return null;
        bool Current()=>authorized()&&scope.IsCurrent()&&target.Identity.IsCurrent();
        var endpoint=ScopedCoordinateInput.NativeEndpoint.CreateForWindow(identity.Handle,identity.Pid,
            identity.StartTimeUtcTicks,Current,p=>PointIdentity(target,rootId,p));
        return endpoint is not null&&Current()&&endpoint.IsCurrent()?new Anchor(target,endpoint,Current,rootId):null;
    }
    internal static Frame? Freeze(Anchor anchor,CapturePixels pixels,int encodedWidth,int encodedHeight,long sampleAt)
    {
        if(!anchor.Current()||pixels.Width!=anchor.Endpoint.Width||pixels.Height!=anchor.Endpoint.Height||
            !Dimensions(encodedWidth,encodedHeight,pixels.Width,pixels.Height)||
            pixels.Bgra.LongLength!=(long)pixels.Width*pixels.Height*4||
            Stopwatch.GetElapsedTime(sampleAt)>=TimeSpan.FromSeconds(15))return null;
        string hash=Convert.ToHexString(SHA256.HashData(pixels.Bgra));
        return anchor.Current()?new Frame(anchor,Guid.NewGuid(),pixels.Width,pixels.Height,encodedWidth,encodedHeight,sampleAt,hash):null;
    }
    internal static bool Dimensions(int width,int height,int sourceWidth,int sourceHeight)=>
        width is >0 and <=1280&&height is >0 and <=1280&&sourceWidth>=width&&sourceHeight>=height&&
        sourceWidth is >0 and <=32768&&sourceHeight is >0 and <=32768&&
        (long)sourceWidth*sourceHeight<=16_777_216;
    internal static bool TryMap(int x,int y,int width,int height,int sourceWidth,int sourceHeight,out ScopedCoordinateInput.Point point)
    {
        point=default;if(!Dimensions(width,height,sourceWidth,sourceHeight)||x<0||y<0||x>=width||y>=height)return false;
        // Use the center of the displayed pixel in the unscaled WGC source.
        long sx=((2L*x+1)*sourceWidth)/(2L*width),sy=((2L*y+1)*sourceHeight)/(2L*height);
        if(sx<0||sy<0||sx>=sourceWidth||sy>=sourceHeight)return false;
        point=new((int)sx,(int)sy);return true;
    }
    internal static async Task<string> DispatchAsync(Frame witness,BackgroundCoordinateRequest request,Func<bool> authorized,
        CancellationToken token,Func<Func<string>,Task<string>> runNative)
    {
        if(!witness.Take()||request.FrameId!=witness.Id||
           !TryMap(request.X,request.Y,witness.Width,witness.Height,witness.SourceWidth,witness.SourceHeight,out var start))return "not_dispatched:invalid_request";
        if(!witness.Fresh)return "not_dispatched:frame_expired";
        if(!authorized()||token.IsCancellationRequested)return "not_dispatched:access_revoked";
        var end=start;
        if(request.Kind==ScopedCoordinateInput.Kind.Drag&&(!TryMap(request.ToX,request.ToY,witness.Width,witness.Height,witness.SourceWidth,witness.SourceHeight,out end)||end==start))return "not_dispatched:invalid_request";
        bool Current()=>!token.IsCancellationRequested&&witness.Fresh&&authorized()&&witness.Anchor.Current();
        bool nativeStarted=false;
        // Capture belongs to the caller's WPF dispatcher. The native worker may
        // wait on an async dispatcher operation; the owner awaits the worker
        // asynchronously. Never block the owner or create a new dispatcher.
        var owner=Dispatcher.FromThread(Thread.CurrentThread);
        if(owner is null||owner.HasShutdownStarted||owner.HasShutdownFinished)return "not_dispatched:target_unavailable";
        long proofAt=0;
        string? Invalidity()
        {
            if(token.IsCancellationRequested||!authorized())return "not_dispatched:access_revoked";
            if(!witness.Fresh)
            {
#if OPSDOCK_CONSUMER_VALIDATION
                CoordinateQaTrace.Record("witness_expired");
#endif
                return "not_dispatched:frame_expired";
            }
            return witness.Anchor.Current()?null:"not_dispatched:scope_changed";
        }
        bool FrameCurrent()
        {
            if(Invalidity() is not null)return false;
            long proof=Interlocked.Read(ref proofAt);
            if(proof!=0&&Stopwatch.GetElapsedTime(proof)<TimeSpan.FromSeconds(2))return true;
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record("recapture_proof_expired");
#endif
            return false;
        }
        async Task<string?> RecaptureAsync()
        {
            Interlocked.Exchange(ref proofAt,0);
            if(Invalidity() is { } invalid)return invalid;
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record("recapture_proof_begin");
#endif
            // Only exact selected WGC pixels from original immutable witness.
            // No cached/remote PNG and no change of the original 15s lifetime.
            using var capture=BoundWindowCapture.OpenAfterConsent(witness.Anchor.Target.Identity,Current,preferNativePacing:false);
            var sample=await capture.PollAsync(token);
            long sampledAt=Stopwatch.GetTimestamp();
            if(sample.Pixels is not { } pixels)return "not_dispatched:target_unavailable";
            try
            {
                if(Invalidity() is { } revoked)return revoked;
                if(pixels.Width!=witness.SourceWidth||pixels.Height!=witness.SourceHeight||
                    pixels.Bgra.LongLength!=(long)pixels.Width*pixels.Height*4||
                    Convert.ToHexString(SHA256.HashData(pixels.Bgra))!=witness.Sha)
                {
#if OPSDOCK_CONSUMER_VALIDATION
                    CoordinateQaTrace.Record("recapture_proof_changed");
#endif
                    return "not_dispatched:frame_changed";
                }
                if(Invalidity() is { } changed)return changed;
                Interlocked.Exchange(ref proofAt,sampledAt);
#if OPSDOCK_CONSUMER_VALIDATION
                CoordinateQaTrace.Record("recapture_proof_same");
#endif
                return null;
            }
            finally{CryptographicOperations.ZeroMemory(pixels.Bgra);}
        }
        int proofRequested=0;
        string? RenewProof()
        {
            // At most one recapture per consumed witness. A semantic attempt
            // that reached this boundary is terminal even if final identity fails.
            if(Interlocked.Exchange(ref proofRequested,1)!=0)return "not_dispatched:invalid_request";
            if(Invalidity() is { } invalid)return invalid;
            // Defensive guard against someone passing an inline owner-thread runner.
            if(owner.CheckAccess()||owner.HasShutdownStarted||owner.HasShutdownFinished)return "not_dispatched:target_unavailable";
            try
            {
                Func<Task<string?>> renew=RecaptureAsync;
                return owner.InvokeAsync(renew,DispatcherPriority.Normal,token)
                    .Task.Unwrap().WaitAsync(token).GetAwaiter().GetResult();
            }
            catch(OperationCanceledException){return "not_dispatched:access_revoked";}
            catch(Exception ex) when(ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.IO.IOException or ExternalException or System.ComponentModel.Win32Exception)
            {return Invalidity()??"not_dispatched:target_unavailable";}
        }
        try
        {
            if(Invalidity() is { } invalid)return invalid;
            var nativeRequest=new ScopedCoordinateInput.Request(witness.Id,request.Kind,start,end,request.Wheel);
            nativeStarted=true;
            return await runNative(()=>ScopedCoordinateInput.Run(witness.DispatchWitness,nativeRequest,witness.Anchor.Endpoint,
                FrameCurrent,Current,token,(point,gate)=>
                {
                    if(witness.Anchor.Endpoint.SemanticPoint(point) is not { } screen)return null;
                    var backend=new SemanticWindowBackend(witness.Anchor.Target);
                    return backend.TryInvokeButtonAt(screen.X,screen.Y,witness.Anchor.RootId,token,gate,RenewProof,FrameCurrent);
                },RenewProof)).WaitAsync(token);
        }
        catch(Exception ex) when(ex is OperationCanceledException or ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.IO.IOException or ExternalException or System.ComponentModel.Win32Exception)
        {return nativeStarted?"outcome_unknown":"not_dispatched:target_unavailable";}
    }
    private static int[]? RootId(SemanticWindowBackend.Target target)
    {
        try
        {
            var root=AutomationElement.FromHandle(target.Identity.Handle);
            return root is not null&&root.Current.ProcessId==target.Identity.Pid&&AllowedAncestor(root)?root.GetRuntimeId():null;
        }
        catch(Exception e) when(ProviderFailure(e)){return null;}
    }
    private static bool SameRoot(SemanticWindowBackend.Target target,int[] rootId)=>RootId(target) is { } now&&now.AsSpan().SequenceEqual(rootId);
    private static string? PointIdentity(SemanticWindowBackend.Target target,int[] rootId,ScopedCoordinateInput.Point point)
    {
        try
        {
            if(!SameRoot(target,rootId))return null;
            var element=AutomationElement.FromPoint(new System.Windows.Point(point.X,point.Y));
            if(element is null||element.Current.ProcessId!=target.Identity.Pid||
                element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty,true) is not false||
                element.GetCurrentPropertyValue(AutomationElement.IsEnabledProperty,true) is not true||
                element.GetCurrentPropertyValue(AutomationElement.IsOffscreenProperty,true) is not false||
                !element.Current.BoundingRectangle.Contains(point.X,point.Y))return null;
            int[] id=element.GetRuntimeId(); var walker=TreeWalker.RawViewWalker;
            AutomationElement? current=element;
            for(int i=0;i<64&&current is not null;i++)
            {
                if(current.Current.ProcessId!=target.Identity.Pid||!AllowedAncestor(current))return null;
                if(current.GetRuntimeId().AsSpan().SequenceEqual(rootId))
                    return string.Join('.',id.Select(x=>x.ToString(CultureInfo.InvariantCulture)));
                current=walker.GetParent(current);
            }
            return null;
        }
        catch(Exception e) when(ProviderFailure(e)){return null;}
    }
    private static bool AllowedAncestor(AutomationElement element)
    {
        object password=element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty,true);
        if(password is bool known)return !known;
        var role=element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty,true) as ControlType;
        return ReferenceEquals(password,AutomationElement.NotSupported)&&
            (role==ControlType.Window||role==ControlType.Pane||role==ControlType.Group)&&
            !element.TryGetCurrentPattern(ValuePattern.Pattern,out _)&&!element.TryGetCurrentPattern(TextPattern.Pattern,out _);
    }
    private static bool ProviderFailure(Exception ex)=>ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or TimeoutException;
}
