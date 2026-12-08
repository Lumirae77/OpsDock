using System.Text.Json;

namespace OpsDock.VoiceActions;

public readonly record struct LayoutProposal(string FrameId,string Mode,string? Display=null,int? X=null,int? Y=null)
{
    internal static bool TryParse(JsonElement json,out LayoutProposal result)
    {
        result=default;
        if(json.ValueKind!=JsonValueKind.Object)return false;
        string? frame=null,mode=null,display=null;int? x=null,y=null;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var f in json.EnumerateObject())
        {
            if(!seen.Add(f.Name))return false;
            var v=f.Value;
            switch(f.Name)
            {
                case "frame": if(v.ValueKind!=JsonValueKind.String)return false;frame=v.GetString();break;
                case "mode": if(v.ValueKind!=JsonValueKind.String)return false;mode=v.GetString();break;
                case "display": if(v.ValueKind!=JsonValueKind.String)return false;display=v.GetString();break;
                case "x": if(v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out int px)||px is <0 or >16000)return false;x=px;break;
                case "y": if(v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out int py)||py is <0 or >16000)return false;y=py;break;
                default:return false;
            }
        }
        if(!Router.ValidId(frame))return false;
        bool valid=mode switch
        {
            "minimize" or "maximize" or "restore" or "fullscreen-on" or "fullscreen-off"=>seen.Count==2,
            "move"=>seen.Count==4&&x.HasValue&&y.HasValue,
            "move-monitor"=>seen.Count==3&&display is "primary" or "secondary",
            _=>false
        };
        if(!valid)return false;
        result=new(frame!,mode!,display,x,y);return true;
    }
}