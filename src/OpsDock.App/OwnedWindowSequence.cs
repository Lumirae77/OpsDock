using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using OpsDock.VoiceActions;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using Forms = System.Windows.Forms;

namespace OpsDock.App;

internal static class OwnedWindowSequence
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    internal static async Task<(string Status, Result Data)> Run(Window owner, Func<bool> fresh,
        Func<string, bool> beginStep)
    {
        var editor = new System.Windows.Controls.TextBox { Margin = new Thickness(16), Height = 42 };
        AutomationProperties.SetAutomationId(editor, "SequenceEditor");
        var window = new Window
        {
            Owner = owner, Title = "OpsDock | Проверка команд", Width = 420, Height = 170,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = editor
        };
        string step = "1. Открыть тестовое окно";
        bool targetVerified = false, dispatched = false, closed = false;
        window.Closed += (_, _) => closed = true;
        Result Evidence(bool verified) => new(step, verified_window:targetVerified,
            action_sent:dispatched, display_verified:verified, cursor_state:"not_moved");
        bool Begin(string name)
        {
            step = name;
            return !closed && fresh() && beginStep(step);
        }
        try
        {
            if (!Begin(step)) return ("rejected", Evidence(false));
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            var shell = new DesktopShell(() => handle);
            if (WindowLayout.Identify(handle) is not {} id || id.Pid != Environment.ProcessId)
                return ("rejected", Evidence(false));
            targetVerified = true;
            bool Authorized() => fresh() && shell.DefaultDesktop && WindowLayout.Identify(handle) == id;

            if (!Begin("2. Проверить фокус редактора") || !Authorized() ||
                !window.Activate() || !editor.Focus() || shell.Foreground != handle ||
                !editor.IsKeyboardFocused || editor.Text.Length != 0 ||
                WindowLayout.ReadBounds(id) is not {} bounds)
                return ("needs_user_focus", Evidence(false));
            var display = Forms.Screen.FromHandle(handle);
            var b = display.Bounds;
            var monitor = new MonitorStamp(display.DeviceName, b.X, b.Y, b.Width, b.Height, GetDpiForWindow(handle));
            var target = new WindowActions.VisualTarget(handle, id.Pid, id.ProcessBirth,
                bounds.X, bounds.Y, bounds.Width, bounds.Height, true);
            var backend = new ScopedWindowsInput(target, monitor, Authorized);
            var runner = new VisualGestureRunner(backend);
            async Task<bool> Send(VisualGesture command, Func<bool> verified)
            {
                var result = await Task.Run(() => runner.Run(command, monitor, target));
                dispatched |= result != GestureOutcome.Rejected;
                if (result != GestureOutcome.DispatchedUnverified)
                {
                    step += $" [{backend.FirstRejection ?? result.ToString()}]";
                    return false;
                }
                for (int i = 0; i < 12 && !closed && Authorized() && shell.Foreground == handle; i++)
                {
                    if (verified()) return true;
                    await Task.Delay(25);
                }
                return false;
            }
            const string sample = "OpsDock";
            if (!Begin("3. Ввести контрольный текст") || !await Send(new VisualGesture.Text(sample), () => editor.Text == sample))
                return ("requested_unverified", Evidence(false));
            if (!Begin("4. Выделить контрольный текст Ctrl+A") || !await Send(new VisualGesture.Chord([0x11, 0x41]), () => editor.SelectedText == sample))
                return ("requested_unverified", Evidence(false));

            var layout = new[]
            {
                ("5. Свернуть окно", WindowPlacementAction.Minimize),
                ("6. Восстановить окно", WindowPlacementAction.Restore),
                ("7. Развернуть окно", WindowPlacementAction.Maximize),
                ("8. Восстановить исходный режим", WindowPlacementAction.Restore)
            };
            foreach (var (name, action) in layout)
            {
                if (!Begin(name) || !await Task.Run(() => WindowLayout.Run(id, action, Authorized) == LayoutResult.Confirmed))
                    return ("requested_unverified", Evidence(false));
            }
            return ("confirmed", Evidence(true));
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            return ("requested_unverified", Evidence(false));
        }
        finally { if (!closed && window.IsVisible) window.Close(); }
    }
}
