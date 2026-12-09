namespace OpsDock.WindowActions;

public sealed class SessionPointerReturn
{
    private FramePoint? original,expected;
    private uint inputStamp;
    private bool abandoned;
    public bool CanContinue => !abandoned;
    public void Begin(FramePoint point,uint stamp,bool pointer)
    {
        if(abandoned)return;
        if(expected is {} e&&(e!=point||inputStamp!=stamp)){abandoned=true;return;}
        if(pointer&&original is null){original=expected=point;inputStamp=stamp;}
    }
    public void EndMove(FramePoint actual,FramePoint? dispatchedPointer,uint stamp,bool pointer)
    {
        if(abandoned||original is null)return;
        if(pointer&&dispatchedPointer is {} sent)
        {
            if(actual!=sent){abandoned=true;return;}
            expected=actual;inputStamp=stamp;return;
        }
        if(expected!=actual){abandoned=true;return;}
        if(!pointer)inputStamp=stamp;
    }
    public void Invalidate()=>abandoned=true;
    public FramePoint? Restore(FramePoint current,uint stamp,bool buttonsUp,bool desktopOK,bool originalDisplay)
    {
        if(abandoned||original is not {} start||expected is not {} end||start==end||current!=end||
           stamp!=inputStamp||!buttonsUp||!desktopOK||!originalDisplay)return null;
        abandoned=true;return start;
    }
}
