using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using W=System.Windows.Controls;
using OpsDock.Infrastructure;
namespace OpsDock.App.Services;

internal static class ConsumerWelcome
{
    private static string T(string ru,string en)=>ConsumerAppearance.Tr(ru,en);
    internal static bool ShowIfNeeded(Window owner)
    {
        string marker=Path.Combine(AppPaths.DataDirectory,"welcome-seen-v2");
        if(!FirstRunSetupPolicy.ShouldShow(Environment.GetCommandLineArgs().Skip(1).ToArray(),File.Exists(marker),SemanticControlWindow.HasValidWebBinding()))return false;
        bool configured=ShowSetup(owner);
        try{Directory.CreateDirectory(AppPaths.DataDirectory);File.WriteAllText(marker,"seen");}catch(IOException){}catch(UnauthorizedAccessException){}
        return configured;
    }

    // Also available from the connection card after the first launch. Returning true
    // opens only the local scope selector; pairing never starts an access session.
    internal static bool ShowSetup(Window owner)
    {
        bool configured=false;
        var dialog=CreateDialog(owner,()=>configured=true);
        dialog.ShowDialog();
        return configured;
    }

    private static Window CreateDialog(Window owner,Action configure)
    {
        var origin=SemanticControlWindow.ReadWebOrigin();
        bool linked=SemanticControlWindow.HasValidWebBinding();
        var body=new W.StackPanel();
        body.Children.Add(ConsumerDialogs.Header(T("Настройка OpsDock","Set up OpsDock"),
            T("Все шаги здесь. Переключаться между окнами OpsDock не нужно.","All steps are here. No need to switch between OpsDock windows."),"\uE7F4"));
        W.TextBlock Text(string text,bool secondary=false,int size=13)
        {
            var block=new W.TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,Margin=new Thickness(0,0,0,5)};
            block.SetResourceReference(W.TextBlock.ForegroundProperty,secondary?"SecondaryTextBrush":"PrimaryTextBrush");return block;
        }
        W.Button Button(string text,string id)
        {
            var button=new W.Button{Content=text,Padding=new Thickness(11,7,11,7),MinHeight=34,Margin=new Thickness(0,3,7,3),HorizontalAlignment=HorizontalAlignment.Left};
            AutomationProperties.SetAutomationId(button,id);return button;
        }
        W.TextBox ReadOnlyField(string text,string name,string id)
        {
            var field=new W.TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,4,0,4)};
            field.SetResourceReference(W.Control.BackgroundProperty,"ControlBackgroundBrush");field.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");field.SetResourceReference(W.Control.BorderBrushProperty,"BorderBrush");
            AutomationProperties.SetAutomationId(field,id);AutomationProperties.SetName(field,name);field.GotKeyboardFocus+=(_,_)=>field.SelectAll();return field;
        }
        W.StackPanel Step(string title,string id,string detail)
        {
            var content=new W.StackPanel();var heading=Text(title,size:16);heading.FontWeight=FontWeights.SemiBold;content.Children.Add(heading);content.Children.Add(Text(detail,true));
            var box=ConsumerDialogs.Section(content,11);AutomationProperties.SetAutomationId(box,id);body.Children.Add(box);return content;
        }
        bool Copy(string value,W.TextBlock status,string success)
        {
            try{System.Windows.Clipboard.SetText(value);status.Text=success;return true;}
            catch{status.Text=T("Не удалось скопировать. Выдели поле и нажми Ctrl+C.","Could not copy. Select the field and press Ctrl+C.");return false;}
        }
        bool Open(Uri address)
        {
            try{using var launched=Process.Start(new ProcessStartInfo(address.AbsoluteUri){UseShellExecute=true});return true;}catch{return false;}
        }

        var mcp=Step(T("1. Добавь MCP в ChatGPT","1. Add MCP to ChatGPT"),"ConsumerMcpStep",
            T("ChatGPT → Настройки → Плагины → Добавить пользовательский MCP. Назови OpsDock, вставь адрес и подтверди вход.","ChatGPT → Settings → Plugins → Add custom MCP. Name it OpsDock, paste the address and sign in."));
        var mcpAddress=ReadOnlyField(origin is null?"":new Uri(origin,"/mcp").AbsoluteUri,T("Адрес MCP","MCP address"),"ConsumerMcpAddress");
        var copyMcp=Button(T("Скопировать MCP и открыть ChatGPT","Copy MCP and open ChatGPT"),"ConsumerCopyMcp");
        var mcpStatus=Text(origin is null?T("Веб-сервис пока недоступен. Можно пользоваться локальным OpsDock.","Web service is not configured. Local OpsDock is available."):T("Если уже добавлял OpsDock, пропусти этот шаг.","Skip this step if OpsDock is already added."),true,12);
        copyMcp.IsEnabled=origin is not null;mcp.Children.Add(mcpAddress);mcp.Children.Add(copyMcp);mcp.Children.Add(mcpStatus);
        copyMcp.Click+=(_,_)=>{
            if(origin is null)return;
            if(!Copy(mcpAddress.Text,mcpStatus,T("Адрес скопирован. Добавь его в ChatGPT и вернись сюда.","Address copied. Add it in ChatGPT and return here.")))return;
            if(!Open(new Uri("https://chatgpt.com/")))mcpStatus.Text=T("Адрес скопирован. Открой ChatGPT вручную.","Address copied. Open ChatGPT manually.");
        };

        var extension=Step(T("2. Установи расширение браузера (необязательно)","2. Install the browser extension (optional)"),"ConsumerExtensionStep",
            T("Для управления сайтами: открой расширения, включи режим разработчика → Загрузить распакованное → вставь путь. Один раз разреши нужный сайт в расширении. Для обычных окон этот шаг не нужен.","To control websites: open extensions, enable developer mode → Load unpacked → paste the folder. Grant the appropriate site once. This step is not needed for other windows."));
        var extensionPath=ReadOnlyField(OpsDock.Browser.BrowserConsumerRegistration.ExtensionDirectory,T("Путь расширения","Extension folder"),"ConsumerExtensionPath");
        var openExtension=Button(T("Открыть расширения и скопировать путь","Open extensions and copy folder"),"ConsumerOpenExtension");
        var extensionStatus=Text(T("Если расширение уже установлено, пропусти этот шаг.","Skip this step if the extension is already installed."),true,12);
        extension.Children.Add(extensionPath);extension.Children.Add(openExtension);extension.Children.Add(extensionStatus);
        openExtension.Click+=(_,_)=>{
            if(!OpsDock.Browser.BrowserConsumerRegistration.OpenExtensionSetup(out bool pageOpened)){extensionStatus.Text=T("Расширение не найдено или не удалось зарегистрировать. Проверь папку App.","Extension not found or registration failed. Check the App folder.");return;}
            Copy(extensionPath.Text,extensionStatus,pageOpened?T("Страница расширений открывается. Путь скопирован.","Opening extensions. Folder copied."):T("Путь скопирован. Открой страницу расширений в своём браузере.","Folder copied. Open your browser extensions page."));
        };

        var pairing=Step(T("3. Привяжи компьютер","3. Link this PC"),"ConsumerPairingStep",
            T("Нажми кнопку, войди в аккаунт в браузере и введи код. Привязка не запускает управление.","Press the button, sign in with your browser and enter the code. Linking does not start control."));
        var pair=Button(T("Привязать ПК","Link PC"),"ConsumerLinkPc");
        var pairingStatus=Text(linked?T("Компьютер уже привязан.","Computer already linked."):origin is null?T("Веб-сервис пока недоступен.","Web service is not configured."):T("Компьютер пока не привязан.","Computer not linked yet."),true,12);
        var promptPanel=new W.StackPanel{Visibility=Visibility.Collapsed};
        var code=ReadOnlyField("",T("Код привязки","Pairing code"),"ConsumerPairingCode");code.FontSize=18;code.FontWeight=FontWeights.SemiBold;
        var copyCode=Button(T("Копировать код","Copy code"),"ConsumerPairingCopy");
        var address=ReadOnlyField("",T("Ссылка для привязки","Pairing page address"),"ConsumerPairingAddress");
        var openPair=Button(T("Открыть страницу ещё раз","Open page again"),"ConsumerPairingOpen");
        promptPanel.Children.Add(code);promptPanel.Children.Add(copyCode);promptPanel.Children.Add(address);promptPanel.Children.Add(openPair);
        pairing.Children.Add(pair);pairing.Children.Add(pairingStatus);pairing.Children.Add(promptPanel);
        copyCode.Click+=(_,_)=>{if(promptPanel.Visibility==Visibility.Visible&&!string.IsNullOrEmpty(code.Text))Copy(code.Text,pairingStatus,T("Код скопирован. Вставь его в браузере.","Code copied. Paste it in your browser."));};
        Uri? verificationUri=null;
        openPair.Click+=(_,_)=>{if(origin is not null&&verificationUri==new Uri(origin,"/pair")&&!Open(verificationUri!))pairingStatus.Text=T("Не удалось открыть браузер. Скопируй ссылку из поля.","Could not open browser. Copy the address from the field.");};

        var row=new W.StackPanel{Orientation=W.Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,9,0,0)};
        var finish=Button(T("Готово · перейти к управлению","Done · choose scope"),"ConsumerSetupFinish");finish.IsDefault=true;
        var later=Button(T("Позже","Later"),"ConsumerSetupLater");later.IsCancel=true;later.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
        row.Children.Add(finish);row.Children.Add(later);
        var layout=new W.DockPanel();W.DockPanel.SetDock(row,W.Dock.Bottom);layout.Children.Add(row);
        layout.Children.Add(new W.ScrollViewer{Content=body,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=W.ScrollBarVisibility.Disabled});
        var dialog=ConsumerDialogs.Create(owner,T("Настройка OpsDock","Set up OpsDock"),layout,630);
        AutomationProperties.SetAutomationId(dialog,"ConsumerFirstRun");
        CancellationTokenSource? flow=null;bool closeAfterCancel=false,closed=false;
        void UpdatePairControls()
        {
            pair.Content=flow is not null?T("Отменить привязку","Cancel linking"):linked?T("ПК привязан","PC linked"):T("Привязать ПК","Link PC");
            pair.IsEnabled=flow is not null||!linked&&origin is not null;
            finish.IsEnabled=linked&&flow is null;
        }
        void ClearPrompt(){promptPanel.Visibility=Visibility.Collapsed;code.Clear();address.Clear();verificationUri=null;}
        UpdatePairControls();
        pair.Click+=async(_,_)=>{
            if(flow is { } existing){existing.Cancel();return;}
            if(linked||origin is null||closed)return;
            using var cancel=new CancellationTokenSource();flow=cancel;UpdatePairControls();
            pairingStatus.Text=T("Подключаюсь к серверу…","Connecting to server…");
            try
            {
                using var client=SemanticWebAgent.NewClient();
                // The pinned-origin device protocol validates code and URL. It has no
                // scope, agent lease or remote action. Cancellation revokes/cancels.
                var binding=await PersistentDeviceClient.LinkAsync(client,origin,(prompt,token)=>dialog.Dispatcher.InvokeAsync(()=>{
                    if(token.IsCancellationRequested||closed||!ReferenceEquals(flow,cancel))return;
                    verificationUri=prompt.VerificationUri;code.Text=prompt.UserCode;address.Text=prompt.VerificationUri.AbsoluteUri;promptPanel.Visibility=Visibility.Visible;
                    pairingStatus.Text=T("Войди на странице и введи код ниже.","Sign in on the page and enter the code below.");
                    if(!Open(prompt.VerificationUri))pairingStatus.Text=T("Не удалось открыть браузер. Скопируй ссылку из поля.","Could not open browser. Copy the address from the field.");
                }).Task,cancel.Token);
                if(cancel.IsCancellationRequested||closed)
                {
                    try{await PersistentDeviceClient.RevokeAsync(client,binding,origin,CancellationToken.None);}catch(Exception){}
                    return;
                }
                try{PersistentDeviceStore.Save(AppPaths.DataDirectory,binding,origin);linked=true;}
                catch{try{await PersistentDeviceClient.RevokeAsync(client,binding,origin,CancellationToken.None);}catch(Exception){}throw;}
                pairingStatus.Text=T("Компьютер привязан. Теперь можно перейти к выбору окон.","PC linked. You can now choose a control scope.");
            }
            catch(OperationCanceledException){if(!closed)pairingStatus.Text=cancel.IsCancellationRequested?T("Привязка отменена.","Link cancelled."):T("Сервер не ответил вовремя. Повтори попытку.","Server did not respond in time. Try again.");}
            catch(System.Net.Http.HttpRequestException){if(!closed)pairingStatus.Text=T("Не удалось связаться с сервером. Проверь интернет/VPN и повтори.","Could not reach the server. Check your internet/VPN and try again.");}
            catch(Exception){if(!closed)pairingStatus.Text=T("Не удалось подтвердить привязку. Повтори попытку.","Could not confirm the link. Try again.");}
            finally{flow=null;ClearPrompt();UpdatePairControls();if(closeAfterCancel&&!closed)dialog.Close();}
        };
        // During device polling, keep this one wizard alive until cancel/revoke finishes.
        dialog.Closing+=(_,e)=>{if(flow is not null){e.Cancel=true;closeAfterCancel=true;flow.Cancel();}};
        dialog.Closed+=(_,_)=>{closed=true;flow?.Cancel();};
        finish.Click+=(_,_)=>{if(!linked||flow is not null)return;configure();dialog.DialogResult=true;};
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
            // Look at the actual WPF logical tree, not duplicate text or a separate mock dialog.
            var ids=new List<string>();
            void Visit(DependencyObject node)
            {
                var id=AutomationProperties.GetAutomationId(node);if(!string.IsNullOrEmpty(id))ids.Add(id);
                foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())Visit(child);
            }
            Visit(dialog);
            string[] ordered=["ConsumerMcpStep","ConsumerCopyMcp","ConsumerExtensionStep","ConsumerOpenExtension","ConsumerPairingStep","ConsumerLinkPc","ConsumerPairingCode","ConsumerPairingCopy","ConsumerPairingOpen"];
            int previous=-1;foreach(var id in ordered){int index=ids.IndexOf(id);if(index<=previous)throw new InvalidOperationException("Single-window onboarding order/actions missing: "+id);previous=index;}
            if(!ids.Contains("ConsumerSetupFinish")||dialog.OwnedWindows.Count!=0)throw new InvalidOperationException("Single-window setup missing finish or created a second dialog.");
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
