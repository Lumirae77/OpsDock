namespace OpsDock.WindowActions;

public readonly record struct MonitorStamp(string Name,int X,int Y,int Width,int Height,uint Dpi);
public readonly record struct VisualTarget(nint Handle,int Pid,long ProcessBirth,int X,int Y,int Width,int Height,bool Foreground);
public readonly record struct VisualClick(Guid Frame,int X,int Y);
public sealed class VisualRound(TimeProvider clock)
{
    private (Guid Id,MonitorStamp Monitor,VisualTarget Target,long When)? pending;
    public Guid Arm(MonitorStamp monitor,VisualTarget target)
    {
        pending=null;
        if(string.IsNullOrWhiteSpace(monitor.Name)||monitor.Width<=0||monitor.Height<=0||monitor.Dpi==0||
            target.Handle==0||target.Pid<=0||target.ProcessBirth<=0||target.Width<=0||target.Height<=0||!target.Foreground)
            return Guid.Empty;
        var id=Guid.NewGuid();
        pending=(id,monitor,target,clock.GetTimestamp());
        return id;
    }

    // Authorization is a local UI gesture attached to this proposed action. Receiving a command cannot grant it.
    // The pixel witness refers to the patch around the proposed point, not the volatile full-monitor image.
    public (int X,int Y)? Consume(VisualClick click,MonitorStamp monitor,VisualTarget target,nint topLevelUnderPoint,
        bool localApproved,bool defaultDesktop,bool pixelWitnessMatches)
    {
        var old=pending;
        if(old is not {} p||p.Id!=click.Frame)return null;
        pending=null;
        if(!localApproved||!defaultDesktop||!pixelWitnessMatches||clock.GetElapsedTime(p.When)>=TimeSpan.FromSeconds(75)||
            p.Monitor!=monitor||p.Target!=target||!target.Foreground||topLevelUnderPoint!=target.Handle||
            click.X<0||click.Y<0||click.X>=monitor.Width||click.Y>=monitor.Height)
            return null;
        long x=(long)monitor.X+click.X,y=(long)monitor.Y+click.Y;
        if(x<int.MinValue||x>int.MaxValue||y<int.MinValue||y>int.MaxValue||
            x<target.X||x>=(long)target.X+target.Width||y<target.Y||y>=(long)target.Y+target.Height)return null;
        return ((int)x,(int)y);
    }
    public void Cancel()=>pending=null;
}