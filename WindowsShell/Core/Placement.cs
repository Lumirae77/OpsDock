namespace OpsDock.WindowsShell;

public enum WindowMode { Normal, Minimized, Maximized }
public enum WindowPlacementAction { MoveWithin, MoveAcross, Minimize, Maximize, Restore }
public readonly record struct PixelBox(int X,int Y,int Width,int Height)
{
    public long Right=>(long)X+Width;
    public long Bottom=>(long)Y+Height;
    public bool Valid=>Width>0&&Height>0&&Right<=int.MaxValue&&Bottom<=int.MaxValue;
}
public readonly record struct DisplaySpace(string Name,PixelBox Work,uint Dpi,bool Primary=false);

public static class Placement
{
    // Within-monitor positions are relative to the work area. Across-monitor moves keep
    // the original normalized placement and scale the size by the DPI ratio.
    public static PixelBox? Destination(PixelBox current,DisplaySpace from,DisplaySpace to,WindowPlacementAction kind,
        int? left=null,int? top=null)
    {
        if(!current.Valid||!from.Work.Valid||!to.Work.Valid||from.Dpi is <72 or >768||to.Dpi is <72 or >768||
            string.IsNullOrWhiteSpace(from.Name)||string.IsNullOrWhiteSpace(to.Name))return null;
        if(kind==WindowPlacementAction.MoveWithin)
        {
            if(from!=to||left is null||top is null||left<0||top<0||left>=to.Work.Width||top>=to.Work.Height)return null;
            return Clamp((long)to.Work.X+left.Value,(long)to.Work.Y+top.Value,current.Width,current.Height,to.Work);
        }
        if(kind!=WindowPlacementAction.MoveAcross||from.Name==to.Name||left is not null||top is not null)return null;
        int Scale(int value)=>(int)Math.Clamp(Math.Round((double)value*to.Dpi/from.Dpi),1,int.MaxValue);
        double fx=Math.Clamp(((double)current.X-from.Work.X)/Math.Max(1L,(long)from.Work.Width-current.Width),0,1);
        double fy=Math.Clamp(((double)current.Y-from.Work.Y)/Math.Max(1L,(long)from.Work.Height-current.Height),0,1);
        int w=Math.Min(Scale(current.Width),to.Work.Width),h=Math.Min(Scale(current.Height),to.Work.Height);
        return Clamp(to.Work.X+(long)Math.Round((to.Work.Width-w)*fx),to.Work.Y+(long)Math.Round((to.Work.Height-h)*fy),w,h,to.Work);
    }

    private static PixelBox Clamp(long x,long y,int width,int height,PixelBox work)
    {
        int w=Math.Min(width,work.Width),h=Math.Min(height,work.Height);
        return new((int)Math.Clamp(x,work.X,work.Right-w),(int)Math.Clamp(y,work.Y,work.Bottom-h),w,h);
    }
}