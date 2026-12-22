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
    internal sealed record Target(BoundWindowIdentity Identity, string Title)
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
            if (TryWindow(hwnd) is { } candidate) result.Add(candidate);
            return result.Count < MaxWindows;
        };
        // EnumWindows returns false either for failure or our deliberate limit.
        _ = EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return result;
    }

    internal static bool IsDefaultDesktop() => Desktop.DefaultDesktop;

    internal bool IsCurrent() =>
        Desktop.DefaultDesktop && TryWindow(target.Identity.Handle)?.Identity == target.Identity;

    // One Observe creates one short-lived immutable reference set. The actual field
    // values, password UIA subtrees, and text/document contents are not read.
    internal IReadOnlyList<Control> Observe(CancellationToken token, int budgetMs = 2200)
    {
        if (!TryBeginOperation()) return [];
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
                !TryWindowBounds(target.Identity.Handle, out var windowBounds)) return [];
            var root = AutomationElement.FromHandle(target.Identity.Handle);
            if (root is null || root.Current.ProcessId != target.Identity.Pid ||
                !KnownNonPassword(root)) return [];
            int[] rootId = root.GetRuntimeId();
            if (rootId.Length == 0) return [];

            var walker = TreeWalker.ControlViewWalker;
            var watch = Stopwatch.StartNew();
            int scanned = 0;
            void Visit(AutomationElement element, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth > MaxDepth || scanned++ >= MaxNodes ||
                    controls.Count >= MaxControls || watch.ElapsedMilliseconds >= budgetMs)
                    return;
                // Do not descend into a password or unknown-password subtree.
                if (!KnownNonPassword(element)) return;
                if (element.Current.ProcessId == target.Identity.Pid &&
                    TryDescribeControl(element, windowBounds, out var info) && allowedBounds(info.Bounds))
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
                if (depth == MaxDepth || controls.Count >= MaxControls) return;
                var child = walker.GetFirstChild(element);
                while (child is not null && scanned < MaxNodes &&
                       controls.Count < MaxControls && watch.ElapsedMilliseconds < budgetMs)
                {
                    Visit(child, depth + 1);
                    child = walker.GetNextSibling(child);
                }
            }

            // Root might have a window action (close, modal). Never offer it.
            var child = walker.GetFirstChild(root);
            while (child is not null && scanned < MaxNodes && controls.Count < MaxControls &&
                   watch.ElapsedMilliseconds < budgetMs)
            {
                Visit(child, 1);
                child = walker.GetNextSibling(child);
            }
            token.ThrowIfCancellationRequested();
            if (!IsCurrent() || TryWindow(target.Identity.Handle)?.Title != window.Title)
                return [];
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
            // No partial snapshot on a broken provider. Disconnecting references
            // also avoids accidentally using previous state.
            return [];
        }
        finally { EndOperation(); }
    }

    internal string Act(string reference, string kind, string? text, CancellationToken token,
        Func<bool> authorized)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        if (!TryBeginOperation()) return "busy";
        bool dispatched = false;
        bool dispatchCompleted = false;
        Func<bool>? stillBound = null;
        nint foreground = 0;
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

            if (expected is null || token.IsCancellationRequested || !authorized())
                return "rejected";
            if (!expected.Actions.Contains(kind, StringComparer.Ordinal) ||
                (kind == "set_text" ? !ValidText(text) : text is not null))
                return "unsupported";

            bool CheckTarget() => !token.IsCancellationRequested && authorized() && IsCurrent() &&
                TryWindow(target.Identity.Handle)?.Title == expected.WindowTitle;

            if (!CheckTarget()) return "target_changed";
            var root = AutomationElement.FromHandle(target.Identity.Handle);
            var element = expected.Element;
            if (root is null || root.Current.ProcessId != target.Identity.Pid ||
                !root.GetRuntimeId().AsSpan().SequenceEqual(expected.RootId))
                return "target_changed";

            // The action may legitimately replace or remove the control. Scope
            // and target must remain current, but provider focus changes alone
            // are informational and do not revoke an otherwise valid share.
            stillBound = () =>
            {
                if (!CheckTarget()) return false;
                try
                {
                    if (element.Current.ProcessId != target.Identity.Pid) return false;
                    var currentBounds=element.Current.BoundingRectangle;
                    return currentBounds.IsEmpty || allowedBounds(currentBounds);
                }
                catch (ElementNotAvailableException) { return CheckTarget(); }
            };

            // Runtime IDs are only session-local. Revalidate exact element, root,
            // UIA type/name/bounds and current descendant chain before executing.
            bool MatchesElement()
            {
                if (!CheckTarget() || !TryWindowBounds(target.Identity.Handle, out var bounds))
                    return false;
                return element.Current.ProcessId == target.Identity.Pid &&
                    KnownNonPassword(element) &&
                    element.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) &&
                    TryDescribeControl(element, bounds, out var now) &&
                    now.TypeId == expected.ControlTypeId && now.RawName == expected.RawName &&
                    now.Bounds == expected.Bounds && allowedBounds(now.Bounds) && now.Actions.Contains(kind, StringComparer.Ordinal) &&
                    IsDescendantOfRoot(element, expected.RootId, token);
            }

            if (!MatchesElement()) return "target_changed";

            // Stale authorization or changed UI must be detected immediately
            // before the one native UI Automation call. No keyboard fallback.
            bool Dispatch(Action perform)
            {
                if (!MatchesElement() || !CheckTarget()) return false;
                foreground = GetForegroundWindow();
                if (token.IsCancellationRequested || !authorized()) return false;
                dispatched = true; // If provider throws, action outcome is unknown.
                perform();
                dispatchCompleted = true;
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
                    if (value.Current.IsReadOnly || element.Current.ControlType != ControlType.Edit)
                        return "unsupported";
                    if (!Dispatch(() => value.SetValue(text!))) return "target_changed";
                    // Only compare to the submitted text; never expose or log the value.
                    verified = CheckTarget() && KnownNonPassword(element) &&
                        string.Equals(value.Current.Value, text, StringComparison.Ordinal);
                    break;
                default:
                    return "unsupported";
            }

            // Check authority before interpreting focus information. A
            // completed native dispatch is not a verified outcome unless a
            // pattern-specific readback actually established the effect.
            if (!CurrentAfterDispatch()) return "target_changed_after_dispatch";
            if (GetForegroundWindow() != foreground) return "dispatched_focus_changed";
            return verified ? "verified" : "dispatched_unverified";
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            if (!dispatched) return "rejected";
            if (!CurrentAfterDispatch()) return "target_changed_after_dispatch";
            if (!dispatchCompleted) return "outcome_unknown";
            return GetForegroundWindow() != foreground
                ? "dispatched_focus_changed" : "dispatched_unverified";
        }
        finally { EndOperation(); }

        bool CurrentAfterDispatch()
        {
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

    private static bool TryDescribeControl(AutomationElement element, Rect windowBounds, out Description info)
    {
        info = null!;
        if (!KnownNonPassword(element) || !element.Current.IsEnabled || element.Current.IsOffscreen)
            return false;
        var type = element.Current.ControlType;
        // Never offer windows/title bars or text surfaces for input. A document
        // may support direct scrolling, but never offer its text to the caller.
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
        if (type == ControlType.Edit && Pattern<ValuePattern>(element, ValuePattern.Pattern) is { } value &&
            !value.Current.IsReadOnly) actions.Add("set_text");
        if (actions.Count == 0) return false;
        string rawName = element.Current.Name ?? "";
        // Very large/custom labels are not safe to serialize. A named editable
        // field may supply a label, but no Value/Text pattern is read in Observe.
        if (rawName.Length > 1024) return false;
        string name = CleanLabel(rawName, 120);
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

    private static bool IsDescendantOfRoot(AutomationElement element, int[] rootId, CancellationToken token)
    {
        var walker = TreeWalker.RawViewWalker;
        AutomationElement? current = element;
        for (int i = 0; i <= 64 && current is not null; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!KnownNonPassword(current)) return false;
            if (i > 0 && current.GetRuntimeId().AsSpan().SequenceEqual(rootId)) return true;
            current = walker.GetParent(current);
        }
        return false;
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

    private static Target? TryWindow(nint hwnd)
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
            if (GetWindowText(hwnd, title, title.Capacity) == 0 ||
                title.Length >= title.Capacity - 1) return null;
            string label = CleanLabel(title.ToString(), 240);
            if (label.Length == 0 || !identity.IsCurrent()) return null;
            return new(identity, label);
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            return null;
        }
    }

    // Same user, non-elevated medium integrity, interactive Windows session:
    // don't use UIA as an avenue around the normal desktop integrity boundary.
    private static bool HasNormalInteractiveToken(int pid)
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
