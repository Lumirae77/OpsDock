using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OpsDock.VoiceActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using Cmd = OpsDock.WindowsShell.Action;
using Operation = OpsDock.VoiceActions.Operation;
using WpfButton = System.Windows.Controls.Button;

namespace OpsDock.App;
public partial class ShellWindow
{
    private Window? _windowsActions;
    private void OpenWindowsActions(Window owner)
    {
        if (_windowsActions is {} existing) { existing.Activate(); return; }
        Window? fixture = null;
        nint fixtureHandle = 0;
        var desktop = new DesktopShell(() => fixtureHandle);
        var actions = new Actions(desktop);
        var body = new StackPanel { Margin = new Thickness(18) };
        var popup = new Window
        {
            Owner = owner, Title = "OpsDock | Штатные действия Windows", Width = 530, Height = 680,
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        popup.SetResourceReference(BackgroundProperty, "AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        _windowsActions = popup;
        var status = new TextBlock { Text = "Выберите действие.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,8) };
        AutomationProperties.SetAutomationId(status, "WindowsActionsStatus");
        body.Children.Add(status);
        var store = FileHandoff.Create();
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        bool busy = false;
        Request? offered = null;
        WpfButton Add(string id, string name, Func<Task> run)
        {
            var button = new WpfButton { Content = name, Padding = new Thickness(5), Margin = new Thickness(0,3,0,3) };
            AutomationProperties.SetAutomationId(button, id);
            button.SetResourceReference(StyleProperty, "QuietButtonStyle");
            button.Click += async (_, _) =>
            {
                if (!popup.IsActive || busy) return;
                busy = true;
                try { await run(); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException)
                { status.Text = "Результат не подтверждён. Повторите только сверку по ID."; }
                finally { busy = false; }
            };
            body.Children.Add(button);
            return button;
        }
        static string Describe(Outcome answer) => answer switch
        {
            Outcome.Verified => "Результат проверен.",
            Outcome.NeedsUserFocus => "Windows не передала фокус. Выберите окно вручную.",
            Outcome.RequestedUnverified => "Запрос отправлен. Результат не подтверждён.",
            _ => "Остановлено при проверке окна или системного элемента."
        };
        void Direct(string id, string label, Cmd command) => Add(id, label, async () =>
        {
            status.Text = "Принято. Проверяю окно…";
            var result = await Task.Run(() => actions.Run(command, true));
            status.Text = $"Принято. {Describe(result)} Курсор не перемещался.";
        });
        async Task RunRequest(Request shown)
        {
            if (store.Claim(shown) is not {} request)
            {
                status.Text = "Запрос истёк или уже принят. Проверьте прежний ID.";
                return;
            }
            bool Fresh() => !token.IsCancellationRequested && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < request.ExpiryMs;
            string prefix = $"ID {request.Id}\nПринято.";
            string currentStep = "Проверка разрешения";
            bool Step(string label)
            {
                currentStep = label;
                status.Text = $"{prefix} Шаг {label}.";
                return Fresh() && store.Complete(request, "executing", new(label, cursor_state:"not_moved"));
            }
            string phase = "requested_unverified"; Result evidence = new(currentStep, cursor_state:"not_moved");
            try
            {
                if (request.Operation == Operation.LabWindowSequence)
                    (phase, evidence) = await OwnedWindowSequence.Run(popup, Fresh, Step);
                else
                {
                    Cmd? cmd = request.Operation switch
                    {
                        Operation.SettingsOpen => Cmd.SettingsOpen, Operation.ExplorerOpen => Cmd.ExplorerOpen,
                        Operation.StartPrimary => Cmd.StartPrimary, Operation.StartSecondary => Cmd.StartSecondary,
                        _ => null
                    };
                    if (cmd is {} command && Step(HandoffPolicy.Explain(request.Operation)!) && Fresh())
                    {
                        var answer = await Task.Run(() => Fresh() ? actions.Run(command, true) : Outcome.Rejected);
                        phase = answer switch { Outcome.Verified => "confirmed", Outcome.Rejected => "rejected",
                            Outcome.NeedsUserFocus => "needs_user_focus", _ => "requested_unverified" };
                        evidence = new(Describe(answer), verified_window:answer == Outcome.Verified,
                            display_verified:answer == Outcome.Verified, cursor_state:"not_moved");
                    }
                    else { phase = "rejected"; evidence = new(currentStep); }
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException)
            { evidence = new(currentStep, cursor_state:"not_moved"); }
            bool saved = store.Complete(request, phase, evidence);
            status.Text = $"{prefix} " + (phase == "confirmed" ? "Результат проверен." : $"Остановлено на шаге «{evidence.state}».") +
                " Курсор не перемещался." + (saved ? "" : " Не удалось записать квитанцию.");
        }
        void Submit(string id, string label, Operation operation) => Add(id, label, async () =>
        {
            var request = new Request(Guid.NewGuid().ToString("N"), operation, DateTimeOffset.UtcNow.AddSeconds(60).ToUnixTimeMilliseconds());
            if (store.Enqueue(request) == OfferStatus.Available) await RunRequest(request);
            else status.Text = "Очередь занята или недоступна. Проверьте ожидающий запрос.";
        });

        Submit("StartPrimary", "Пуск на основном мониторе", Operation.StartPrimary);
        Submit("StartSecondary", "Пуск на втором мониторе", Operation.StartSecondary);
        Submit("SettingsOpen", "Открыть настройки Windows", Operation.SettingsOpen);
        Direct("SettingsFocus", "Вывести единственное окно настроек вперёд", Cmd.SettingsFocus);
        Submit("ExplorerOpen", "Открыть Проводник", Operation.ExplorerOpen);
        Direct("ExplorerFocus", "Вывести единственное окно Проводника вперёд", Cmd.ExplorerFocus);
        Add("OpenFixture", "Открыть своё окно для проверки фокуса", () =>
        {
            if (fixture is null)
            {
                fixture = new Window { Owner = popup, Title = "OpsDock | Проверка фокуса", Width = 320, Height = 160,
                    Content = new TextBlock { Text = "Тестовое окно для проверки фокуса.", Margin = new Thickness(16) } };
                fixture.Closed += (_, _) => { fixture = null; fixtureHandle = 0; };
                fixture.Show();
                fixtureHandle = new WindowInteropHelper(fixture).Handle;
            }
            else fixture.Activate();
            return Task.CompletedTask;
        });
        Direct("FixtureFocus", "Вывести своё тестовое окно вперёд", Cmd.OwnFocus);
        Submit("WindowSequence", "Проверить фокус, ввод, Ctrl+A и режимы тестового окна", Operation.LabWindowSequence);
        PhysicalCursorLab? lab = null;
        Add("PhysicalClick", "Проверить клик и возврат курсора", () =>
        {
            if (lab is null)
            {
                lab = new PhysicalCursorLab { Owner = popup, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                lab.Completed += (clicked, restored) => status.Text = (clicked ? "Результат проверен." : "Клик не подтверждён.") +
                    (restored ? " Курсор возвращён." : " Курсор оставлен под управлением пользователя.");
                lab.Closed += (_, _) => lab = null;
                lab.Show();
            }
            else lab.Activate();
            return Task.CompletedTask;
        });
        var approval = Add("ApproveWindowsRequest", "Нет ожидающих запросов", async () =>
        {
            if (offered is {} request) await RunRequest(request);
        });
        void Refresh()
        {
            offered = store.Peek() is {} next && LocalControl.CanApprove(next.Operation) ? next : null;
            approval.IsEnabled = !busy && offered.HasValue;
            approval.Content = offered is {} pending ? $"Разрешить • {HandoffPolicy.Explain(pending.Operation)}\nID {pending.Id}" : "Нет ожидающих запросов";
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Refresh();
        popup.Closed += (_, _) => { lifetime.Cancel(); timer.Stop(); _windowsActions = null; lifetime.Dispose(); };
        Refresh(); timer.Start(); popup.Show();
    }
}
