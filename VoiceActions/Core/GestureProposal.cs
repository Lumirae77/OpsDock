using System.Globalization;
using System.Text.Json;

namespace OpsDock.VoiceActions;

// Parsed values are stable across the JSON spool round trip. An envelope is a proposal, never a permit.
public readonly record struct GestureProposal(string FrameId,string Kind,int? X=null,int? Y=null,int? ToX=null,int? ToY=null,
    int? Steps=null,string? Button=null,string? Text=null,string? Keys=null,string? ExpectedCalcDisplay=null)
{
    internal static bool TryParse(JsonElement json,out GestureProposal result)
    {
        result=default;
        if(json.ValueKind!=JsonValueKind.Object)return false;
        string? frame=null,kind=null,button=null,text=null,keys=null,expect=null;
        int? x=null,y=null,tx=null,ty=null,steps=null;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        static bool S(JsonElement value,out string? s){s=null;if(value.ValueKind!=JsonValueKind.String)return false;s=value.GetString();return s is not null;}
        static bool N(JsonElement value,out int? n){n=null;if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int p)||p is <-16 or >16000)return false;n=p;return true;}
        foreach(var f in json.EnumerateObject())
        {
            if(!seen.Add(f.Name))return false;
            bool ok=f.Name switch
            {
                "frame"=>S(f.Value,out frame),"kind"=>S(f.Value,out kind),"button"=>S(f.Value,out button),
                "text"=>S(f.Value,out text),"keys"=>S(f.Value,out keys),"expect_calc"=>S(f.Value,out expect),
                "x"=>N(f.Value,out x),"y"=>N(f.Value,out y),"to_x"=>N(f.Value,out tx),
                "to_y"=>N(f.Value,out ty),"steps"=>N(f.Value,out steps),_=>false
            };
            if(!ok)return false;
        }
        if(!Router.ValidId(frame))return false;
        bool at=x is >=0&&y is >=0;
        bool mouse=button is "left" or "right";
        bool valid=kind switch
        {
            "move"=>at&&seen.Count==4,
            "click"=>at&&mouse&&seen.Count==(expect is null?5:6)&&(expect is null||expect is {Length:>0 and <=12}&&expect.All(char.IsAsciiDigit)),
            "scroll"=>at&&steps is >=-6 and <=6 and not 0&&seen.Count==5,
            "drag"=>at&&mouse&&tx is >=0&&ty is >=0&&(x!=tx||y!=ty)&&seen.Count==7,
            "text"=>text is {Length:>0 and <=96}&&!text.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\t')&&seen.Count==3,
            "keys"=>ValidKeys(keys)&&seen.Count==3,
            _=>false
        };
        if(!valid)return false;
        result=new(frame!,kind!,x,y,tx,ty,steps,button,text,keys,expect);
        return true;
    }

    private static bool ValidKeys(string? keys)
    {
        if(keys is not {Length:>0 and <=15})return false;
        var parts=keys.Split(',');
        if(parts.Length is <1 or >4)return false;
        var parsed=new List<int>(parts.Length);
        foreach(var part in parts)
        {
            if(!int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out int k)||k<=0||k>255||
                k.ToString(CultureInfo.InvariantCulture)!=part||parsed.Contains(k))return false;
            parsed.Add(k);
        }
        if(parsed.Take(parsed.Count-1).Any(k=>k is not (16 or 17 or 18)))return false;
        int last=parsed[^1];
        return (last is 8 or 9 or 13 or 27 or >=32 and <=46 or >=48 and <=57 or >=65 and <=90 or >=112 and <=123)
               && !(last==46&&parsed.Contains(17)&&parsed.Contains(18));
    }
}