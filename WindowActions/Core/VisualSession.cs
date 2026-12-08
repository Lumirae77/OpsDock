namespace OpsDock.WindowActions;

public enum VisualSessionOutcome { Confirmed, RejectedBeforeInput, InputOutcomeUnknown }
public readonly record struct SessionSurface(nint Handle,int Pid,long ProcessBirth,MonitorStamp Monitor);
public readonly record struct RoundFrame(Guid Session,Guid Id,SessionSurface Surface);
public readonly record struct RoundAction(Guid Session,Guid Frame,Guid Id);

/// <summary>Single selected window, one fresh frame and at most one live input per round.</summary>
public sealed class VisualSession(TimeProvider time,SessionSurface surface,int actionLimit=8)
{
    public Guid Id {get;}=Guid.NewGuid();
    private readonly object gate=new();
    private readonly long created=time.GetTimestamp();
    private readonly int limit=Math.Clamp(actionLimit,1,16);
    private RoundFrame? pending;
    private RoundAction? active;
    private long frameTick;
    private TimeSpan frameLifetime=TimeSpan.FromSeconds(40);
    private bool closed;
    private int used;
    private bool Live()=>!closed&&used<limit&&time.GetElapsedTime(created)<TimeSpan.FromMinutes(3)&&
        surface.Handle!=0&&surface.Pid>0&&surface.ProcessBirth>0&&!string.IsNullOrWhiteSpace(surface.Monitor.Name);
    public bool CanCapture {get {lock(gate)return Live()&&active is null;}}

    // A snapshot request cannot change the approved window or monitor. Capture must already be authorized.
    public RoundFrame? Capture(Guid session,SessionSurface current,bool visualReadAuthorized)
    {
        lock(gate)
        {
            if(!Live()||active is not null||session!=Id||!visualReadAuthorized)return null;
            if(current!=surface){closed=true;pending=null;return null;}
            var frame=new RoundFrame(Id,Guid.NewGuid(),surface);
            pending=frame;frameTick=time.GetTimestamp();frameLifetime=TimeSpan.FromSeconds(40);return frame;
        }
    }

    public RoundFrame? PromoteReviewed(Guid session,SessionSurface current,long capturedAt,bool delivered)
    {
        lock(gate)
        {
            var ttl=TimeSpan.FromSeconds(12);
            if(!Live()||active is not null||pending is not null||session!=Id||!delivered||current!=surface||
               capturedAt>time.GetTimestamp()||time.GetElapsedTime(capturedAt)>=ttl)return null;
            var frame=new RoundFrame(Id,Guid.NewGuid(),surface);
            pending=frame;frameTick=capturedAt;frameLifetime=ttl;return frame;
        }
    }
    public RoundAction? Begin(Guid session,Guid frame,SessionSurface current,bool safeNow)
    {
        lock(gate)
        {
            if(!Live()||active is not null||session!=Id||pending is not {} p||frame!=p.Id)return null;
            pending=null;
            if(current!=surface){closed=true;return null;}
            if(!safeNow||time.GetElapsedTime(frameTick)>=frameLifetime)return null;
            var round=new RoundAction(Id,p.Id,Guid.NewGuid());
            active=round;used++;return round;
        }
    }

    public bool Finish(RoundAction action,VisualSessionOutcome outcome)
    {
        lock(gate)
        {
            if(active!=action)return false;
            active=null;pending=null;
            if(outcome is not (VisualSessionOutcome.Confirmed or VisualSessionOutcome.RejectedBeforeInput))closed=true;
            return true;
        }
    }
    public void Cancel(){lock(gate){closed=true;pending=null;active=null;}}
}