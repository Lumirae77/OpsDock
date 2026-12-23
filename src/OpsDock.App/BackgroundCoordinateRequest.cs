using System.Text.Json;
namespace OpsDock.App;
internal sealed record BackgroundCoordinateRequest(Guid FrameId, ScopedCoordinateInput.Kind Kind, int X,int Y,int Wheel,int ToX,int ToY)
{
    internal static BackgroundCoordinateRequest? Parse(JsonElement e)
    {
        if(e.ValueKind!=JsonValueKind.Object)return null;
        var f=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var p in e.EnumerateObject())if(!f.TryAdd(p.Name,p.Value))return null;
        if(!Str("op",out var op)||op!="coordinate"||!Str("frame_id",out var raw)||!Guid.TryParseExact(raw,"D",out var frame)||frame==Guid.Empty||raw!=frame.ToString("D")||
            !Str("kind",out var kind)||!Pixel("x",out int x)||!Pixel("y",out int y))return null;
        if(kind=="click"&&f.Count==5)return new(frame,ScopedCoordinateInput.Kind.Click,x,y,0,0,0);
        if(kind=="double_click"&&f.Count==5)return new(frame,ScopedCoordinateInput.Kind.DoubleClick,x,y,0,0,0);
        if(kind=="scroll"&&f.Count==6&&Int("wheel",out int wheel)&&wheel is >=-360 and <=360 and not 0&&wheel%120==0)
            return new(frame,ScopedCoordinateInput.Kind.Scroll,x,y,wheel/120,0,0);
        if(kind=="drag"&&f.Count==7&&Pixel("to_x",out int toX)&&Pixel("to_y",out int toY)&&(x!=toX||y!=toY))
            return new(frame,ScopedCoordinateInput.Kind.Drag,x,y,0,toX,toY);
        return null;
        bool Str(string name,out string result){result="";if(!f.TryGetValue(name,out var v)||v.ValueKind!=JsonValueKind.String)return false;result=v.GetString()!;return true;}
        bool Int(string name,out int result){result=0;return f.TryGetValue(name,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out result);}
        bool Pixel(string name,out int result)=>Int(name,out result)&&result is >=0 and <1280;
    }
}
