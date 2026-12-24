using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;
using OpsDock.ScreenView.Capture;
using OpsDock.WindowsShell.Desktop;

namespace OpsDock.App;

// Strict pointer-free actions. All calls to UIA are synchronous provider calls:
// callers should schedule them off the UI thread and never retry an uncertain dispatch.
internal sealed class SemanticWindowBackend
{
    internal sealed record Target(BoundWindowIdentity Identity, string Title, BoundWindowIdentity? HostedChild = null)
    {
        public override string ToString() => $"{Title} · PID {Identity.Pid}";
    }

    internal sealed record Control(string Ref, string Name, string Role, string[] Actions,
        int X, int Y, int Width, int Height)
    {
        public override string ToString() => $"{Name} · {Role}";
    }

    private sealed record Entry(int[] RuntimeId, string RawName, int ControlTypeId,
        int[] RootId, string WindowTitle, Rect Bounds, string[] Actions, AutomationElement Element);

    private const int MaxWindows = 80;
    private const int MaxNodes = 750;
    private const int MaxDepth = 28;
    private const int MaxControls = 64;
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromSeconds(30);
    private static readonly DesktopShell Desktop = new(() => 0);
    private readonly Target target;
    private readonly Func<Rect,bool> allowedBounds;
    private readonly object gate = new();
    private Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private long observedAt;
    private long snapshotGeneration;
    private bool operationActive;
    internal bool ObservationLimited { get; private set; }
    internal string? ObservationDiagnostic { get; private set; }

    internal SemanticWindowBackend(Target target, Func<Rect,bool>? allowedBounds = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        this.target = target;
        this.allowedBounds = allowedBounds ?? (_ => true);
    }

    internal static IReadOnlyList<Target> ListWindows()
    {
        if (!Desktop.DefaultDesktop) return [];
        var result = new List<Target>();
        EnumWindow callback = (hwnd, _) =>
        {
            if (TryWindow(hwnd) is { } candidate)
                result.Add(candidate with { HostedChild = HostedWindowRoot.TryBind(candidate.Identity) });
            return result.Count < MaxWindows;
        };
        // EnumWindows returns false either for failure or our deliberate limit.
        _ = EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return result;
    }

    internal static bool IsDefaultDesktop() => Desktop.DefaultDesktop;

    internal bool IsCurrent() =>
        Desktop.DefaultDesktop && TryWindow(target.Identity.Handle, requireTitle: false)?.Identity == target.Identity &&
        (target.HostedChild is not { } child || HostedWindowRoot.IsCurrent(target.Identity, child));

    private BoundWindowIdentity UiaIdentity => target.HostedChild ?? target.Identity;

    // One Observe creates one short-lived immutable reference set. The actual field
    // values, password UIA subtrees, and text/document contents are not read.
    internal IReadOnlyList<Control> Observe(CancellationToken token, int budgetMs = 2200)
    {
        if (!TryBeginOperation()) return [];
        ObservationLimited = false;
        ObservationDiagnostic = null;
        var controls = new List<Control>();
        var candidates = new Dictionary<string, Entry>(StringComparer.Ordinal);
        long generation;
        lock (gate)
        {
            entries.Clear();
            observedAt = 0;
            generation = ++snapshotGeneration;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrent() || TryWindow(target.Identity.Handle) is not { } window ||
                !TryWindowBounds(target.Identity.Handle, out var windowBounds))
            {
                ObservationDiagnostic = "target_unavailable";
                return [];
            }
            var root = AutomationElement.FromHandle(UiaIdentity.Handle);
            if (root is null || root.Current.ProcessId != UiaIdentity.Pid)
            {
                ObservationDiagnostic = "uia_root_unavailable";
                return [];
            }
            // Some HWND proxy roots (including modern Notepad) do not expose
            // IsPassword at all. Permit traversal of only an explicitly typed,
            // non-text structural container, never observation/action on it.
            // A known-password root or ambiguous/text surface stays denied.
            if (Traversal(root) == TraversalAccess.Denied)
            {
                ObservationLimited = true;
                var type = root.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, true) as ControlType;
                ObservationDiagnostic = "uia_root_password_unverified:" +
                    (type?.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal) ?? "unknown");
                return [];
            }
            int[] rootId = root.GetRuntimeId();
            if (rootId.Length == 0)
            {
                ObservationDiagnostic = "uia_root_identity_unavailable";
                return [];
            }

            var watch = Stopwatch.StartNew();
            int scanned = 0;
            bool incomplete = false;
            bool providerFailure = false;
            bool passwordUnverified = false;

            // Prefer a breadth-first control view so expensive/deep sidebar or
            // menu providers cannot consume the entire budget before the editor.
            // If controls were found but there was no editor, use the remaining
            // budget for RawView, which may expose a hosted Win32 editor.
            // Both walks begin at the exact same selected AutomationElement.
            bool Scan(TreeWalker walker, int deadlineMs, int nodeLimit)
            {
                var pending = new Queue<(AutomationElement Element, int Depth)>();
                int passScanned = 0;
                bool limited = false;

                bool WithinBudget() => passScanned < nodeLimit && scanned < MaxNodes &&
                    controls.Count < MaxControls && watch.ElapsedMilliseconds < deadlineMs;

                void QueueChildren(AutomationElement parent, int depth)
                {
                    if (depth > MaxDepth) { limited = true; return; }
                    try
                    {
                        var child = walker.GetFirstChild(parent);
                        while (child is not null)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!WithinBudget() || pending.Count >= nodeLimit - passScanned ||
                                pending.Count >= MaxNodes - scanned)
                            {
                                limited = true;
                                break;
                            }
                            pending.Enqueue((child, depth));
                            child = walker.GetNextSibling(child);
                        }
                    }
                    catch (Exception ex) when (IsProviderFailure(ex) && ex is not OperationCanceledException)
                    {
                        // A broken sibling/provider must not discard already
                        // validated controls from another branch. No retries.
                        providerFailure = true;
                    }
                }

                QueueChildren(root, 1);
                while (pending.Count > 0 && WithinBudget())
                {
                    token.ThrowIfCancellationRequested();
                    var (element, depth) = pending.Dequeue();
                    passScanned++;
                    scanned++;
                    try
                    {
                        if (element.Current.ProcessId != UiaIdentity.Pid) continue;
                        var access = Traversal(element);
                        if (access == TraversalAccess.Denied)
                        {
                            passwordUnverified = true;
                            continue;
                        }
                        // Unknown structural containers may only contribute their
                        // child links. Never query their names/values/patterns
                        // for an action or create references. For known-safe
                        // nodes recheck the RAW ancestry before reading labels:
                        // ControlView can omit structural/password ancestors.
                        if (access == TraversalAccess.KnownNonPassword &&
                            TryDescribeControl(element, windowBounds, out var info,
                                () => IsDescendantOfRoot(element, rootId, UiaIdentity.Pid, token)) &&
                            allowedBounds(info.Bounds))
                        {
                            int[] id = element.GetRuntimeId();
                            if (id.Length > 0 && !id.AsSpan().SequenceEqual(rootId) &&
                                !candidates.Values.Any(e => e.RuntimeId.AsSpan().SequenceEqual(id)))
                            {
                                string reference = $"c-{Guid.NewGuid():N}";
                                candidates.Add(reference, new(id, info.RawName, info.TypeId,
                                    rootId, window.Title, info.Bounds, info.Actions, element));
                                controls.Add(new(reference, info.Name, info.Role, info.Actions.ToArray(),
                                    (int)Math.Round(info.Bounds.X), (int)Math.Round(info.Bounds.Y),
                                    (int)Math.Round(info.Bounds.Width), (int)Math.Round(info.Bounds.Height)));
                            }
                        }
                    }
                    catch (Exception ex) when (IsProviderFailure(ex) && ex is not OperationCanceledException)
                    {
                        providerFailure = true;
                        // Never descend through an element whose own checks
                        // failed, and never retry a provider call.
                        continue;
                    }
                    if (depth < MaxDepth && controls.Count < MaxControls)
                        QueueChildren(element, depth + 1);
                }
                return limited || pending.Count > 0;
            }

            // Reserve a small raw-view fallback budget. If an ordinary control
            // walk found an editor and still has time, no raw fallback is needed.
            int firstBudget = Math.Max(1, budgetMs * 2 / 3);
            int firstNodes = MaxNodes * 2 / 3;
            incomplete = Scan(TreeWalker.ControlViewWalker, firstBudget, firstNodes);
            if (controls.Count < MaxControls && scanned < MaxNodes &&
                watch.ElapsedMilliseconds < budgetMs &&
                !controls.Any(c => c.Role is "Edit" or "Document"))
            {
                incomplete |= Scan(TreeWalker.RawViewWalker, budgetMs, MaxNodes - scanned);
            }
            ObservationLimited = incomplete || providerFailure ||
                watch.ElapsedMilliseconds >= budgetMs || controls.Count >= MaxControls || scanned >= MaxNodes;
            if (controls.Count == 0)
                ObservationDiagnostic = providerFailure ? "uia_provider_failure" :
                    ObservationLimited ? "uia_scan_limit" :
                    passwordUnverified ? "uia_password_or_unverified_subtree" : "uia_no_supported_controls";
            token.ThrowIfCancellationRequested();
            if (!IsCurrent() || TryWindow(target.Identity.Handle)?.Title != window.Title ||
                !root.GetRuntimeId().AsSpan().SequenceEqual(rootId))
            {
                ObservationDiagnostic = "target_changed";
                return [];
            }
            lock (gate)
            {
                if (generation != snapshotGeneration || token.IsCancellationRequested)
                    return [];
                entries = candidates;
                observedAt = Stopwatch.GetTimestamp();
            }
            return controls;
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            // Root/identity/desktop failures invalidate the whole snapshot.
            ObservationLimited = true;
            ObservationDiagnostic = token.IsCancellationRequested ? "observation_cancelled" : "uia_provider_failure";
            return [];
        }
        finally { EndOperation(); }
    }

    // Selected-root only visual click preference. Null means no input was attempted,
    // allowing the pre-existing guarded Win32 route. A dispatch attempt is terminal.
    internal string? TryInvokeButtonAt(int x,int y,int[] expectedRootId,CancellationToken token,Func<bool> authorized,
        Func<string?>? renewProof=null,Func<bool>? proofCurrent=null)
    {
        if(!TryBeginOperation())return "not_dispatched:busy";
        bool attempted=false,proofAttempted=false;
        try
        {
            bool Current()=>!token.IsCancellationRequested&&authorized()&&IsCurrent();
            if(!Current())return Refused("semantic_preflight_revoked");
            var root=AutomationElement.FromHandle(target.Identity.Handle);
            if(root is null||root.Current.ProcessId!=target.Identity.Pid||Traversal(root)==TraversalAccess.Denied||
                expectedRootId.Length==0||!root.GetRuntimeId().AsSpan().SequenceEqual(expectedRootId)||
                !TryWindowBounds(target.Identity.Handle,out var windowBounds))return Refused("semantic_root_refused");
            var point=new System.Windows.Point(x,y);
            if(!windowBounds.Contains(point))return Refused("semantic_point_refused");

            // Complete bounded RawView walk. Never select by nearest/rounded rectangle,
            // by screen hit test or by title. Any incomplete/protected/foreign tree
            // denies this preference; the legacy route remains independently guarded.
            var seen=new HashSet<string>(StringComparer.Ordinal);
            var pending=new Queue<(AutomationElement Element,int Depth)>();
            var walker=TreeWalker.RawViewWalker;
            var watch=Stopwatch.StartNew();
            AutomationElement? candidate=null;
            int[]? candidateId=null;
            Rect candidateBounds=Rect.Empty;
            bool budgetExceeded=false;
            bool Budget(bool inspectNode)
            {
                // Enumeration only queues opaque RawView handles. Check
                // cancellation/bounds on enumeration, full current-grant and
                // endpoint scope on each dequeue BEFORE reading any node
                // property, and again before/after recapture. This avoids
                // two redundant native identity/geometry probes per node.
                if(token.IsCancellationRequested||inspectNode&&!Current())return false;
                if(watch.ElapsedMilliseconds<1000&&seen.Count<MaxNodes)return true;
                budgetExceeded=true;return false;
            }
            string? ScanRefused()=>Refused(budgetExceeded?"semantic_scan_budget":"semantic_scan_incomplete");
            bool Children(AutomationElement parent,int depth)
            {
                if(depth>MaxDepth)return walker.GetFirstChild(parent) is null;
                for(var child=walker.GetFirstChild(parent);child is not null;child=walker.GetNextSibling(child))
                {
                    if(!Budget(inspectNode:false)||pending.Count+seen.Count>=MaxNodes)return false;
                    pending.Enqueue((child,depth));
                }
                return true;
            }
            if(!Children(root,1))return ScanRefused();
            while(pending.Count>0)
            {
                if(!Budget(inspectNode:true))return ScanRefused();
                var (element,depth)=pending.Dequeue();
                if(element.Current.ProcessId!=target.Identity.Pid)return Refused("semantic_node_refused");
                var access=Traversal(element);
                if(access==TraversalAccess.Denied)return Refused("semantic_node_refused");
                int[] id=element.GetRuntimeId();
                if(id.Length==0||id.AsSpan().SequenceEqual(expectedRootId)||!seen.Add(string.Join(",",id)))return Refused("semantic_duplicate_node");
                if(element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty,true) is ControlType type&&type==ControlType.Button)
                {
                    Rect bounds=element.Current.BoundingRectangle;
                    if(bounds.Contains(point))
                    {
                        // Reject any overlapping button rather than guessing which is active.
                        if(candidate is not null||access!=TraversalAccess.KnownNonPassword||
                            element.GetCurrentPropertyValue(AutomationElement.IsEnabledProperty,true) is not true||
                            element.GetCurrentPropertyValue(AutomationElement.IsOffscreenProperty,true) is not false||
                            !windowBounds.Contains(bounds)||!allowedBounds(bounds)||
                            Pattern<InvokePattern>(element,InvokePattern.Pattern) is null||
                            !IsDescendantOfRoot(element,expectedRootId,target.Identity.Pid,token))return Refused("semantic_candidate_refused");
                        candidate=element;candidateId=id;candidateBounds=bounds;
                    }
                }
                else if(element.Current.BoundingRectangle.Contains(point)&&
                    (element.GetCurrentPropertyValue(AutomationElement.IsKeyboardFocusableProperty,true) is true||
                     Pattern<InvokePattern>(element,InvokePattern.Pattern) is not null||
                     Pattern<TogglePattern>(element,TogglePattern.Pattern) is not null||
                     Pattern<SelectionItemPattern>(element,SelectionItemPattern.Pattern) is not null||
                     Pattern<ValuePattern>(element,ValuePattern.Pattern) is not null||
                     Pattern<TextPattern>(element,TextPattern.Pattern) is not null))
                    return Refused("semantic_competing_surface"); // competing interactive surface, no guess
                if(!Children(element,depth+1))return ScanRefused();
            }
            if(candidate is null||candidateId is null||!Current())return Refused("semantic_no_candidate");
            bool Exact()
            {
                var currentRoot=AutomationElement.FromHandle(target.Identity.Handle);
                return Current()&&currentRoot is not null&&currentRoot.Current.ProcessId==target.Identity.Pid&&
                    currentRoot.GetRuntimeId().AsSpan().SequenceEqual(expectedRootId)&&
                    candidate.Current.ProcessId==target.Identity.Pid&&KnownNonPassword(candidate)&&
                    candidate.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty,true) is ControlType type&&type==ControlType.Button&&
                    candidate.GetCurrentPropertyValue(AutomationElement.IsEnabledProperty,true) is true&&
                    candidate.GetCurrentPropertyValue(AutomationElement.IsOffscreenProperty,true) is false&&
                    candidate.GetRuntimeId().AsSpan().SequenceEqual(candidateId)&&
                    candidate.Current.BoundingRectangle==candidateBounds&&candidateBounds.Contains(point)&&
                    TryWindowBounds(target.Identity.Handle,out var currentBounds)&&currentBounds==windowBounds&&
                    currentBounds.Contains(candidateBounds)&&allowedBounds(candidateBounds)&&
                    IsDescendantOfRoot(candidate,expectedRootId,target.Identity.Pid,token);
            }
            if(!Exact()||Pattern<InvokePattern>(candidate,InvokePattern.Pattern) is not { } invoke)
                return Refused("semantic_exact_refused");
            if(renewProof is not null)
            {
                // Perform the complete read-only walk and first exact check before
                // recapture. A refusal from this point is terminal, never fall back
                // to another route or renew a second time for this witness.
                proofAttempted=true;
                if(renewProof() is { } refusal)return refusal;
                if(proofCurrent is null||!proofCurrent())return "not_dispatched:frame_expired";
            }
            if(!Exact()||!Current())
                return proofAttempted?"not_dispatched:scope_changed":Refused("semantic_exact_refused");
            // Slow provider checks happened after the fresh hash: re-check TTL and
            // the unchanged local grant once more immediately before Invoke.
            if(proofAttempted&&proofCurrent?.Invoke()!=true)return "not_dispatched:frame_expired";
            attempted=true;
            invoke.Invoke();
            return Current()?"dispatched_unverified":"dispatched_unverified_scope_changed";
        }
        catch(Exception ex) when(IsProviderFailure(ex)||ex is NotSupportedException)
        {return attempted?"outcome_unknown":proofAttempted?"not_dispatched:target_unavailable":Refused("semantic_provider_refused");}
        finally{EndOperation();}

        static string? Refused(string code)
        {
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record(code);
#endif
            return null;
        }
    }

    internal string Act(string reference, string kind, string? text, CancellationToken token,
        Func<bool> authorized)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        if (!TryBeginOperation()) return "busy";
        try
        {
            Entry? expected;
            lock (gate)
            {
                // Invalidate all references even on decline: a fresh observation
                // is required before another action and duplicates never dispatch.
                expected = observedAt != 0 && Stopwatch.GetElapsedTime(observedAt) <= SnapshotLifetime &&
                    entries.TryGetValue(reference, out var found) ? found : null;
                entries.Clear();
                observedAt = 0;
                ++snapshotGeneration;
            }
            return expected is null ? "rejected" : ExecuteEntry(expected, kind, text, token, authorized);
        }
        finally { EndOperation(); }
    }

    internal sealed record SequenceResult(string Status, int Requested, int Dispatched, string LastStatus);
    internal const int MaximumSequenceSteps = SemanticRequest.MaximumSequenceSteps;

    // One explicit batch consumes one current observation atomically. The
    // immutable button intents are never exposed again. Before each action,
    // ExecuteEntry re-reads the exact element/root identity, name, type, bounds,
    // ancestry and Invoke pattern. No new selector, coordinate or keyboard
    // fallback is accepted; no retry when the outcome is uncertain.
    internal SequenceResult InvokeSequence(IReadOnlyList<string> refs, CancellationToken token, Func<bool> authorized)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        int requested=refs.Count;
        using var qaTiming=SemanticActionQaTrace.BeginSequence(requested);
        if(!TryBeginOperation())return new("rejected",requested,0,"busy");
        try
        {
            var intents=new List<Entry>(Math.Min(requested,MaximumSequenceSteps));
            bool valid=requested is >=1 and <=MaximumSequenceSteps;
            lock(gate)
            {
                valid &= observedAt!=0 && Stopwatch.GetElapsedTime(observedAt)<=SnapshotLifetime;
                if(valid)
                foreach(string reference in refs)
                {
                    if(!entries.TryGetValue(reference,out var entry) ||
                        entry.ControlTypeId!=ControlType.Button.Id ||
                        !entry.Actions.Contains("invoke",StringComparer.Ordinal))
                    {valid=false;break;}
                    intents.Add(entry);
                }
                entries.Clear();observedAt=0;++snapshotGeneration;
            }
            if(!valid || intents.Count!=requested)return new("rejected",requested,0,"unknown_or_expired_control");
            int completed=0;string last="rejected";
            foreach(var intent in intents)
            {
                if(token.IsCancellationRequested || !authorized())
                    return new(completed==0?"rejected":"partial",requested,completed,"access_revoked");
                last=ExecuteEntry(intent,"invoke",null,token,authorized);
                if(last is "verified" or "dispatched_unverified" or "dispatched_focus_changed")
                {completed++;continue;}
                bool unknown=last is "outcome_unknown" or "target_changed_after_dispatch";
                return new(unknown?"outcome_unknown":completed==0?"rejected":"partial",requested,completed,last);
            }
            return new("dispatched_unverified",requested,completed,last);
        }
        finally {EndOperation();}
    }

    private string ExecuteEntry(Entry expected,string kind,string? text,CancellationToken token,Func<bool> authorized)
    {
        bool dispatched = false;
        bool dispatchCompleted = false;
        Func<bool>? stillBound = null;
        nint foreground = 0;
        try
        {
            if (token.IsCancellationRequested || !authorized())
                return "rejected";
            if (!expected.Actions.Contains(kind, StringComparer.Ordinal) ||
                (kind == MultilineTextPolicy.Kind ? !MultilineTextPolicy.IsValid(text) : kind == "set_text" ? !ValidText(text) : text is not null))
                return "unsupported";

            bool CheckTarget()
            {
                using var timing=SemanticActionQaTrace.Measure(SemanticActionQaTrace.Stage.TargetProof);
                return !token.IsCancellationRequested && authorized() && IsCurrent() &&
                    TryWindow(target.Identity.Handle)?.Title == expected.WindowTitle;
            }

            if (!CheckTarget()) return "target_changed";
            var root = AutomationElement.FromHandle(UiaIdentity.Handle);
            var element = expected.Element;
            if (root is null || root.Current.ProcessId != UiaIdentity.Pid ||
                !root.GetRuntimeId().AsSpan().SequenceEqual(expected.RootId))
                return "target_changed";

            // A successful text edit may rename the window or editor (e.g. Unsaved).
            // Only post-dispatch receipt checking may ignore mutable labels; never
            // relax the pre-dispatch proof or accept a different root/editor.
            bool ExactTextReceiptIdentity()
            {
                if (!dispatched || !dispatchCompleted ||
                    (kind != "set_text" && kind != MultilineTextPolicy.Kind) ||
                    token.IsCancellationRequested || !authorized() || !IsCurrent() ||
                    !TryWindowBounds(target.Identity.Handle, out var currentBounds))
                {
                    SemanticActionQaTrace.Record("receipt_authority_lost");
                    return false;
                }
                var currentRoot = AutomationElement.FromHandle(UiaIdentity.Handle);
                if (currentRoot is null || currentRoot.Current.ProcessId != UiaIdentity.Pid ||
                    !currentRoot.GetRuntimeId().AsSpan().SequenceEqual(expected.RootId))
                {
                    SemanticActionQaTrace.Record("receipt_root_changed");
                    return false;
                }
                bool editorCurrent = element.Current.ProcessId == UiaIdentity.Pid &&
                    KnownNonPassword(element) &&
                    element.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) &&
                    element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, true) is ControlType type &&
                    type.Id == expected.ControlTypeId &&
                    element.GetCurrentPropertyValue(AutomationElement.IsEnabledProperty, true) is true &&
                    element.GetCurrentPropertyValue(AutomationElement.IsOffscreenProperty, true) is false &&
                    element.Current.BoundingRectangle == expected.Bounds &&
                    currentBounds.Contains(expected.Bounds) && allowedBounds(expected.Bounds) &&
                    IsDescendantOfRoot(element, expected.RootId, UiaIdentity.Pid, token);
                if (!editorCurrent) SemanticActionQaTrace.Record("receipt_editor_changed");
                return editorCurrent;
            }

            // The action may legitimately replace or remove the control. Scope
            // and target must remain current, but provider focus changes alone
            // are informational and do not revoke an otherwise valid share.
            stillBound = () =>
            {
                // A completed text write can rebuild its UIA editor. That invalidates
                // exact readback, not the already selected window's authority. Never
                // accept a new target or dispatch again; require a fresh observation.
                if (dispatchCompleted && (kind == "set_text" || kind == MultilineTextPolicy.Kind))
                    return !token.IsCancellationRequested && authorized() && IsCurrent() &&
                        TryWindowBounds(target.Identity.Handle, out var currentWindow) && allowedBounds(currentWindow);
                if (!CheckTarget()) return false;
                try
                {
                    if (element.Current.ProcessId != UiaIdentity.Pid) return false;
                    var currentBounds=element.Current.BoundingRectangle;
                    return currentBounds.IsEmpty || allowedBounds(currentBounds);
                }
                catch (ElementNotAvailableException) { return CheckTarget(); }
            };

            // Runtime IDs are only session-local. Revalidate exact element, root,
            // UIA type/name/bounds and current descendant chain before executing.
            bool MatchesElement()
            {
                using var timing=SemanticActionQaTrace.Measure(SemanticActionQaTrace.Stage.ElementProof);
                if (!CheckTarget() || !TryWindowBounds(target.Identity.Handle, out var bounds))
                    return false;
                return element.Current.ProcessId == UiaIdentity.Pid &&
                    KnownNonPassword(element) &&
                    element.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) &&
                    TryDescribeControl(element, bounds, out var now,
                        () => IsDescendantOfRoot(element, expected.RootId, UiaIdentity.Pid, token)) &&
                    now.TypeId == expected.ControlTypeId && now.RawName == expected.RawName &&
                    now.Bounds == expected.Bounds && allowedBounds(now.Bounds) && now.Actions.Contains(kind, StringComparer.Ordinal);
            }

            if (!MatchesElement()) return "target_changed";

            // Stale authorization or changed UI must be detected immediately
            // before the one native UI Automation call. No keyboard fallback.
            bool Dispatch(Action perform, Func<bool>? finalCheck = null)
            {
                if (!MatchesElement() || !CheckTarget()) return false;
                foreground = GetForegroundWindow();
                if (token.IsCancellationRequested || !authorized() || (finalCheck is not null && !finalCheck()) ||
                    token.IsCancellationRequested || !authorized()) return false;
                dispatched = true; // If provider throws, action outcome is unknown.
                SemanticActionQaTrace.Record("native_dispatch_begin");
                using(SemanticActionQaTrace.Measure(SemanticActionQaTrace.Stage.ProviderDispatch))perform();
                dispatchCompleted = true;
                SemanticActionQaTrace.Record("native_dispatch_returned");
                return true;
            }

            bool verified;
            switch (kind)
            {
                case "invoke" when Pattern<InvokePattern>(element, InvokePattern.Pattern) is { } invoke:
                    if (!Dispatch(invoke.Invoke)) return "target_changed";
                    verified = false; // no universal read-back for Invoke
                    break;
                case "toggle" when Pattern<TogglePattern>(element, TogglePattern.Pattern) is { } toggle:
                {
                    var before = toggle.Current.ToggleState;
                    if (!Dispatch(toggle.Toggle)) return "target_changed";
                    verified = CheckTarget() && toggle.Current.ToggleState != before;
                    break;
                }
                case "select" when Pattern<SelectionItemPattern>(element, SelectionItemPattern.Pattern) is { } select:
                    if (!Dispatch(select.Select)) return "target_changed";
                    verified = CheckTarget() && select.Current.IsSelected;
                    break;
                case "expand" when Pattern<ExpandCollapsePattern>(element, ExpandCollapsePattern.Pattern) is { } expand:
                    if (expand.Current.ExpandCollapseState == ExpandCollapseState.LeafNode) return "unsupported";
                    if (!Dispatch(expand.Expand)) return "target_changed";
                    verified = CheckTarget() && expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded;
                    break;
                case "collapse" when Pattern<ExpandCollapsePattern>(element, ExpandCollapsePattern.Pattern) is { } collapse:
                    if (collapse.Current.ExpandCollapseState == ExpandCollapseState.LeafNode) return "unsupported";
                    if (!Dispatch(collapse.Collapse)) return "target_changed";
                    verified = CheckTarget() && collapse.Current.ExpandCollapseState == ExpandCollapseState.Collapsed;
                    break;
                case "scroll_up" or "scroll_down" when Pattern<ScrollPattern>(element, ScrollPattern.Pattern) is { } scroll:
                {
                    if (!scroll.Current.VerticallyScrollable) return "unsupported";
                    double before = scroll.Current.VerticalScrollPercent;
                    var direction = kind == "scroll_up" ? ScrollAmount.SmallDecrement : ScrollAmount.SmallIncrement;
                    if (!Dispatch(() => scroll.Scroll(ScrollAmount.NoAmount, direction))) return "target_changed";
                    double after = CheckTarget() ? scroll.Current.VerticalScrollPercent : before;
                    verified = kind == "scroll_up" ? after >= 0 && after < before : before >= 0 && after > before;
                    break;
                }
                case "set_text" when Pattern<ValuePattern>(element, ValuePattern.Pattern) is { } value:
                    if (value.Current.IsReadOnly || !IsTextSurface(element.Current.ControlType))
                        return "unsupported";
                    if (!Dispatch(() => value.SetValue(text!))) return "target_changed";
                    // Never query ValuePattern.Current.Value: it has no length cap.
                    // Read a bounded TextPattern range of the exact authorized element only.
                    bool ReceiptCurrent() => ExactTextReceiptIdentity();
                    verified = VerifyBoundedTextReceipt(text!, ReceiptCurrent, limit =>
                    {
                        if (Pattern<TextPattern>(element, TextPattern.Pattern) is not { } document) return null;
                        var range = document.DocumentRange;
                        var enclosing = range.GetEnclosingElement();
                        if (enclosing is null || enclosing.Current.ProcessId != UiaIdentity.Pid ||
                            !KnownNonPassword(enclosing) ||
                            !enclosing.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) ||
                            !IsDescendantOfRoot(enclosing, expected.RootId, UiaIdentity.Pid, token) ||
                            !ReceiptCurrent()) return null;
                        return range.GetText(limit);
                    });
                    break;
                case MultilineTextPolicy.Kind when Pattern<ValuePattern>(element, ValuePattern.Pattern) is { } editor:
                {
                    bool CurrentEditor()
                    {
                        if (dispatchCompleted)
                            return ExactTextReceiptIdentity() && EligibleEmptyEditor(element);
                        if (!MatchesElement() || !CheckTarget() || !EligibleEmptyEditor(element)) return false;
                        var currentRoot = AutomationElement.FromHandle(UiaIdentity.Handle);
                        return currentRoot is not null && currentRoot.Current.ProcessId == UiaIdentity.Pid &&
                            currentRoot.GetRuntimeId().AsSpan().SequenceEqual(expected.RootId);
                    }
                    string? ReadEditor(int limit)
                    {
                        if (!CurrentEditor() || Pattern<TextPattern>(element, TextPattern.Pattern) is not { } document)
                            return null;
                        var range = document.DocumentRange;
                        var enclosing = range.GetEnclosingElement();
                        if (enclosing is null || enclosing.Current.ProcessId != UiaIdentity.Pid ||
                            !KnownNonPassword(enclosing) ||
                            !enclosing.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) ||
                            !IsDescendantOfRoot(enclosing, expected.RootId, UiaIdentity.Pid, token) ||
                            !CurrentEditor()) return null;
                        return range.GetText(limit);
                    }
                    string refusal = "target_changed";
                    // No content inspection in Observe; immediately before dispatch
                    // check exact editor identity + explicit empty state locally.
                    bool EmptyAndCurrent()
                    {
                        refusal = MultilineTextPolicy.CheckEmpty(CurrentEditor, ReadEditor);
                        return refusal == "empty";
                    }
                    if (!Dispatch(() => editor.SetValue(text!), EmptyAndCurrent))
                        return refusal == "empty" ? "target_changed" : refusal;
                    verified = MultilineTextPolicy.VerifyReceipt(text!, CurrentEditor, ReadEditor);
                    break;
                }
                default:
                    return "unsupported";
            }

            // Check authority before interpreting focus information. A
            // completed native dispatch is not a verified outcome unless a
            // pattern-specific readback actually established the effect.
            SemanticActionQaTrace.Record(verified ? "receipt_verified" : "receipt_unverified");
            if (!CurrentAfterDispatch())
            {
                SemanticActionQaTrace.Record("post_dispatch_scope_lost");
                return "target_changed_after_dispatch";
            }
            return DispatchReceipt(kind, verified, foreground, GetForegroundWindow());

        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            SemanticActionQaTrace.Record(dispatched ? "native_provider_failed_after_dispatch" : "native_provider_failed_before_dispatch");
            if (!dispatched) return "rejected";
            if (!CurrentAfterDispatch()) return "target_changed_after_dispatch";
            if (!dispatchCompleted) return "outcome_unknown";
            return GetForegroundWindow() != foreground
                ? "dispatched_focus_changed" : "dispatched_unverified";
        }

        bool CurrentAfterDispatch()
        {
            using var timing=SemanticActionQaTrace.Measure(SemanticActionQaTrace.Stage.PostDispatch);
            try { return stillBound?.Invoke() == true; }
            catch (Exception ex) when (IsProviderFailure(ex)) { return false; }
        }
    }

    private bool TryBeginOperation()
    {
        lock (gate)
        {
            if (operationActive) return false;
            operationActive = true;
            return true;
        }
    }

    private void EndOperation()
    {
        lock (gate) operationActive = false;
    }

    private sealed record Description(string RawName, string Name, string Role, int TypeId,
        Rect Bounds, string[] Actions);

    // Multiline Windows editors commonly expose Document rather than Edit.
    // TextPattern alone is read-only: set_text is offered only for ValuePattern
    // with an explicit writable property.
    private static bool IsTextSurface(ControlType type) => type == ControlType.Edit || type == ControlType.Document;
    private static bool EligibleEmptyEditor(AutomationElement element) =>
        element.Current.ControlType == ControlType.Document && KnownNonPassword(element) &&
        Pattern<ValuePattern>(element, ValuePattern.Pattern) is { } value && !value.Current.IsReadOnly &&
        Pattern<TextPattern>(element, TextPattern.Pattern) is not null;

    private static bool TryDescribeControl(AutomationElement element, Rect windowBounds, out Description info,
        Func<bool> rawAncestryVerified)
    {
        info = null!;
        if (!KnownNonPassword(element) || !element.Current.IsEnabled || element.Current.IsOffscreen)
            return false;
        var type = element.Current.ControlType;
        // Never offer windows/title bars/static text for input. An editor
        // may support direct ValuePattern writes or scrolling; no document
        // contents are read or serialized by Observe.
        if (type == ControlType.Window || type == ControlType.Text ||
            type == ControlType.TitleBar) return false;
        Rect bounds = element.Current.BoundingRectangle;
        if (bounds.IsEmpty || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width < 1 || bounds.Height < 1 ||
            bounds.Left < int.MinValue + 1 || bounds.Top < int.MinValue + 1 ||
            bounds.Right > int.MaxValue - 1 || bounds.Bottom > int.MaxValue - 1 ||
            bounds.Width > 32768 || bounds.Height > 32768 ||
            !windowBounds.IntersectsWith(bounds)) return false;

        var actions = new List<string>(8);
        if (type != ControlType.Document)
        {
            if (Pattern<InvokePattern>(element, InvokePattern.Pattern) is not null) actions.Add("invoke");
            if (Pattern<TogglePattern>(element, TogglePattern.Pattern) is not null) actions.Add("toggle");
            if (Pattern<SelectionItemPattern>(element, SelectionItemPattern.Pattern) is not null) actions.Add("select");
        }
        if (type != ControlType.Document &&
            Pattern<ExpandCollapsePattern>(element, ExpandCollapsePattern.Pattern) is { } exp &&
            exp.Current.ExpandCollapseState != ExpandCollapseState.LeafNode)
        {
            actions.Add("expand");
            actions.Add("collapse");
        }
        if (Pattern<ScrollPattern>(element, ScrollPattern.Pattern) is { } scroll && scroll.Current.VerticallyScrollable)
        {
            actions.Add("scroll_up");
            actions.Add("scroll_down");
        }
        if (IsTextSurface(type) && Pattern<ValuePattern>(element, ValuePattern.Pattern) is { } value &&
            !value.Current.IsReadOnly) actions.Add("set_text");
        // Document with two explicit UIA patterns only: not generic single-line
        // Edit controls, search fields, web URL bars or arbitrary text surfaces.
        if (EligibleEmptyEditor(element)) actions.Add(MultilineTextPolicy.Kind);
        // TextPattern-only editors legitimately have no supported write action.
        // Return a metadata-only observation so the caller can distinguish
        // an unsupported editor from an empty/missing window. Do not fetch
        // TextPattern.DocumentRange/Value, and don't advertise a fake action.
        if (actions.Count == 0 && !(IsTextSurface(type) &&
            (Pattern<TextPattern>(element, TextPattern.Pattern) is not null ||
             Pattern<ValuePattern>(element, ValuePattern.Pattern) is not null))) return false;
        // Never read a label belonging to an explicitly protected or unknown
        // text ancestor omitted by the control view. All actionable refs pass
        // this same raw-chain check both at observation and before dispatch.
        if (!rawAncestryVerified()) return false;
        string rawName = element.Current.Name ?? "";
        // Very large/custom labels are not safe to serialize. A named editable
        // field may supply a label, but no Value/Text pattern is read in Observe.
        if (rawName.Length > 1024) return false;
        string name = type == ControlType.Document ? "Text editor" : CleanLabel(rawName, 120);
        string role = type.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal);
        if (name.Length == 0)
            name = $"Unnamed {role}";
        info = new(rawName, name, role, type.Id, bounds, actions.ToArray());
        return true;
    }

    private static T? Pattern<T>(AutomationElement element, AutomationPattern pattern) where T : class =>
        element.TryGetCurrentPattern(pattern, out var raw) ? raw as T : null;

    private static bool KnownNonPassword(AutomationElement element) =>
        element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false;

    internal enum TraversalAccess { Denied, KnownNonPassword, StructuralOnly }

    internal static TraversalAccess DecideTraversal(object? passwordProperty, ControlType? explicitType,
        bool hasValuePattern, bool hasTextPattern)
    {
        if (passwordProperty is bool known)
            return known ? TraversalAccess.Denied : TraversalAccess.KnownNonPassword;
        // Only the actual UI Automation NotSupported sentinel is recognized.
        // Never interpret null, exceptions, arbitrary values or mixed data
        // as a negative password indication.
        if (!ReferenceEquals(passwordProperty, AutomationElement.NotSupported) ||
            !IsStructuralContainer(explicitType) || hasValuePattern || hasTextPattern)
            return TraversalAccess.Denied;
        return TraversalAccess.StructuralOnly;
    }

    private static bool IsStructuralContainer(ControlType? type) =>
        type == ControlType.Window || type == ControlType.Pane || type == ControlType.Group;

    private static TraversalAccess Traversal(AutomationElement element)
    {
        object password = element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true);
        if (password is bool known)
            return DecideTraversal(known, null, false, false);
        if (!ReferenceEquals(password, AutomationElement.NotSupported))
            return TraversalAccess.Denied;
        var type = element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, true) as ControlType;
        if (!IsStructuralContainer(type)) return TraversalAccess.Denied;
        // Only check pattern availability, never fetch a value or Text range.
        bool hasValue = element.TryGetCurrentPattern(ValuePattern.Pattern, out _);
        bool hasText = element.TryGetCurrentPattern(TextPattern.Pattern, out _);
        return DecideTraversal(password, type, hasValue, hasText);
    }

    private static bool IsDescendantOfRoot(AutomationElement element, int[] rootId, int pid, CancellationToken token)
    {
        var walker = TreeWalker.RawViewWalker;
        AutomationElement? current = element;
        for (int i = 0; i <= 64 && current is not null; i++)
        {
            token.ThrowIfCancellationRequested();
            if (current.Current.ProcessId != pid) return false;
            var access = Traversal(current);
            if (access == TraversalAccess.Denied || (i == 0 && access != TraversalAccess.KnownNonPassword))
                return false;
            if (i > 0 && current.GetRuntimeId().AsSpan().SequenceEqual(rootId)) return true;
            current = walker.GetParent(current);
        }
        return false;
    }

    // Only the already submitted text is compared. The callback must bind the
    // exact range to the authorized element, and never request an unbounded value.
    internal static bool VerifyBoundedTextReceipt(string text, Func<bool> current, Func<int,string?> read)
    {
        if (!ValidText(text) || !current()) return false;
        string? actual = read(text.Length + 2);
        return current() && string.Equals(actual, text, StringComparison.Ordinal);
    }

    internal static string DispatchReceipt(string kind, bool verified, nint before, nint after)
    {
        if (after != before && !((kind == "set_text" || kind == MultilineTextPolicy.Kind) && verified))
            return "dispatched_focus_changed";
        return verified ? "verified" : "dispatched_unverified";
    }
    private static bool ValidText(string? text)
    {
        if (text is null || text.Length is < 1 or > 1024) return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) return false;
                continue;
            }
            if (char.IsLowSurrogate(c) || char.IsControl(c) ||
                char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned)
                return false;
        }
        return true;
    }

    private static string CleanLabel(string s, int maximum)
    {
        var result = new StringBuilder(Math.Min(s.Length, maximum));
        foreach (Rune rune in s.EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > maximum) break;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.OtherNotAssigned) continue;
            result.Append(rune.ToString());
        }
        return result.ToString().Trim();
    }

    private static bool IsProviderFailure(Exception ex) =>
        ex is OperationCanceledException or ElementNotAvailableException or ElementNotEnabledException or
        COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or
        System.Security.SecurityException or System.ComponentModel.Win32Exception or TimeoutException;

    internal static bool TryWindowBounds(nint hwnd, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (!GetWindowRect(hwnd, out var r)) return false;
        long width = (long)r.Right - r.Left, height = (long)r.Bottom - r.Top;
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768) return false;
        bounds = new Rect(r.Left, r.Top, width, height);
        return true;
    }

    private static Target? TryWindow(nint hwnd, bool requireTitle = true)
    {
        try
        {
            if (BoundWindowIdentity.Read(hwnd) is not { } identity ||
                identity.Pid == Environment.ProcessId || GetAncestor(hwnd, 2) != hwnd ||
                GetWindow(hwnd, 4) != 0 || hwnd == GetShellWindow() ||
                (GetWindowLong(hwnd, -20) & (0x80 | 0x08000000)) != 0 ||
                DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) != 0 || cloaked != 0 ||
                !TryWindowBounds(hwnd, out _))
                return null;
            using var caller = Process.GetCurrentProcess();
            using var candidate = Process.GetProcessById(identity.Pid);
            if (candidate.SessionId == 0 || candidate.SessionId != caller.SessionId ||
                !HasNormalInteractiveToken(identity.Pid)) return null;

            var title = new StringBuilder(1025);
            var titleLength = GetWindowText(hwnd, title, title.Capacity);
            if (requireTitle && (titleLength == 0 || title.Length >= title.Capacity - 1)) return null;
            string label = CleanLabel(title.ToString(), 240);
            if ((requireTitle && label.Length == 0) || !identity.IsCurrent()) return null;
            return new(identity, label);
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            return null;
        }
    }

    // Same user, non-elevated medium integrity, interactive Windows session:
    // don't use UIA as an avenue around the normal desktop integrity boundary.
    internal static bool HasNormalInteractiveToken(int pid, bool requirePackagedAppContainer = false)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) return false;
        if (!OpenProcessToken(process, 8, out var token))
        {
            token?.Dispose();
            return false;
        }
        using (token)
        {
            if (!GetTokenNumber(token, 20, out int elevated, sizeof(int), out _) || elevated != 0 ||
                !GetTokenNumber(token, 26, out int uiAccess, sizeof(int), out _) || uiAccess != 0)
                return false;
            using var caller = WindowsIdentity.GetCurrent();
            using var other = new WindowsIdentity(token.DangerousGetHandle());
            if (caller.User is null || other.User is null || !caller.User.Equals(other.User)) return false;
            _ = GetTokenInformation(token, 25, 0, 0, out int size);
            if (size < nint.Size || size > 4096) return false;
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, 25, buffer, size, out _)) return false;
                nint sid = Marshal.ReadIntPtr(buffer);
                if (sid == 0 || !IsValidSid(sid)) return false;
                nint countAddress = GetSidSubAuthorityCount(sid);
                if (countAddress == 0) return false;
                byte count = Marshal.ReadByte(countAddress);
                if (count == 0) return false;
                nint ridAddress = GetSidSubAuthority(sid, (uint)(count - 1));
                if (ridAddress == 0) return false;
                int rid = Marshal.ReadInt32(ridAddress);
                if (requirePackagedAppContainer)
                    return GetTokenNumber(token, 29, out int appContainer, sizeof(int), out _) &&
                        appContainer == 1 && rid is >= 0x1000 and < 0x3000;
                return rid is >= 0x2000 and < 0x3000;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumWindow(nint hwnd, nint arg);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindow callback, nint arg);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flag);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint flag);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int result, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenNumber(SafeAccessTokenHandle token, int type, out int number, int size, out int returned);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int type, nint data, int size, out int returned);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsValidSid(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint index);
}
