using OpsDock.Browser;
using OpsDock.AppLaunchPrototype;
using OpsDock.AppLaunchPrototype.Windows;
using OpsDock.AppLaunchPrototype.Picker;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using System.Windows.Threading;
using OpsDock.App.Services;
using OpsDock.LaunchOnly;
using OpsDock.LaunchOnly.Windows;
using W = System.Windows.Controls;

namespace OpsDock.App;

// Independent UIA control. Capture is optional and separately authorized.
// Scope selection and arming happen here, never in MCP.
internal sealed class SemanticControlWindow : Window
{
    private sealed class Share(SemanticScopeBackend scope,bool localVoice,bool active,bool visual=false,bool coordinate=false,bool hybrid=false)
    {
        internal readonly SemanticScopeBackend Scope = scope;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly bool LocalVoice=localVoice;
        internal readonly bool Visual=visual;
        internal readonly bool CoordinateEnabled=coordinate;
        internal readonly bool Hybrid=hybrid;
        internal volatile bool NumericReadbackArmed;
        internal long NumericSequenceAt;
        internal BackgroundCoordinateBackend.Frame? CoordinateWitness;
        internal volatile bool Active=active;
        internal volatile bool FrameEnabled;
        internal long FrameEpoch;
        internal CancellationTokenSource? FrameLease;
        internal bool MicEnabled,SpeechEnabled=localVoice,Recording;
        internal LocalVoiceController? Voice;
        internal string LastReport="";
        internal IReadOnlyList<SemanticWindowBackend.Control> Controls = [];
        internal bool Busy;
        internal long ObservedAt;
    }

    private readonly W.ComboBox assistantMode = new() { MinHeight=34,SelectedIndex=0 };
    private readonly W.ComboBox scopeMode = new() { MinHeight = 34, SelectedIndex = 0 };
    private readonly W.ComboBox connectionChoice=new(){MinHeight=34,SelectedIndex=0,Margin=new(0,0,0,4)};
    private readonly W.TextBlock localConnectionStatus=new(){FontSize=13,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)};
    private bool LocalMcpReady=>fixtureQaRunning||connectionHost?.LocalHelperConnected==true;
    private int connectionSelection;
    private bool UseWebConnection=>connectionSelection==0;
    private Uri? ActiveWebOrigin=>!LocalMode&&UseWebConnection?webOrigin:null;
    private sealed class LaunchShare(IUriLauncher launcher,string url)
    {
        internal readonly CancellationTokenSource Stop=new();
        internal readonly LaunchGrant Grant=new(launcher);
        internal Caller Caller=null!;
        internal readonly string Url=url;
        internal bool Current=>!Stop.IsCancellationRequested&&Grant.Status(Caller).State!="idle";
    }
    private LaunchShare? launchShare;
    private sealed class AppShare(AppLaunchSession session,long epoch)
    {
        internal readonly CancellationTokenSource Stop=new();
        internal readonly AppLaunchSession Session=session;
        internal readonly long Epoch=epoch;
        internal volatile bool Ready;
        internal bool Current=>!Stop.IsCancellationRequested&&Session.LocalStatus().State!="idle";
    }
    private AppShare? appShare;
    private sealed class BrowserShare
    {
        internal readonly CancellationTokenSource Stop=new();
        internal volatile BrowserConsumerSession? Session;
        internal bool Ready=>Session is {Current:true}&&!Stop.IsCancellationRequested;
    }
    private BrowserShare? browserShare;
    private bool BrowserQaEnabled
    {
        get
        {
#if OPSDOCK_CONSUMER_VALIDATION
            return ActiveWebOrigin is not null&&!fixtureQaRunning&&Environment.GetEnvironmentVariable("OPSDOCK_BROWSER_QA_ENABLED")=="true";
#else
            return false;
#endif
        }
    }
    private string BrowserQaLabel=>T("Вкладка браузера","Browser tab");
    private readonly WindowsStartAppCatalog appCatalog=new();
    private AppLaunchPicker? appPicker;
    // Browser app-launch remains opt-in until separate v10 relay/SQL is reviewed.
    private bool AppModeAvailable=>!UseWebConnection||ActiveWebOrigin is not null&&Environment.GetEnvironmentVariable("OPSDOCK_APP_LAUNCH_ENABLED")=="true";
    private bool SessionExists=>share is not null||launchShare is not null||appShare is not null||browserShare is not null;
    private readonly W.Button browserSetup=new(){MinHeight=34,Visibility=Visibility.Collapsed,Margin=new(0,7,0,4)};
    private readonly W.ComboBox launchSite=new(){MinHeight=36,Visibility=Visibility.Collapsed,SelectedIndex=-1,Margin=new(0,7,0,4)};
#if OPSDOCK_CONSUMER_VALIDATION
    private IUriLauncher? qaUriLauncher;
#endif
    private string? SelectedLaunchUrl=>launchSite.SelectedIndex switch{0=>LaunchContract.Youtube,1=>LaunchContract.Yandex,_=>null};
    private string[] ScopeChoices(bool local)
    {
        string[] choices=[!ShowAdvancedScopes?T("Одно окно","One window"):local?T("Одно окно · элементы интерфейса","One window · UI controls"):
            T("Одно окно · элементы интерфейса (без изображения)","One window · UI controls (no image)"),T("Несколько окон","Multiple windows"),T("Монитор","Monitor"),T("Весь рабочий стол","Entire desktop")];
        if(local||!ShowAdvancedScopes)return choices;
        string[] remote=ActiveWebOrigin is null?[..choices,T("Открыть сайт один раз","Open one website once")]:
            [..choices,T("Открыть сайт один раз","Open one website once"),T("Одно окно · только изображение","One window · view only"),T("Одно окно · изображение и клики","One window · image + actions")];
        if(AppModeAvailable)remote=[..remote,T("Открыть приложение один раз","Open one app once")];
        return BrowserQaEnabled?[..remote,BrowserQaLabel]:remote;
    }
    private readonly W.ListBox windows = new() { MinHeight = 76, MaxHeight = 220 };
    private readonly W.ListBox monitors = new() { MinHeight = 60, MaxHeight = 180 };
    private readonly W.ListBox controls = new() { MinHeight = 96, MaxHeight = 220 };
    private readonly W.ComboBox kinds = new() { MinHeight = 34 };
    private readonly W.TextBox value = new() { MinHeight = 34, MaxLength = 1024 };
    private readonly W.TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,8) };
    private readonly W.TextBlock pairing = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,6,0,0) };
    private readonly W.StackPanel pairingCodePanel=new(){Orientation=W.Orientation.Horizontal,Visibility=Visibility.Collapsed,Margin=new(0,4,0,4)};
    private readonly W.TextBox pairingCode=new(){IsReadOnly=true,MinWidth=128,MinHeight=34,FontSize=18,FontWeight=FontWeights.SemiBold,Padding=new(8,4,8,4),Margin=new(0,0,8,0),VerticalContentAlignment=System.Windows.VerticalAlignment.Center};
    private readonly W.Button pairingCopy=new(){MinHeight=34,Padding=new(10,6,10,6)};
    private readonly W.StackPanel browserPanel=new(){Visibility=Visibility.Collapsed};
    private readonly W.TextBox pairingAddress=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,4),Padding=new(8,5,8,5)};
    private Uri? verificationUri;
#if OPSDOCK_CONSUMER_VALIDATION
    private Func<System.Net.Http.HttpClient>? qaLinkClient;
    private Action<Uri>? qaBrowserOpen;
#endif
    private readonly W.TextBlock selection = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,6,0,0) };
    private readonly W.TextBlock scopeHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,6,0,0) };
    private readonly W.Button refresh, start, arm, stop, observe, execute, copy, copyConfig;
    private readonly W.Border connectionCard, scopeSurface;
    private readonly W.Expander webDetails=new(){IsExpanded=true,Margin=new(0,3,0,0)};
    private readonly W.Expander codexDetails=new(){IsExpanded=true,Margin=new(0,3,0,0)};
    private readonly ConnectionDetailsState webDetailsState=new(),codexDetailsState=new();
    private bool applyingConnectionDetails;
    private readonly W.WrapPanel webBindingActions=new(){Margin=new(0,0,0,4)};
    private bool? bindingActionsCompact;
    private W.TextBlock? connectionTitle, setupHint;
    private readonly Uri? webOrigin=ReadWebOrigin();
    private PersistentDeviceBinding? webDevice;
    private CancellationTokenSource? linkStop;
    private W.Button? linkDevice, unlinkDevice, setupWizardButton;
    private W.TextBlock? deviceStatus;
    private Task ShowConsumerSetupAsync(Uri relay)
    {
        if(SessionExists||closed||!UseWebConnection||webOrigin!=relay||linkStop is not null)return Task.CompletedTask;
        ConsumerWelcome.ShowSetup(this);ReadDevice();
        if(webDevice is { } binding&&PersistentDeviceClient.Valid(binding,relay))webDetailsState.MarkLinkSucceeded();
        UpdateButtons();return Task.CompletedTask;
    }
    private void ReadDevice()
    {
        if(webOrigin is null)return;
        try{webDevice=PersistentDeviceStore.Load(OpsDock.Infrastructure.AppPaths.DataDirectory,webOrigin);}
        catch(Exception){webDevice=null;}
    }
    private void RefreshDeviceUi(bool exists)
    {
        if(webOrigin is null || linkDevice is null || unlinkDevice is null || deviceStatus is null)return;
        bool linked=webDevice is { } binding&&PersistentDeviceClient.Valid(binding,webOrigin);
        linkDevice.IsEnabled=!exists;
        unlinkDevice.IsEnabled=!exists&&linkStop is null&&linked;
        deviceStatus.Text=linked?T("Компьютер привязан","Computer linked"):T("Компьютер не привязан","Computer not linked");
    }
    internal static bool HasValidWebBinding()
    {
        try
        {
            var origin=ReadWebOrigin();
            return origin is not null&&PersistentDeviceStore.Load(OpsDock.Infrastructure.AppPaths.DataDirectory,origin) is { } binding&&PersistentDeviceClient.Valid(binding,origin);
        }
        catch(Exception){return false;}
    }
    internal static Uri? ReadWebOrigin()
    {
        try
        {
            // Installer-supplied public origin only. Never read credentials,
            // URLs from a model response, or tokens in query parameters.
            var path=System.IO.Path.Combine(AppContext.BaseDirectory,"opsdock-relay-origin.txt");
            var value=System.IO.File.ReadAllText(path).Trim();
            if(value.Length>200||!Uri.TryCreate(value,UriKind.Absolute,out var origin)||origin.Scheme!="https"||
                origin.AbsolutePath!="/"||origin.UserInfo.Length!=0||origin.Query.Length!=0||origin.Fragment.Length!=0||
                origin.HostNameType!=UriHostNameType.Dns||origin.IsLoopback||!origin.IsDefaultPort||!origin.Host.Contains('.')||
                origin.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase))return null;
            return origin;
        }
        catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException) {return null;}
    }
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Share? share;
    private readonly SemanticConnectionHost? connectionHost;
    private readonly bool ownsConnectionHost;
    private SemanticPointerMarker? marker;
    private (int X,int Y)? lastMarkerPoint;
    private SemanticSessionOverlay? overlay;
    private bool fixtureQaRunning;
    private bool ShowAdvancedScopes=>ConsumerScopePolicy.ShowAdvanced(ConsumerBuild.Enabled,fixtureQaRunning);
    internal bool LocalMode=>assistantMode.SelectedIndex==1;
    private IReadOnlyList<SemanticMonitor> availableMonitors = [];
    private string Mode => BrowserQaEnabled&&Equals(scopeMode.SelectedItem,BrowserQaLabel)?"browser-qa":scopeMode.SelectedIndex switch { 1 => "windows", 2 => "monitor", 3 => "desktop", 4 => "launch", 5 => ActiveWebOrigin is null ? "app-launch" : "visual", 6 => "coordinate", 7 => "app-launch", _ => "window" };
    private bool closed, permanentClose;
    private bool CanDismissManagement => !permanentClose && !closed && share is not null && overlay is { IsVisible:true };
    internal void ClosePermanently()
    {
        if(closed)return;
        permanentClose=true;
        Revoke(T("Доступ закрыт.","Access closed."));
        Close();
    }
    private bool scanningWindows;
    private static int nativeOperation;
    private static bool NativeBusy => Volatile.Read(ref nativeOperation) != 0;

    // A provider can block after dispatch. Keep the process-wide gate held until
    // the actual worker exits, even when the caller timed out or closes a panel.
    private static Task<TValue> RunNative<TValue>(Func<TValue> work)
    {
        if (Interlocked.CompareExchange(ref nativeOperation, 1, 0) != 0)
            return Task.FromException<TValue>(new InvalidOperationException("Native provider still busy."));
        return Task.Run(() =>
        {
            try { return work(); }
            finally { Volatile.Write(ref nativeOperation, 0); }
        });
    }

    private static string T(string ru, string en) => ConsumerAppearance.Tr(ru, en);
    internal SemanticControlWindow(Window owner,SemanticConnectionHost? host=null,bool localVoice=false)
    {
        connectionHost=host;
        if(connectionHost is null)
        {try {connectionHost=new SemanticConnectionHost(Dispatcher);ownsConnectionHost=true;}catch(Exception){}}
        Owner = owner;
        Title = T("OpsDock · Управление компьютером", "OpsDock · Computer control");
        Width=700; MaxHeight=Math.Min(820,SystemParameters.WorkArea.Height*.90); SizeToContent=SizeToContent.Height;
        MinWidth = 540; MinHeight = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var body = new W.StackPanel { Margin = new(20) };
        body.Children.Add(ConsumerDialogs.Header(T("Управление компьютером", "Computer control"),
            T("ИИ управляет выбранными окнами. Показ экрана доступен отдельно в ChatGPT.", "AI controls your selection. Screen sharing is optional in ChatGPT."), "\uE7F4"));
        var scopeCard = new W.StackPanel();
        scopeCard.Children.Add(Heading(T("Какими окнами можно управлять?", "Which windows can AI control?")));
        assistantMode.ItemsSource=new[]{T("ChatGPT","ChatGPT"),T("Локальный OpsDock","Local OpsDock")};
        assistantMode.SelectedIndex=localVoice?1:0;
        AutomationProperties.SetAutomationId(assistantMode,"SemanticAssistantMode");
        assistantMode.Margin=new(0,0,0,10); body.Children.Add(assistantMode);
        scopeMode.ItemsSource = ScopeChoices(LocalMode);
        scopeMode.SelectedIndex=0;
        AutomationProperties.SetAutomationId(scopeMode,"SemanticScopeMode");
        scopeCard.Children.Add(scopeMode);
        AutomationProperties.SetAutomationId(windows,"SemanticWindows");
        AutomationProperties.SetAutomationId(monitors,"SemanticMonitors");
        AutomationProperties.SetName(windows,T("Доступные окна","Available windows"));
        AutomationProperties.SetName(monitors,T("Доступные мониторы","Available monitors"));
        foreach(var list in new[]{windows,monitors,controls}) ThemeList(list); windows.DisplayMemberPath="Title"; monitors.DisplayMemberPath="Id";
        scopeCard.Children.Add(windows);
        scopeCard.Children.Add(monitors);
        launchSite.ItemsSource=new[]{T("YouTube","YouTube"),T("Яндекс Музыка","Yandex Music")};
        AutomationProperties.SetAutomationId(launchSite,"SemanticLaunchSite");
        launchSite.ToolTip=T("Только выбранный сайт, только один запуск. Никаких окон или экрана.","Only the selected website, one launch. No window or screen access.");
        scopeCard.Children.Add(launchSite);
        browserSetup.Content=T("Настроить расширение браузера","Set up browser extension"); AutomationProperties.SetAutomationId(browserSetup,"SemanticBrowserSetup"); browserSetup.ToolTip=T("Однократная установка: в браузере открой страницу расширений, включи режим разработчика и загрузи эту папку.","One-time setup: open browser extensions, enable developer mode and load this folder."); browserSetup.Click+=(_,_)=>{
            if(!BrowserConsumerRegistration.OpenExtensionSetup(out bool pageOpened)){status.Text=T("Не удалось подготовить расширение.","Could not prepare the extension.");return;}
            try{System.Windows.Clipboard.SetText(BrowserConsumerRegistration.ExtensionDirectory);status.Text=pageOpened?T("Страница расширений открывается. Включи режим разработчика, нажми «Загрузить распакованное», вставь путь и разреши сайт.","Opening extensions. Enable developer mode, choose Load unpacked, paste the path and grant the site."):T("Путь скопирован. Открой меню расширений своего браузера, включи режим разработчика и загрузи распакованную папку.","Path copied. Open your browser extensions, enable developer mode and load the unpacked folder.");}
            catch(Exception){status.Text=T("Открой папку расширения вручную: ","Open the extension folder manually: ")+BrowserConsumerRegistration.ExtensionDirectory;}
        }; scopeCard.Children.Add(browserSetup);
        appPicker=new AppLaunchPicker(appCatalog,PrepareAppAsync,()=>Revoke(T("Разрешение запуска приложения отозвано.","App launch permission revoked."))){Visibility=Visibility.Collapsed};
        scopeCard.Children.Add(appPicker);
        scopeCard.Children.Add(scopeHint);
        scopeCard.Children.Add(selection);
        scopeCard.Children.Add(status);
        refresh = Button(T("Обновить список", "Refresh sources"), "SemanticRefresh", async () => await RefreshWindowsAsync());
        start = Button(T("Начать сеанс", "Start session"), "SemanticStart", () => { Start(); return Task.CompletedTask; });
        arm=Button(T("Подготовить запуск из ChatGPT","Prepare start from ChatGPT"),"SemanticArm",()=>{Start(remoteArm:true);return Task.CompletedTask;});
        stop = Button(T("Стоп", "Stop"), "SemanticStop", () => { Revoke(T("Доступ отозван.", "Access revoked.")); return Task.CompletedTask; });
        start.ClearValue(StyleProperty); arm.ClearValue(StyleProperty);
        refresh.ToolTip=T("Обновить список доступных окон и мониторов; доступ не включается.","Refresh available windows and monitors; no control is granted.");
        start.ToolTip=T("Начать управление выбранными окнами или мониторами сейчас.","Start control of selected windows or monitors now.");
        arm.ToolTip=T("Подготовить выбранные окна. ChatGPT сможет запустить этот сеанс командой; сам доступ ещё выключен.","Prepare selected windows. ChatGPT can start this session by calling the tool; control remains off until then.");
        stop.ToolTip=T("Остановить управление и показ экрана; новые команды не выполняются.","Stop control and screen sharing; further commands are rejected.");
        stop.SetResourceReference(W.Control.BackgroundProperty,"DangerBackgroundBrush");
        stop.SetResourceReference(W.Control.ForegroundProperty,"DangerBrush");
        stop.SetResourceReference(W.Control.BorderBrushProperty,"DangerBrush");
        start.MinHeight=44;arm.MinHeight=44;start.Margin=arm.Margin=new Thickness(0,7,0,5);
        scopeCard.Children.Add(start);scopeCard.Children.Add(arm);
        scopeCard.Children.Add(Row(refresh,stop));
        var connection = new W.StackPanel();
        connection.Children.Add(Heading(FirstRunSetupPolicy.ShowLocalMcpControls(ConsumerBuild.Enabled)?T("Подключение","Connection"):T("Подключение ChatGPT Web","ChatGPT Web connection")));
        connectionChoice.ItemsSource=new[]{T("ChatGPT Web","ChatGPT Web"),T("Codex / локальный MCP","Codex / local MCP")};
        connectionChoice.SelectedIndex=0;
        AutomationProperties.SetAutomationId(connectionChoice,"SemanticConnectionChoice");
        AutomationProperties.SetName(connectionChoice,T("Инструкция подключения","Connection instructions"));
        connectionChoice.Visibility=FirstRunSetupPolicy.ShowLocalMcpControls(ConsumerBuild.Enabled)?Visibility.Visible:Visibility.Collapsed;
        connection.Children.Add(connectionChoice);
        var webConnection=new W.StackPanel();
        var codexConnection=new W.StackPanel{Visibility=Visibility.Collapsed};
        var webDetailBody=new W.StackPanel();
        var codexDetailBody=new W.StackPanel();
        webDetails.Content=webDetailBody;codexDetails.Content=codexDetailBody;
        webDetails.Header=codexDetails.Header=T("Настройки подключения","Connection settings");
        webDetails.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");
        codexDetails.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");
        AutomationProperties.SetAutomationId(webDetails,"SemanticWebDetails");
        AutomationProperties.SetAutomationId(codexDetails,"SemanticCodexDetails");
        connection.Children.Add(webConnection);connection.Children.Add(codexConnection);
        // Transport can change only while stopped and not pairing. Reset local
        // scope selection; do not carry a previous selection into a different path.
        connectionChoice.SelectionChanged+=(_,_)=>{
            int wanted=connectionChoice.SelectedIndex;
            if(wanted is not (0 or 1)||SessionExists||linkStop is not null)
            {
                if(connectionChoice.SelectedIndex!=connectionSelection)connectionChoice.SelectedIndex=connectionSelection;
                return;
            }
            if(connectionSelection==wanted)return;
            connectionSelection=wanted;
            webConnection.Visibility=UseWebConnection?Visibility.Visible:Visibility.Collapsed;
            codexConnection.Visibility=UseWebConnection?Visibility.Collapsed:Visibility.Visible;
            scopeMode.ItemsSource=ScopeChoices(LocalMode);scopeMode.SelectedIndex=0;
            windows.SelectedIndex=-1;monitors.SelectedIndex=-1;launchSite.SelectedIndex=-1;
            ApplyMode();UpdateButtons();
        };
        connectionTitle=Heading(T("Подключить ChatGPT","Connect ChatGPT")); webDetailBody.Children.Add(connectionTitle);
        setupHint=new W.TextBlock{Text=webOrigin is null?
            T("Веб-сервис пока не настроен. Эта тестовая сборка не подключается к обычному чату в браузере.",
            "The web service is not configured. This test build cannot connect to ordinary web chat."):
            T("Войди в браузере, чтобы привязать этот компьютер. Управление не начнётся автоматически.","Sign in in your browser to link this computer. Control does not start automatically."),
            TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new(0,0,0,8)};
        setupHint.ToolTip=T("Лимиты зависят от тарифа и модели ChatGPT.","Usage limits depend on your ChatGPT plan and model.");
        setupHint.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");webDetailBody.Children.Add(setupHint);
        if(webOrigin is { } origin)
        {
            var add=Button(ConsumerBuild.Enabled?T("Мастер подключения","Connection setup"):T("Скопировать MCP и открыть ChatGPT","Copy MCP address and open ChatGPT"),"SemanticCopyWebAddress",()=>
            {
                if(ConsumerBuild.Enabled)return ShowConsumerSetupAsync(origin);
                var address=new Uri(origin,"/mcp").AbsoluteUri;
                try
                {
                    System.Windows.Clipboard.SetText(address);
                    Process.Start(new ProcessStartInfo("https://chatgpt.com/"){UseShellExecute=true});
                    pairing.Text=T("ChatGPT → Плагины → Добавить пользовательский MCP → вставь адрес и войди.",
                        "ChatGPT → Plugins → Add custom MCP server → paste the address and sign in.");
                }
                catch(Exception){pairing.Text=address;}
                return Task.CompletedTask;
            });
            ReadDevice();
            deviceStatus=new W.TextBlock{FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,2)};
            deviceStatus.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");webConnection.Children.Add(deviceStatus);
            linkDevice=Button(T("Привязать этот компьютер","Link this computer"),"SemanticLinkDevice",()=>{
#if OPSDOCK_CONSUMER_VALIDATION
                if(qaLinkClient is not null)return LinkWebDeviceAsync(origin);
#endif
                if(ConsumerBuild.Enabled&&linkStop is null&&!(webDevice is { } binding&&PersistentDeviceClient.Valid(binding,origin)))return ShowConsumerSetupAsync(origin);
                return LinkWebDeviceAsync(origin);
            });
            unlinkDevice=Button(T("Отвязать","Unlink"),"SemanticUnlinkDevice",()=>UnlinkWebDeviceAsync(origin));
            linkDevice.Margin=new Thickness(0,4,8,4);
            unlinkDevice.Margin=new Thickness(0,4,8,4);unlinkDevice.MinHeight=30;unlinkDevice.Padding=new Thickness(8,4,8,4);
            // Direct actions stay beside the connection status; no extra settings panel.
            webBindingActions.Children.Add(linkDevice);webBindingActions.Children.Add(unlinkDevice);
            webDetailBody.Children.Add(webBindingActions);
            var pluginHelp=new W.TextBlock{Text=T("Настрой MCP, расширение и привязку в одном мастере.","Set up MCP, the extension and device linking in one setup window."),TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new(0,5,0,4)};
            pluginHelp.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");
            webDetailBody.Children.Add(pluginHelp);
            setupWizardButton=add;webDetailBody.Children.Add(add);
        }
        webDetailBody.Children.Add(pairing);
        pairingCode.SetResourceReference(W.Control.BackgroundProperty,"ControlBackgroundBrush");
        pairingCode.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");
        pairingCode.SetResourceReference(W.Control.BorderBrushProperty,"BorderBrush");
        pairingCode.ToolTip=T("Код можно выделить мышью или Ctrl+A и скопировать Ctrl+C.","Select the code with the mouse or Ctrl+A, and copy it with Ctrl+C.");
        AutomationProperties.SetAutomationId(pairingCode,"SemanticPairingCode");
        AutomationProperties.SetName(pairingCode,T("Код привязки","Pairing code"));
        pairingCode.GotKeyboardFocus+=(_,_)=>pairingCode.SelectAll();
        pairingCopy.Content=T("Копировать код","Copy code");
        pairingCopy.ToolTip=T("Скопировать код привязки для ввода на странице браузера.","Copy the pairing code to paste into the browser.");
        pairingCopy.ClearValue(StyleProperty);
        AutomationProperties.SetAutomationId(pairingCopy,"SemanticPairingCopyCode");
        pairingCopy.Click+=(_,_)=>CopyPairingCode();
        pairingCodePanel.Children.Add(pairingCode);pairingCodePanel.Children.Add(pairingCopy);
        webDetailBody.Children.Add(pairingCodePanel);
        pairingAddress.SetResourceReference(W.Control.BackgroundProperty,"ControlBackgroundBrush");
        pairingAddress.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");
        pairingAddress.SetResourceReference(W.Control.BorderBrushProperty,"BorderBrush");
        pairingAddress.GotKeyboardFocus+=(_,_)=>pairingAddress.SelectAll();
        AutomationProperties.SetAutomationId(pairingAddress,"SemanticPairingAddress");
        browserPanel.Children.Add(pairingAddress);
        var reopen=Button(T("Открыть в браузере","Open browser"),"SemanticPairingOpen",()=>{OpenPairingPage();return Task.CompletedTask;});
        var copyAddress=Button(T("Копировать ссылку","Copy link"),"SemanticPairingCopyAddress",()=>{
            if(verificationUri is not null)System.Windows.Clipboard.SetText(verificationUri.AbsoluteUri);
            return Task.CompletedTask;});
        browserPanel.Children.Add(Row(reopen,copyAddress));webDetailBody.Children.Add(browserPanel);
        copy = Button(T("Скопировать команду Codex", "Copy Codex terminal command"), "SemanticCopyMcp", () => { CopyCommand(); return Task.CompletedTask; });
        copyConfig=Button(T("Скопировать JSON локального MCP","Copy local MCP JSON"),"SemanticCopyMcpJson",()=>{CopyConfiguration();return Task.CompletedTask;});
        copy.ToolTip=T("Выполни команду в терминале один раз, чтобы добавить локальный сервер OpsDock в Codex.","Run once in a terminal to add the local OpsDock server to Codex.");
        copyConfig.ToolTip=T("JSON содержит путь к OpsDock.SemanticMcp.exe и параметр --config с путём к настройкам. Для совместимого локального MCP-клиента.","JSON contains the OpsDock.SemanticMcp.exe path and --config argument. For a compatible local MCP client.");
        codexDetailBody.Children.Add(Heading(T("Codex","Codex")));
        AutomationProperties.SetAutomationId(localConnectionStatus,"SemanticLocalConnectionStatus");
        AutomationProperties.SetName(localConnectionStatus,T("Состояние локального MCP","Local MCP connection status"));
        codexConnection.Children.Add(localConnectionStatus);
        var codexHelp=new W.TextBlock{Text=T("1. Скопируй команду. 2. Выполни в терминале один раз. 3. Открой новый чат Codex и дождись подключения. Привязка Web не нужна.","1. Copy the command. 2. Run it once in a terminal. 3. Open a new Codex chat and wait for the connection. No Web link needed."),
            TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new(0,0,0,7)};
        codexHelp.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");
        codexDetailBody.Children.Add(codexHelp);codexDetailBody.Children.Add(copy);
        var advanced=new W.StackPanel{Margin=new(4,4,0,0)};
        advanced.Children.Add(new W.TextBlock{Text=T("Если клиент поддерживает локальные MCP, скопируй JSON и используй command и args при добавлении сервера. Для браузера не подходит.","If your client supports local MCP, copy JSON and use command and args when adding a server. Not for the browser."),TextWrapping=TextWrapping.Wrap,FontSize=12});
        advanced.Children.Add(copyConfig);
        var localTools=new W.Expander{Header=T("Другие локальные MCP-клиенты","Other local MCP clients"),Content=advanced,IsExpanded=false};
        localTools.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush"); foreach(var text in advanced.Children.OfType<W.TextBlock>())text.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush"); localTools.ToolTip=T("Не нужно для сайта ChatGPT. Только локальные клиенты и Codex.","Not needed for ChatGPT web; local clients and Codex only.");
        localTools.Margin=new(0,8,0,0);
        localTools.Expanded+=(_,_)=>{
            if(SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&ConsumerAppearance.Read().LiveBackground)
                advanced.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.25,1,TimeSpan.FromMilliseconds(180)));
        };
        var advancedCard=new W.Border{CornerRadius=new(11),BorderThickness=new(1),Padding=new(9,6,9,7),Margin=new(0,5,0,0),Child=localTools};
        advancedCard.SetResourceReference(W.Border.BackgroundProperty,"ControlBackgroundBrush");
        advancedCard.SetResourceReference(W.Border.BorderBrushProperty,"BorderBrush");
        codexDetailBody.Children.Add(advancedCard);
        webConnection.Children.Add(webDetails);codexConnection.Children.Add(codexDetails);
        webDetails.Expanded+=(_,_)=>OnConnectionDetailsChanged(web:true);
        webDetails.Collapsed+=(_,_)=>OnConnectionDetailsChanged(web:true);
        codexDetails.Expanded+=(_,_)=>OnConnectionDetailsChanged(web:false);
        codexDetails.Collapsed+=(_,_)=>OnConnectionDetailsChanged(web:false);
        connectionCard=Card(connection);
        scopeSurface=Card(scopeCard);body.Children.Add(connectionCard);body.Children.Add(scopeSurface);
        var actions = new W.StackPanel();
        actions.Children.Add(Heading(T("3. Элементы и действия", "3. Controls and actions")));
        observe = Button(T("Обновить элементы", "Refresh controls"), "SemanticObserve", async () => { await RouteAsync(new("observe"), CancellationToken.None); });
        actions.Children.Add(observe);
        AutomationProperties.SetAutomationId(controls, "SemanticControls");
        actions.Children.Add(controls);
        AutomationProperties.SetAutomationId(kinds, "SemanticActionKind");
        actions.Children.Add(kinds);
        AutomationProperties.SetAutomationId(value, "SemanticText");
        value.Visibility = Visibility.Collapsed;
        actions.Children.Add(value);
        execute = Button(T("Выполнить выбранное действие", "Perform selected action"), "SemanticExecute", ExecuteLocalAsync);
        actions.Children.Add(execute);
        #if OPSDOCK_CONSUMER_VALIDATION
        var actionCard=Card(actions);actionCard.Visibility=Visibility.Collapsed;body.Children.Add(actionCard);
        // Visible only when the explicit synthetic QA entry selects it.
        actions.Visibility=Visibility.Collapsed;
#else
        actions.Visibility=Visibility.Collapsed;
#endif
        var inset = new W.Grid();
        var reflection = new W.Border { IsHitTestVisible=false };
        inset.Children.Add(reflection);
        inset.Children.Add(new W.ScrollViewer { Content=body, VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto });
        var surface=new W.Border {Child=inset};
        var background=new W.Grid {ClipToBounds=true};
        background.Children.Add(surface);
        Content=background;
        Closing += (_, e) =>
        {
            if(!CanDismissManagement)return;
            e.Cancel=true;
            Dispatcher.BeginInvoke(new Action(Hide));
        };
        ConsumerDialogs.ApplySurface(this,background,surface,reflection);

        assistantMode.SelectionChanged+=(_,_)=>{if(SessionExists)Revoke(T("Режим изменён.","Mode changed."));ApplyMode();UpdateButtons();};
        scopeMode.SelectionChanged += (_,_) => { if(share is not null||browserShare is not null) Revoke(T("Область изменена.","Scope changed.")); ApplyMode(); UpdateButtons(); };
        windows.SelectionChanged += (_,_) => { if(share is not null) Revoke(T("Окна изменены.","Windows changed.")); UpdateSelection(); UpdateButtons(); };
        monitors.SelectionChanged += (_,_) => { if(share is not null) Revoke(T("Монитор изменён.","Monitor changed.")); UpdateSelection(); UpdateButtons(); };
        launchSite.SelectionChanged+=(_,_)=>{if(SessionExists)Revoke(T("Сайт изменён.","Website changed."));UpdateSelection();UpdateButtons();};
        controls.SelectionChanged += (_, _) =>
        {
            kinds.ItemsSource = (controls.SelectedItem as SemanticWindowBackend.Control)?.Actions;
            kinds.SelectedIndex = kinds.Items.Count > 0 ? 0 : -1;
            UpdateButtons();
        };
        kinds.SelectionChanged += (_, _) => { value.AcceptsReturn = kinds.SelectedItem is MultilineTextPolicy.Kind; value.MaxLength = value.AcceptsReturn ? MultilineTextPolicy.MaxUtf16 : 1024; value.Visibility = kinds.SelectedItem is "set_text" or MultilineTextPolicy.Kind ? Visibility.Visible : Visibility.Collapsed; UpdateButtons(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && !CanDismissManagement) Revoke(T("Окно управления свёрнуто.", "Control panel minimized.")); };
        IsVisibleChanged += (_, _) => { if (!IsVisible && SessionExists && !CanDismissManagement) Revoke(T("Окно управления скрыто.", "Control panel hidden.")); };
        Closed += (_, _) =>
        {
            closed = true; timer.Stop();linkStop?.Cancel();
            Revoke(T("Доступ закрыт.", "Access closed."));
            connectionHost?.Detach(this);
            if(ownsConnectionHost&&connectionHost is { } current) _=current.DisposeAsync();
        };
        timer.Tick += (_, _) =>
        {
            if (share is { } s && (!s.Scope.IsCurrent() || s.Stop.IsCancellationRequested))
            {
                SemanticActionQaTrace.Record("watchdog_scope_revoked");
                Revoke(T("Целевое окно недоступно. Доступ отозван.", "Target unavailable. Access revoked."));
            }
            else if(launchShare is { } launch&&!launch.Current)
                Revoke(T("Разрешение открытия сайта истекло.","Website launch permission expired."));
            else if(appShare is {Ready:true} app&&!app.Current)
                Revoke(T("Разрешение запуска приложения истекло.","App launch permission expired."));
            else if(browserShare is {Session:{Current:false}})Revoke(T("Вкладка отключена.","Browser tab disconnected."));
            else UpdateButtons();
        };
        timer.Start();
        Loaded += async (_, _) => await RefreshWindowsAsync();
        status.Text = T("Доступ выключен.", "Access is off.");
        if(connectionHost is null&&!LocalMode)pairing.Text=T("Локальная связь недоступна. Закрой панель и повтори запуск или используй локальный режим.","Local connection unavailable. Close the panel and retry, or use local mode.");
        else if(!LocalMode)pairing.Text=T("Управление начинается только после выбора окон и запуска.","Control starts only after you select windows and start.");
        connectionHost?.Attach(this);
        ApplyMode();
        UpdateButtons();
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal async Task<string> VerifyFixtureForQaAsync(string exe,string resultPath)
    {
        if(!System.IO.Path.IsPathFullyQualified(exe)||!System.IO.File.Exists(exe))
            throw new InvalidOperationException("Synthetic fixture executable missing.");
        await VerifyLinkCtaForQaAsync();
        System.IO.File.Delete(resultPath);System.IO.File.Delete(resultPath+".receipt");
        var info=new ProcessStartInfo(exe) {UseShellExecute=false};
        info.Environment["OPSDOCK_QA_RESULT_FILE"]=resultPath;
        using var fixture=Process.Start(info)??throw new InvalidOperationException("Fixture did not start.");
        fixtureQaRunning=true;
        int previousTransport=connectionSelection;
        var previousBinding=webDevice;
        try
        {
            connectionChoice.SelectedIndex=1;webDevice=null;
            if(UseWebConnection||ActiveWebOrigin is not null)
                throw new InvalidOperationException("Local QA selected a web transport.");
            SemanticWindowBackend.Target? target=null;
            for(int attempt=0;attempt<30 && target is null;attempt++)
            {
                await Task.Delay(200);
                if(scanningWindows) continue;
                await RefreshWindowsAsync();
                target=windows.Items.OfType<SemanticWindowBackend.Target>().SingleOrDefault(t=>
                    t.Identity.Pid==fixture.Id&&t.Title=="OpsDock QA — Target");
            }
            if(target is null) throw new InvalidOperationException("Synthetic target not found.");
            scopeMode.SelectedIndex=0;
            windows.SelectedItem=target;
            UpdateButtons();
            if(StatusOf(await SendWireAsync(new("status")))!="idle"||IsOk(await SendWireAsync(new("start"))))
                throw new InvalidOperationException("Idle persistent connection granted a remote start.");
            Start(remoteArm:true);
            if(share is not { Active:false } active||overlay is not {Topmost:true,IsVisible:true})
                throw new InvalidOperationException("Remote arm/overlay did not start in the armed state.");
            foreach(var denied in new[]{new SemanticRequest("observe"),new SemanticRequest("frame"),new SemanticRequest("report",null,"message","synthetic")})
                if(IsOk(await SendWireAsync(denied)))
                    throw new InvalidOperationException("Operation permitted before remote start: "+denied.Op);
            if(!IsOk(await SendWireAsync(new("start")))||!active.Active)
                throw new InvalidOperationException("Pre-armed remote start did not work through the pipe.");
            if(IsOk(await SendWireAsync(new("open_url",Url:LaunchContract.Youtube))))throw new InvalidOperationException("Ordinary window grant permitted launch.");
            if(IsOk(await SendWireAsync(new("frame"))))
                throw new InvalidOperationException("Frame was enabled by default.");
            var reportReply=await SendWireAsync(new("report",null,"action","Synthetic report"));
            if(!IsOk(reportReply)||reportReply.TryGetProperty("text",out _))
                throw new InvalidOperationException("Active ChatGPT message was rejected or echoed private text.");
            await VerifyCursorForQaAsync();
            SetFrameEnabled(active,true);
            string single=await ProbeFrameAsync(1);
            SetFrameEnabled(active,false);
            if(IsOk(await SendWireAsync(new("frame"))))
                throw new InvalidOperationException("Frame survives explicit sharing Off.");
            // Capture and UIA are separate capabilities; a WGC failure is reported
            // independently and must not hide the action/Stop regression checks.
            await RouteAsync(new("observe"),CancellationToken.None);
            // Document labels are intentionally anonymized ("Text editor").
            // Validate actual provider role/pattern combinations, not private names.
            if(!active.Controls.Any(c=>c.Role=="Document"&&c.Actions.Contains("set_text")) ||
                !active.Controls.Any(c=>c.Role=="Document"&&!c.Actions.Contains("set_text")))
                throw new InvalidOperationException("Synthetic Document capability mismatch. UIA roles/actions: "+
                    string.Join("; ",active.Controls.Select(c=>c.Role+"="+string.Join(",",c.Actions)))+
                    "; diagnostic="+active.Scope.ObservationDiagnostic);
            var unknownEditor=active.Controls.Single(c=>c.Role=="Document"&&!c.Actions.Contains("set_text"));
            if(IsOk(await SendWireAsync(new("action",unknownEditor.Ref,MultilineTextPolicy.Kind,"must not edit readonly"))))
                throw new InvalidOperationException("Multiline accepted unknown/readonly editor.");
            await RouteAsync(new("observe"),CancellationToken.None);
            var documentControl=active.Controls.Single(c=>c.Role=="Document"&&c.Actions.Contains(MultilineTextPolicy.Kind));
            if(active.Controls.Any(c=>c.Role!="Document"&&c.Actions.Contains(MultilineTextPolicy.Kind)))
                throw new InvalidOperationException("Multiline advertised on non-document.");
            string snippet="int main() {\n\treturn 0;\n}\n";
            var writeReply=await SendWireAsync(new("action",documentControl.Ref,MultilineTextPolicy.Kind,snippet));
            string actualReceipt="";
            for(int i=0;i<30;i++)
            {
                try{if(System.IO.File.Exists(resultPath+".receipt"))actualReceipt=System.IO.File.ReadAllText(resultPath+".receipt");}
                catch(System.IO.IOException){}
                if(actualReceipt.Length!=0)break;
                await Task.Delay(100);
            }
            string textReceipt=StatusOf(writeReply);
            var receiptJson=System.Text.Json.JsonSerializer.SerializeToElement(writeReply);
            if(!IsOk(writeReply)||textReceipt!="verified"||
                actualReceipt.Replace("\r\n","\n")!="1:"+snippet||
                !receiptJson.TryGetProperty("mustObserveAgain",out var observeRequired)||!observeRequired.GetBoolean())
                throw new InvalidOperationException("Synthetic multiline failed: "+textReceipt+", write count/content mismatch or ref not expired.");
            if(IsOk(await SendWireAsync(new("action",documentControl.Ref,MultilineTextPolicy.Kind,"must not replay"))))
                throw new InvalidOperationException("Multiline reference replay accepted.");
            await RouteAsync(new("observe"),CancellationToken.None);
            documentControl=active.Controls.Single(c=>c.Role=="Document"&&c.Actions.Contains(MultilineTextPolicy.Kind));
            if(StatusOf(await SendWireAsync(new("action",documentControl.Ref,MultilineTextPolicy.Kind,"must not overwrite")))!="editor_not_empty")
                throw new InvalidOperationException("Multiline accepted nonempty editor.");
            if(System.IO.File.ReadAllText(resultPath+".receipt").Replace("\r\n","\n")!="1:"+snippet)
                throw new InvalidOperationException("Multiline changed existing content.");
            await RouteAsync(new("observe"),CancellationToken.None);
            var button=active.Controls.SingleOrDefault(c=>c.Name.EndsWith(" · Increment counter",StringComparison.Ordinal)
                &&c.Actions.Contains("invoke"));
            if(button is null) throw new InvalidOperationException("Synthetic increment control missing.");
            if(active.Controls.Any(c=>c.Name.Contains("Test password",StringComparison.Ordinal)))
                throw new InvalidOperationException("Password control exposed.");
            var reply=await RouteAsync(new("action",button.Ref,"invoke"),CancellationToken.None);
            bool ok=IsOk(reply);
            string replyStatus=StatusOf(reply);
            string count="<missing>";
            for(int i=0;i<30;i++)
            {
                try
                {
                    if(System.IO.File.Exists(resultPath))
                    {
                        count=System.IO.File.ReadAllText(resultPath).Trim();
                        // File creation can precede its completed write. Wait for
                        // meaningful content, but never hide a count >= 2.
                        if(count.Length!=0) break;
                    }
                }
                catch(System.IO.IOException) {count="<read pending>";}
                await Task.Delay(100);
            }
            if(!ok||count!="1")
                throw new InvalidOperationException($"Synthetic invoke failed: ok={ok}; status={replyStatus}; count={count}; single PNG={single}; multi PNG=NOT RUN after action failure.");
            if(!IsOk(await SendWireAsync(new("stop"))))
                throw new InvalidOperationException($"Stop did not report success; invoke status={replyStatus}; count={count}; single PNG={single}; multi PNG=NOT RUN.");
            if(StatusOf(await SendWireAsync(new("status")))!="idle")throw new InvalidOperationException("Persistent MCP did not return idle after Stop.");
            foreach(var op in new[]{new SemanticRequest("observe"),new SemanticRequest("action",button.Ref,"invoke"),new SemanticRequest("action",documentControl.Ref,MultilineTextPolicy.Kind,"must not write after Stop"),new SemanticRequest("frame")})
                if(IsOk(await SendWireAsync(op)))
                    throw new InvalidOperationException("Access survived Stop: "+op.Op);
            if(System.IO.File.ReadAllText(resultPath)!="1")
                throw new InvalidOperationException("Synthetic count changed after Stop.");
            if(System.IO.File.ReadAllText(resultPath+".receipt").Replace("\r\n","\n")!="1:"+snippet)
                throw new InvalidOperationException("Synthetic editor changed after Stop.");
            string multi="NOT RUN: synthetic peer missing";
            var peer=windows.Items.OfType<SemanticWindowBackend.Target>().SingleOrDefault(t=>
                t.Identity.Pid==fixture.Id&&t.Title=="OpsDock QA — Peer");
            if(peer is not null)
            {
                scopeMode.SelectedIndex=1;
                windows.SelectedItems.Clear();
                windows.SelectedItems.Add(target);
                windows.SelectedItems.Add(peer);
                UpdateButtons();
                Start();
                if(share is not { } multiShare) throw new InvalidOperationException("Multi fixture session did not start.");
                SetFrameEnabled(multiShare,true);
                multi=await ProbeFrameAsync(2);
                if(!IsOk(await RouteAsync(new("stop"),CancellationToken.None)))
                    throw new InvalidOperationException($"Multi fixture Stop failed; invoke status={replyStatus}; count={count}; single PNG={single}; multi PNG={multi}.");
            }
            assistantMode.SelectedIndex=1;scopeMode.SelectedIndex=0;
            windows.SelectedItem=target;UpdateButtons();Start();
            if(share is not {LocalVoice:true,Active:true,MicEnabled:false} || HasRemoteShare ||
                IsOk(await RouteAsync(new("frame"),CancellationToken.None)) ||
                IsOk(await SendWireAsync(new("start"))))
                throw new InvalidOperationException("Local voice scope leaked MCP/frame or activated microphone.");
            if(!IsOk(await RouteAsync(new("stop"),CancellationToken.None)))throw new InvalidOperationException("Local session Stop failed.");
            assistantMode.SelectedIndex=0;
            if(webOrigin is not null)connectionChoice.SelectedIndex=0;
            windows.SelectedItem=target;UpdateButtons();Start(remoteArm:true);
            if(share is not {Active:false,LocalVoice:false} webShare || connectionHost is null)
                throw new InvalidOperationException("Web synthetic share not armed.");
            using(var handler=new WebFixtureHttp())
            using(var http=new System.Net.Http.HttpClient(handler))
            {
                await connectionHost.RunWebPairingForQaAsync(new Uri("https://127.0.0.1/agent"),handler.Agent,handler.Lease,webShare.Stop.Token,http)
                    .WaitAsync(TimeSpan.FromSeconds(15));
                if(!handler.Passed||share is not null||HasRemoteShare||StatusOf(await SendWireAsync(new("status")))!="idle")
                    throw new InvalidOperationException("Web fixture route or Stop did not pass.");
                for(int i=0;i<30 && System.IO.File.ReadAllText(resultPath)!="2";i++) await Task.Delay(100);
                if(System.IO.File.ReadAllText(resultPath)!="2"||IsOk(await SendWireAsync(new("observe"))))
                    throw new InvalidOperationException("Web synthetic count/Stop mismatch.");
            }
            connectionChoice.SelectedIndex=1;
            scopeMode.SelectedIndex=4;launchSite.SelectedIndex=0;
            var fake=new QaUriLauncher();qaUriLauncher=fake;UpdateButtons();Start(remoteArm:true);
            try
            {
                if(launchShare is null||share is not null||!stop.IsEnabled||!HasRemoteShare||
                    StatusOf(await SendWireAsync(new("status")))!="armed"||
                    IsOk(await SendWireAsync(new("open_url",Url:LaunchContract.Youtube))))
                    throw new InvalidOperationException("Launch-only arm leaked dispatch or scope.");
                if(!IsOk(await SendWireAsync(new("start"))))throw new InvalidOperationException("Launch-only start failed.");
                foreach(var req in new[]{new SemanticRequest("observe"),new SemanticRequest("frame"),new SemanticRequest("action","fake","invoke"),new SemanticRequest("open_url",Url:LaunchContract.Yandex),new SemanticRequest("open_url",Url:LaunchContract.Youtube+"?x=1")})
                    if(IsOk(await SendWireAsync(req)))throw new InvalidOperationException("Launch-only permitted denied operation "+req.Op);
                var accepted=await SendWireAsync(new("open_url",Url:LaunchContract.Youtube));
                if(!IsOk(accepted)||StatusOf(accepted)!="launch_accepted"||accepted.GetProperty("loaded_verified").GetBoolean()||
                    accepted.GetProperty("retry").GetBoolean()||fake.Count!=1||fake.Last!=new Uri(LaunchContract.Youtube))
                    throw new InvalidOperationException("Launch-only receipt or dispatch wrong.");
                if(IsOk(await SendWireAsync(new("open_url",Url:LaunchContract.Youtube)))||fake.Count!=1||
                    !IsOk(await SendWireAsync(new("stop")))||IsOk(await SendWireAsync(new("open_url",Url:LaunchContract.Youtube))))
                    throw new InvalidOperationException("Launch-only replay or Stop failed.");
            }
            finally{Revoke("Launch QA finished.");qaUriLauncher=null;scopeMode.SelectedIndex=0;}
            if(webOrigin is { } testOrigin&&connectionHost is { } testHost)
            {
                connectionChoice.SelectedIndex=0;
                scopeMode.SelectedIndex=4;launchSite.SelectedIndex=1;qaUriLauncher=new QaUriLauncher();UpdateButtons();Start(remoteArm:true);
                try
                {
                    if(launchShare is not { } webLaunch)throw new InvalidOperationException("Launch-only web QA not armed.");
                    var nativeFake=(QaUriLauncher)qaUriLauncher;
                    using var handler=new LaunchWebFixtureHttp(testOrigin);
                    using var http=new System.Net.Http.HttpClient(handler);
                    long epoch=testHost.Epoch;
                    var binding=new PersistentDeviceBinding(testOrigin,handler.Device,handler.Token,DateTimeOffset.UtcNow.AddDays(1));
                    var grant=await PersistentDeviceClient.ArmLaunchAsync(http,binding,testOrigin,LaunchContract.Yandex,epoch,()=>testHost.Epoch,webLaunch.Stop.Token);
                    if(!handler.Armed||grant.Lease!=handler.Lease||grant.AgentToken!=handler.Agent)
                        throw new InvalidOperationException("Launch-only arm request mismatch.");
                    await testHost.RunWebPairingForQaAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,webLaunch.Stop.Token,http)
                        .WaitAsync(TimeSpan.FromSeconds(15));
                    if(!handler.Passed||nativeFake.Count!=1||nativeFake.Last!=new Uri(LaunchContract.Yandex)||launchShare is not null||HasRemoteShare)
                        throw new InvalidOperationException("Launch-only web mock receipt, launch count, or Stop not confirmed.");
                }
                finally{Revoke("Launch web QA finished.");qaUriLauncher=null;scopeMode.SelectedIndex=0;}
            }
            string visualEvidence=await VerifyVisualWebForQaAsync(target);
            return visualEvidence+"\nPASS launch-only mock arm + web poll/complete/stop; exact one-shot named pipe with fake launcher, no real URL; cross URL/window/frame denied, Stop.\nPASS unlinked CTA: mocked device/start, code + URL, exactly one injected browser launch, cancel and visible failure.\nPASS Web mock HTTP through actual native host: start, observe, single real fixture invoke (+1), Stop/no new access. Frame stays disabled.\nPASS persistent startup/idle, armed remote start, display-only pointer motion, active ChatGPT message and frame separate grant/Off, local no MCP/frame/mic; invoke count=1; status="+replyStatus+"; password excluded; Stop denies observe/action/frame"+
                "\nPASS synthetic multiline exactly once, nonempty/replay/Stop denied; mustObserveAgain=true; provider receipt="+textReceipt+"\nsingle-window PNG: "+single+"\nmulti-window PNG: "+multi;
            async Task<System.Text.Json.JsonElement> SendWireAsync(SemanticRequest req)
            {
                string name=connectionHost?.PipeName??throw new InvalidOperationException("QA session has no MCP connection.");
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",name,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);
                await pipe.ConnectAsync(timeout.Token);
                var fields=new Dictionary<string,string>{{"op",req.Op}};
                if(req.Ref is { } reference)fields["ref"]=reference;
                if(req.Kind is { } kind)fields["kind"]=kind;
                if(req.Text is { } text)fields["text"]=text;if(req.Url is { } url)fields["url"]=url;
                var message=System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(fields)+"\n");
                await pipe.WriteAsync(message,timeout.Token);
                var line=await SemanticPipeEndpoint.ReadLineAsync(pipe,SemanticPipeEndpoint.MaximumResponse,timeout.Token);
                using var document=System.Text.Json.JsonDocument.Parse(line??throw new InvalidOperationException("QA pipe returned no response."));
                return document.RootElement.Clone();
            }
            async Task<string> ProbeFrameAsync(int expected)
            {
                try
                {
                    var response=System.Text.Json.JsonSerializer.SerializeToElement(await RouteAsync(new("frame"),CancellationToken.None));
                    if(!response.TryGetProperty("ok",out var success)||!success.GetBoolean())
                        return "FAIL "+(response.TryGetProperty("status",out var error)?error.GetString():"frame_unavailable");
                    if(!response.TryGetProperty("frames",out var frames)||frames.GetArrayLength()!=expected)
                        return "FAIL wrong frame count";
                    var names=new HashSet<string>();
                    foreach(var frame in frames.EnumerateArray())
                    {
                        if(frame.GetProperty("scope").GetString()!="window" ||
                           frame.GetProperty("mimeType").GetString()!="image/png" ||
                           !names.Add(frame.GetProperty("label").GetString()??"") ||
                           frame.GetProperty("sourceWidth").GetInt32() is <100 or >2000 ||
                           frame.GetProperty("sourceHeight").GetInt32() is <100 or >2000)
                            return "FAIL invalid scoped frame metadata";
                        byte[] png=Convert.FromBase64String(frame.GetProperty("data").GetString()??"");
                        if(png.Length<24 || !png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
                           System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16,4))!=frame.GetProperty("width").GetInt32() ||
                           System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20,4))!=frame.GetProperty("height").GetInt32())
                            return "FAIL invalid PNG bytes/dimensions";
                    }
                    return "PASS "+expected+" distinct scoped PNG frame(s)";
                }
                catch(Exception ex) { return "FAIL "+ex.GetType().Name; }
            }
        }
        finally
        {
            Revoke("QA finished.");
            fixtureQaRunning=false;webDevice=previousBinding;connectionChoice.SelectedIndex=previousTransport;ApplyMode();UpdateButtons();
            if(!fixture.HasExited)
            {
                fixture.CloseMainWindow();
                if(!fixture.WaitForExit(1000)) fixture.Kill();
            }
        }
        static bool IsOk(object response)=>System.Text.Json.JsonSerializer.SerializeToElement(response)
            .TryGetProperty("ok",out var ok)&&ok.ValueKind==System.Text.Json.JsonValueKind.True;
        static string StatusOf(object response)=>System.Text.Json.JsonSerializer.SerializeToElement(response)
            .TryGetProperty("status",out var value)?value.GetString()??"<null>":"<missing>";
    }

    private async Task<string> VerifyVisualWebForQaAsync(SemanticWindowBackend.Target target)
    {
        if(webOrigin is not { } origin||connectionHost is not { } host)return "NOT RUN visual web mock: TEST origin missing";
        scopeMode.SelectedIndex=5;
        windows.SelectedItem=target;UpdateButtons();Start(remoteArm:true);
        try
        {
            if(share is not {Visual:true,CoordinateEnabled:false,FrameEnabled:true,Active:false} s||
                s.Scope.Mode!="window"||s.Scope.Targets.Count!=1)throw new InvalidOperationException("Visual-only QA grant incorrect.");
            using var handler=new VisualWebFixtureHttp(origin);
            using var http=new System.Net.Http.HttpClient(handler);
            long epoch=host.Epoch;
            var binding=new PersistentDeviceBinding(origin,handler.Device,handler.Token,DateTimeOffset.UtcNow.AddDays(1));
            var grant=await PersistentDeviceClient.ArmVisualAsync(http,binding,origin,false,epoch,()=>host.Epoch,s.Stop.Token);
            if(!handler.Armed||grant.Lease!=handler.Lease||grant.AgentToken!=handler.Agent)
                throw new InvalidOperationException("Visual arm contract failed.");
            await host.RunWebPairingForQaAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,s.Stop.Token,http)
                .WaitAsync(TimeSpan.FromSeconds(35));
            if(!handler.Passed||share is not null||HasRemoteShare)
                throw new InvalidOperationException("Visual web mock incomplete: "+handler.Evidence);
            return handler.Evidence+"; frame-only coordinate denied and Stop/revoke PASS";
        }
        finally{Revoke("Visual-only QA finished.");scopeMode.SelectedIndex=0;}
    }
    private sealed class VisualWebFixtureHttp(Uri origin):System.Net.Http.HttpMessageHandler
    {
        internal readonly string Device=new('d',64),Token=new('e',64),Agent=new('a',64),Lease=new('b',64);
        private readonly System.Security.Cryptography.RSA key=System.Security.Cryptography.RSA.Create(2048);
        internal bool Armed,Revoked;private int issued,completed;
        private string? frameId;
        private readonly string[] ops=["start","frame","coordinate","stop"];
        internal string Evidence="NOT RUN";
        internal bool Passed=>Armed&&Revoked&&issued==4&&completed==4&&frameId is not null&&Evidence.StartsWith("PASS",StringComparison.Ordinal);
        protected override void Dispose(bool disposing){if(disposing)key.Dispose();base.Dispose(disposing);}
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,CancellationToken ct)
        {
            using var doc=System.Text.Json.JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));var b=doc.RootElement;
            object response;
            if(req.RequestUri==new Uri(origin,"/device/arm-visual"))
            {
                if(Armed||req.Headers.Authorization?.Parameter!=Token||b.GetProperty("device_id").GetString()!=Device||
                    b.GetProperty("coordinate_enabled").GetBoolean()||!PersistentDeviceClient.Opaque(b.GetProperty("arm_nonce").GetString()))
                    throw new InvalidOperationException("Visual QA arm auth or separate permission mismatch.");
                Armed=true;response=new{lease=Lease,agent_token=Agent,expires_in=600};
            }
            else
            {
                if(!Armed||req.RequestUri!=new Uri(origin,"/agent")||req.Headers.Authorization?.Parameter!=Agent||b.GetProperty("lease").GetString()!=Lease)
                    throw new InvalidOperationException("Visual QA agent auth mismatch.");
                switch(b.GetProperty("op").GetString())
                {
                    case "poll":
                        if(issued!=completed||issued>=ops.Length)response=new{job=(object?)null};
                        else
                        {
                            var op=ops[issued];object fields=op switch
                            {
                                "frame"=>new{op,frame_key=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())},
                                "coordinate"=>new{op,frame_id=frameId,kind="click",x=5,y=5},
                                _=>new{op}
                            };
                            response=new{job=new{id=(++issued).ToString("x64"),lease=Lease,state="taken",request=fields}};
                        }
                        break;
                    case "complete":
                        var r=b.GetProperty("response");
                        if(issued!=completed+1||b.GetProperty("id").GetString()!=issued.ToString("x64"))
                            throw new InvalidOperationException("Visual completion id mismatch.");
                        bool ok=r.GetProperty("ok").GetBoolean();string? status=r.GetProperty("status").GetString();var operation=ops[completed];
                        if(operation=="start"&&(!ok||status!="active")||operation=="stop"&&(!ok||status!="stopped")||
                           operation=="coordinate"&&(ok||status!="not_dispatched"||r.GetProperty("reason").GetString()!="access_revoked"||r.GetProperty("retry").GetBoolean()||!r.GetProperty("mustObserveAgain").GetBoolean()))
                            throw new InvalidOperationException("Visual start/stop/coordinate scope result "+status);
                        if(operation=="frame")
                        {
                            if(!ok||status!="frame"){Evidence="FAIL WGC frame: "+status;throw new InvalidOperationException(Evidence);}
                            var f=r.GetProperty("frame");
                            if(f.TryGetProperty("data",out _)||r.TryGetProperty("frames",out _)||!f.TryGetProperty("encrypted",out _))
                                throw new InvalidOperationException("Plain frame leaked into web completion.");
                            frameId=f.GetProperty("frame_id").GetString();
                            string? nodeScript=Environment.GetEnvironmentVariable("OPSDOCK_QA_FRAME_VALIDATE_JS");
                            if(string.IsNullOrWhiteSpace(nodeScript)||!System.IO.File.Exists(nodeScript))
                                throw new InvalidOperationException("QA Node validator missing.");
                            var info=new ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                            info.ArgumentList.Add(nodeScript);
                            using var proc=Process.Start(info)??throw new InvalidOperationException("QA Node validator unavailable.");
                            await proc.StandardInput.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new{response=r,privateKey=key.ExportPkcs8PrivateKeyPem(),lease=Lease,job=issued.ToString("x64")}));
                            proc.StandardInput.Close();
                            var outTask=proc.StandardOutput.ReadToEndAsync();var errTask=proc.StandardError.ReadToEndAsync();
                            await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(8));
                            string output=await outTask;_ = await errTask;
                            if(proc.ExitCode!=0||!output.StartsWith("PASS WPF PNG",StringComparison.Ordinal))
                                throw new InvalidOperationException("WPF frame relay validator failed: "+output);
                            Evidence=output.Trim();
                        }
                        completed++;response=new{ok=true};break;
                    case "revoke":Revoked=true;response=new{ok=true};break;
                    default:throw new InvalidOperationException("Unknown visual QA operation.");
                }
            }
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {RequestMessage=req,Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(response),System.Text.Encoding.UTF8,"application/json")};
        }
    }

    private sealed class LaunchWebFixtureHttp(Uri origin):System.Net.Http.HttpMessageHandler
    {
        internal readonly string Device=new('d',64),Token=new('e',64),Agent=new('a',64),Lease=new('b',64);
        internal bool Armed,Revoked;private int issued,completed;
        private readonly string[] ops=["start","open_url","stop"];
        internal bool Passed=>Armed&&Revoked&&issued==3&&completed==3;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,CancellationToken ct)
        {
            using var doc=System.Text.Json.JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));var b=doc.RootElement;
            object response;
            if(req.RequestUri==new Uri(origin,"/device/arm-launch"))
            {
                if(Armed||req.Headers.Authorization?.Parameter!=Token||b.GetProperty("device_id").GetString()!=Device||
                    b.GetProperty("url").GetString()!=LaunchContract.Yandex||!PersistentDeviceClient.Opaque(b.GetProperty("arm_nonce").GetString()))
                    throw new InvalidOperationException("Native launch arm auth or URL mismatch.");
                Armed=true;response=new{lease=Lease,agent_token=Agent,expires_in=120};
            }
            else
            {
                if(!Armed||req.RequestUri!=new Uri(origin,"/agent")||req.Headers.Authorization?.Parameter!=Agent||b.GetProperty("lease").GetString()!=Lease)
                    throw new InvalidOperationException("Launch-only agent auth mismatch.");
                switch(b.GetProperty("op").GetString())
                {
                    case "poll":
                        if(issued!=completed||issued>=ops.Length)response=new{job=(object?)null};
                        else
                        {
                            var op=ops[issued];var fields=new Dictionary<string,string>{{"op",op}};
                            if(op=="open_url")fields["url"]=LaunchContract.Yandex;
                            response=new{job=new{id=(++issued).ToString("x64"),lease=Lease,state="taken",request=fields}};
                        }
                        break;
                    case "complete":
                        var r=b.GetProperty("response");
                        if(!r.GetProperty("ok").GetBoolean()||issued!=completed+1||b.GetProperty("id").GetString()!=issued.ToString("x64"))
                            throw new InvalidOperationException("Launch-only completion mismatch.");
                        string? status=r.GetProperty("status").GetString();
                        if(ops[completed]=="start"&&status!="active"||ops[completed]=="stop"&&status!="stopped"||
                            ops[completed]=="open_url"&&(status!="launch_accepted"||r.GetProperty("retry").GetBoolean()||r.GetProperty("loaded_verified").GetBoolean()))
                            throw new InvalidOperationException("Launch-only completion receipt wrong.");
                        completed++;response=new{ok=true};break;
                    case "revoke":Revoked=true;response=new{ok=true};break;
                    default:throw new InvalidOperationException("Unknown launch-only QA operation.");
                }
            }
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {RequestMessage=req,Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(response),System.Text.Encoding.UTF8,"application/json")};
        }
    }

    private sealed class QaUriLauncher:IUriLauncher
    {
        internal int Count;internal Uri? Last;
        public Task<bool> OpenAsync(Uri uri,CancellationToken token){token.ThrowIfCancellationRequested();Count++;Last=uri;return Task.FromResult(true);}
    }

    private async Task VerifyLinkCtaForQaAsync()
    {
        if(webOrigin is null||linkDevice is null)return;
        if(webDevice is not null)throw new InvalidOperationException("QA requires a fresh unlinked profile.");
        int starts=0,opens=0,cancels=0;bool fail=false;
        qaBrowserOpen=uri=>{if(uri!=new Uri(webOrigin,"/pair"))throw new InvalidOperationException("Unexpected QA URL.");opens++;};
        qaLinkClient=()=>new System.Net.Http.HttpClient(new LinkFixtureHttp(req=>{
            if(req.RequestUri==new Uri(webOrigin,"/device/start"))
            {
                starts++;return fail?(503,"{}"):(200,System.Text.Json.JsonSerializer.Serialize(new{request_id=new string('a',64),poll_secret=new string('b',64),user_code="ABCDE-FGHJK",verification_uri=new Uri(webOrigin,"/pair").AbsoluteUri,expires_in=180}));
            }
            if(req.RequestUri==new Uri(webOrigin,"/device/poll"))return (200,"{\"status\":\"authorization_pending\",\"interval\":2}");
            if(req.RequestUri==new Uri(webOrigin,"/device/cancel")){cancels++;return (200,"{\"ok\":true}");}
            throw new InvalidOperationException("Unexpected QA link request.");
        }));
        try
        {
            linkDevice.RaiseEvent(new RoutedEventArgs(W.Button.ClickEvent,linkDevice));
            for(int i=0;i<50&&pairingCodePanel.Visibility!=Visibility.Visible;i++)await Task.Delay(50);
            if(starts!=1||opens!=1||pairingCode.Text!="ABCDE-FGHJK"||pairingAddress.Text!=new Uri(webOrigin,"/pair").AbsoluteUri||
                browserPanel.Visibility!=Visibility.Visible||scopeSurface.Visibility!=Visibility.Collapsed||
                !Equals(linkDevice.Content,T("Отменить","Cancel"))||!linkDevice.IsEnabled)
                throw new InvalidOperationException($"Link CTA regression: starts={starts}, opens={opens}, code visible={pairingCodePanel.Visibility}, scope={scopeSurface.Visibility}.");
            linkDevice.RaiseEvent(new RoutedEventArgs(W.Button.ClickEvent,linkDevice));
            for(int i=0;i<50&&linkStop is not null;i++)await Task.Delay(50);
            if(linkStop is not null||cancels!=1||pairingCode.Text.Length!=0||browserPanel.Visibility!=Visibility.Collapsed||
                !Equals(linkDevice.Content,T("Подключить ChatGPT","Connect ChatGPT")))
                throw new InvalidOperationException("Link CTA cancellation failed.");
            fail=true;
            linkDevice.RaiseEvent(new RoutedEventArgs(W.Button.ClickEvent,linkDevice));
            for(int i=0;i<50&&linkStop is not null;i++)await Task.Delay(50);
            if(starts!=2||opens!=1||linkStop is not null||pairing.Text!=T("Сервер не подтвердил подключение. Повтори попытку.","Server did not confirm connection. Try again."))
                throw new InvalidOperationException("Link CTA failure was hidden or opened an unvalidated URL.");
        }
        finally{linkStop?.Cancel();qaLinkClient=null;qaBrowserOpen=null;}
    }
    private sealed class LinkFixtureHttp(Func<System.Net.Http.HttpRequestMessage,(int Status,string Body)> respond):System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();var r=respond(req);return Task.FromResult(new System.Net.Http.HttpResponseMessage((System.Net.HttpStatusCode)r.Status){RequestMessage=req,Content=new System.Net.Http.StringContent(r.Body,System.Text.Encoding.UTF8,"application/json")});
        }
    }

    private async Task VerifyCursorForQaAsync()
    {
        var anchor=PointToScreen(new System.Windows.Point(25,25));
        int x=(int)Math.Round(anchor.X),y=(int)Math.Round(anchor.Y);
        var pointer=new SemanticPointerMarker(x,y);
        try
        {
            pointer.Show();
            await Task.Delay(30);
            if(!pointer.Topmost||pointer.ShowActivated||pointer.IsHitTestVisible)
                throw new InvalidOperationException("Virtual pointer can activate or intercept input.");
            pointer.MoveTo(x+40,y+30,false);
            if(pointer.IsGlidingForQa||pointer.TipForQa!=(x+40,y+30))
                throw new InvalidOperationException("Reduced-motion pointer did not move immediately.");
            bool motion=SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
            pointer.MoveTo(x+80,y+50,true);
            if(pointer.IsGlidingForQa!=motion)
                throw new InvalidOperationException("Pointer easing did not obey system motion policy.");
            await Task.Delay(300);
            if(pointer.IsGlidingForQa||pointer.TipForQa!=(x+80,y+50))
                throw new InvalidOperationException("Pointer did not reach its physical endpoint.");
        }
        finally {pointer.Close();}
    }

    // No listener or real endpoint: actual native host gets synthetic HTTPS
    // response messages from this handler, and dispatches only to QA fixture.
    private sealed class WebFixtureHttp : System.Net.Http.HttpMessageHandler
    {
        internal readonly string Agent=new('a',64),Lease=new('b',64);
        private readonly string[] ops=["start","observe","action","stop"];
        private int issued,completed;
        private string? reference;private bool revoked;
        internal bool Passed=>issued==4&&completed==4&&revoked;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,CancellationToken ct)
        {
            if(req.RequestUri!=new Uri("https://127.0.0.1/agent") || req.Headers.Authorization?.Parameter!=Agent)
                throw new InvalidOperationException("Web fixture auth mismatch.");
            using var doc=System.Text.Json.JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var body=doc.RootElement;
            if(body.GetProperty("lease").GetString()!=Lease)throw new InvalidOperationException("Wrong lease.");
            object response;
            switch(body.GetProperty("op").GetString())
            {
                case "poll":
                    if(issued!=completed||issued>=ops.Length) response=new{job=(object?)null};
                    else
                    {
                        var op=ops[issued];
                        var fields=new Dictionary<string,string>{{"op",op}};
                        if(op=="action"){fields["ref"]=reference??throw new InvalidOperationException("Missing observed fixture ref.");fields["kind"]="invoke";}
                        response=new{job=new{id=(++issued).ToString("x64"),lease=Lease,state="taken",request=fields}};
                    }
                    break;
                case "complete":
                    var result=body.GetProperty("response");
                    if(!result.GetProperty("ok").GetBoolean()||body.GetProperty("id").GetString()!=issued.ToString("x64")||issued!=completed+1)
                        throw new InvalidOperationException("Web fixture completion failed.");
                    if(ops[completed]=="observe")
                    {
                        var c=result.GetProperty("controls").EnumerateArray().Single(x=>x.GetProperty("name").GetString()!.EndsWith(" · Increment counter",StringComparison.Ordinal));
                        reference=c.GetProperty("ref").GetString();
                    }
                    completed++;response=new{ok=true};break;
                case "revoke":
                    revoked=true;response=new{ok=true};break;
                default:throw new InvalidOperationException("Unknown Web fixture operation.");
            }
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {RequestMessage=req,Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(response),System.Text.Encoding.UTF8,"application/json")};
        }
    }

    internal void VerifyScopeUiForQa()
    {
        SemanticSessionOverlay.VerifyCompactUiForQa();
        if(webOrigin is not null && !LocalMode)
        {
            if(linkDevice is null||unlinkDevice is null)
                throw new InvalidOperationException("Binding actions are missing.");
            ApplyDisclosure(false,false);
            CaptureDisclosureForQa("unlinked");
            if(!webDetails.IsExpanded||scopeSurface.Visibility!=Visibility.Collapsed||linkDevice.Parent!=webBindingActions||
               unlinkDevice.Parent!=webBindingActions||unlinkDevice.Visibility!=Visibility.Collapsed||
               !Equals(linkDevice.Content,T("Подключить ChatGPT","Connect ChatGPT"))||linkDevice.MinHeight!=44)
                throw new InvalidOperationException("Unlinked web setup must show one main connect action.");
            ApplyDisclosure(true,false);
            CaptureDisclosureForQa("linked");
            if(webDetails.IsExpanded||scopeSurface.Visibility!=Visibility.Visible||linkDevice.Parent!=webBindingActions||
               unlinkDevice.Parent!=webBindingActions||unlinkDevice.Visibility!=Visibility.Visible||
               !Equals(linkDevice.Content,T("Привязать заново","Relink"))||linkDevice.MinHeight!=30||unlinkDevice.MinHeight!=30||
               linkDevice.ToolTip is not string relinkHint||string.IsNullOrWhiteSpace(relinkHint)||
               unlinkDevice.ToolTip is not string unlinkHint||string.IsNullOrWhiteSpace(unlinkHint)||
               arm.Visibility!=Visibility.Visible)
                throw new InvalidOperationException("Linked web setup must show two compact binding actions and one main arm.");
            if(ConsumerBuild.Enabled)
            {
                if(scopeMode.Items.Count!=4||!Equals(scopeMode.Items[0],T("Одно окно","One window"))||
                   !Equals(scopeMode.Items[1],T("Несколько окон","Multiple windows"))||!Equals(scopeMode.Items[2],T("Монитор","Monitor"))||
                   !Equals(scopeMode.Items[3],T("Весь рабочий стол","Entire desktop")))
                    throw new InvalidOperationException("Consumer scope menu must contain exactly four scopes.");
            }
            else if(!Equals(scopeMode.Items[0],T("Одно окно · элементы интерфейса (без изображения)","One window · UI controls (no image)"))||
               !Equals(scopeMode.Items[6],T("Одно окно · изображение и клики","One window · image + actions")))
                throw new InvalidOperationException("Developer diagnostics scope labels changed.");
            RefreshDeviceUi(true);
            if(linkDevice.IsEnabled||unlinkDevice.IsEnabled)
                throw new InvalidOperationException("Binding actions must remain disabled while a session exists.");
            ApplyDisclosure(false,true);
            if(scopeSurface.Visibility!=Visibility.Visible)
                throw new InvalidOperationException("Disclosure hid the active session and Stop.");
            UpdateButtons();
        }
        VerifyPairingCodeForQa();
        SemanticPointerMarker.VerifyArtworkForQa();
        if(ConsumerBuild.Enabled&&connectionChoice.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Consumer mode exposes a developer transport selector.");
        if(!UseWebConnection||connectionChoice.SelectedIndex!=0)
            throw new InvalidOperationException("Web transport must be the initial choice.");
        var savedBinding=webDevice;
        try
        {
            webDevice=null;
            connectionChoice.SelectedIndex=1;
            bool helperConnected=connectionHost?.LocalHelperConnected==true;
            if(UseWebConnection||ActiveWebOrigin is not null||scopeSurface.Visibility!=(helperConnected?Visibility.Visible:Visibility.Collapsed)||
               scopeMode.SelectedIndex!=0||scopeMode.Items.Count!=(ConsumerBuild.Enabled?4:6)||Mode!="window"||SessionExists||!helperConnected&&start.IsEnabled)
                throw new InvalidOperationException("Local MCP scope must wait for actual matching helper health, without web binding or implicit grant.");
        }
        finally{connectionChoice.SelectedIndex=0;webDevice=savedBinding;UpdateButtons();}
        if(!UseWebConnection||scopeMode.Items.Count!=ScopeChoices(LocalMode).Length || assistantMode.Items.Count!=2 || Content is not W.Grid || start.IsEnabled && windows.SelectedItems.Count==0)
            throw new InvalidOperationException("Scope panel is incomplete or opened with an implicit grant.");
        if(start.Visibility!=Visibility.Collapsed||arm.Visibility!=Visibility.Visible)
            throw new InvalidOperationException("ChatGPT mode must offer only the remote prepare action.");
        assistantMode.SelectedIndex=1;
        if(scopeMode.Items.Count!=4 || start.Visibility!=Visibility.Visible || arm.Visibility!=Visibility.Collapsed || copy.Visibility!=Visibility.Collapsed || copyConfig.Visibility!=Visibility.Collapsed || connectionCard.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Local mode offers an MCP arm/copy.");
        assistantMode.SelectedIndex=0;
        scopeMode.SelectedIndex=1;
        if(windows.SelectionMode!=W.SelectionMode.Multiple || windows.Visibility!=Visibility.Visible)
            throw new InvalidOperationException("Multiple-window mode is not available.");
        scopeMode.SelectedIndex=2;
        if(monitors.Visibility!=Visibility.Visible || windows.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Monitor mode is not available.");
        scopeMode.SelectedIndex=3;
        if(monitors.Visibility!=Visibility.Collapsed || windows.Visibility!=Visibility.Collapsed || Mode!="desktop")
            throw new InvalidOperationException("Desktop mode is not available.");
        scopeMode.SelectedIndex=0;
        if(windows.SelectionMode!=W.SelectionMode.Single || Mode!="window")
            throw new InvalidOperationException("Single window mode is not available.");
        if(share is not null || stop.IsEnabled)
            throw new InvalidOperationException("Scope did not begin stopped.");
    }
#endif

#if OPSDOCK_CONSUMER_VALIDATION
    private void CaptureDisclosureForQa(string name)
    {
        if(Environment.GetEnvironmentVariable("OPSDOCK_QA_DISCLOSURE_CAPTURE")!="1" || Content is not FrameworkElement view)return;
        // Never include real window names/monitor IDs in these synthetic captures.
        var oldWindows=windows.ItemsSource;var oldMonitors=monitors.ItemsSource;
        var oldScope=scopeMode.SelectedIndex;
        try
        {
            windows.ItemsSource=Array.Empty<SemanticWindowBackend.Target>();
            monitors.ItemsSource=Array.Empty<SemanticMonitor>();
            scopeMode.SelectedIndex=0;
            // Selection events call UpdateButtons, restore the requested visual-only state.
            ApplyDisclosure(name=="linked",false);
            UpdateLayout();
            var dpi=VisualTreeHelper.GetDpi(view);
            var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(view.ActualWidth*dpi.DpiScaleX),
                (int)Math.Ceiling(view.ActualHeight*dpi.DpiScaleY),
                96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);
            bmp.Render(view);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            var path=System.IO.Path.Combine(OpsDock.Infrastructure.AppPaths.DataDirectory,"v6-disclosure-"+name+".png");
            using var stream=System.IO.File.Create(path);encoder.Save(stream);
        }
        finally
        {
            windows.ItemsSource=oldWindows;monitors.ItemsSource=oldMonitors;scopeMode.SelectedIndex=oldScope;
            ApplyDisclosure(name=="linked",false);
        }
    }
#endif

    private W.Button Button(string text, string id, Func<Task> click)
    {
        var b = new W.Button { Content = text, Margin = new(0,5,7,5), Padding = new(10,6,10,6), MinHeight = 32 };
        b.SetResourceReference(StyleProperty, "QuietButtonStyle");
        AutomationProperties.SetAutomationId(b, id);
        b.ToolTip=id switch
        {
            "SemanticLinkDevice"=>T("Один раз привяжи этот компьютер к аккаунту в браузере. Само управление не запускается.","Link this computer to your account once in the browser. Control does not start."),
            "SemanticUnlinkDevice"=>T("Отвязать компьютер от аккаунта и отозвать его подключение.","Unlink this computer and revoke its connection."),
            "SemanticCopyWebAddress"=>T("Скопировать адрес плагина. В ChatGPT выбери добавление пользовательского MCP и вставь его.","Copy the plugin address. Add a custom MCP in ChatGPT and paste it."),
            _=>text
        };
        W.ToolTipService.SetShowOnDisabled(b,true);
        b.Click += async (_, _) => { try { await click(); } catch (Exception) { if(id.StartsWith("SemanticPairing",StringComparison.Ordinal)||id=="SemanticLinkDevice")pairing.Text=T("Не удалось выполнить подключение. Повтори попытку.","Could not connect. Try again.");else status.Text=T("Операция недоступна.","Operation unavailable."); } };
        return b;
    }

    private static W.WrapPanel Row(params W.Button[] buttons)
    {
        var row = new W.WrapPanel();
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    private static W.TextBlock Heading(string text) => new() { Text=text, FontSize=16, FontWeight=FontWeights.SemiBold, Margin=new(0,0,0,8) };
    private static W.Border Card(W.StackPanel inner)
    {
        var backing=new W.Grid();
        var sheen=new W.Border{CornerRadius=new(15),IsHitTestVisible=false};
        sheen.SetResourceReference(W.Border.BackgroundProperty,"ConsumerHeroSheenBrush");
        backing.Children.Add(sheen);
        backing.Children.Add(new W.Border{Child=inner,Padding=new(14)});
        var rim=new W.Border{CornerRadius=new(15),Margin=new(1),BorderThickness=new(1),IsHitTestVisible=false};
        rim.SetResourceReference(W.Border.BorderBrushProperty,"ConsumerHeroRimBrush");backing.Children.Add(rim);
        var card=new W.Border { Child=backing, CornerRadius=new(16), BorderThickness=new(1), Margin=new(0,0,0,12) };
        card.SetResourceReference(W.Border.BackgroundProperty,"ConsumerGlassBrush");
        card.SetResourceReference(W.Border.BorderBrushProperty,"ConsumerEdgeBrush");
        return card;
    }
    private static void ThemeList(W.ListBox list)
    {
        list.Margin=new(0,7,0,4); list.BorderThickness=new(1);
        list.SetResourceReference(W.Control.BackgroundProperty,"ControlBackgroundBrush");
        list.SetResourceReference(W.Control.ForegroundProperty,"PrimaryTextBrush");
        list.SetResourceReference(W.Control.BorderBrushProperty,"BorderBrush");

    }
    private void ApplyMode()
    {
        int wantedCount=ScopeChoices(LocalMode).Length;
        if(scopeMode.Items.Count!=wantedCount)
        {
            int index=scopeMode.SelectedIndex;
            scopeMode.ItemsSource=ScopeChoices(LocalMode);
            scopeMode.SelectedIndex=index>=0&&index<wantedCount?index:0;
        }
        launchSite.Visibility=Mode=="launch"&&!LocalMode?Visibility.Visible:Visibility.Collapsed; browserSetup.Visibility=Mode=="browser-qa"&&!LocalMode?Visibility.Visible:Visibility.Collapsed;
        if(appPicker is not null)appPicker.Visibility=Mode=="app-launch"&&!LocalMode?Visibility.Visible:Visibility.Collapsed;
        bool onWindows=Mode is "window" or "windows" or "visual" or "coordinate";
        windows.SelectionMode=Mode=="windows"?W.SelectionMode.Multiple:W.SelectionMode.Single;
        windows.Visibility=onWindows?Visibility.Visible:Visibility.Collapsed;
        monitors.Visibility=Mode=="monitor"?Visibility.Visible:Visibility.Collapsed;
        scopeHint.Text=Mode switch
        {
            "browser-qa"=>T("Разреши сайты в расширении один раз. Затем выбирай вкладку прямо здесь.","Allow sites in the extension once. Then select a tab here."),
            "visual"=>T("ChatGPT сможет видеть только выбранное окно после запуска. Действия по пикселям запрещены. Не выбирай окно с личными данными.","ChatGPT can see only the selected window after start. Pixel actions are disabled. Do not select private content."),
            "coordinate"=>T("ChatGPT сможет видеть выбранное окно и выполнять одно действие по свежему кадру. Физическая мышь не двигается; другие окна недоступны. Стоп отзывает доступ.","ChatGPT can see the selected window and request one action per fresh frame. No physical mouse movement or access to other windows. Stop revokes access."),
            "app-launch"=>T("Выбери одно приложение. ChatGPT сможет открыть его один раз, но не получит доступ к новому окну.","Choose one app. ChatGPT may launch it once, without access to the new window."),
            "launch"=>T("ChatGPT сможет один раз открыть только этот сайт в браузере. Доступ к окнам и экрану не предоставляется. Разрешение действует 2 минуты.","ChatGPT can open only this website once in the browser. No window or screen access. Permission expires in 2 minutes."),
            "windows"=>T("Выбери два или больше окон. Новые окна не получают доступ автоматически.","Select two or more windows; new windows are not granted access."),
            "monitor"=>T("Доступ к выбранному физическому монитору. При отдельном показе кадр содержит всё видимое.","Access to the selected physical monitor. Separately enabled frames contain all visible content."),
            "desktop"=>T("Доступ ко всем подключённым мониторам. При отдельном показе кадры содержат всё видимое.","Access to all connected monitors. Separately enabled frames contain all visible content."),
            _=>ActiveWebOrigin is not null?T("OpsDock использует элементы интерфейса и кадры выбранного окна по запросу. В браузере можно выбрать вкладку.","OpsDock uses UI controls and frames of the selected window on request. For browsers, choose a tab."):
                T("Доступ только к выбранному окну. Поддерживаемые действия выполняются без отдельного подтверждения.","Only the selected window; supported actions need no separate confirmation.")
        };
        if(LocalMode)
        {
            scopeHint.Text=Mode switch
            {
                "windows"=>T("Выбери два или больше окон. Новые окна не получают доступ.","Select two or more windows; new windows are not granted access."),
                "monitor"=>T("Управление только на выбранном мониторе; экран не передаётся.","Control only on the chosen monitor; no screen transfer."),
                "desktop"=>T("Управление на выбранном рабочем столе; экран не передаётся.","Control on the desktop; no screen transfer."),
                _=>T("Управление только в выбранном окне.","Control only in the selected window.")
            };
        }
        arm.Content=Mode switch
        {
            "launch"=>T("Разрешить открытие сайта","Allow website launch"),
            "visual"=>T("Разрешить показ выбранного окна","Allow sharing selected window"),
            "coordinate"=>T("Разрешить показ и действия по изображению","Allow sharing and image actions"),
            _=>T("Подготовить запуск из ChatGPT","Prepare start from ChatGPT")
        };
        start.Content=LocalMode?T("Начать локально","Start local"):T("Начать сейчас","Start now");
        UpdateSelection();
    }
    private void UpdateSelection()
    {
        selection.Text=Mode switch
        {
            "browser-qa"=>T("Выбор вкладки появится при подготовке запуска.","Choose a browser tab when preparing the session."),
            "app-launch"=>T("Выбери приложение в списке.","Choose an app in the list."),
            "launch"=>SelectedLaunchUrl is { } site?site:T("Выбери сайт.","Choose a website."),
            "monitor"=>monitors.SelectedItem is SemanticMonitor monitor ? T("Выбран монитор: ","Selected monitor: ")+monitor.Id+" · "+monitor.Bounds.Width+"×"+monitor.Bounds.Height : T("Монитор не выбран","No monitor selected"),
            "desktop"=>T("Мониторов: ","Monitors: ")+availableMonitors.Count,
            _=>T("Выбрано окон: ","Selected windows: ")+windows.SelectedItems.Count
        };
    }
    private void UpdateButtons()
    {
        bool exists=SessionExists;
        connectionChoice.IsEnabled=!exists&&linkStop is null; browserSetup.IsEnabled=!exists&&linkStop is null;
        bool active=share is {Active:true,Stop.IsCancellationRequested:false};
        bool ready=active && share is { Busy:false } && !NativeBusy;
        refresh.IsEnabled=assistantMode.IsEnabled=scopeMode.IsEnabled=windows.IsEnabled=monitors.IsEnabled=launchSite.IsEnabled=!exists&&!scanningWindows;
        bool selected=Mode switch { "browser-qa"=>BrowserQaEnabled, "app-launch"=>false, "launch"=>!LocalMode&&SelectedLaunchUrl is not null, "windows"=>windows.SelectedItems.Count>=2, "monitor"=>monitors.SelectedItem is SemanticMonitor,
            "desktop"=>availableMonitors.Count>0, _=>windows.SelectedItems.Count==1 };
        bool webReady=UseWebConnection?ActiveWebOrigin is { } origin&&
            (fixtureQaRunning||webDevice is { } linked&&PersistentDeviceClient.Valid(linked,origin)):LocalMcpReady;
        bool helperConnected=connectionHost?.LocalHelperConnected==true;
        localConnectionStatus.Text=helperConnected?T("Локальный MCP подключён · управление выключено до запуска сеанса","Local MCP connected · control stays off until a session starts"):
            connectionHost is null?T("Локальный сервер недоступен","Local server unavailable"):
            T("Ожидаю подключение Codex · после команды открой новый чат","Waiting for Codex · open a new chat after running the command");
        if(exists&&helperConnected)localConnectionStatus.Text=T("Локальный MCP подключён","Local MCP connected");
        localConnectionStatus.SetResourceReference(W.TextBlock.ForegroundProperty,helperConnected?"SuccessBrush":"SecondaryTextBrush");
        start.IsEnabled=!exists&&!scanningWindows&&!NativeBusy&&selected&&linkStop is null&&
            (LocalMode||connectionHost is not null&&webReady);
        RefreshDeviceUi(exists);
        ApplyDisclosure(ActiveWebOrigin is not null && webReady,exists);
        arm.IsEnabled=start.IsEnabled&&!LocalMode&&connectionHost is not null;
        // ChatGPT has one visible primary path: locally prepare exact scope,
        // then let semantic_start activate it. Keep start.IsEnabled as the
        // existing common guard; local voice still starts immediately.
        start.Visibility=LocalMode?Visibility.Visible:Visibility.Collapsed;
        arm.Visibility=LocalMode||Mode=="app-launch"?Visibility.Collapsed:Visibility.Visible;
        stop.IsEnabled=exists;stop.Visibility=exists?Visibility.Visible:Visibility.Collapsed;refresh.Visibility=Mode is "launch" or "app-launch" or "browser-qa"?Visibility.Collapsed:Visibility.Visible;
        copy.IsEnabled=copyConfig.IsEnabled=connectionHost is not null&&!LocalMode;
        copy.Visibility=copyConfig.Visibility=LocalMode?Visibility.Collapsed:Visibility.Visible;
        connectionCard.Visibility=LocalMode?Visibility.Collapsed:Visibility.Visible;
        observe.IsEnabled=ready;
        execute.IsEnabled=ready&&controls.SelectedItem is SemanticWindowBackend.Control&&kinds.SelectedItem is string;
        UpdateOverlay();
    }

    private void OnConnectionDetailsChanged(bool web)
    {
        if(applyingConnectionDetails)return;
        bool linked=web?webOrigin is { } origin&&webDevice is { } device&&PersistentDeviceClient.Valid(device,origin):LocalMcpReady;
        bool pairing=web&&linkStop is not null;
        var state=web?webDetailsState:codexDetailsState;
        var expander=web?webDetails:codexDetails;
        state.SetUserExpanded(expander.IsExpanded,linked,pairing);
        if(!linked||pairing)
        {
            applyingConnectionDetails=true;
            try{expander.IsExpanded=true;}finally{applyingConnectionDetails=false;}
        }
    }

    private void ApplyDisclosure(bool linked,bool exists)
    {
        bool setupOnly=!LocalMode&&!(UseWebConnection?linked:LocalMcpReady)&&!fixtureQaRunning&&!exists;
        // Presentation only; existing authorization and Start guards are unchanged.
        scopeSurface.Visibility=setupOnly?Visibility.Collapsed:Visibility.Visible; MinHeight=setupOnly?330:470;
        applyingConnectionDetails=true;
        try
        {
            webDetails.IsExpanded=webDetailsState.Update(!LocalMode&&UseWebConnection,linked,linkStop is not null);
            codexDetails.IsExpanded=codexDetailsState.Update(!LocalMode&&!UseWebConnection,LocalMcpReady,false);
            webDetails.Header=linked?T("Подключено · настройки","Connected · settings"):T("Настройки подключения","Connection settings");
            codexDetails.Header=LocalMcpReady?T("Подключено · настройки","Connected · settings"):T("Настройки подключения","Connection settings");
            if(deviceStatus is not null)deviceStatus.Visibility=linked?Visibility.Collapsed:Visibility.Visible;
            localConnectionStatus.Visibility=LocalMcpReady?Visibility.Collapsed:Visibility.Visible;
        }
        finally{applyingConnectionDetails=false;}
        if(webOrigin is null||linkDevice is null||unlinkDevice is null)return;
        if(connectionTitle is not null)connectionTitle.Visibility=linked?Visibility.Collapsed:Visibility.Visible;
        if(deviceStatus is not null)deviceStatus.Text=linked?T("Компьютер подключён","Computer connected"):T("Компьютер не подключён","Computer not connected");
        if(setupHint is not null)setupHint.Visibility=linked?Visibility.Collapsed:Visibility.Visible;
        if(setupWizardButton is not null)setupWizardButton.Visibility=ConsumerBuild.Enabled&&!linked?Visibility.Collapsed:Visibility.Visible;
        // Use a large connect action only for first setup. The small pair of
        // management buttons stays in the same row and never jumps on refresh.
        if(bindingActionsCompact!=linked)
        {
            bindingActionsCompact=linked;
            linkDevice.MinHeight=linked?30:44;
            linkDevice.MinWidth=linked?0:180;
            linkDevice.Padding=linked?new Thickness(8,4,8,4):new Thickness(14,8,14,8);
            if(linked)linkDevice.SetResourceReference(StyleProperty,"QuietButtonStyle");
            else linkDevice.ClearValue(StyleProperty);
        }
        linkDevice.Content=linkStop is not null?T("Отменить","Cancel"):linked?T("Привязать заново","Relink"):T("Подключить ChatGPT","Connect ChatGPT");
        linkDevice.ToolTip=linkStop is not null?T("Отменить текущую операцию привязки.","Cancel the current connection operation."):
            linked?T("Заново привязать компьютер через браузер. Управление не запустится автоматически.","Link this computer again in the browser. Control will not start automatically."):
            T("Один раз привяжи этот компьютер к аккаунту в браузере. Само управление не запускается.","Link this computer to your account once in the browser. Control does not start.");
        // Pairing progress and its copyable code remain directly visible.
        // Never hide the main Stop/session panel, even if a link becomes invalid.
        unlinkDevice!.Visibility=linked?Visibility.Visible:Visibility.Collapsed;
    }

    private async Task RefreshWindowsAsync()
    {
        if (closed || SessionExists || scanningWindows) return;
        scanningWindows = true; UpdateButtons();
        try
        {
            var sources = await Task.Run(() => (Windows:SemanticWindowBackend.ListWindows(), Monitors:SemanticScopeBackend.ListMonitors())).WaitAsync(TimeSpan.FromSeconds(4));
            var list=sources.Windows;
            if (closed || SessionExists) return;
            windows.ItemsSource = list;
            windows.SelectedIndex = -1;
            availableMonitors=sources.Monitors; monitors.ItemsSource=availableMonitors; monitors.SelectedIndex=-1;
            UpdateSelection();
            status.Text = list.Count == 0 ? T("Подходящие окна не найдены.", "No supported windows found.") : T("Выбери окна или монитор.", "Choose windows or a monitor.");
        }
        catch (TimeoutException) { status.Text = T("Поиск окон занял слишком много времени.", "Window search timed out."); }
        finally { scanningWindows = false; if (!closed) UpdateButtons(); }
    }

    private void Start(bool remoteArm=false)
    {
        if (closed || SessionExists || NativeBusy || !start.IsEnabled || (remoteArm&&LocalMode)||!LocalMode&&!UseWebConnection&&!LocalMcpReady) return;
        if(Mode=="browser-qa")
        {
            if(remoteArm&&BrowserQaEnabled&&ActiveWebOrigin is { } browserRelay)_=StartBrowserQaAsync(browserRelay);
            return;
        }
        if(Mode=="launch")
        {
            if(remoteArm&&!LocalMode&&SelectedLaunchUrl is { } url)StartLaunch(url);
            return;
        }
        bool visual=Mode is "visual" or "coordinate",coordinate=Mode=="coordinate";
        if(visual&&(!remoteArm||LocalMode||ActiveWebOrigin is null))return;
        var targets=Mode is "window" or "windows" or "visual" or "coordinate" ? windows.SelectedItems.Cast<SemanticWindowBackend.Target>().ToArray() : [];
        var screens=Mode=="monitor" && monitors.SelectedItem is SemanticMonitor one ? new[]{one} :
            Mode=="desktop" ? availableMonitors.ToArray() : [];
        var scope=new SemanticScopeBackend(visual?"window":Mode,targets,screens);
        if (!scope.IsCurrent()) { status.Text=T("Область изменилась. Обнови список.","Scope changed. Refresh sources."); return; }
        var route=ConsumerScopePolicy.Choose(ConsumerBuild.Enabled,fixtureQaRunning,Mode,LocalMode,remoteArm,ActiveWebOrigin is not null,BrowserQaEnabled,
            targets.Length==1?SelectedProcessName(targets[0]):null);
        if(route==ConsumerControlRoute.Browser&&ActiveWebOrigin is { } tabRelay)
        {
            _=StartBrowserQaAsync(tabRelay);
            return;
        }
        bool hybrid=route==ConsumerControlRoute.Hybrid;
        if(hybrid){visual=true;coordinate=true;}
        var s=new Share(scope,LocalMode,!remoteArm,visual,coordinate,hybrid);
        if(visual){s.FrameEnabled=true;s.FrameLease=new();}
        connectionHost?.Advance();
        Volatile.Write(ref share,s);
        if(!s.LocalVoice)
            pairing.Text=T("Если клиент подключён, ИИ может работать только в этом сеансе.","If connected, AI can work only within this session.");
        else pairing.Text=T("Локальный голос. Удалённое управление и показ экрана выключены.","Local voice. Remote control and screen sharing are off.");
        status.Text=remoteArm?T("Готов к удалённому запуску; управление ещё выключено.","Remote start armed; control is still off."):
            T("Управление включено. Показ экрана выключен.","Control active. Screen sharing is off.");
        OpenOverlay(s);
        if(s.LocalVoice) EnableLocalVoice(s);
        else if(ActiveWebOrigin is { } relay&&!fixtureQaRunning) _=PairWebAsync(s,relay);
        UpdateButtons();
    }

    private static string? SelectedProcessName(SemanticWindowBackend.Target target)
    {
        try{using var process=Process.GetProcessById(target.Identity.Pid);return process.ProcessName;}catch{return null;}
    }

    private async Task<AppStatus> PrepareAppAsync(string catalogId,CancellationToken choiceStop)
    {
        if(closed||SessionExists||LocalMode||Mode!="app-launch"||!AppModeAvailable||connectionHost is not { } host||fixtureQaRunning||UseWebConnection&&ActiveWebOrigin is null||!UseWebConnection&&!LocalMcpReady)return new("idle");
        host.Advance();
        var next=new AppShare(new AppLaunchSession(appCatalog,new WindowsStartAppLauncher()),host.Epoch);
        Volatile.Write(ref appShare,next);UpdateButtons();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(choiceStop,next.Stop.Token);
        bool Current()=>ReferenceEquals(appShare,next)&&host.Epoch==next.Epoch&&!limit.IsCancellationRequested&&!closed;
        try
        {
            var selected=await next.Session.PrepareLocalAsync("local-chatgpt",catalogId,next.Epoch,limit.Token);
            if(!Current()||selected.State!="armed")throw new InvalidOperationException("App unavailable.");
            PersistentDeviceClient.Grant? webGrant=null;
            if(ActiveWebOrigin is { } relay)
            {
                using var http=SemanticWebAgent.NewClient();
                var binding=webDevice??throw new InvalidOperationException("Device link required.");
                webGrant=await PersistentDeviceClient.ArmAppAsync(http,binding,relay,selected.AppId!,next.Epoch,()=>host.Epoch,limit.Token);
                if(!Current()){
                    try{
                        using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        using var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,webGrant.AgentEndpoint);
                        request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",webGrant.AgentToken);
                        request.Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(new{op="revoke",lease=webGrant.Lease}),System.Text.Encoding.UTF8,"application/json");
                        using var ignored=await http.SendAsync(request,finish.Token);
                    }catch(Exception){}
                    throw new InvalidOperationException("Local arm changed.");
                }
            }
            next.Ready=true;UpdateButtons();
            if(webGrant is { } grant)_=RunAppWebAsync(next,grant);
            return selected;
        }
        catch{if(ReferenceEquals(appShare,next))Revoke(T("Не удалось подготовить запуск приложения.","App launch preparation failed."));return new("idle");}
    }
    private async Task RunAppWebAsync(AppShare next,PersistentDeviceClient.Grant grant)
    {
        try{if(connectionHost is { } host&&ReferenceEquals(appShare,next))await host.RunWebPairingAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,next.Stop.Token);}
        catch(Exception){}finally{if(ReferenceEquals(appShare,next))Revoke(T("Подключение для запуска приложения остановлено.","App launch connection stopped."));}
    }
    private async Task<object> RouteAppAsync(AppShare next,SemanticRequest req,CancellationToken token,bool remote)
    {
        if(!next.Ready||!next.Current||!remote||closed||!ReferenceEquals(appShare,next)||connectionHost?.Epoch!=next.Epoch)
            return SemanticPipeEndpoint.Error("access_revoked");
        byte[] wire=req.Op=="open_app"?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{op=req.Op,app_id=req.AppId}):
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{op=req.Op});
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(next.Stop.Token,token);
        var result=await next.Session.RouteAsync(wire,next.Epoch,remote,linked.Token);
        if(req.Op=="stop"&&ReferenceEquals(appShare,next))Revoke(T("Разрешение запуска приложения отозвано.","App launch permission revoked."));
        if(req.Op=="open_app"&&ReferenceEquals(appShare,next)){status.Text=T("Запрос запуска обработан. Повторный запуск запрещён.","Launch request handled. No repeat.");UpdateButtons();}
        return result;
    }

    private void StartLaunch(string url)
    {
        if(SessionExists||LocalMode||connectionHost is null||UseWebConnection&&ActiveWebOrigin is null||!UseWebConnection&&!LocalMcpReady||!LaunchContract.TryUri(url,out _))return;
        IUriLauncher launcher;
#if OPSDOCK_CONSUMER_VALIDATION
        if(fixtureQaRunning)launcher=qaUriLauncher??throw new InvalidOperationException("QA must inject the URI launcher.");
        else
#endif
        launcher=new WindowsUriLauncher();
        var next=new LaunchShare(launcher,url);
        next.Caller=next.Grant.LocalArm("local-chatgpt",url);
        connectionHost.Advance();Volatile.Write(ref launchShare,next);
        status.Text=T("Готов открыть только выбранный сайт один раз. Жду команду ChatGPT. Стоп отменяет разрешение.","Ready to open the selected site once. Waiting for ChatGPT. Stop revokes permission.");
        if(ActiveWebOrigin is { } relay&&!fixtureQaRunning)_=PairLaunchWebAsync(next,relay);
        UpdateButtons();
    }
    private async Task<object> RouteLaunchAsync(LaunchShare s,SemanticRequest req,CancellationToken token,bool remote)
    {
        if(closed||token.IsCancellationRequested||!ReferenceEquals(launchShare,s)||!s.Current)
            return SemanticPipeEndpoint.Error("access_revoked");
        if(req.Op=="stop"){Revoke(T("Разрешение открытия сайта отозвано.","Website permission revoked."));return new{ok=true,status="stopped"};}
        if(!remote)return SemanticPipeEndpoint.Error("remote_start_required");
        if(req.Op=="status")
        {
            var st=s.Grant.Status(s.Caller);
            return new{ok=true,status=st.State,capability="launch-only",allowedUri=st.AllowedUri,frameEnabled=false};
        }
        if(req.Op=="start")
        {
            var r=s.Grant.Start(s.Caller);
            if(r.Ok)status.Text=T("Можно открыть выбранный сайт один раз.","The selected website can be opened once.");
            return new{ok=r.Ok,status=r.Status};
        }
        if(req.Op!="open_url")return SemanticPipeEndpoint.Error("launch_only");
        var args=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{url=req.Url});
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token,token);
        var result=await s.Grant.OpenAsync(s.Caller,args,limit.Token);
        if(ReferenceEquals(launchShare,s)&&!closed)
        {
            if(result.Status=="launch_accepted")status.Text=T("Windows приняла запрос на открытие сайта. Загрузка страницы не проверялась. Повторный запуск запрещён.","Windows accepted the website launch. Page loading not verified. Further launch denied.");
            else if(result.Status is "launch_refused" or "outcome_unknown")status.Text=T("Запуск не подтверждён. Повторять автоматически нельзя.","Launch was not confirmed. No automatic retry.");
            UpdateButtons();
        }
        return new{ok=result.Ok,status=result.Status,retry=false,loaded_verified=false};
    }
    private async Task PairLaunchWebAsync(LaunchShare s,Uri relay)
    {
        if(connectionHost is not { } host||!ReferenceEquals(launchShare,s))return;
        long epoch=host.Epoch;
        try
        {
            using var client=SemanticWebAgent.NewClient();
            var binding=webDevice??throw new InvalidOperationException("Device link required.");
            var grant=await PersistentDeviceClient.ArmLaunchAsync(client,binding,relay,s.Url,epoch,()=>host.Epoch,s.Stop.Token);
            if(!ReferenceEquals(launchShare,s)||host.Epoch!=epoch||s.Stop.IsCancellationRequested||!s.Current)
            {
                try
                {
                    using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    using var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,grant.AgentEndpoint);
                    request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",grant.AgentToken);
                    request.Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(new{op="revoke",lease=grant.Lease}),System.Text.Encoding.UTF8,"application/json");
                    using var ignored=await client.SendAsync(request,finish.Token);
                }catch(Exception){}
                return;
            }
            await host.RunWebPairingAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,s.Stop.Token);
        }
        catch(Exception){if(ReferenceEquals(launchShare,s))Revoke(T("Подключение для открытия сайта остановлено.","Website launch connection stopped."));}
    }

    // Linking alone does not grant access or arm a scope.
    private void ShowPairingCode(string code)
    {
        if(string.IsNullOrWhiteSpace(code))return;
        pairingCode.Text=code;
        pairingCopy.Content=T("Копировать код","Copy code");
        pairingCopy.IsEnabled=true;
        pairingCodePanel.Visibility=Visibility.Visible;
    }
    private void OpenPairingPage()
    {
        if(verificationUri is not { } address||webOrigin is null||address!=new Uri(webOrigin,"/pair"))return;
        try
        {
#if OPSDOCK_CONSUMER_VALIDATION
            if(qaBrowserOpen is not null){qaBrowserOpen(address);return;}
#endif
            using var launched=Process.Start(new ProcessStartInfo(address.AbsoluteUri){UseShellExecute=true});
            // ShellExecute can reuse an existing browser process and return null.
        }
        catch(Exception)
        {pairing.Text=T("Не удалось открыть браузер. Скопируй ссылку и открой её вручную; код остался ниже.","Could not open browser. Copy the link and open it manually; the code remains below.");}
    }

    private void ClearPairingCode()
    {
        pairingCodePanel.Visibility=Visibility.Collapsed;browserPanel.Visibility=Visibility.Collapsed;pairingAddress.Clear();verificationUri=null;
        pairingCode.Clear();
        pairingCopy.Content=T("Копировать код","Copy code");
        pairingCopy.IsEnabled=false;
    }
    private void CopyPairingCode()
    {
        if(pairingCodePanel.Visibility!=Visibility.Visible||string.IsNullOrWhiteSpace(pairingCode.Text))return;
        try
        {
            // Explicit local click only. Never copy account credentials or tokens.
            System.Windows.Clipboard.SetText(pairingCode.Text);
            pairingCopy.Content=T("Скопировано","Copied");
        }
        catch(System.Runtime.InteropServices.ExternalException)
        {
            pairingCode.Focus();pairingCode.SelectAll();
            pairingCopy.Content=T("Повторить","Retry");
        }
    }
#if OPSDOCK_CONSUMER_VALIDATION
    private void VerifyPairingCodeForQa()
    {
        ShowPairingCode("QA-TEST");
        pairingCode.SelectAll();
        if(!pairingCode.IsReadOnly||pairingCode.SelectedText!="QA-TEST"||
            pairingCodePanel.Visibility!=Visibility.Visible||!pairingCopy.IsEnabled||
            string.IsNullOrWhiteSpace(AutomationProperties.GetName(pairingCode)))
            throw new InvalidOperationException("Pairing code is not selectable or keyboard accessible.");
        ClearPairingCode();
        if(pairingCode.Text.Length!=0||pairingCodePanel.Visibility!=Visibility.Collapsed||pairingCopy.IsEnabled)
            throw new InvalidOperationException("Pairing code remained visible after cancellation.");
    }
#endif

    private async Task LinkWebDeviceAsync(Uri relay)
    {
        if(linkStop is { } existing){existing.Cancel();return;}
        if(SessionExists||closed||!UseWebConnection||webOrigin!=relay){if(!closed)pairing.Text=T("Подключение недоступно в текущем состоянии.","Connection is unavailable in the current state.");return;}
        using var stopLink=new CancellationTokenSource();
        bool linkSucceeded=false;linkStop=stopLink;pairing.Text=T("Подключаюсь к серверу…","Connecting to server…");UpdateButtons();
        try
        {
            #if OPSDOCK_CONSUMER_VALIDATION
            using var client=qaLinkClient?.Invoke()??SemanticWebAgent.NewClient();
#else
            using var client=SemanticWebAgent.NewClient();
#endif
            var binding=await PersistentDeviceClient.LinkAsync(client,relay,(prompt,token)=>Dispatcher.InvokeAsync(()=>
            {
                if(token.IsCancellationRequested||closed)return;
                pairing.Text=T("Войди на странице и вставь код ниже. Если браузер не открылся, используй ссылку.","Sign in and paste the code below. If the browser did not open, use the link.");
                ShowPairingCode(prompt.UserCode);
                verificationUri=prompt.VerificationUri;pairingAddress.Text=prompt.VerificationUri.AbsoluteUri;browserPanel.Visibility=Visibility.Visible;
                OpenPairingPage();
            }).Task,stopLink.Token);
            if(stopLink.IsCancellationRequested||closed)
            {
                try{await PersistentDeviceClient.RevokeAsync(client,binding,relay,CancellationToken.None);}catch(Exception){}
                return;
            }
            try{PersistentDeviceStore.Save(OpsDock.Infrastructure.AppPaths.DataDirectory,binding,relay);webDevice=binding;linkSucceeded=true;}
            catch
            {
                try{await PersistentDeviceClient.RevokeAsync(client,binding,relay,CancellationToken.None);}catch(Exception){}
                throw;
            }
            pairing.Text=T("Готово. Выбери окна. Если плагин ещё не добавлен, скопируй адрес для ChatGPT.","Done. Select windows. If the plugin is not installed yet, copy the ChatGPT address.");
        }
        catch(OperationCanceledException){if(!closed)pairing.Text=stopLink.IsCancellationRequested?
            T("Подключение отменено.","Link cancelled."):
            T("Сервер не ответил вовремя. Проверь интернет/VPN и повтори.","Server did not respond in time. Check your internet/VPN and try again.");}
        catch(System.Net.Http.HttpRequestException){if(!closed)pairing.Text=T("Не удалось связаться с сервером. Проверь интернет/VPN и повтори.","Could not reach the server. Check your internet/VPN and try again.");}
        catch(Exception){if(!closed)pairing.Text=T("Сервер не подтвердил подключение. Повтори попытку.","Server did not confirm connection. Try again.");}
        finally{ClearPairingCode();linkStop=null;if(linkSucceeded)webDetailsState.MarkLinkSucceeded();if(!closed)UpdateButtons();}
    }

    private async Task UnlinkWebDeviceAsync(Uri relay)
    {
        if(SessionExists||closed||linkStop is not null||webDevice is not { } binding)return;
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        linkStop=cancel;UpdateButtons();
        try
        {
            using var client=SemanticWebAgent.NewClient();
            await PersistentDeviceClient.RevokeAsync(client,binding,relay,cancel.Token);
            PersistentDeviceStore.ForgetLocal(OpsDock.Infrastructure.AppPaths.DataDirectory);webDevice=null;
            pairing.Text=T("Компьютер отвязан.","Computer unlinked.");
        }
        catch(Exception){if(!closed)pairing.Text=T("Не удалось подтвердить отвязку. Попробуй позже.","Unlink not confirmed. Try later.");}
        finally{ClearPairingCode();linkStop=null;if(!closed)UpdateButtons();}
    }

    // Triggered solely from local Start/Prepare; no network on application launch.
    private async Task StartBrowserQaAsync(Uri relay)
    {
        if(SessionExists||!BrowserQaEnabled||connectionHost is not { } host||webDevice is not { } binding)return;
        var next=new BrowserShare();connectionHost.Advance();long epoch=host.Epoch;
        Volatile.Write(ref browserShare,next);status.Text=T("Подключаю браузер…","Connecting the browser…");UpdateButtons();
        try
        {
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(next.Stop.Token))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(65));
                if(!BrowserConsumerRegistration.Ensure()){Revoke(T("Сначала настрой расширение браузера.","Set up the browser extension first."));return;} var transport=await BrowserConsumerPipe.ConnectAsync(limit.Token);
                try
                {
                    if(!ReferenceEquals(browserShare,next)||next.Stop.IsCancellationRequested||host.Epoch!=epoch)return;
                    var tabs=await BrowserConsumerSession.ListLocalAsync(transport,limit.Token);
                    if(tabs.Count==0){Revoke(T("Нет разрешённых вкладок. Разреши нужный сайт в расширении OpsDock.","No permitted tabs. Grant the site in the OpsDock extension."));return;}
                    var choice=PickConsumerBrowserTab(tabs);
                    if(choice is null||!ReferenceEquals(browserShare,next)||next.Stop.IsCancellationRequested||host.Epoch!=epoch)return;
                    next.Session=await BrowserConsumerSession.BindLocalAsync(transport,choice,limit.Token);
                }
                finally{if(next.Session is null)transport.Dispose();}
            }
            using var client=SemanticWebAgent.NewClient();
            var grant=await PersistentDeviceClient.ArmAsync(client,binding,relay,epoch,()=>host.Epoch,next.Stop.Token);
            if(!ReferenceEquals(browserShare,next)||host.Epoch!=epoch||!next.Ready)
            {
                try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,grant.AgentEndpoint);request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",grant.AgentToken);request.Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(new{op="revoke",lease=grant.Lease}),System.Text.Encoding.UTF8,"application/json");using var ignored=await client.SendAsync(request,finish.Token);}catch(Exception){}
                return;
            }
            status.Text=T("Вкладка подключена. Дай команду ChatGPT.","Browser tab connected. Ask ChatGPT.");UpdateButtons();
            await host.RunWebPairingAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,next.Stop.Token);
        }
        catch(Exception){if(ReferenceEquals(browserShare,next))Revoke(T("Браузер не подключён. Проверь расширение OpsDock.","Browser disconnected. Check the OpsDock extension."));}
        finally{if(ReferenceEquals(browserShare,next))Revoke(T("Сеанс браузера завершён.","Browser session ended."));}
    }
    private BrowserTabChoice? PickConsumerBrowserTab(IReadOnlyList<BrowserTabChoice> tabs)
    {
        var dialog=new Window{Owner=this,Title=T("Выбрать вкладку","Choose browser tab"),Width=480,Height=360,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.CanResizeWithGrip,ShowInTaskbar=false};
        var layout=new W.DockPanel{Margin=new Thickness(16)};
        var caption=new W.TextBlock{Text=T("Какой вкладкой управлять?","Which tab should OpsDock control?"),FontSize=17,Margin=new Thickness(0,0,0,12),TextWrapping=TextWrapping.Wrap};
        W.DockPanel.SetDock(caption,W.Dock.Top);layout.Children.Add(caption);
        var buttons=new W.StackPanel{Orientation=W.Orientation.Horizontal,HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        W.DockPanel.SetDock(buttons,W.Dock.Bottom);layout.Children.Add(buttons);
        var choose=new W.Button{Content=T("Выбрать","Choose"),MinWidth=100,Padding=new Thickness(12,6,12,6),IsEnabled=false};
        var cancel=new W.Button{Content=T("Отмена","Cancel"),MinWidth=90,Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0),IsCancel=true};
        buttons.Children.Add(choose);buttons.Children.Add(cancel);
        var list=new W.ListBox{ItemsSource=tabs,DisplayMemberPath="Display",SelectedIndex=-1};
        layout.Children.Add(list);dialog.Content=layout;
        list.SelectionChanged+=(_,_)=>choose.IsEnabled=list.SelectedItem is BrowserTabChoice;
        choose.Click+=(_,_)=>dialog.DialogResult=true;
        return dialog.ShowDialog()==true?list.SelectedItem as BrowserTabChoice:null;
    }

    private async Task<object> RouteBrowserQaAsync(BrowserShare s,SemanticRequest req,CancellationToken token,bool remote)
    {
        if(!ReferenceEquals(browserShare,s)||s.Stop.IsCancellationRequested||closed)return SemanticPipeEndpoint.Error("access_revoked");
        if(req.Op=="stop")
        {
            if(s.Session is { } st)await st.StopAsync(token);
            if(ReferenceEquals(browserShare,s))Revoke(T("Вкладка отключена.","Browser tab stopped."));
            return new{ok=true,status="stopped"};
        }
        if(!remote||req.WebJob is null||req.WebLease is null||s.Session is not {Current:true} session||token.IsCancellationRequested)return SemanticPipeEndpoint.Error("access_revoked");
        if(req.Op=="status")return new{ok=true,status=session.Active?"active":"armed",capability="window",frameEnabled=false,coordinateEnabled=false,scope="browser-tab"};
        if(req.Op=="start")return await session.StartAsync(token)?new{ok=true,status="active"}:SemanticPipeEndpoint.Error("denied");
        if(req.Op=="observe")return await session.ObserveAsync(token);
        if(req.Op=="action"&&req.Ref is { } reference&&req.Kind is { } kind)return await session.ActionAsync(reference,kind,req.Text,token);
        return SemanticPipeEndpoint.Error("unsupported_browser_action");
    }
    private async Task PairWebAsync(Share s,Uri relay)
    {
        if(connectionHost is not { } host || !ReferenceEquals(share,s)||s.LocalVoice)return;
        long epoch=host.Epoch;
        try
        {
            using var client=SemanticWebAgent.NewClient();
            var binding=webDevice??throw new InvalidOperationException("Device link required.");
            bool numeric=false;
#if OPSDOCK_CONSUMER_VALIDATION
            // Explicit QA opt-in for paired V27 relay only. Old endpoint behavior
            // is unchanged when off. No fallback after the new endpoint fails.
            if(s.Visual&&s.FrameEnabled&&Environment.GetEnvironmentVariable("OPSDOCK_QA_NUMERIC_READBACK_ENABLED")=="true")
                numeric=await RunNative(()=>KnownCalculatorReadback.IsSupported(s.Scope,s.Stop.Token)).WaitAsync(s.Stop.Token);
#endif
            if(!ReferenceEquals(share,s)||host.Epoch!=epoch||s.Stop.IsCancellationRequested)return;
            var grant=numeric?
                await PersistentDeviceClient.ArmVisualNumericAsync(client,binding,relay,s.CoordinateEnabled,epoch,()=>host.Epoch,s.Stop.Token):
                s.Visual?await PersistentDeviceClient.ArmVisualAsync(client,binding,relay,s.CoordinateEnabled,epoch,()=>host.Epoch,s.Stop.Token):
                await PersistentDeviceClient.ArmAsync(client,binding,relay,epoch,()=>host.Epoch,s.Stop.Token);
            if(!ReferenceEquals(share,s)||host.Epoch!=epoch||s.Stop.IsCancellationRequested)
            {
                try
                {
                    using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    using var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,grant.AgentEndpoint);
                    request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",grant.AgentToken);
                    request.Content=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(new{op="revoke",lease=grant.Lease}),System.Text.Encoding.UTF8,"application/json");
                    using var ignored=await client.SendAsync(request,finish.Token);
                }catch(Exception){}
                return;
            }
            s.NumericReadbackArmed=numeric;
            overlay?.SetReport(T("Сообщение","Message"),T("Подключено. Можно работать в ChatGPT.","Connected. You can use ChatGPT now."));
            await host.RunWebPairingAsync(grant.AgentEndpoint,grant.AgentToken,grant.Lease,s.Stop.Token);
        }
        catch(OperationCanceledException) { RevokeIf(s,T("Подключение остановлено.","Connection stopped.")); }
        catch(Exception) { RevokeIf(s,T("Не удалось подключиться. Попробуй начать новый сеанс.","Couldn't connect. Start a new session.")); }
    }

    private void OpenOverlay(Share s)
    {
        if(overlay is { } previous){overlay=null;previous.CloseFromSession();}
        overlay=new SemanticSessionOverlay(
            ()=>Revoke(T("Доступ отозван.","Access revoked.")),
            ()=>Revoke(T("Выбери другие окна или монитор.","Choose other windows or a monitor.")),
            CopyConfiguration,()=>{if(!closed&&Owner is ShellWindow shell&&overlay is {IsVisible:true} current) shell.OpenConsumerSettingsFromOverlay(current);},enabled=>SetMicrophone(s,enabled),enabled=>SetSpeech(s,enabled),
            enabled=>SetFrameEnabled(s,enabled),()=>ToggleRecording(s));
        UpdateOverlay();
        overlay.Show();
        // The user keeps the control panel visible; the overlay is independent.
    }

    private void UpdateOverlay()
    {
        if(overlay is null||share is not { } s)return;
        string label=s.Scope.Mode switch
        {
            "windows"=>T("Окна: ","Windows: ")+s.Scope.Targets.Count,
            "monitor"=>T("Монитор: ","Monitor: ")+s.Scope.Monitors.FirstOrDefault()?.Id,
            "desktop"=>T("Рабочий стол · мониторов: ","Desktop · monitors: ")+s.Scope.Monitors.Count,
            _=>T("Окно: ","Window: ")+s.Scope.Targets.FirstOrDefault()?.Title
        };
        overlay.Update(s.LocalVoice,s.Active,label,status.Text,s.MicEnabled,s.Voice?.IsModelReady==true,
            s.SpeechEnabled,!s.LocalVoice||s.Voice?.IsEnabled==true,s.FrameEnabled,s.Recording);
    }

    private void SetFrameEnabled(Share s,bool enabled)
    {
        if(!ReferenceEquals(share,s)||s.Stop.IsCancellationRequested||!s.Active||s.LocalVoice)return;
        if(s.Visual&&!s.Hybrid&&!enabled){Interlocked.Exchange(ref s.CoordinateWitness,null);Revoke(T("Показ окна остановлен; подготовь новый сеанс.","Window sharing stopped; prepare a new session."));return;}
        if(s.FrameEnabled==enabled)return;
        Interlocked.Exchange(ref s.NumericSequenceAt,0);
        Interlocked.Exchange(ref s.CoordinateWitness,null);
        s.FrameEnabled=false;
        Interlocked.Increment(ref s.FrameEpoch);
        var old=s.FrameLease;s.FrameLease=null;
        if(old is not null){old.Cancel();old.Dispose();}
        if(enabled){s.FrameLease=new();s.FrameEnabled=true;}
        status.Text=enabled?T("Показ экрана включён для выбранных окон или мониторов.","Screen sharing is on for selected windows or monitors."):
            T("Показ экрана выключен; управление работает.","Screen sharing off; control stays active.");
        UpdateButtons();
    }

    private LocalVoiceController CreateVoiceController(Share s) => new(
        level=>_ = Dispatcher.InvokeAsync(()=>{if(ReferenceEquals(share,s)&&s.LocalVoice&&s.MicEnabled)overlay?.SetLevel(level);}),
        transcript=>_ = Dispatcher.InvokeAsync(()=>{if(ReferenceEquals(share,s)&&s.LocalVoice&&s.MicEnabled)overlay?.SetTranscript(transcript);}),
        state=>_ = Dispatcher.InvokeAsync(()=>
        {
            if(!ReferenceEquals(share,s)||s.Stop.IsCancellationRequested)return;
            s.Recording=s.LocalVoice&&s.Voice?.HasPendingUtterance==true;
            status.Text=state;UpdateButtons();
        }),
        (intent,ct)=>Dispatcher.InvokeAsync(()=>HandleVoiceIntentAsync(s,intent,ct)).Task.Unwrap());

    private void EnableLocalVoice(Share s)
    {
        if(!ReferenceEquals(share,s)||!s.LocalVoice||s.Stop.IsCancellationRequested)return;
        try
        {
            s.Voice=CreateVoiceController(s);
            s.Voice.SetReportSpeech(s.SpeechEnabled);
            // Start configures speech/local model only. The mic remains muted;
            // PTT requires a second, explicit local action.
            var preferences=ConsumerAppearance.Read();
            s.Voice.SetVoice(null,preferences.VoiceRate);
            s.Voice.Start(preferences.VoiceModelPath);
            s.Voice.SetMuted(true);
            status.Text=T("Проверяю локальную модель. Микрофон пока выключен.","Checking local model. Microphone stays muted.");
        }
        catch(Exception)
        {
            s.Voice?.Dispose();s.Voice=null;
            status.Text=T("Локальный голос недоступен. Проверь модель в настройках или выбери ChatGPT.","Local voice unavailable. Check the model in settings or choose ChatGPT.");
        }
    }

    private void SetMicrophone(Share s,bool enabled)
    {
        if(!ReferenceEquals(share,s)||!s.Active||!s.LocalVoice||s.Stop.IsCancellationRequested||s.Voice is not {IsModelReady:true} voice)return;
        s.MicEnabled=enabled;
        voice.SetMuted(!enabled);
        s.MicEnabled=enabled&&!voice.IsMuted;
        if(!s.MicEnabled){s.Recording=false;overlay?.SetLevel(0);overlay?.SetTranscript("");}
        status.Text=s.MicEnabled?T("Микрофон готов. Нажми «Говорить» для записи.","Microphone ready. Select Speak to record."):
            T("Микрофон выключен.","Microphone muted.");
        UpdateButtons();
    }

    private void SetSpeech(Share s,bool enabled)
    {
        if(!ReferenceEquals(share,s)||!s.Active||s.Stop.IsCancellationRequested)return;
        if(!s.LocalVoice&&enabled&&s.Voice is null)
        {
            try
            {
                s.Voice=CreateVoiceController(s);
                s.Voice.SetVoice(null,ConsumerAppearance.Read().VoiceRate);
                s.Voice.StartSpeechOnly(); // ChatGPT audio never enters this app.
            }
            catch(Exception)
            {
                s.Voice?.Dispose();s.Voice=null;enabled=false;
                status.Text=T("Локальная озвучка недоступна.","Local speech unavailable.");
            }
        }
        s.SpeechEnabled=enabled&&s.Voice is not null;
        s.Voice?.SetReportSpeech(s.SpeechEnabled);
        UpdateButtons();
    }

    private async void ToggleRecording(Share s)
    {
        if(!ReferenceEquals(share,s)||!s.Active||!s.LocalVoice||!s.MicEnabled||
            s.Stop.IsCancellationRequested||s.Voice is not {IsModelReady:true} voice)return;
        try
        {
            if(voice.HasPendingUtterance)
            {
                s.Recording=false;UpdateButtons();
                await voice.EndPushToTalkAsync();
            }
            else
            {
                voice.BeginPushToTalk();
                s.Recording=voice.HasPendingUtterance;
                UpdateButtons();
            }
        }
        catch(Exception)
        {
            if(ReferenceEquals(share,s))
            {s.Recording=false;status.Text=T("Запись недоступна.","Recording unavailable.");UpdateButtons();}
        }
    }

    private async Task<string> HandleVoiceIntentAsync(Share s,LocalVoiceIntent intent,CancellationToken token)
    {
        if(!ReferenceEquals(share,s)||!s.Active||!s.LocalVoice||!s.MicEnabled||s.Stop.IsCancellationRequested||token.IsCancellationRequested)
            return T("Доступ выключен.","Access is off.");
        if(intent.Kind==LocalVoiceCommand.Stop)
        {
            Revoke(T("Локальный сеанс остановлен.","Local session stopped."));
            return T("Остановлено.","Stopped.");
        }
        if(intent.Kind==LocalVoiceCommand.Repeat)
            return string.IsNullOrEmpty(s.LastReport)?T("Сообщений пока нет.","No reports yet."):s.LastReport;
        if(intent.Kind==LocalVoiceCommand.Observe)
        {
            var response=await RouteAsync(new("observe"),token);
            if(!ReferenceEquals(share,s))return T("Доступ отозван.","Access revoked.");
            var result=ResponseStatus(response);
            if(result!="observed")return Finish(T("Наблюдение не удалось: ","Observation failed: ")+result);
            string items=string.Join("; ",s.Controls.Take(6).Select((c,i)=>(i+1)+": "+c.Name));
            return Finish(T("Элементов: ","Controls: ")+s.Controls.Count+". "+items+
                (s.Controls.Count>6?T(". Показаны первые шесть.",". First six shown."):""));
        }
        if(s.Busy||NativeBusy)return Finish(T("Предыдущая операция ещё выполняется.","Previous operation is still running."));
        if(s.Controls.Count==0||Stopwatch.GetElapsedTime(s.ObservedAt)>TimeSpan.FromSeconds(30))
            return Finish(T("Сначала скажи «обнови элементы».","First say refresh controls."));
        int index=intent.Index is int n?n-1:controls.SelectedIndex;
        if(index<0||index>=s.Controls.Count)
            return Finish(T("Укажи номер элемента из текущего списка.","Specify a control number from the current list."));
        var element=s.Controls[index];
        controls.SelectedIndex=index;
        if(intent.Kind==LocalVoiceCommand.Select)return Finish(T("Выбран элемент ","Selected control ")+(index+1)+": "+element.Name);
        string? kind=intent.Kind switch
        {
            LocalVoiceCommand.Invoke=>"invoke",LocalVoiceCommand.Toggle=>"toggle",LocalVoiceCommand.Expand=>"expand",
            LocalVoiceCommand.Collapse=>"collapse",LocalVoiceCommand.ScrollUp=>"scroll_up",LocalVoiceCommand.ScrollDown=>"scroll_down",
            LocalVoiceCommand.SetText=>"set_text",_=>null
        };
        if(kind is null||!element.Actions.Contains(kind,StringComparer.Ordinal))
            return Finish(T("Это действие недоступно для выбранного элемента.","That action is unavailable for the selected control."));
        var args=new Dictionary<string,string>{{"op","action"},{"kind",kind},{"ref",element.Ref}};
        if(kind=="set_text"&&intent.Text is { } text)args["text"]=text;
        var request=SemanticRequest.Parse(System.Text.Json.JsonSerializer.Serialize(args));
        if(request is null)return Finish(T("Укажи допустимый текст или команду.","Specify valid text or a command."));
        var reply=await RouteAsync(request,token);
        return Finish(T("Результат: ","Result: ")+ResponseStatus(reply)+T(". Для следующего действия обнови элементы.",". Refresh controls for the next action."));

        string Finish(string text)
        {
            PublishReport(s,T("Локальный OpsDock","Local OpsDock"),text,speak:false);
            return text;
        }
    }

    private static string ResponseStatus(object response)=>System.Text.Json.JsonSerializer.SerializeToElement(response)
        .TryGetProperty("status",out var status)?status.GetString()??"unknown":"unknown";

    private void PublishReport(Share s,string kind,string text,bool speak=true)
    {
        if(!ReferenceEquals(share,s)||s.Stop.IsCancellationRequested||!s.Active)return;
        s.LastReport=text;
        overlay?.SetReport(kind,text);
        if(speak&&s.SpeechEnabled)s.Voice?.Speak(text,report:true);
    }

    private void CopyCommand()
    {
        if (connectionHost is null || LocalMode) return;
        string tool = System.IO.Path.Combine(AppContext.BaseDirectory, "SemanticMcp", "OpsDock.SemanticMcp.exe");
        string command = $"codex mcp add opsdock-semantic -- \"{tool}\" --config \"{connectionHost.ConfigPath}\"";
        System.Windows.Clipboard.SetText(command);
        status.Text = T("Команда скопирована. Выполни один раз или запусти Connect-MCP.cmd.","Command copied. Run once or use Connect-MCP.cmd.");
    }

    private void CopyConfiguration()
    {
        if(connectionHost is null||LocalMode)return;
        string tool=System.IO.Path.Combine(AppContext.BaseDirectory,"SemanticMcp","OpsDock.SemanticMcp.exe");
        var config=new {command=tool,args=new[]{"--config",connectionHost.ConfigPath}};
        System.Windows.Clipboard.SetText(System.Text.Json.JsonSerializer.Serialize(config,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        status.Text=T("JSON локального MCP скопирован. Используй command и args в совместимом локальном клиенте.","Local MCP JSON copied. Use command and args in a compatible local client.");
        UpdateButtons();
    }

    internal bool HasRemoteShare=>Volatile.Read(ref browserShare) is {Ready:true}||Volatile.Read(ref appShare) is {Ready:true,Stop.IsCancellationRequested:false}||Volatile.Read(ref launchShare) is {Stop.IsCancellationRequested:false}||
        Volatile.Read(ref share) is {LocalVoice:false,Stop.IsCancellationRequested:false};
    internal bool ConnectionAuthorized()
    {
        var browser=Volatile.Read(ref browserShare);if(browser is not null)return browser.Ready;
        var app=Volatile.Read(ref appShare);if(app is not null)return app.Ready&&app.Current;
        var launch=Volatile.Read(ref launchShare);
        if(launch is not null)return launch.Current;
        var current=Volatile.Read(ref share);
        // Idle requests may receive explicit not-armed/idle errors; actual
        // access is gated by RouteAsync and the persistent session epoch.
        return current is null||current.LocalVoice||(!current.Stop.IsCancellationRequested&&current.Scope.IsCurrent());
    }
    internal bool ConnectionFrameEnabled()=>Volatile.Read(ref share) is {LocalVoice:false,Active:true,FrameEnabled:true,Stop.IsCancellationRequested:false};
    internal long ConnectionFrameEpoch()=>Volatile.Read(ref share) is { } current?Interlocked.Read(ref current.FrameEpoch):0;
    internal Task<object> RouteEndpointAsync(SemanticRequest req,CancellationToken token)=>RouteAsync(req,token,remote:true);

    private async Task<object> RouteAsync(SemanticRequest req, CancellationToken token,bool remote=false)
    {
        if(browserShare is { } browser) return await RouteBrowserQaAsync(browser,req,token,remote);
        if(appShare is { } app) return await RouteAppAsync(app,req,token,remote);
        if(launchShare is { } launch) return await RouteLaunchAsync(launch,req,token,remote);
        if (token.IsCancellationRequested || closed || share is not { } s || s.Stop.IsCancellationRequested)
            return req.Op=="coordinate"?CoordinateNotDispatched("access_revoked"):SemanticPipeEndpoint.Error("access_revoked");
        if (req.Op == "stop")
        {
            Revoke(T("Управление остановлено из ChatGPT.", "Control stopped from ChatGPT."));
            return new { ok = true, status = "stopped" };
        }
        if (!s.Scope.IsCurrent())
        {
            Revoke(T("Целевое окно изменилось.", "Target changed."));
            return req.Op=="coordinate"?CoordinateNotDispatched("scope_changed"):SemanticPipeEndpoint.Error("target_changed");
        }
        if (req.Op == "status") return new {ok=true,status=s.Active?"active":"armed",pending=!s.Active,busy=s.Busy,mode=s.Scope.Mode,
            assistant=s.LocalVoice?"local_voice":"chatgpt",frameEnabled=s.FrameEnabled,coordinateEnabled=s.Visual&&s.CoordinateEnabled,capability=s.Visual?"visual-window":"window",scrollAllowed=s.Active};
        if(req.Op=="start")
        {
            if(!remote||s.LocalVoice)return SemanticPipeEndpoint.Error("remote_start_not_armed");
            Interlocked.Exchange(ref s.CoordinateWitness,null);if(s.Active)return new {ok=true,status="active"};
            s.Active=true;
            status.Text=s.FrameEnabled?T("Управление включено. Кадры выбранного окна доступны по запросу.","Control active. Selected window frames available on request."):T("Удалённый сеанс включён. Показ экрана выключен.","Remote control active. Screen sharing off.");
            UpdateButtons();
            return new {ok=true,status="active"};
        }
        if(!s.Active)return req.Op=="coordinate"?CoordinateNotDispatched("access_revoked"):SemanticPipeEndpoint.Error("remote_start_required");
        if(remote&&s.LocalVoice)return req.Op=="coordinate"?CoordinateNotDispatched("access_revoked"):SemanticPipeEndpoint.Error("local_voice_only");
        if(req.Op!="frame"&&req.Op!="coordinate")Interlocked.Exchange(ref s.CoordinateWitness,null);
        // Only one immediate explicit numeric verification may consume a full
        // sequence witness; ordinary frame/observe/report/action invalidates it.
        if(req.Op!="status"&&!(req.Op=="frame"&&req.WebNumericReadback))
            Interlocked.Exchange(ref s.NumericSequenceAt,0);
        if(req.Op=="report")
        {
            if(!remote||s.LocalVoice||req.Text is null||req.Kind is null)return SemanticPipeEndpoint.Error("report_not_allowed");
            var label=req.Kind switch {"question"=>T("Вопрос","Question"),"clarification"=>T("Уточнение","Clarification"),
                "action"=>T("Действие","Action"),_=>T("Сообщение ChatGPT","ChatGPT message")};
            PublishReport(s,label,req.Text);
            return new {ok=true,status="reported"};
        }
        if (s.Busy || NativeBusy)
        {
            if(req.Op is "coordinate" or "frame")Interlocked.Exchange(ref s.CoordinateWitness,null);
            if(req.WebNumericReadback)Interlocked.Exchange(ref s.NumericSequenceAt,0);
            return req.Op=="coordinate"?CoordinateNotDispatched("busy"):SemanticPipeEndpoint.Error("busy");
        }
        if(req.Op=="coordinate")return await CoordinateAsync(s,req,token);
        if (req.Op == "observe") return await ObserveAsync(s, token);
        if(req.Op=="invoke_sequence")
        {
            if(!remote||s.LocalVoice||s.Scope.Mode!="window"||req.SequenceRefs is null)
                return SequenceReply(new("rejected",req.SequenceRefs?.Count??0,0,"unsupported"));
            return await InvokeSequenceAsync(s,req.SequenceRefs,token,req.WebJob is not null);
        }
        if(req.Op=="frame")
        {
            Interlocked.Exchange(ref s.CoordinateWitness,null);
            if(req.WebJob is not null)return await WebVisualFrameAsync(s,req,token);
            if(s.LocalVoice||!s.FrameEnabled||s.FrameLease is not { } lease)return SemanticPipeEndpoint.Error("frame_disabled");
            long epoch=Interlocked.Read(ref s.FrameEpoch);
            s.Busy=true; UpdateButtons();
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token,token,lease.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(14));
            try
            {
                var response=await SemanticFrameCapture.CaptureAsync(s.Scope,limit.Token);
                if(!ReferenceEquals(share,s)||limit.IsCancellationRequested||!s.Scope.IsCurrent()||!s.FrameEnabled||epoch!=Interlocked.Read(ref s.FrameEpoch))
                    return SemanticPipeEndpoint.Error("access_revoked");
                return response;
            }
            catch(OperationCanceledException) { return SemanticPipeEndpoint.Error("frame_interrupted"); }
            catch(Exception) { return SemanticPipeEndpoint.Error("frame_failed"); }
            finally {s.Busy=false; if(!closed) UpdateButtons();}
        }
        if (req.Op == "point")
        {
            var point = s.Controls.FirstOrDefault(c => c.Ref == req.Ref);
            if (point is null || Stopwatch.GetElapsedTime(s.ObservedAt) > TimeSpan.FromSeconds(30))
                return SemanticPipeEndpoint.Error("unknown_or_expired_control");
            // Guide only: an outline may be stale if the app moved since observation.
            ShowMarker(point);
            return new { ok = true, status = "marked_observed_position", action = false };
        }
        if (req.Op != "action" || req.Kind is null) return SemanticPipeEndpoint.Error("invalid_operation");
        var control = s.Controls.FirstOrDefault(c => c.Ref == req.Ref && c.Actions.Contains(req.Kind, StringComparer.Ordinal));
        if (control is null || Stopwatch.GetElapsedTime(s.ObservedAt) > TimeSpan.FromSeconds(30)) return SemanticPipeEndpoint.Error("unknown_or_expired_control");
        ShowMarker(control);
        return await ActAsync(s, req, token);
    }

    private async Task<object> WebVisualFrameAsync(Share s,SemanticRequest req,CancellationToken token)
    {
        bool numeric=req.WebNumericReadback;
        void Trace(string reason){if(numeric)SemanticActionQaTrace.Numeric(reason);}
        long sequenceAt=Interlocked.Exchange(ref s.NumericSequenceAt,0);
        if(numeric&&(!s.NumericReadbackArmed||sequenceAt==0||Stopwatch.GetElapsedTime(sequenceAt)>TimeSpan.FromSeconds(12)))
            {Trace("sequence_gate");return SemanticPipeEndpoint.Error("frame_disabled");}
        if(!s.Visual||s.LocalVoice||!s.Active||!s.FrameEnabled||s.FrameLease is not { } lease||
            req.WebFrameKey is not { } key||req.WebLease is not { } webLease||req.WebJob is not { } webJob||
            s.Scope.Mode!="window"||s.Scope.Targets.Count!=1)
            {Trace("scope_gate");return SemanticPipeEndpoint.Error("frame_disabled");}
        long epoch=Interlocked.Read(ref s.FrameEpoch);
        marker?.Close();marker=null;lastMarkerPoint=null;
        s.Busy=true;UpdateButtons();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token,token,lease.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(14));
        bool LeaseCurrent()=>ReferenceEquals(Volatile.Read(ref share),s)&&!limit.IsCancellationRequested&&
            !s.Stop.IsCancellationRequested&&s.Active&&s.FrameEnabled&&s.Visual&&epoch==Interlocked.Read(ref s.FrameEpoch);
        bool Current()=>LeaseCurrent()&&s.Scope.IsCurrent();
        try
        {
            NumericFrameAgreement.Observation? before=null;
            if(numeric)
            {
                before=await RunNative(()=>KnownCalculatorReadback.Read(s.Scope,LeaseCurrent,limit.Token)).WaitAsync(limit.Token);
                if(before is null||!Current()){Trace("before_missing");return SemanticPipeEndpoint.Error(Current()?"frame_disabled":"access_revoked");}
            }
            // Numeric verification never creates a coordinate-action witness.
            var captured=await SemanticFrameCapture.CaptureCoordinateAsync(s.Scope,Current,s.CoordinateEnabled&&!numeric,limit.Token);
            if(!Current()){Trace("scope_revoked");return SemanticPipeEndpoint.Error("access_revoked");}
            var result=System.Text.Json.JsonSerializer.SerializeToElement(captured.Response);
            if(!result.TryGetProperty("ok",out var ok)||!ok.GetBoolean()){Trace("capture_refused");return captured.Response;}
            var f=result.GetProperty("frame");
            var metadata=new FrameEnvelope.Metadata(f.GetProperty("frame_id").GetString()!,f.GetProperty("width").GetInt32(),f.GetProperty("height").GetInt32(),
                f.GetProperty("sourceWidth").GetInt32(),f.GetProperty("sourceHeight").GetInt32(),f.GetProperty("expiresInSeconds").GetInt32(),f.GetProperty("capturedAtUnixMs").GetInt64(),f.GetProperty("mimeType").GetString()!);
            NumericReadbackEnvelope.Envelope? numericReadback=null;
            if(numeric)
            {
                var after=await RunNative(()=>KnownCalculatorReadback.Read(s.Scope,LeaseCurrent,limit.Token)).WaitAsync(limit.Token);
                if(!Current()){Trace("scope_revoked");return SemanticPipeEndpoint.Error("access_revoked");}
                if(!NumericFrameAgreement.Match(before,after,metadata.sourceWidth,metadata.sourceHeight,captured.CapturedMonotonic,metadata.capturedAtUnixMs))
                    {Trace(after is null?"after_missing":"agreement_refused");return SemanticPipeEndpoint.Error("frame_disabled");}
                numericReadback=NumericReadbackEnvelope.Seal(key,webLease,webJob,metadata.frame_id,after!.UnixMs,after.Result);Trace("sidecar_sealed");
            }
            byte[] png=Convert.FromBase64String(f.GetProperty("data").GetString()!);
            FrameEnvelope.Reply sealedFrame;
            try
            {
                if(!Current()){Trace("scope_revoked");return SemanticPipeEndpoint.Error("access_revoked");}
                sealedFrame=FrameEnvelope.Seal(key,webLease,webJob,metadata,png);
            }
            finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(png);}
            if(!Current()||!numeric&&s.CoordinateEnabled&&(captured.Witness is null||!captured.Witness.Fresh))
                {Trace("frame_expired");return SemanticPipeEndpoint.Error("frame_expired");}
            if(numeric)
            {
                // Both encrypted products are bound to same job/frame; ordinary
                // frame parser never accepts a sidecar from any other request.
                if(numericReadback is null||Stopwatch.GetElapsedTime(captured.CapturedMonotonic)>=TimeSpan.FromSeconds(15))
                    {Trace("frame_expired");return SemanticPipeEndpoint.Error("frame_expired");}
                Trace("frame_sealed");return new FrameEnvelope.NumericReply(true,"frame",sealedFrame.frame,numericReadback);
            }
            Interlocked.Exchange(ref s.CoordinateWitness,captured.Witness);
            return sealedFrame;
        }
        catch(OperationCanceledException){Trace("interrupted");return SemanticPipeEndpoint.Error("frame_interrupted");}
        catch(Exception){Trace("exception");return SemanticPipeEndpoint.Error("frame_failed");}
        finally{s.Busy=false;if(!closed)UpdateButtons();}
    }

    private static object CoordinateNotDispatched(string reason)
    {
        if(reason is "frame_expired" or "frame_changed" or "scope_changed" or "target_unavailable" or "input_blocked" or "access_revoked" or "busy" or "invalid_request" or "unsupported_gesture")
            return new{ok=false,status="not_dispatched",reason,mustObserveAgain=true,retry=false};
        return new{ok=false,status="outcome_unknown",mustObserveAgain=true,retry=false};
    }

    private async Task<object> CoordinateAsync(Share s,SemanticRequest req,CancellationToken token)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        CoordinateQaTrace.Record("coordinate_start");
#endif
        // Consume on every attempt, including denied or stale. No reuse after await.
        var witness=Interlocked.Exchange(ref s.CoordinateWitness,null);
        if(req.Coordinate is not { } request||req.WebJob is null||req.WebLease is null||
            !s.Visual||!s.CoordinateEnabled||!s.Active||s.LocalVoice||!s.FrameEnabled||
            s.FrameLease is not { } lease||s.Scope.Mode!="window"||s.Scope.Targets.Count!=1)
            return CoordinateNotDispatched("access_revoked");
        if(witness is null)return CoordinateNotDispatched("invalid_request");
        long epoch=Interlocked.Read(ref s.FrameEpoch);
        marker?.Close();marker=null;lastMarkerPoint=null;
        s.Busy=true;UpdateButtons();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token,token,lease.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        bool Current()=>ReferenceEquals(Volatile.Read(ref share),s)&&!limit.IsCancellationRequested&&
            !s.Stop.IsCancellationRequested&&s.Active&&s.FrameEnabled&&s.CoordinateEnabled&&epoch==Interlocked.Read(ref s.FrameEpoch)&&s.Scope.IsCurrent();
        try
        {
            string outcome=await BackgroundCoordinateBackend.DispatchAsync(witness,request,Current,limit.Token,work=>RunNative(work).WaitAsync(limit.Token));
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record(outcome);
#endif
            if(!Current()&&!outcome.StartsWith("not_dispatched:",StringComparison.Ordinal))outcome="outcome_unknown";
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record(outcome);
#endif
            s.Controls=[];controls.ItemsSource=null;value.Clear();
            if(outcome is "outcome_unknown" or "partial_cancelled" or "dispatched_unverified_scope_changed" or "target_changed")
            {
#if OPSDOCK_CONSUMER_VALIDATION
                CoordinateQaTrace.Record("coordinate_revoking");
#endif
                RevokeIf(s,T("Действие не подтверждено; доступ отозван. Не повторяй автоматически.","Coordinate outcome unknown; access revoked. Do not retry."));
            }
            if(outcome.StartsWith("not_dispatched:",StringComparison.Ordinal))
            {
                string reason=outcome["not_dispatched:".Length..];
                if(reason=="scope_changed"||!s.Scope.IsCurrent())RevokeIf(s,T("Целевое окно изменилось.","Target changed."));
                else if(!closed) status.Text=T("Действие не отправлено: ","Action not dispatched: ")+reason;
                return CoordinateNotDispatched(reason);
            }
            return new{ok=outcome=="dispatched_unverified",status=outcome,mustObserveAgain=true,retry=false};
        }
        catch(Exception){
#if OPSDOCK_CONSUMER_VALIDATION
            CoordinateQaTrace.Record("coordinate_catch");
#endif
            RevokeIf(s,T("Действие прервано; не повторяй автоматически.","Coordinate action interrupted; do not retry."));return new{ok=false,status="outcome_unknown",mustObserveAgain=true,retry=false};}
        finally{s.Busy=false;if(!closed)UpdateButtons();}
    }

    private async Task<object> ObserveAsync(Share s, CancellationToken token)
    {
        s.Busy = true; UpdateButtons();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token, token);
        limit.CancelAfter(TimeSpan.FromSeconds(13));
        try
        {
            CancellationToken ct = limit.Token;
            s.Controls = await RunNative(() => s.Scope.Observe(ct)).WaitAsync(ct);
            if (!ReferenceEquals(share,s) || limit.IsCancellationRequested) return SemanticPipeEndpoint.Error("access_revoked");
            s.ObservedAt = Stopwatch.GetTimestamp();
            controls.ItemsSource = s.Controls; controls.SelectedIndex = -1;
            status.Text = T("Найдено элементов: ", "Controls found: ") + s.Controls.Count;
            return new { ok = true, status = "observed", controls = s.Controls.Select(c => new
            {
                @ref = c.Ref, name = c.Name, role = c.Role, actions = c.Actions
            }), diagnostic = s.Scope.ObservationDiagnostic, truncated = s.Scope.ObservationLimited, expiresInSeconds = 30, singleUse = true };
        }
        catch (OperationCanceledException) { RevokeIf(s, T("Наблюдение прервано. Начни новый сеанс.", "Observation interrupted. Start a new session.")); return SemanticPipeEndpoint.Error("observation_interrupted"); }
        catch (Exception) { RevokeIf(s, T("Наблюдение не удалось.", "Observation failed.")); return SemanticPipeEndpoint.Error("observation_failed"); }
        finally { s.Busy = false; if (!closed) UpdateButtons(); }
    }

    private async Task ExecuteLocalAsync()
    {
        if (share is not { Busy: false, Active:true } s || NativeBusy || controls.SelectedItem is not SemanticWindowBackend.Control c ||
            kinds.SelectedItem is not string kind || !c.Actions.Contains(kind)) return;
        var text = kind is "set_text" or MultilineTextPolicy.Kind ? value.Text : null;
        var args = new Dictionary<string, string> { ["op"] = "action", ["ref"] = c.Ref, ["kind"] = kind };
        if (text is not null) args["text"] = text;
        var req = SemanticRequest.Parse(System.Text.Json.JsonSerializer.Serialize(args));
        if (req is null) { status.Text = T("Недопустимый текст.", "Invalid text."); return; }
        ShowMarker(c);
        await ActAsync(s, req, CancellationToken.None);
    }

    private static object SequenceReply(SemanticWindowBackend.SequenceResult result) => new
    {
        ok=result.Status=="dispatched_unverified",
        status=result.Status,requested=result.Requested,dispatched=result.Dispatched,
        last_status=result.LastStatus,mustObserveAgain=true,retry=false
    };

    private async Task<object> InvokeSequenceAsync(Share s,IReadOnlyList<string> refs,CancellationToken token,bool fromWeb=false)
    {
        if(!ReferenceEquals(share,s)||!s.Active||s.Stop.IsCancellationRequested||token.IsCancellationRequested||NativeBusy)
            return SequenceReply(new("rejected",refs.Count,0,"access_revoked"));
        if(refs.Count is <1 or >SemanticRequest.MaximumSequenceSteps||s.ObservedAt==0||Stopwatch.GetElapsedTime(s.ObservedAt)>TimeSpan.FromSeconds(30)||
            refs.Any(r=>!s.Controls.Any(c=>c.Ref==r&&c.Role=="Button"&&c.Actions.Contains("invoke",StringComparer.Ordinal))))
        {
            s.Controls=[];s.ObservedAt=0;controls.ItemsSource=null;
            return SequenceReply(new("rejected",refs.Count,0,"unknown_or_expired_control"));
        }
        s.Busy=true;
        status.Text=T("Выполняю последовательность: ","Performing sequence: ")+refs.Count;
        ShowMarker(s.Controls.First(c=>c.Ref==refs[0]));
        s.Controls=[];s.ObservedAt=0;controls.ItemsSource=null;value.Clear();UpdateButtons();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token,token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var ct=limit.Token;
            var result=await RunNative(()=>s.Scope.InvokeSequence(refs,ct,
                ()=>!ct.IsCancellationRequested&&!s.Stop.IsCancellationRequested)).WaitAsync(ct);
            if(!ReferenceEquals(share,s)||limit.IsCancellationRequested)
                return SequenceReply(new("outcome_unknown",refs.Count,result.Dispatched,"access_revoked"));
            if(!s.Scope.IsCurrent())
            {
                Revoke(T("Целевое окно изменилось.","Target changed."));
                return SequenceReply(new("outcome_unknown",refs.Count,result.Dispatched,"target_changed_after_dispatch"));
            }
            if(fromWeb&&s.NumericReadbackArmed&&s.Visual&&s.FrameEnabled&&result.Status=="dispatched_unverified"&&
                result.Requested==refs.Count&&result.Dispatched==refs.Count&&!ct.IsCancellationRequested)
                Interlocked.Exchange(ref s.NumericSequenceAt,Stopwatch.GetTimestamp());
            status.Text=T("Последовательность: ","Sequence: ")+result.Dispatched+"/"+result.Requested+
                T(". Проверь результат свежим наблюдением.",". Verify with fresh observation.");
            return SequenceReply(result);
        }
        catch(OperationCanceledException)
        {
            RevokeIf(s,T("Последовательность прервана. Не повторяй автоматически.","Sequence interrupted. Do not retry automatically."));
            return SequenceReply(new("outcome_unknown",refs.Count,0,"local_timeout"));
        }
        catch(Exception)
        {
            RevokeIf(s,T("Последовательность прервана. Не повторяй автоматически.","Sequence interrupted. Do not retry automatically."));
            return SequenceReply(new("outcome_unknown",refs.Count,0,"operation_failed"));
        }
        finally{s.Busy=false;if(!closed)UpdateButtons();}
    }

    // Agent jobs have a separate 27-second bounded lifetime; leave room for
    // delivering the receipt even on a slower text provider. Stop still cancels.
    internal static TimeSpan ActionBudget(string? kind) =>
        TimeSpan.FromSeconds(kind is "set_text" or MultilineTextPolicy.Kind ? 12 : 5);

    private async Task<object> ActAsync(Share s, SemanticRequest req, CancellationToken token)
    {
        if (!ReferenceEquals(share,s) || !s.Active || s.Stop.IsCancellationRequested || token.IsCancellationRequested || NativeBusy) return SemanticPipeEndpoint.Error("access_revoked");
        s.Busy = true; status.Text=T("Выполняю действие: ","Performing action: ")+req.Kind; UpdateButtons();
        SemanticActionQaTrace.Record("local_action_start");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token, token);
        limit.CancelAfter(ActionBudget(req.Kind));
        try
        {
            CancellationToken ct = limit.Token;
            var outcome = await RunNative(() => s.Scope.Act(req.Ref!, req.Kind!, req.Text, ct,
                () => !ct.IsCancellationRequested && !s.Stop.IsCancellationRequested)).WaitAsync(ct);
            SemanticActionQaTrace.Record("local_action_result:" + outcome);
            if (!ReferenceEquals(share,s) || limit.IsCancellationRequested)
            {
                SemanticActionQaTrace.Record("local_action_cancelled");
                return SemanticPipeEndpoint.Error("outcome_unknown");
            }
            s.Controls = []; controls.ItemsSource = null; value.Clear();
            status.Text = T("Результат: ", "Result: ") + outcome + T(". Для следующего действия обнови элементы.", ". Refresh controls before the next action.");
            if (outcome is "target_changed" or "target_changed_after_dispatch" or "outcome_unknown" || !s.Scope.IsCurrent())
            {
                if(outcome is "verified" or "dispatched_unverified" or "dispatched_focus_changed")
                    outcome = "target_changed_after_dispatch";
                SemanticActionQaTrace.Record("local_action_revoking");
                Revoke(T("Результат: ", "Result: ") + outcome + T(". Доступ отозван; не повторяй действие автоматически.", ". Access revoked; do not retry automatically."));
            }
            return new { ok = outcome is "verified" or "dispatched_unverified" or "dispatched_focus_changed", status = outcome, mustObserveAgain = true };
        }
        catch (OperationCanceledException) { SemanticActionQaTrace.Record("local_action_timeout"); RevokeIf(s, T("Действие прервано; результат неизвестен. Не повторяй автоматически.", "Action interrupted; outcome unknown. Do not retry automatically.")); return SemanticPipeEndpoint.Error("outcome_unknown"); }
        catch (Exception) { SemanticActionQaTrace.Record("local_action_exception"); RevokeIf(s, T("Действие не завершилось; результат неизвестен.", "Action did not complete; outcome unknown.")); return SemanticPipeEndpoint.Error("outcome_unknown"); }
        finally { s.Busy = false; if (!closed) UpdateButtons(); }
    }

    private void ShowMarker(SemanticWindowBackend.Control c)
    {
        if(c.Width<=0||c.Height<=0)return;
        int x=c.X+c.Width/2,y=c.Y+c.Height/2;
        bool motion=ConsumerAppearance.Read().LiveBackground;
        try
        {
            if(marker is { } current)current.MoveTo(x,y,motion);
            else
            {
                var previous=lastMarkerPoint;
                bool glide=motion&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&previous.HasValue;
                var origin=glide?previous.GetValueOrDefault():(X:x,Y:y);
                var created=new SemanticPointerMarker(origin.Item1,origin.Item2);
                marker=created;
                created.Closed+=(_,_)=>{if(ReferenceEquals(marker,created))marker=null;};
                if(glide)created.Loaded+=(_,_)=>created.MoveTo(x,y,true);
                created.Show();
            }
            lastMarkerPoint=(x,y);
        }
        catch(Exception){marker=null;} // Visual-only; never input or pointer relocation.
    }

    private void RevokeIf(Share expected, string reason)
    {
        if (ReferenceEquals(share, expected)) Revoke(reason);
    }

    private void Revoke(string reason)
    {
        if(browserShare is { } browser){connectionHost?.Advance();Volatile.Write(ref browserShare,null);browser.Stop.Cancel();browser.Session?.Dispose();}
        if(appShare is { } oldApp)
        {
            connectionHost?.Advance();Volatile.Write(ref appShare,null);
            oldApp.Ready=false;oldApp.Stop.Cancel();oldApp.Session.Dispose();
            appPicker?.ShowEnded();
        }
        if(launchShare is { } oldLaunch)
        {
            connectionHost?.Advance();Volatile.Write(ref launchShare,null);
            oldLaunch.Stop.Cancel();oldLaunch.Grant.Dispose();
        }
        if (share is { } old)
        {
            connectionHost?.Advance();
            Volatile.Write(ref share,null);
            old.Active=false;old.FrameEnabled=false;Interlocked.Exchange(ref old.CoordinateWitness,null);Interlocked.Increment(ref old.FrameEpoch);
            old.Stop.Cancel(); // Any provider call already dispatched may finish; never retry it.
            if(old.FrameLease is { } lease){lease.Cancel();lease.Dispose();old.FrameLease=null;}
            old.Voice?.Stop();old.Voice?.Dispose();old.Voice=null;
            old.Controls = [];
        }
        marker?.Close(); marker = null;lastMarkerPoint=null;
        controls.ItemsSource = null; pairing.Text = ""; value.Clear();
        status.Text = reason;
        if(overlay is { } current){overlay=null;current.CloseFromSession();}
        // Preparation never hides the panel; Stop must not steal focus.
        if (!closed) UpdateButtons();
    }
}

// Display-only guide. The arrow tip follows the referenced control in physical
// screen coordinates; it neither moves the user's cursor nor dispatches input.
internal sealed class SemanticPointerMarker : Window
{
    private const int NoActivate = 0x08000000, Transparent = 0x20, ToolWindow = 0x80;
    private const uint NoActivatePos = 0x0010, NoSize = 0x0001, NoOwnerZOrder = 0x0200;
    private const double MarkerWidth = 29, MarkerHeight = 36, Tip = 5;
    private readonly DispatcherTimer expiry;
    private readonly DispatcherTimer glideTimer;
    private long started;
    private double durationMs=180;
    private double fromX,fromY,currentX,currentY,toX,toY;
    internal SemanticPointerMarker(int x, int y)
    {
        Width = MarkerWidth; Height = MarkerHeight; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowActivated = false; ShowInTaskbar = false; Focusable = false; IsHitTestVisible = false;
        Content = new W.Viewbox { Stretch = Stretch.Fill, Child = new PointerArtwork(), IsHitTestVisible = false };
        currentX=toX=x;currentY=toY=y;
        expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.7) };
        expiry.Tick += (_, _) => Close();
        glideTimer=new DispatcherTimer(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
        glideTimer.Tick+=(_,_)=>GlideTick();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(hwnd, -20, (nint)(GetWindowLongPtr(hwnd, -20).ToInt64() | NoActivate | Transparent | ToolWindow));
            // Determine DPI on the target monitor instead of the owner monitor.
            // In particular, negative origins must not be interpreted as DIPs.
            _ = SetWindowPos(hwnd, new(-1), x, y, 0, 0, NoActivatePos | NoSize | NoOwnerZOrder);
            Place(hwnd, x, y);
        };
        Loaded += (_, _) =>
        {
            // WPF's initial layout may adjust HWND dimensions during a DPI
            // transition. Restore the exact physical anchor after layout.
            Place(new WindowInteropHelper(this).Handle, x, y);
            expiry.Start();
        };
        Closed += (_, _) => {expiry.Stop();glideTimer.Stop();};
    }

    internal void MoveTo(int x,int y,bool animate)
    {
        if(!IsLoaded)return;
        expiry.Stop();expiry.Start();
        if(glideTimer.IsEnabled&&toX==x&&toY==y&&animate&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)return;
        toX=x;toY=y;
        if(!animate||!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast)
        {
            glideTimer.Stop();currentX=x;currentY=y;
            Place(new WindowInteropHelper(this).Handle,x,y);return;
        }
        fromX=currentX;fromY=currentY;started=Stopwatch.GetTimestamp();
        double dx=toX-fromX,dy=toY-fromY;
        durationMs=Math.Clamp(105+Math.Sqrt(dx*dx+dy*dy)*.20,105,235);
        glideTimer.Start();
    }
#if OPSDOCK_CONSUMER_VALIDATION
    internal bool IsGlidingForQa=>glideTimer.IsEnabled;
    internal (int X,int Y) TipForQa=>((int)Math.Round(currentX),(int)Math.Round(currentY));
#endif
    private void GlideTick()
    {
        double t=Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds/durationMs,0,1);
        // Ease out from the last rendered physical position, not WPF logical coordinates.
        double eased=t*t*(3-2*t);
        currentX=fromX+(toX-fromX)*eased;currentY=fromY+(toY-fromY)*eased;
        if(!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast)t=1;
        if(t>=1){currentX=toX;currentY=toY;glideTimer.Stop();}
        Place(new WindowInteropHelper(this).Handle,(int)Math.Round(currentX),(int)Math.Round(currentY));
    }

    private static void Place(nint hwnd, int x, int y)
    {
        uint dpi=GetDpiForWindow(hwnd);
        Apply(dpi);
        uint updated=GetDpiForWindow(hwnd);
        if(updated!=dpi)Apply(updated); // Per-monitor DPI transition, including negative origins.
        void Apply(uint physicalDpi)
        {
            var scale=physicalDpi is >=96 and <=768?physicalDpi/96d:1d;
            int Px(double dip)=>(int)Math.Round(dip*scale);
            _=SetWindowPos(hwnd,new(-1),x-Px(Tip),y-Px(Tip),Px(MarkerWidth),Px(MarkerHeight),
                NoActivatePos|NoOwnerZOrder);
        }
    }

    // Translucent render-only glass cursor. The exact physical tip is still (Tip,Tip).
    // No glow ring, hit-test target, additional windows or backdrop blur.
    private sealed class PointerArtwork : FrameworkElement
    {
        private static readonly Geometry Silhouette = Geometry.Parse(
            "M 5,5 C 5.35,5 5.65,5.17 5.95,5.4 L 21.3,17.1 Q 22.1,17.75 21.55,18.55 Q 21.25,18.95 20.35,18.95 L 13.35,19.35 Q 12.45,19.5 11.85,20.15 L 7.1,24.5 Q 6.3,25.2 5.55,24.5 Q 5,24.1 5,23.2 Z");
        private static readonly DependencyProperty LightThemeProperty=DependencyProperty.Register(
            "LightTheme",typeof(bool),typeof(PointerArtwork),
            new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
        internal PointerArtwork()
        {
            Width=MarkerWidth;Height=MarkerHeight;
            IsHitTestVisible=false;Focusable=false;
            // ThemeManager publishes the resolved theme (including System);
            // dynamic resource invalidates rendering when the theme changes.
            SetResourceReference(LightThemeProperty,"ConsumerLightWaves");
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            bool high=SystemParameters.HighContrast;
            System.Windows.Media.Pen Outline(System.Windows.Media.Brush brush,double width)=>
                new(brush,width){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            if(high)
            {
                dc.DrawGeometry(System.Windows.SystemColors.HighlightBrush,
                    Outline(System.Windows.SystemColors.WindowTextBrush,2.2),Silhouette);
                dc.DrawGeometry(null,Outline(System.Windows.SystemColors.WindowBrush,1.0),Silhouette);
                return;
            }

            // Neutral, restrained cursor independent of seasonal/accent colors.
            bool light=GetValue(LightThemeProperty) is true;
            var fill=new LinearGradientBrush(light?System.Windows.Media.Color.FromArgb(248,255,255,255):System.Windows.Media.Color.FromArgb(248,76,80,87),light?System.Windows.Media.Color.FromArgb(238,236,241,246):System.Windows.Media.Color.FromArgb(238,32,35,41),new System.Windows.Point(.1,0),new System.Windows.Point(.9,1));
            var edge=new SolidColorBrush(light?System.Windows.Media.Color.FromArgb(240,26,30,36):System.Windows.Media.Color.FromArgb(240,245,248,255));
            var shadow=new SolidColorBrush(System.Windows.Media.Color.FromArgb(35,0,0,0));
            dc.PushTransform(new TranslateTransform(.45,.7));
            dc.DrawGeometry(shadow,Outline(shadow,1),Silhouette);
            dc.Pop();
            dc.DrawGeometry(fill,Outline(edge,1.0),Silhouette);
            dc.PushClip(Silhouette);
            dc.DrawGeometry(null,Outline(new SolidColorBrush(System.Windows.Media.Color.FromArgb(light?(byte)180:(byte)110,255,255,255)),.65),Geometry.Parse("M 6.3,7.3 Q 10,10 18.8,16.9"));
            dc.Pop();
        }
#if OPSDOCK_CONSUMER_VALIDATION
        internal static void VerifyGeometry()
        {
            if(Silhouette.Bounds.Left!=Tip||Silhouette.Bounds.Top!=Tip||
                Silhouette.Bounds.Right>MarkerWidth-5||Silhouette.Bounds.Bottom>MarkerHeight-5||
                Silhouette.Bounds.Bottom>25.5||Silhouette.Bounds.Width>18.5||Silhouette.Bounds.Height>21||Silhouette.FillContains(new System.Windows.Point(16.5,27.5))||
                !Silhouette.FillContains(new System.Windows.Point(10,13)))
                throw new InvalidOperationException("Pointer geometry or physical anchor changed.");
        }
#endif
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal static void VerifyArtworkForQa()=>PointerArtwork.VerifyGeometry();
#endif

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}



public partial class ShellWindow
{
    private SemanticControlWindow? semanticPanel;
    private SemanticConnectionHost? semanticConnection;

    private void InitializeSemanticConnection()
    {
        if(semanticConnection is not null)return;
        try {semanticConnection=new SemanticConnectionHost(Dispatcher);}
        catch(Exception) { /* Local voice remains available; setup explains the failure. */ }
    }
#if OPSDOCK_CONSUMER_VALIDATION
    internal async Task VerifyStartupIdleForQaAsync()
    {
        if(semanticConnection is null||semanticPanel is not null)
            throw new InvalidOperationException("Persistent MCP host was not initialized before panel entry.");
        foreach(var op in new[]{"status","start"})
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",semanticConnection.PipeName,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            var bytes=System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new{op})+"\n");
            await pipe.WriteAsync(bytes,timeout.Token);
            var line=await SemanticPipeEndpoint.ReadLineAsync(pipe,SemanticPipeEndpoint.MaximumResponse,timeout.Token);
            using var json=System.Text.Json.JsonDocument.Parse(line??throw new InvalidOperationException("Idle status missing."));
            var result=json.RootElement;
            if(op=="status"&&(!result.GetProperty("ok").GetBoolean()||result.GetProperty("status").GetString()!="idle")||
               op=="start"&&result.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException("Startup persistent connection was not idle or granted control.");
        }
    }
#endif
    internal void CloseSemanticControlForExit()=>semanticPanel?.ClosePermanently();
    private void DisposeSemanticConnection()
    {
        if(semanticConnection is { } connection)
        {semanticConnection=null;_=connection.DisposeAsync();}
    }
    private void SemanticControl_Click(object sender,RoutedEventArgs e)=>OpenSemanticControl(localVoice:false);
    private void LocalVoiceControl_Click(object sender,RoutedEventArgs e)=>OpenSemanticControl(localVoice:true);
    internal void OpenSemanticControl(bool localVoice=false)
    {
        if(semanticPanel is { } existing)
        {
            // Switching modes is a local action: never carry its prior grant.
            if(existing.LocalMode==localVoice){existing.Show();if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;existing.Activate();return;}
            existing.ClosePermanently();
        }
        InitializeSemanticConnection();
        var panel=new SemanticControlWindow(this,semanticConnection,localVoice);
        semanticPanel=panel;
        panel.Closed+=(_,_)=>{if(ReferenceEquals(semanticPanel,panel))semanticPanel=null;};
        panel.Show();
    }
}
