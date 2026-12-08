using System.Runtime.InteropServices;
using OpsDock.VoiceActions;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using Drawing=System.Drawing;

namespace OpsDock.App;

// First bridge integration: the trusted test launch limits this lease to the exact known Calculator.
// General app selection is not inferred from a title or from an arbitrary desktop coordinate.
internal sealed class CalculatorGestureLease(string frameId,long until,KeyState anchor,Drawing.Rectangle area,
    string monitorName,Drawing.Bitmap original) : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Rect box);

    internal GestureOutcome Run(GestureProposal proposal,KeyState? current,Func<bool> approved)
    {
        if(proposal.FrameId!=frameId||DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=until||
            current!=anchor||!approved()||!GetWindowRect(anchor.App.Frame,out var box))return GestureOutcome.Rejected;
        FramePoint At()=>new(proposal.X??-1,proposal.Y??-1);
        MouseSide Side()=>proposal.Button=="right"?MouseSide.Right:MouseSide.Left;
        VisualGesture? gesture=proposal.Kind switch
        {
            "move"=>new VisualGesture.Move(At()),
            "click"=>new VisualGesture.Click(At(),Side()),
            "scroll"=>new VisualGesture.Scroll(At(),proposal.Steps??0),
            "drag"=>new VisualGesture.Drag(At(),new(proposal.ToX??-1,proposal.ToY??-1),Side()),
            "text" when proposal.Text is {} text=>new VisualGesture.Text(text),
            "keys" when proposal.Keys is {} keys=>ParseKeys(keys),
            _=>null
        };
        bool SamePatch(FramePoint at)
        {
            const int r=3;
            if(at.X<r||at.Y<r||at.X+r>=original.Width||at.Y+r>=original.Height)return false;
            using var patch=new Drawing.Bitmap(2*r+1,2*r+1,Drawing.Imaging.PixelFormat.Format24bppRgb);
            using(var g=Drawing.Graphics.FromImage(patch))
                g.CopyFromScreen(area.Left+at.X-r,area.Top+at.Y-r,0,0,patch.Size,Drawing.CopyPixelOperation.SourceCopy);
            for(int y=0;y<patch.Height;y++)for(int x=0;x<patch.Width;x++)
                if(patch.GetPixel(x,y).ToArgb()!=original.GetPixel(at.X-r+x,at.Y-r+y).ToArgb())return false;
            return true;
        }
        if(gesture is null)return GestureOutcome.Rejected;
        if(gesture is VisualGesture.Move or VisualGesture.Click or VisualGesture.Scroll or VisualGesture.Drag)
        {
            if(!SamePatch(At()))return GestureOutcome.Rejected;
            if(gesture is VisualGesture.Drag drag&&!SamePatch(drag.To))return GestureOutcome.Rejected;
        }
        var monitor=new MonitorStamp(monitorName,area.Left,area.Top,area.Width,area.Height,anchor.Dpi);
        var target=new OpsDock.WindowActions.VisualTarget(anchor.App.Frame,(int)anchor.App.FramePid,anchor.App.FrameBorn,
            box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top,true);
        var backend=new ScopedWindowsInput(target,monitor,()=>approved()&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()<until);
        return new VisualGestureRunner(backend).Run(gesture,monitor,target);
    }
    private static VisualGesture? ParseKeys(string s)
    {
        var fields=s.Split(',');
        if(fields.Length is <1 or >4)return null;
        var values=new int[fields.Length];
        for(int i=0;i<fields.Length;i++)if(!int.TryParse(fields[i],out values[i]))return null;
        return values.Length==1?new VisualGesture.Key(values[0]):new VisualGesture.Chord(values);
    }
    public void Dispose()=>original.Dispose();
}