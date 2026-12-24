using System.Diagnostics;

namespace OpsDock.App;

// Experimental proof; no own window discovery, capture, input, network, or disk writes.
// Caller must already have an explicit selected-window visual grant and current lease.
internal static class VisibleNumericReadback
{
    internal enum Role { Unknown, Window, Pane, Group, Text, Other }
    internal readonly record struct Rect(double X,double Y,double W,double H)
    {
        internal bool Valid=>double.IsFinite(X)&&double.IsFinite(Y)&&double.IsFinite(W)&&double.IsFinite(H)
            &&W>=1&&H>=1&&W<=32768&&H<=32768&&X>=int.MinValue&&Y>=int.MinValue
            &&X+W<=int.MaxValue&&Y+H<=int.MaxValue;
        internal bool Contains(Rect r)=>Valid&&r.Valid&&r.X>=X&&r.Y>=Y&&r.X+r.W<=X+W&&r.Y+r.H<=Y+H;
    }
    internal sealed record Metadata(int Pid,string Identity,Role Role,bool? Password,bool? Offscreen,Rect Bounds,string AutomationId="");
    internal interface INode
    {
        Metadata ReadMetadata();
        string ReadName();
        INode? RawParent();
        IEnumerable<INode> RawChildren();
    }
    internal sealed record Result(string status,string? text=null,string? identity=null,Rect? bounds=null)
    {
        internal static Result Unavailable(string status="unavailable")=>new(status);
    }
    internal const int MaximumNodes=128,MaximumDepth=12, MaximumBudgetMs=600;
    // ASCII numeric grammar only; no URLs, labels, display prefixes, document text,
    // tabs, controls, thousands separators or exponent guesses. Preserve exact glyphs.
    internal static bool IsNumericLabel(string? value)
    {
        if(value is null||value.Length is <1 or >40)return false;
        int pos=value[0] is '+' or '-' or '\u2212'?1:0;
        int whole=0,fraction=0;bool point=false;
        for(;pos<value.Length;pos++)
        {
            char c=value[pos];
            if(c is >= '0' and <= '9'){if(point)fraction++;else whole++;}
            else if((c=='.'||c==',')&&!point&&whole>0)point=true;
            else return false;
        }
        return whole is >=1 and <=24&&(!point||fraction is >=1 and <=12);
    }
    // Diagnostic-only expansion of the unchanged root predicate. No metadata values.
    internal static IEnumerable<string> RootIssueCodes(Metadata m,int expectedPid,string expectedIdentity,Rect selectedBounds)
    {
        bool issue=false;
        if(m.Pid!=expectedPid){issue=true;yield return "root_pid_mismatch";}
        if(m.Password!=false){issue=true;yield return m.Password==true?"root_password_true":"root_password_unknown";}
        if(m.Offscreen!=false){issue=true;yield return m.Offscreen==true?"root_offscreen_true":"root_offscreen_unknown";}
        if(!selectedBounds.Contains(m.Bounds)){issue=true;yield return m.Bounds.Valid?"root_bounds_outside":"root_bounds_invalid";}
        if(string.IsNullOrEmpty(m.Identity)){issue=true;yield return "root_identity_empty";}
        if(m.Identity!=expectedIdentity){issue=true;yield return "root_identity_changed";}
        if(m.Role!=Role.Window){issue=true;yield return m.Role switch{Role.Pane=>"root_role_pane",Role.Group=>"root_role_group",Role.Text=>"root_role_text",Role.Unknown=>"root_role_unknown",_=>"root_role_other"};}
        if(!issue)yield return "root_strict_pass";
    }
    // Structural traversal evidence is never a password=false substitution. It is
    // valid only for the exact selected HWND root and never grants root Name read.
    internal readonly record struct RootEvidence(bool ExactWindow,bool NativeVisible,bool PasswordUnsupported,bool OffscreenUnsupported,bool ValueAbsent,bool TextAbsent);
    internal static bool StructuralRootEvidenceAccepts(Metadata m,RootEvidence proof)=>
        m.Role==Role.Window&&proof.ExactWindow&&proof.NativeVisible&&proof.ValueAbsent&&proof.TextAbsent&&
        (m.Password==false||m.Password is null&&proof.PasswordUnsupported)&&
        (m.Offscreen==false||m.Offscreen is null&&proof.OffscreenUnsupported);
    internal static Result Read(INode root,int expectedPid,string expectedIdentity,Rect selectedBounds,
        string requiredAutomationId,Func<string,string?> normalize,Func<bool> admitted,Func<bool> exactTargetCurrent,
        CancellationToken token,int budgetMs=MaximumBudgetMs,Func<Metadata,RootEvidence?>? rootProof=null)
    {
        if(!selectedBounds.Valid||expectedPid<=0||string.IsNullOrEmpty(expectedIdentity)||string.IsNullOrEmpty(requiredAutomationId)||budgetMs<1)
            return Result.Unavailable();
        budgetMs=Math.Min(budgetMs,MaximumBudgetMs);
        var watch=Stopwatch.StartNew();
        bool Current()=>!token.IsCancellationRequested&&admitted();
        bool Budget()=>watch.ElapsedMilliseconds<budgetMs;
        bool Structural(Role r)=>r is Role.Window or Role.Pane or Role.Group;
        bool VisibleSafe(Metadata m)=>m.Pid==expectedPid&&m.Password==false&&m.Offscreen==false&&selectedBounds.Contains(m.Bounds)&&!string.IsNullOrEmpty(m.Identity);
        if(!Current())return Result.Unavailable("revoked");
        try
        {
            if(!exactTargetCurrent())return Result.Unavailable("revoked");
            var rootMeta=root.ReadMetadata();
            if(!Current())return Result.Unavailable("revoked");
            bool RootSafe(Metadata m)
            {
                if(m.Role!=Role.Window||m.Pid!=expectedPid||m.Identity!=expectedIdentity||
                    !selectedBounds.Contains(m.Bounds)||!Current()||!Budget())return false;
                if(VisibleSafe(m))return true;
                // Root is only a structural boundary. Descendants and all read
                // targets still require affirmative, explicit password/offscreen false.
                if(m.Password==true||m.Offscreen==true||rootProof is null)return false;
                return rootProof(m) is { } proof&&StructuralRootEvidenceAccepts(m,proof)&&Current()&&Budget();
            }
            if(!RootSafe(rootMeta))return Result.Unavailable("unverified_root");
            var pending=new Queue<(INode Node,int Depth)>();
            var seen=new HashSet<string>(StringComparer.Ordinal){expectedIdentity};
            Result? found=null;
            bool matchedSlot=false;
            bool incomplete=false;
            int visited=1;
            // Do not call provider Name until the selected identity + explicit
            // safe structural RAW parent chain have both been revalidated.
            bool Revalidate(INode leaf,Metadata expected)
            {
                if(!Current()||!Budget())return false;
                var m=leaf.ReadMetadata();
                if(!VisibleSafe(m)||m.Role!=Role.Text||m.Identity!=expected.Identity||m.Bounds!=expected.Bounds||
                    m.AutomationId!=requiredAutomationId)return false;
                INode? node=leaf;var chain=new HashSet<string>(StringComparer.Ordinal){m.Identity};
                for(int depth=0;depth<MaximumDepth;depth++)
                {
                    if(!Current()||!Budget())return false;
                    node=node.RawParent();
                    if(node is null)return false;
                    var parent=node.ReadMetadata();
                    if(!chain.Add(parent.Identity))return false;
                    if(parent.Identity==expectedIdentity)return parent==rootMeta&&RootSafe(parent);
                    if(!VisibleSafe(parent)||!Structural(parent.Role))return false;
                }
                return false;
            }
            void Enqueue(INode node,int depth)
            {
                if(depth>MaximumDepth){incomplete=true;return;}
                foreach(var child in node.RawChildren())
                {
                    if(!Current()||!Budget()||pending.Count+visited>=MaximumNodes){incomplete=true;break;}
                    pending.Enqueue((child,depth));
                }
            }
            Enqueue(root,1);
            while(pending.Count>0)
            {
                if(!Current())return Result.Unavailable("revoked");
                if(!Budget()||visited>=MaximumNodes){incomplete=true;break;}
                var (node,depth)=pending.Dequeue();visited++;
                var m=node.ReadMetadata();
                // Unknown/secret/foreign/offscreen structural nodes: prune entire subtree.
                if(!VisibleSafe(m))continue;
                if(!seen.Add(m.Identity)){incomplete=true;continue;}
                if(Structural(m.Role)){Enqueue(node,depth+1);continue;}
                // Explicitly exclude Button, Edit, Document, Menu, Custom, etc.
                if(m.Role!=Role.Text||m.AutomationId!=requiredAutomationId)continue;
                // The caller pins a documented display slot in a known package.
                // No Name read from arbitrary numeric labels, even if visible.
                if(matchedSlot)return Result.Unavailable("ambiguous");
                matchedSlot=true;
                if(!Revalidate(node,m)||!exactTargetCurrent())return Result.Unavailable(Current()?"incomplete":"revoked");
                if(!Current()||!Budget())return Result.Unavailable(!Current()?"revoked":"incomplete");
                string? label=normalize(node.ReadName());
                if(!Current())return Result.Unavailable("revoked");
                if(!Budget())return Result.Unavailable("incomplete");
                if(!IsNumericLabel(label))return Result.Unavailable();
                // Check raw ancestry, package/target and exact display slot again.
                if(!Revalidate(node,m)||!exactTargetCurrent())return Result.Unavailable(Current()?"incomplete":"revoked");
                found=new("visible_static_numeric_label",label,m.Identity,m.Bounds);
            }
            if(!Current())return Result.Unavailable("revoked");
            if(incomplete||!Budget())return Result.Unavailable("incomplete");
            var after=root.ReadMetadata();
            if(!Current())return Result.Unavailable("revoked");
            if(!Budget()||after!=rootMeta||!RootSafe(after)||!exactTargetCurrent()||!Current())return Result.Unavailable("incomplete");
            return found??Result.Unavailable();
        }
        // Provider/caller exceptions fail closed, never serialize exception text.
        catch(Exception){return Result.Unavailable(Current()?"provider_failed":"revoked");}
    }
}
