using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;
using OpsDock.App.Services;
using OpsDock.ScreenView.Capture;
using OpsDock.WindowsShell.Desktop;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using ListBox = System.Windows.Controls.ListBox;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;

namespace OpsDock.App;

// Groundwork only: this chooser grants no input by itself. A future caller must
// bind a separate input grant to the selected live capture and revoke it on Stop.
internal static class BoundScreenControl
{
    private static readonly DesktopShell Desktop = new(() => 0);
    private static readonly HashSet<string> Chromium = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "thorium", "msedge", "brave"
    };

    internal sealed record Target(BoundWindowIdentity Identity, string Browser, string WindowClass, string Caption)
    {
        internal bool HasCaptionPrefix(string prefix) =>
            TryDescribe(Identity.Handle) is { } current && current.Identity == Identity &&
            current.Caption.StartsWith(prefix, StringComparison.Ordinal);

        public string DisplayName => $"{Browser} · {Caption}";

        internal bool IsCurrent() =>
            Desktop.DefaultDesktop && Identity.IsCurrent() &&
            TryDescribe(Identity.Handle) is { } current &&
            current.Identity == Identity &&
            string.Equals(current.Browser, Browser, StringComparison.OrdinalIgnoreCase) &&
            current.WindowClass == WindowClass;
    }

    private static string T(string ru, string en) => ConsumerAppearance.Tr(ru, en);

    // Opens a local modal chooser; no window can be preselected or confirmed by title.
    internal sealed record Choice(Target Window, bool AllowClicksForThisShare, bool AllowScrollForThisShare);

    internal static Choice? Choose(Window owner, Func<Target, bool>? videoFixture = null, Action? openWindowsPicker = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!owner.Dispatcher.CheckAccess() || !Desktop.DefaultDesktop) return null;

        var choices = ReadCandidates().Where(item => videoFixture?.Invoke(item) != false).ToArray();
        bool video = videoFixture is not null;
        bool sourceOnly = openWindowsPicker is not null;
        var body = new StackPanel();
        string title = video ? T("Тест видео", "Video test") : T("Выбор окна для управления", "Select a window to control");
        body.Children.Add(ConsumerDialogs.Header(title,
            T("Управление можно разрешить только для одного окна браузера.", "Control can be allowed for one browser window only."),
            "\uE7F4"));

        if (sourceOnly)
        {
            body.Children.Clear();
            title = T("Выбрать источник", "Select a source");
            body.Children.Add(ConsumerDialogs.Header(title,
                T("Выберите окно браузера. Управление можно разрешить позже.", "Choose a browser window. You can allow control later."), "\uE7F4"));
        }

        var list = new ListBox
        {
            ItemsSource = choices,
            DisplayMemberPath = nameof(Target.DisplayName),
            MinHeight = 75,
            MaxHeight = Math.Min(240, SystemParameters.WorkArea.Height * .35)
        };
        list.SetResourceReference(Control.BackgroundProperty, "PanelBackgroundBrush");
        list.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
        AutomationProperties.SetAutomationId(list, "ConsumerControlledWindowChoices");
        body.Children.Add(list);
        var allowForShare = new System.Windows.Controls.CheckBox
        {
            IsChecked = false,
            IsEnabled = false,
            Margin = new Thickness(0,12,0,0),
            Content = new TextBlock
            {
                Text = T("Разрешить левые клики до «Стоп», без подтверждения каждого.",
                    "Allow left clicks until Stop, without confirming each click."),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 350
            }
        };
        allowForShare.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
        AutomationProperties.SetAutomationId(allowForShare, "ConsumerAllowClicksForShare");
        body.Children.Add(allowForShare);
        var allowScroll = new System.Windows.Controls.CheckBox
        {
            IsChecked = false, IsEnabled = false, Margin = new Thickness(0,8,0,0),
            Content = new TextBlock
            {
                Text = T("\u0420\u0430\u0437\u0440\u0435\u0448\u0438\u0442\u044c \u043f\u0440\u043e\u043a\u0440\u0443\u0442\u043a\u0443 \u0434\u043e \u00ab\u0421\u0442\u043e\u043f\u00bb \u0431\u0435\u0437 \u043e\u0442\u0434\u0435\u043b\u044c\u043d\u043e\u0433\u043e \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u0438\u044f.",
                    "Allow scrolling until Stop, without confirming each request."),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 350
            }
        };
        allowScroll.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
        AutomationProperties.SetAutomationId(allowScroll, "ConsumerAllowScrollForShare");
        body.Children.Add(allowScroll);
        if (video || sourceOnly) allowForShare.Visibility = allowScroll.Visibility = Visibility.Collapsed;

        var status = new TextBlock
        {
            Margin = new Thickness(0,8,0,9), TextWrapping = TextWrapping.Wrap,
            Text = video ? T("Выбери тестовое окно. Только просмотр, без управления.", "Select the test window. View only, no input.") : choices.Length == 0
                ? T("Открой обычное окно браузера и попробуй снова.", "Open a normal browser window, then try again.")
                : T("Разрешение включает показ и управление выбранным окном до остановки сеанса.", "Allowing starts sharing and control of the selected window until you stop the session.")
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        if (!sourceOnly) body.Children.Add(status);

        Window? dialogForOther = null;
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var cancel = new Button
        {
            Content = T("Отмена", "Cancel"), IsCancel = true,
            Margin = new Thickness(0,0,8,0)
        };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "QuietButtonStyle");
        var allow = new Button { Content = T("Разрешить", "Allow"), IsEnabled = false };
        AutomationProperties.SetAutomationId(allow, "ConsumerAllowSelectedWindowControl");
        if (sourceOnly)
        {
            allow.Content = T("Выбрать", "Select");
            var other = new Button { Content = T("Другой источник Windows", "Other Windows source"), Margin = new Thickness(0,0,8,0) };
            other.SetResourceReference(FrameworkElement.StyleProperty, "QuietButtonStyle");
            other.Click += (_, _) => { if (!ConsumerMotion.IsExiting(dialogForOther!)) { openWindowsPicker!(); dialogForOther!.Close(); } };
            buttons.Children.Add(other);
        }
        buttons.Children.Add(cancel);
        buttons.Children.Add(allow);
        body.Children.Add(buttons);

        var dialog = ConsumerDialogs.Create(owner, title, body, 475);
        dialogForOther = dialog;
        Choice? approved = null;
        list.SelectionChanged += (_, _) =>
        {
            allow.IsEnabled = allowForShare.IsEnabled = allowScroll.IsEnabled = list.SelectedItem is Target;
            allowForShare.IsChecked = allowScroll.IsChecked = false;
        };
        allow.Click += (_, _) =>
        {
            if (ConsumerMotion.IsExiting(dialog) || list.SelectedItem is not Target selected) return;
            if (!selected.IsCurrent() || videoFixture?.Invoke(selected) == false)
            {
                list.SelectedIndex = -1;
                status.Text = T("Это окно изменилось. Открой выбор заново.", "This window changed. Reopen the chooser.");
                return;
            }
            approved = new Choice(selected, !sourceOnly && !video && allowForShare.IsChecked == true, !sourceOnly && !video && allowScroll.IsChecked == true);
            dialog.Close();
        };
        dialog.Loaded += (_, _) => cancel.Focus();
        dialog.ShowDialog();
        return approved is { } choice && choice.Window.IsCurrent() ? choice : null;
    }

    internal static Choice? ConfirmExisting(Window owner, Target target)
    {
        if (!owner.Dispatcher.CheckAccess() || !target.IsCurrent()) return null;

        var title = T("Разрешить управление ПК", "Allow PC control");
        var body = new StackPanel();
        body.Children.Add(ConsumerDialogs.Header(title, target.DisplayName, "\uE7F4"));
        var clicks = new System.Windows.Controls.CheckBox
        {
            Content = T("Разрешить левые клики на этот сеанс", "Allow left clicks for this session"),
            IsChecked = false, Margin = new Thickness(0, 9, 0, 0)
        };
        var scroll = new System.Windows.Controls.CheckBox
        {
            Content = T("Разрешить прокрутку на этот сеанс", "Allow scrolling for this session"),
            IsChecked = false, Margin = new Thickness(0, 9, 0, 0)
        };
        foreach (var box in new[] { clicks, scroll })
        {
            box.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
            body.Children.Add(box);
        }
        var detail = new TextBlock
        {
            Text = T("Без галочек каждое действие нужно подтвердить через Ctrl+Shift+F11.",
                "Without these permissions, approve each action with Ctrl+Shift+F11."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12)
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        body.Children.Add(detail);
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var cancel = new Button { Content = T("Отмена", "Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "QuietButtonStyle");
        var allow = new Button { Content = T("Разрешить", "Allow") };
        buttons.Children.Add(cancel);
        buttons.Children.Add(allow);
        body.Children.Add(buttons);
        var dialog = ConsumerDialogs.Create(owner, title, body, 475);
        Choice? result = null;
        allow.Click += (_, _) =>
        {
            if (ConsumerMotion.IsExiting(dialog) || !target.IsCurrent()) return;
            result = new Choice(target, clicks.IsChecked == true, scroll.IsChecked == true);
            dialog.Close();
        };
        dialog.Loaded += (_, _) => cancel.Focus();
        dialog.ShowDialog();
        return target.IsCurrent() ? result : null;
    }

    private static IReadOnlyList<Target> ReadCandidates()
    {
        var found = new List<Target>();
        EnumWindow collector = (handle, _) =>
        {
            if (TryDescribe(handle) is { } item) found.Add(item);
            return found.Count < 60;
        };
        EnumWindows(collector, 0);
        return found;
    }

    private static Target? TryDescribe(nint handle)
    {
        if (BoundWindowIdentity.Read(handle) is not { } identity ||
            identity.Pid == Environment.ProcessId || GetAncestor(handle, 2) != handle ||
            GetWindow(handle, 4) != 0 || !IsVisibleApplication(handle))
            return null;

        var cls = new StringBuilder(128);
        if (GetClassName(handle, cls, cls.Capacity) == 0) return null;
        string windowClass = cls.ToString();
        if (windowClass is not ("Chrome_WidgetWin_1" or "MozillaWindowClass")) return null;

        try
        {
            using var process = Process.GetProcessById(identity.Pid);
            using var caller = Process.GetCurrentProcess();
            if (process.SessionId == 0 || process.SessionId != caller.SessionId) return null;
            var browser = process.ProcessName;
            bool known = windowClass == "MozillaWindowClass"
                ? string.Equals(browser, "firefox", StringComparison.OrdinalIgnoreCase)
                : Chromium.Contains(browser);
            if (!known || !HasNormalInteractiveToken(identity.Pid) || !identity.IsCurrent()) return null;

            var caption = new StringBuilder(321);
            if (GetWindowText(handle, caption, caption.Capacity) == 0) return null;
            var text = new string(caption.ToString().Where(c => !char.IsControl(c) &&
                char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(120).ToArray()).Trim();
            if (string.IsNullOrEmpty(text) || !identity.IsCurrent()) return null;
            return new Target(identity, browser, windowClass, text);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsVisibleApplication(nint handle)
    {
        // Exclude tool and no-activate windows, as well as virtual-desktop cloaked windows.
        var flags = GetWindowLong(handle, -20);
        return (flags & (0x80 | 0x08000000)) == 0 &&
            DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked == 0;
    }

    private static bool HasNormalInteractiveToken(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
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
            using var current = WindowsIdentity.GetCurrent();
            using var candidate = new WindowsIdentity(token.DangerousGetHandle());
            if (current.User is null || candidate.User is null || !current.User.Equals(candidate.User)) return false;

            GetTokenInformation(token, 25, 0, 0, out int size); // TokenIntegrityLevel
            if (size < IntPtr.Size || size > 4096) return false;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, 25, buffer, size, out _)) return false;
                var sid = Marshal.ReadIntPtr(buffer);
                if (sid == 0 || !IsValidSid(sid)) return false;
                var countPtr = GetSidSubAuthorityCount(sid);
                if (countPtr == 0) return false;
                var count = Marshal.ReadByte(countPtr);
                if (count == 0) return false;
                var ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
                if (ridPtr == 0) return false;
                int rid = Marshal.ReadInt32(ridPtr);
                return rid is >= 0x2000 and < 0x3000;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    private delegate bool EnumWindow(nint hwnd, nint arg);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindow callback, nint arg);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flag);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint flag);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint hwnd, StringBuilder cls, int size);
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

