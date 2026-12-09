namespace OpsDock.WindowActions;

public enum MouseSide { Left=1, Right=2 }
public readonly record struct FramePoint(int X,int Y);
public abstract record VisualGesture
{
    private VisualGesture(){}
    public sealed record Move(FramePoint To):VisualGesture;
    public sealed record Click(FramePoint At,MouseSide Button):VisualGesture;
    public sealed record Scroll(FramePoint At,int Steps):VisualGesture;
    public sealed record Drag(FramePoint From,FramePoint To,MouseSide Button):VisualGesture;
    public sealed record Text(string Value):VisualGesture;
    public sealed record Key(int VirtualKey):VisualGesture;
    public sealed record Chord(int[] Keys):VisualGesture;

    // Validation only: the action adapter must still verify the window/hit, consent and freshness.
    // Drag holds exactly one button and is bounded to the same target in the authorized monitor.
    public static bool InScope(VisualGesture? g,MonitorStamp m,VisualTarget w)
    {
        if(!w.Foreground||w.Handle==0||m.Width<=0||m.Height<=0)return false;
        bool P(FramePoint p)
        {
            long x=(long)m.X+p.X,y=(long)m.Y+p.Y;
            return p.X>=0&&p.X<m.Width&&p.Y>=0&&p.Y<m.Height&&
                   x>=w.X&&x<(long)w.X+w.Width&&y>=w.Y&&y<(long)w.Y+w.Height;
        }
        static bool Button(MouseSide v)=>v is MouseSide.Left or MouseSide.Right;
        static bool Mod(int key)=>key is 0x10 or 0x11 or 0x12;
        static bool KeyCode(int key)=>key is 0x08 or 0x09 or 0x0D or 0x1B or
            >=0x20 and <=0x2E or >=0x30 and <=0x39 or >=0x41 and <=0x5A or >=0x70 and <=0x7B;
        return g switch
        {
            Move a=>P(a.To),
            Click a=>P(a.At)&&Button(a.Button),
            Scroll a=>P(a.At)&&a.Steps is >=-6 and <=6 and not 0,
            Drag a=>P(a.From)&&P(a.To)&&a.From!=a.To&&Button(a.Button),
            Text {Value:{Length:>0 and <=512} content}=>!content.Any(ch=>char.IsControl(ch)&&ch!='\n'&&ch!='\t'),
            Key a=>KeyCode(a.VirtualKey),
            Chord {Keys:{Length:>=2 and <=4} keys}=>keys.Take(keys.Length-1).All(Mod)&&
                keys.Distinct().Count()==keys.Length&&KeyCode(keys[^1])&&
                !(keys.Contains(0x11)&&keys.Contains(0x12)&&keys[^1]==0x2E),
            _=>false
        };
    }
}