using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace OpsDock.App;

// Read metadata only; never read a field's value, password, or clipboard.
internal static class BoundTextField
{
    internal static bool AllowsStableRequest(BoundScreenCommandPipe.ClickRequest request) =>
        request.InputText is { } text && !request.ToClipboard && !request.Right && request.Wheel == 0 && !request.ToX.HasValue && !request.ToY.HasValue &&
        BoundScreenCommandPipe.IsPlainText(text);

    internal sealed record Anchor(AutomationElement Element, AutomationElement Document, System.Windows.Rect Bounds, int X, int Y)
    {
        internal bool Holds(BoundScreenClick.Geometry geometry, int x, int y)
        {
            if (!geometry.Client.Holds(x, y) || !Bounds.Contains(new System.Windows.Point(x, y))) return false;
            try { return Element.Current.BoundingRectangle == Bounds &&
                StillFocused(Element, geometry.Identity.Pid, x, y) && FindDocument(Element, geometry.Identity.Pid) is { } doc && Automation.Compare(Document, doc); }
            catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException)
            { return false; }
        }
    }

    internal static Anchor? TryAnchor(BoundScreenClick.Geometry geometry)
    {
        try
        {
            var field = AutomationElement.FocusedElement;
            if (field is null) return null;
            var bounds = field.Current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width < 2 || bounds.Height < 2 ||
                !geometry.Client.Holds((long)Math.Floor(bounds.Left), (long)Math.Floor(bounds.Top)) ||
                !geometry.Client.Holds((long)Math.Ceiling(bounds.Right) - 1, (long)Math.Ceiling(bounds.Bottom) - 1))
                return null;
            int x = (int)(bounds.Left + bounds.Width / 2), y = (int)(bounds.Top + bounds.Height / 2);
            var verified = Find(geometry.Identity.Pid, x, y);
            return verified is not null && Automation.Compare(field, verified) &&
                verified.Current.BoundingRectangle == bounds && FindDocument(verified, geometry.Identity.Pid) is { } doc
                ? new Anchor(verified, doc, bounds, x, y) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException or ArgumentException)
        { return null; }
    }

    internal static AutomationElement? Find(int pid, int x, int y)
    {
        try
        {
            var field = AutomationElement.FocusedElement;
            if (field is null || !Matches(field, pid, x, y)) return null;
            return FindDocument(field, pid) is not null ? field : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException or ArgumentException) { }
        return null;
    }

    private static AutomationElement? FindDocument(AutomationElement field, int pid)
    {
        var node = field;
        for (int i = 0; i < 24; i++)
        {
            node = TreeWalker.ControlViewWalker.GetParent(node);
            if (node is null || node.Current.ProcessId != pid) return null;
            if (node.Current.ControlType == ControlType.Document) return node;
        }
        return null;
    }

    internal static bool StillFocused(AutomationElement original, int pid, int x, int y)
    {
        try
        {
            var actual = AutomationElement.FocusedElement;
            return actual is not null && Automation.Compare(original, actual) && Matches(actual, pid, x, y);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException or ArgumentException)
        { return false; }
    }

    private static bool Matches(AutomationElement field, int pid, int x, int y)
    {
        var info = field.Current;
        return info.ProcessId == pid && info.ControlType == ControlType.Edit && info.IsEnabled &&
            info.HasKeyboardFocus && !info.IsOffscreen && info.BoundingRectangle.Contains(new System.Windows.Point(x, y)) &&
            field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false &&
            field.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) &&
            raw is ValuePattern value && !value.Current.IsReadOnly;
    }
}