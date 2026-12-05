namespace OpsDock.WindowActions;

public enum GestureOutcome { Rejected, DispatchedUnverified, DispatchFailed }
public interface IVisualInputBackend
{
    // Match exact approved HWND, creation identity, monitor, focus, and hit at every physical step.
    bool StillAuthorized();
    bool HitsTarget(int screenX,int screenY);
    bool MoveTo(int screenX,int screenY);
    bool MouseDown(MouseSide button);
    bool MouseUp(MouseSide button);
    bool Wheel(int steps);
    bool SendUnicode(string text);
    bool KeyDown(int key);
    bool KeyUp(int key);
}

public sealed class VisualGestureRunner(IVisualInputBackend backend)
{
    public GestureOutcome Run(VisualGesture gesture,MonitorStamp monitor,VisualTarget target)
    {
        if(!VisualGesture.InScope(gesture,monitor,target)||!backend.StillAuthorized())return GestureOutcome.Rejected;
        bool attempted=false;
        bool Move(FramePoint p)
        {
            long x=(long)monitor.X+p.X, y=(long)monitor.Y+p.Y;
            if(x<int.MinValue||x>int.MaxValue||y<int.MinValue||y>int.MaxValue||
                !backend.StillAuthorized()||!backend.HitsTarget((int)x,(int)y))return false;
            attempted=true;
            return backend.MoveTo((int)x,(int)y);
        }
        bool Tap(MouseSide side)
        {
            if(!backend.StillAuthorized())return false;
            attempted=true;
            bool down=backend.MouseDown(side);
            return down&&backend.MouseUp(side);
        }
        bool Drag(VisualGesture.Drag drag)
        {
            if(!Move(drag.From)||!backend.StillAuthorized())return false;
            if(!backend.MouseDown(drag.Button))return false;
            bool moved=true,released=false;
            try
            {
                for(int i=1;i<=8;i++)
                {
                    var q=new FramePoint((int)(drag.From.X+((long)drag.To.X-drag.From.X)*i/8),
                        (int)(drag.From.Y+((long)drag.To.Y-drag.From.Y)*i/8));
                    if(!Move(q)){moved=false;break;} Thread.Sleep(16);
                }
            }
            finally{released=backend.MouseUp(drag.Button);}
            return moved&&released;
        }
        bool Keys(ReadOnlySpan<int> keys)
        {
            int held=0;bool released=true,pressed=true;
            try
            {
                for(int i=0;i<keys.Length;i++)
                {
                    if(!backend.StillAuthorized()){pressed=false;break;}
                    attempted=true;
                    if(!backend.KeyDown(keys[i])){pressed=false;break;}
                    held++;
                }
            }
            finally{while(held>0)released=backend.KeyUp(keys[--held])&&released;}
            return pressed&&released;
        }
        bool Text(string text)
        {
            if(!backend.StillAuthorized())return false;
            attempted=true;
            return backend.SendUnicode(text);
        }
        bool ok=gesture switch
        {
            VisualGesture.Move a=>Move(a.To),
            VisualGesture.Click a=>Move(a.At)&&Tap(a.Button),
            VisualGesture.Scroll a=>Move(a.At)&&backend.StillAuthorized()&&backend.Wheel(a.Steps),
            VisualGesture.Drag a=>Drag(a),
            VisualGesture.Text a=>Text(a.Value),
            VisualGesture.Key a=>Keys([a.VirtualKey]),
            VisualGesture.Chord a=>Keys(a.Keys.ToArray()),
            _=>false
        };
        return ok?GestureOutcome.DispatchedUnverified:attempted?GestureOutcome.DispatchFailed:GestureOutcome.Rejected;
    }
}