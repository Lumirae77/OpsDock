namespace OpsDock.WindowActions;

public enum Target { Editor = 1, ScrollLab = 2 }
public enum Named { Open = 1, Focus = 2, Status = 3 }
public enum Direction { Up = 1, Down = 2 }
public readonly record struct Command(Named Name, Target Target);
public abstract record Input
{
    private Input() {}
    public sealed record Click(int X, int Y) : Input;
    public sealed record Type(string? Text) : Input;
    public sealed record Scroll(int X, int Y, Direction Direction, int Rows) : Input;
}
public readonly record struct State(Guid Instance,long ProcessStart,int Pid,nint Handle,
    int X,int Y,int Width,int Height,double ScaleX,double ScaleY,long Revision,bool Foreground,Target Target=Target.Editor);
public readonly record struct Ticket(Guid Id,State Target,byte[] Png);
public interface ITestWindow {
    // All calls on one UI dispatcher. Only an internal allowlisted fixture.
    bool Open(Target target); bool Focus(Target target); State? Read(); byte[] Render();
    bool FocusEditorAt(int x,int y); bool InsertAndVerify(string text);
    bool ScrollAndVerify(int x,int y,Direction direction,int rows);
}
public sealed class Session(ITestWindow window,TimeProvider clock) {
    private (Guid id,State state,long tick)? pending;
    public static bool IsAllowed(Target target) => target is Target.Editor or Target.ScrollLab;
    public bool Dispatch(Command cmd) {
        if(cmd.Name!=Named.Status) pending=null;
        if(!IsAllowed(cmd.Target)) return false;
        return cmd.Name switch {
            Named.Open=>window.Open(cmd.Target),
            Named.Focus=>window.Read()?.Target==cmd.Target && window.Focus(cmd.Target),
            Named.Status=>Status(cmd.Target) is not null,
            _=>false };
    }
    public State? Status(Target target)=>IsAllowed(target) && window.Read() is {} state && state.Target==target ? state : null;
    // The WPF adapter routes this only from the user's in-window consent button.
    public Ticket? SnapshotFromUserGesture() {
        pending=null;
        if(window.Read() is not {Foreground:true} s || !IsAllowed(s.Target) || s.Width<=0 || s.Height<=0) return null;
        var pixels=window.Render();
        if(pixels.Length==0 || window.Read()!=s) return null;
        var id=Guid.NewGuid();pending=(id,s,clock.GetTimestamp());return new(id,s,pixels);
    }
    private bool Consume(Guid id,out State s) {
        var old=pending;pending=null;s=default;
        if(old is not {} p || p.id!=id || clock.GetElapsedTime(p.tick)>=TimeSpan.FromSeconds(5) || window.Read()!=p.state) return false;
        s=p.state;return true;
    }
    private static bool InFrame(State s,int x,int y)=>x>=0 && y>=0 && x<s.Width && y<s.Height;
    public bool Apply(Guid token, Input? action) {
        if(!Consume(token,out var s)) return false;
        return action switch {
            Input.Click a => s.Target==Target.Editor && InFrame(s,a.X,a.Y) && window.FocusEditorAt(a.X,a.Y),
            Input.Type { Text: {Length:>0 and <=96} text } => s.Target==Target.Editor && !text.Any(char.IsControl) && window.InsertAndVerify(text),
            Input.Scroll a => s.Target==Target.ScrollLab && InFrame(s,a.X,a.Y) && a.Rows is >=1 and <=3 &&
                a.Direction is Direction.Up or Direction.Down && window.ScrollAndVerify(a.X,a.Y,a.Direction,a.Rows),
            _=>false
        };
    }
    public void Cancel()=>pending=null;
}