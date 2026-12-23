using System.IO;
using System.Windows;
using W=System.Windows.Controls;
using OpsDock.Infrastructure;
namespace OpsDock.App.Services;

internal static class ConsumerWelcome
{
    private static string T(string ru,string en)=>ConsumerAppearance.Tr(ru,en);
    internal static bool ShowIfNeeded(Window owner)
    {
        string marker=Path.Combine(AppPaths.DataDirectory,"welcome-seen-v1");
        if(!FirstRunSetupPolicy.ShouldShow(Environment.GetCommandLineArgs().Skip(1).ToArray(),File.Exists(marker),SemanticControlWindow.HasValidWebBinding()))return false;
        bool configure=false;
        var dialog=CreateDialog(owner,()=>configure=true);
        dialog.ShowDialog();
        try{Directory.CreateDirectory(AppPaths.DataDirectory);File.WriteAllText(marker,"seen");}catch(IOException){}catch(UnauthorizedAccessException){}
        return configure;
    }

    private static Window CreateDialog(Window owner,Action configure)
    {
        var body=new W.StackPanel();
        body.Children.Add(ConsumerDialogs.Header(T("Начни с OpsDock","Get started with OpsDock"),
            T("Один раз подключи ChatGPT. Дальше выбирай, чем управлять.","Connect ChatGPT once. Then choose what to control."),"\uE7F4"));
        void Step(string ru,string en)
        {
            var text=new W.TextBlock{Text=T(ru,en),TextWrapping=TextWrapping.Wrap,FontSize=14,Margin=new Thickness(0,5,0,9)};
            text.SetResourceReference(W.TextBlock.ForegroundProperty,"PrimaryTextBrush");body.Children.Add(text);
        }
        Step("1. Привяжи компьютер. Нажми «Подключить ChatGPT» и подтверди привязку в браузере.","1. Link your PC. Choose Connect ChatGPT and confirm the link in your browser.");
        Step("2. Добавь MCP в ChatGPT. В OpsDock скопируй MCP. В ChatGPT: Настройки → Плагины → Добавить пользовательский MCP. Назови OpsDock, вставь адрес, подтверди вход.","2. Add MCP to ChatGPT. Copy the MCP address in OpsDock. In ChatGPT: Settings → Plugins → Add custom MCP. Name it OpsDock, paste the address and sign in.");
        Step("3. Для управления сайтами: выбери «Вкладка браузера» → «Настроить расширение браузера». В меню расширений включи режим разработчика и загрузи распакованную папку, путь скопируется. Разреши нужный сайт один раз.","3. To control websites: choose Browser tab → Set up browser extension. Open browser extensions, enable developer mode and load the unpacked folder; its path is copied. Grant the site once.");
        Step("4. Выбери окно или вкладку, нажми «Подготовить запуск из ChatGPT» и дай команду в чате.","4. Choose a window or tab, prepare start from ChatGPT, then ask in chat.");
        var hint=new W.TextBlock{Text=T("Привязка и MCP нужны только один раз. Расширение нужно только для вкладок; для окон оно не требуется. Для локального управления ChatGPT не нужен.","Linking and MCP setup are one-time. The extension is only needed for browser tabs. Local control does not require ChatGPT."),TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,4,0,12)};
        hint.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");body.Children.Add(hint);
        var extension=new W.Button{Content=T("Открыть расширения браузера","Open browser extensions"),Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,0,7)};
        extension.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
        var extensionStatus=new W.TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,0,0,7)};
        extensionStatus.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");
        extension.Click+=(_,_)=>{
            if(!OpsDock.Browser.BrowserConsumerRegistration.OpenExtensionSetup(out bool pageOpened)){extensionStatus.Text=T("Расширение не найдено. Проверь папку App.","Extension not found. Check the App folder.");return;}
            try{System.Windows.Clipboard.SetText(OpsDock.Browser.BrowserConsumerRegistration.ExtensionDirectory);
                extensionStatus.Text=pageOpened?T("Страница расширений открывается. Путь скопирован.","Opening extensions. Path copied."):T("Путь скопирован. Открой страницу расширений в своём браузере.","Path copied. Open your browser extensions page.");
            }catch{extensionStatus.Text=OpsDock.Browser.BrowserConsumerRegistration.ExtensionDirectory;}
        };
        body.Children.Add(extension);body.Children.Add(extensionStatus);
        var buttons=new W.StackPanel{Orientation=W.Orientation.Horizontal,HorizontalAlignment=System.Windows.HorizontalAlignment.Right};
        var start=new W.Button{Content=T("Начать настройку","Start setup"),Padding=new Thickness(14,8,14,8),MinHeight=38,IsDefault=true};
        var later=new W.Button{Content=T("Позже","Later"),Padding=new Thickness(12,8,12,8),Margin=new Thickness(8,0,0,0),IsCancel=true};
        later.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
        buttons.Children.Add(start);buttons.Children.Add(later);body.Children.Add(buttons);
        var dialog=ConsumerDialogs.Create(owner,T("Первый запуск","First launch"),new W.ScrollViewer{Content=body,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto},570);
        System.Windows.Automation.AutomationProperties.SetAutomationId(dialog,"ConsumerFirstRun");
        System.Windows.Automation.AutomationProperties.SetAutomationId(start,"ConsumerBeginSetup");
        System.Windows.Automation.AutomationProperties.SetAutomationId(later,"ConsumerSetupLater");
        start.Click+=(_,_)=>{configure();dialog.DialogResult=true;};
        return dialog;
    }
#if OPSDOCK_CONSUMER_VALIDATION
    internal static void VerifyForQa(Window owner)
    {
        var dialog=CreateDialog(owner,()=>throw new InvalidOperationException("QA must not start setup."));
        dialog.ShowActivated=false;
        try
        {
            dialog.Show();dialog.UpdateLayout();
            if(dialog.Content is not FrameworkElement view||view.ActualWidth<300||view.ActualHeight<180)
                throw new InvalidOperationException("First-run setup layout failed.");
            var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(view);
            var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(view.ActualHeight*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(view);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            Directory.CreateDirectory(AppPaths.DataDirectory);
            using var stream=File.Create(Path.Combine(AppPaths.DataDirectory,"welcome-qa.png"));encoder.Save(stream);
        }
        finally{dialog.Close();}
    }
#endif
}
