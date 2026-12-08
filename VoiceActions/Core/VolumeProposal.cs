using System.Text.Json;

namespace OpsDock.VoiceActions;

public readonly record struct VolumeProposal(int? Level,int? Delta)
{
    internal static bool TryParse(JsonElement value,out VolumeProposal parsed)
    {
        parsed=default;
        if(value.ValueKind!=JsonValueKind.Object)return false;
        int? level=null,delta=null;int count=0;
        foreach(var f in value.EnumerateObject())
        {
            if(++count!=1||f.Value.ValueKind!=JsonValueKind.Number||!f.Value.TryGetInt32(out int n))return false;
            if(f.Name=="level"&&n is >=0 and <=100)level=n;
            else if(f.Name=="delta"&&n is >=-100 and <=100)delta=n;
            else return false;
        }
        if(count!=1)return false;
        parsed=new(level,delta);return true;
    }
}