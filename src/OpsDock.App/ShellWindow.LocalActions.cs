using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using WpfButton = System.Windows.Controls.Button;
using WpfCombo = System.Windows.Controls.ComboBox;
using WpfImage = System.Windows.Controls.Image;

namespace OpsDock.App;

public partial class ShellWindow
{
    private Window? _localActionsPanel;

    private Window? _pultStatus;

    private void OpenLocalActions_Click(object sender, RoutedEventArgs e)
    {
        if(_pultStatus is {} shown){shown.Activate();return;}
        if (ConsumerBuild.Enabled) return;
        bool dev=Environment.GetEnvironmentVariable("OPSDOCK_SHOW_INPUT_LAB")=="1";
        var body=PultOverview.Build(DataContext,ViewingProtection.Describe(),dev,OpenInputLab,out var viewing);
        var scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var popup=new Window{Owner=this,Title="OpsDock | \u041f\u0443\u043b\u044c\u0442 \u041f\u041a",Width=470,MinWidth=360,
            MaxHeight=SystemParameters.WorkArea.Height,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.CanResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,Content=scroll};
        popup.SetResourceReference(BackgroundProperty,"AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty,"PrimaryTextBrush");
        _pultStatus=popup;
        var userStore=new OpsDock.VoiceActions.PultActionSummaryStore(global::OpsDock.Infrastructure.AppPaths.RootDirectory);
        void RefreshLastAction()
        {
            if(body.Tag is TextBlock last)last.Text=PultOverview.DescribeAction(userStore.Read());
        }
        RefreshLastAction();
        var summaryTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        summaryTimer.Tick+=(_,_)=>{if(popup.IsVisible)RefreshLastAction();};
        popup.Activated+=(_,_)=>{viewing.Text=ViewingProtection.Describe();RefreshLastAction();};
        popup.Closed+=(_,_)=>{summaryTimer.Stop();_pultStatus=null;};
        summaryTimer.Start();
        popup.Show();
    }

    private void OpenConsumerPult()
    {
        if (System.Windows.Application.Current is not App app) return;
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock
        {
            Text = "Пульт ПК", FontSize = 24, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0,0,0,10)
        });
        var help = new TextBlock
        {
            Text = "Разреши управление только на время задачи. Просмотр экрана сам по себе не даёт прав на управление.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,16)
        };
        body.Children.Add(help);
        var status = new TextBlock { Text = "Управление выключено.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,10) };
        body.Children.Add(status);
        var toggle = new WpfButton { Content = "Разрешить управление", Padding = new Thickness(12,8,12,8) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(toggle, "ConsumerPultToggle");
        body.Children.Add(toggle);
        var popup = new Window
        {
            Owner = this, Title = "OpsDock | Пульт ПК", Width = 430, MinWidth = 350,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = body
        };
        popup.SetResourceReference(BackgroundProperty, "AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        _pultStatus = popup;
        toggle.Click += (_, _) =>
        {
            bool next = !app.ConsumerPultEnabled;
            if (!app.SetConsumerPult(next))
            {
                status.Text = "Не удалось запустить управление.";
                return;
            }
            status.Text = next
                ? "Управление разрешено с этого компьютера. Закрой окно или нажми «Остановить», чтобы отключить."
                : "Управление выключено.";
            toggle.Content = next ? "Остановить управление" : "Разрешить управление";
        };
        popup.Closed += (_, _) => { app.SetConsumerPult(false); _pultStatus = null; };
        popup.Show();
    }

    private void OpenInputLab()
    {
        if (_localActionsPanel is { } existing) { existing.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window
        {
            Owner = this, Title = "OpsDock | Пульт ПК", Width = 580, Height = 670, MinWidth = 480,
            MinHeight = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        dialog.SetResourceReference(BackgroundProperty, "AppBackgroundBrush");
        dialog.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        _localActionsPanel = dialog;
        dialog.Closed += (_, _) => _localActionsPanel = null;
        PhysicalCursorLab? cursorLab = null;
        var test = new LocalTestWindow { Owner = dialog };
        bool insertNext = false;
        Guid instance = Guid.Empty;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,8) };
        var preview = new WpfImage { Height = 190 };
        var targets = new WpfCombo { IsEditable = false, Margin = new Thickness(0,5,0,5) };
        var scroll = new WpfCombo { IsEditable = false, Margin = new Thickness(0,5,0,5) };
        var allowed = new (Target Value,string Label)[] { (Target.ScrollLab,"Список для прокрутки"), (Target.Editor,"Тестовый редактор") };
        var scrollChoices = new (Direction Value,int Rows,string Label)[] {
            (Direction.Down,3,"Вниз, 3 строки"), (Direction.Up,2,"Вверх, 2 строки"),
            (Direction.Down,1,"Вниз, 1 строка"), (Direction.Up,1,"Вверх, 1 строка") };
        foreach (var item in allowed) targets.Items.Add(item.Label);
        foreach (var item in scrollChoices) scroll.Items.Add(item.Label);
        targets.SelectedIndex = scroll.SelectedIndex = 0;
        Target Selection() => allowed[Math.Max(0,targets.SelectedIndex)].Value;
        targets.SelectionChanged += (_,_) => { scroll.IsEnabled = Selection()==Target.ScrollLab; };

        void Text(string content,double size=14)
        {
            panel.Children.Add(new TextBlock { Text=content, FontSize=size, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,6,0,6) });
        }
        void Add(string name, Action run)
        {
            var button = new WpfButton { Content=name,Padding=new Thickness(6),Margin=new Thickness(0,3,0,2) };
            button.SetResourceReference(StyleProperty,"QuietButtonStyle");
            button.Click += (_,_) => run();panel.Children.Add(button);
        }

        Text("Выбранное тестовое окно",18);
        panel.Children.Add(targets);
        Add("Открыть выбранное окно", () => status.Text=test.Run(new(Named.Open,Selection()))
            ? "Окно открыто. Разрешение на действие даётся кнопкой именно в нём."
            : "Закройте текущее тестовое окно, чтобы открыть другое.");
        Add("Вывести выбранное окно вперёд", () => status.Text=test.Run(new(Named.Focus,Selection()))
            ? "Окно в фокусе." : "Выбранное окно не в фокусе. Если оно открыто, переключитесь на него вручную.");
        Add("Проверить состояние без снимка", () => status.Text=test.GetStatus(Selection()) is {} s
            ? $"Размер окна: {s.Width} × {s.Height} пикселей. Фокус: {(s.Foreground?"да":"нет")}."
            : "Выбранное окно закрыто, свёрнуто или загружается.");
        Text("Ввод по снимку",18);
        Text("Изображение и ввод только для собственных тестовых окон. Прокрутка: выберите направление и нажмите разрешение в списке. Текст: разрешите клик и ввод отдельно.");
        panel.Children.Add(scroll);
        Add("Стенд физического клика (резерв)", () =>
        {
            if (cursorLab is not null) { cursorLab.Activate(); return; }
            cursorLab = new PhysicalCursorLab { Owner = dialog, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            cursorLab.Closed += (_, _) => cursorLab = null;
            cursorLab.Show();
        });
        Add("Действия из чата: Microsoft Calculator", () => OpenVoiceActions(dialog));
        Add("Штатные действия Windows", () => OpenWindowsActions(dialog));
        Add("Один запрос из чата", () => OpenComputerControl(dialog));
        panel.Children.Add(status);
        panel.Children.Add(preview);
        test.FrameReady += ticket =>
        {
            var captured=ticket.Target;
            if(Selection()!=captured.Target) { status.Text="Выбор изменился. Действие не выполнялось."; return; }
            if(instance!=captured.Instance) { instance=captured.Instance; insertNext=false; }
            int x=captured.Width/2, y=captured.Height*2/3;
            if(captured.Target==Target.ScrollLab)
            {
                var choice=scrollChoices[Math.Max(0,scroll.SelectedIndex)];
                var before=test.FirstVisibleRow();
                bool ok=test.RunInput(ticket.Id,new Input.Scroll(x,y,choice.Value,choice.Rows));
                var after=test.FirstVisibleRow();
                status.Text=ok ? $"Прокрутка подтверждена: {before:00} → {after:00}."
                    : $"Прокрутка не выполнена (граница списка или проверка окна): {before:00} → {after:00}.";
            }
            else
            {
                bool wasTyping=insertNext;
                bool ok=test.RunInput(ticket.Id,wasTyping?new Input.Type("Привет, это Толян"):new Input.Click(x,y));
                insertNext=ok&&!wasTyping;
                status.Text=!ok ? "Защита остановила действие. Разрешите новый кадр." :
                    wasTyping ? "Вставка подтверждена. Текст не сохранён." : "Каретка установлена. Нажмите разрешение ещё раз для ввода.";
            }
            using var stream=new MemoryStream(ticket.Png,false);
            var shot=new BitmapImage();
            shot.BeginInit();shot.CacheOption=BitmapCacheOption.OnLoad;shot.StreamSource=stream;shot.EndInit();shot.Freeze();
            preview.Source=shot;
        };
        dialog.Show();
    }
}
