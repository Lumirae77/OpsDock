namespace OpsDock.WindowActions;

public readonly record struct Pixel(int X,int Y);
public readonly record struct PixelRect(int Left,int Top,int Right,int Bottom)
{
    public bool Valid => Right>Left && Bottom>Top;
    public bool Has(Pixel p) => Valid && p.X>=Left && p.X<Right && p.Y>=Top && p.Y<Bottom;
    public bool Covers(PixelRect r) => r.Valid && Has(new(r.Left,r.Top)) && Has(new(r.Right-1,r.Bottom-1));
}
public readonly record struct CursorFrame(nint Window,int Pid,long ProcessStart,nint Monitor,uint Dpi,
    PixelRect MonitorBounds,PixelRect Client,PixelRect Surface,PixelRect Consent)
{
    public bool Ready => Window!=0 && Pid>0 && ProcessStart>0 && Monitor!=0 && Dpi>0 &&
        MonitorBounds.Covers(Client) && Client.Covers(Surface) && Client.Covers(Consent);
}
public static class CursorGuard
{
    public static bool TryPoint(CursorFrame frame,int x,int y,out Pixel point)
    {
        point=default;
        if(!frame.Ready || x<0 || y<0) return false;
        long px=(long)frame.Client.Left+x,py=(long)frame.Client.Top+y;
        if(px>int.MaxValue || py>int.MaxValue) return false;
        var mapped=new Pixel((int)px,(int)py);
        if(!frame.Client.Has(mapped) || !frame.Surface.Has(mapped)) return false;
        point=mapped;return true;
    }
    public static bool CanInject(CursorFrame captured,CursorFrame live,Pixel original,Pixel current,Pixel point,
        bool consent,bool directAvailable,bool ownHit,bool unchangedInput,bool buttonsUp) =>
        consent && !directAvailable && captured.Ready && captured==live && captured.Consent.Has(original) &&
        current==original && captured.Surface.Has(point) && ownHit && unchangedInput && buttonsUp;
    public static bool CanRestore(CursorFrame captured,CursorFrame live,Pixel original,Pixel current,Pixel point,
        bool verified,bool ownHits,bool unchangedInput,bool buttonsUp) =>
        verified && captured.Ready && captured==live && captured.Consent.Has(original) &&
        current==point && captured.Surface.Has(point) && ownHits && unchangedInput && buttonsUp;
}