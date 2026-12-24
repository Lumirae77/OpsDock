using System.Windows;
using System.Windows.Automation;
namespace OpsDock.App;

// Optional native source adapter: exact root supplied by existing selected window
// backend; no AutomationElement.RootElement, global enumeration or arbitrary HWND.
internal sealed class VisibleNumericUiaAdapter(AutomationElement element) : VisibleNumericReadback.INode
{
    internal static string Identity(AutomationElement e)
    {
        int[] id=e.GetRuntimeId();
        return id.Length is >0 and <=32?string.Join(",",id):"";
    }
    public VisibleNumericReadback.Metadata ReadMetadata()
    {
        object Get(AutomationProperty p)=>element.GetCurrentPropertyValue(p,true);
        var role=Get(AutomationElement.ControlTypeProperty) as ControlType;
        var mapped=role==ControlType.Window?VisibleNumericReadback.Role.Window:
            role==ControlType.Pane?VisibleNumericReadback.Role.Pane:
            role==ControlType.Group?VisibleNumericReadback.Role.Group:
            role==ControlType.Text?VisibleNumericReadback.Role.Text:
            role is null?VisibleNumericReadback.Role.Unknown:VisibleNumericReadback.Role.Other;
        var bounds=Get(AutomationElement.BoundingRectangleProperty) is Rect r?
            new VisibleNumericReadback.Rect(r.X,r.Y,r.Width,r.Height):default;
        return new(Get(AutomationElement.ProcessIdProperty) is int pid?pid:0,Identity(element),mapped,
            Get(AutomationElement.IsPasswordProperty) is bool p?p:null,
            Get(AutomationElement.IsOffscreenProperty) is bool o?o:null,bounds,
            mapped==VisibleNumericReadback.Role.Text ? Get(AutomationElement.AutomationIdProperty) as string??"" : "");
    }
    // Called only for the exact caller-provided selected HWND root. A false
    // TryGetCurrentPattern result with null pattern is the documented absence;
    // an affirmative availability, inconsistent value or exception fails closed.
    internal VisibleNumericReadback.RootEvidence? StructuralRootProof(nint hwnd,VisibleNumericReadback.Metadata expected)
    {
        object Get(AutomationProperty p)=>element.GetCurrentPropertyValue(p,true);
        if(expected.Role!=VisibleNumericReadback.Role.Window||ReadMetadata()!=expected||
            Get(AutomationElement.NativeWindowHandleProperty) is not int h||h==0||new nint(h)!=hwnd)return null;
        object pwd=Get(AutomationElement.IsPasswordProperty),off=Get(AutomationElement.IsOffscreenProperty);
        if(pwd is true||off is true||
            (expected.Password==false?pwd is not false:!ReferenceEquals(pwd,AutomationElement.NotSupported))||
            (expected.Offscreen==false?off is not false:!ReferenceEquals(off,AutomationElement.NotSupported)))return null;
        bool Absent(AutomationProperty property,AutomationPattern pattern)
        {
            var available=Get(property);
            if(available is true||!(available is false||ReferenceEquals(available,AutomationElement.NotSupported)))return false;
            return !element.TryGetCurrentPattern(pattern,out var supplied)&&supplied is null;
        }
        bool valueAbsent=Absent(AutomationElement.IsValuePatternAvailableProperty,ValuePattern.Pattern);
        bool textAbsent=Absent(AutomationElement.IsTextPatternAvailableProperty,TextPattern.Pattern);
        if(ReadMetadata()!=expected)return null;
        return new(true,true,ReferenceEquals(pwd,AutomationElement.NotSupported),ReferenceEquals(off,AutomationElement.NotSupported),valueAbsent,textAbsent);
    }
#if OPSDOCK_CONSUMER_VALIDATION
    // Property availability only; never request a value/text range or obtain
    // a pattern object. Explicit NotSupported and unknown stay distinct.
    internal string[] RootPropertyDiagnostics()
    {
        object Get(AutomationProperty p)=>element.GetCurrentPropertyValue(p,true);
        object password=Get(AutomationElement.IsPasswordProperty);
        string pwd=password is bool b?(b?"root_pwd_report_true":"root_pwd_report_false"):
            ReferenceEquals(password,AutomationElement.NotSupported)?"root_pwd_report_unsupported":"root_pwd_report_invalid";
        string value=Get(AutomationElement.IsValuePatternAvailableProperty) is bool v?(v?"root_value_pattern_yes":"root_value_pattern_no"):"root_value_pattern_unknown";
        string text=Get(AutomationElement.IsTextPatternAvailableProperty) is bool t?(t?"root_text_pattern_yes":"root_text_pattern_no"):"root_text_pattern_unknown";
        return [pwd,value,text];
    }
#endif
    public string ReadName()=>element.GetCurrentPropertyValue(AutomationElement.NameProperty,true) as string??"";
    public VisibleNumericReadback.INode? RawParent()=>
        TreeWalker.RawViewWalker.GetParent(element) is { } parent?new VisibleNumericUiaAdapter(parent):null;
    public IEnumerable<VisibleNumericReadback.INode> RawChildren()
    {
        var walker=TreeWalker.RawViewWalker;
        var child=walker.GetFirstChild(element);
        // Caller consumes progressively with its wall/node/lease checks.
        while(child is not null){yield return new VisibleNumericUiaAdapter(child);child=walker.GetNextSibling(child);}
    }
}
