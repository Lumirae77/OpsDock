using System.Diagnostics;
namespace OpsDock.App;

// Deliberately limited to the documented Calculator result slot, not arbitrary
// visible text or other windows. A known localized prefix is stripped only
// after exact package/AutomationId proof in the native adapter.
internal static class NumericFrameAgreement
{
    internal const string Protocol="visible_numeric_v1";
    internal const string PackageFamily="Microsoft.WindowsCalculator_8wekyb3d8bbwe";
    internal const string ResultAutomationId="CalculatorResults";
    internal const int MaximumGapMs=1500;
    internal static string? ParseCalculatorDisplay(string name)
    {
        if(name is null||name.Length>64)return null;
        const string english="Display is ",russian="Отображать как ";
        string? value=name.StartsWith(english,StringComparison.Ordinal)?name[english.Length..]:
            name.StartsWith(russian,StringComparison.Ordinal)?name[russian.Length..]:null;
        return VisibleNumericReadback.IsNumericLabel(value)?value:null;
    }
    internal sealed record Observation(VisibleNumericReadback.Result Result,string RootIdentity,
        VisibleNumericReadback.Rect Outer,VisibleNumericReadback.Rect Extended,long Monotonic,long UnixMs);
    internal static bool Match(Observation? before,Observation? after,int sourceWidth,int sourceHeight,long frameMono,long frameUnix)
    {
        if(before is null||after is null||frameMono<=0||frameUnix<=0||before.Monotonic<=0||before.UnixMs<=0||
            before.Result.status!="visible_static_numeric_label"||after.Result.status!="visible_static_numeric_label"||
            !VisibleNumericReadback.IsNumericLabel(before.Result.text)||before.Result!=after.Result||
            string.IsNullOrEmpty(before.Result.identity)||before.Result.bounds is not { } label||
            string.IsNullOrEmpty(before.RootIdentity)||before.RootIdentity!=after.RootIdentity||
            before.Outer!=after.Outer||before.Extended!=after.Extended||
            before.Monotonic>frameMono||frameMono>after.Monotonic||before.UnixMs>frameUnix||frameUnix>after.UnixMs||
            frameUnix-before.UnixMs>MaximumGapMs||after.UnixMs-frameUnix>MaximumGapMs||
            Stopwatch.GetElapsedTime(before.Monotonic,frameMono).TotalMilliseconds>MaximumGapMs||
            Stopwatch.GetElapsedTime(frameMono,after.Monotonic).TotalMilliseconds>MaximumGapMs||
            !before.Outer.Valid||!before.Extended.Valid||!label.Valid||
            sourceWidth<1||sourceHeight<1||(long)sourceWidth*sourceHeight>16_777_216)return false;
        // Exact captured WGC dimensions must match a visible selected physical
        // window rectangle. If both geometries match, require both to contain it.
        bool outer=before.Outer.W==sourceWidth&&before.Outer.H==sourceHeight;
        bool extended=before.Extended.W==sourceWidth&&before.Extended.H==sourceHeight;
        return (outer||extended)&&(!outer||before.Outer.Contains(label))&&(!extended||before.Extended.Contains(label));
    }
}
