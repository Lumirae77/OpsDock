using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using OpsDock.AgentBridge.Diagnostics;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.AgentBridge.Processes;
using OpsDock.AgentBridge.Upstream;
using OpsDock.Analytics;
using OpsDock.App.Services;
using OpsDock.App.ViewModels;
using OpsDock.Core.Activity;
using OpsDock.Core.Agent;
using OpsDock.Core.Settings;
using OpsDock.Infrastructure;
using OpsDock.Infrastructure.Logging;
using OpsDock.Infrastructure.Windows;
using OpsDock.Storage;
using OpsDock.Storage.Backup;
using OpsDock.Storage.Repositories;
using OpsDock.Storage.Schema;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace OpsDock.App;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\OpsDock.RC6.ScreenView";
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private bool _allowShutdown, _consumerQuitPending;
    private bool _minimizeToTray = true;
    private ServiceProvider? _services;
    private ShellWindow? _shellWindow;
    private StartupPultHost? _startupPult;
    private bool _startPult;
    private bool _exitStarted;
    private Forms.NotifyIcon? _trayIcon;
    private Drawing.Icon? _originalTrayIcon;
    private IntPtr _originalTrayHandle;
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] data, uint length, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool icon,
        uint version, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(IntPtr icon);
    private Forms.ContextMenuStrip? _trayMenu;

    protected override async void OnStartup(StartupEventArgs e)
    {
        CursorPreviewRendering.BeforeStartup(e.Args);
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // A separate QA entry point for the new module. No normal profile,
        // database, tray, Desktop Commander or existing instance is opened.
        if (e.Args is ["--semantic-qa"])
        {
            // The profile-free module test also needs the consumer palette and chrome.
            ConsumerAppearance.Default.Apply(this,new ThemeManager(new WindowsThemeProvider(new WindowsRegistrySettingsReader())));
            var owner = new Window
            {
                Title = "OpsDock — QA", Width = 320, Height = 110,
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = "Изолированное окно проверки UI Automation",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18)
                },
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            owner.Show();
            var panel = new SemanticControlWindow(owner);
            panel.Closed += (_, _) => Shutdown();
            panel.Show();
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] is "--opsdock-scroll-status" or "--opsdock-scroll")
        {
            Shutdown(await QaScrollBroker.RunCliAsync(e.Args));
            return;
        }
        if (e.Args is ["--opsdock-send-one-click", var pipeName])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(66));
            var outcome = await BoundScreenCommandPipe.SendFromStandardInputAsync(pipeName, Console.OpenStandardInput(), timeout.Token);
            Shutdown((int)outcome);
            return;
        }
#if OPSDOCK_CONSUMER_VALIDATION
        if (e.Args is ["--verify-consumer-payload"])
        {
            try { Shutdown(await ScreenBridgePreview.VerifyReuseAsync()); }
            catch { Shutdown(100); }
            return;
        }
#endif
#if !OPSDOCK_CONSUMER
        if (e.Args is ["--verify-screen-companion", var node, var worker])
        {
            try { Shutdown(await CompanionRelayCheck.RunAsync(node, worker)); }
            catch { Shutdown(100); }
            return;
        }
        if (e.Args is ["--verify-preview-reuse"])
        {
            try { Shutdown(await ScreenBridgePreview.VerifyReuseAsync()); }
            catch { Shutdown(100); }
            return;
        }
        if (e.Args is ["--verify-preview-bridge"])
        {
            try { Shutdown(await ScreenBridgePreview.VerifyAsync()); }
            catch { Shutdown(100); }
            return;
        }
        if (e.Args is ["--verify-screen-relay"])
        {
            try { Shutdown(await LoopbackFrameCheck.RunAsync()); }
            catch { Shutdown(100); }
            return;
        }

#endif
        try
        {
            bool isolatedBridge = !ConsumerBuild.Enabled && e.Args is ["--open-screen-bridge-preview"];
            string instanceName = isolatedBridge ? MutexName + ".BridgePreview" : MutexName;
#if OPSDOCK_CONSUMER_VALIDATION
            if (ConsumerBuild.Enabled && (e.Args is ["--verify-consumer-appearance"] or ["--verify-consumer-performance"] or ["--verify-consumer-intro"] or ["--verify-consumer-panels"]) &&
                Environment.GetEnvironmentVariable("OPSDOCK_DATA_HOME") is { Length: > 0 } appearanceTestHome &&
                System.IO.Path.IsPathFullyQualified(appearanceTestHome))
            {
                instanceName = MutexName + ".ConsumerAppearanceQA."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(appearanceTestHome))))[..16];
                if (e.Args is ["--verify-consumer-intro"]) _startupQaAgent = new StartupQaAgent();
            }
#endif
            _singleInstanceMutex = new Mutex(initiallyOwned: true, instanceName, out _ownsMutex);
            if (!_ownsMutex)
            {
                if(e.Args is not [StartupRegistration.Argument]) System.Windows.MessageBox.Show("OpsDock уже запущен. Проверьте значок приложения в системном трее.",
                    "OpsDock", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            if (!ConsumerBuild.Enabled) AgentLauncherProvisioner.Ensure(AppPaths.LauncherPath);
            _services = ConfigureServices();
            CursorPreviewRendering.Milestone("schema:start");
            await _services.GetRequiredService<SchemaMigrator>().MigrateAsync();
            CursorPreviewRendering.Milestone("schema:done");
            CursorPreviewRendering.Milestone("settings-import:start");
            await _services.GetRequiredService<LegacySettingsImporter>().ImportIfNeededAsync();
            CursorPreviewRendering.Milestone("settings-import:done");

            CursorPreviewRendering.Milestone("settings-read:start");
            var settings = await _services.GetRequiredService<ISettingsRepository>().GetAsync();
            CursorPreviewRendering.Milestone("settings-read:done");
            _minimizeToTray = settings.MinimizeToTray;
            if (ConsumerBuild.Enabled)
            {
                ConsumerAppearance.Read().Apply(this, _services.GetRequiredService<ThemeManager>());
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnConsumerSystemPreferenceChanged;
            }
            else _services.GetRequiredService<ThemeManager>().Apply(this, settings.Theme, settings.AccentColor, settings.UseSystemAccent);
            _shellWindow = _services.GetRequiredService<ShellWindow>();
            _shellWindow.Width = settings.WindowWidth;
            _shellWindow.Height = settings.WindowHeight;
            _services.GetRequiredService<SettingsViewModel>().SettingsSaved += (_, saved) => _minimizeToTray = saved.MinimizeToTray;
            _shellWindow.Closing += OnShellWindowClosing;
            CursorPreviewRendering.Milestone("tray:start");
            InitializeTrayIcon();
            CursorPreviewRendering.Milestone("tray:done");
            CursorPreviewRendering.Trace(_shellWindow);
            if(e.Args is [StartupRegistration.Argument]&&ConsumerBuild.Enabled) _shellWindow.ShowActivated=false;
            if(Environment.GetEnvironmentVariable("OPSDOCK_START_MINIMIZED")=="1")
            {
                _shellWindow.ShowActivated=false;
                _shellWindow.WindowState=System.Windows.WindowState.Minimized;
            }
            CursorPreviewRendering.Milestone("window-show:start");
            _shellWindow.Show();
            CursorPreviewRendering.Milestone("window-show:done");
#if OPSDOCK_CONSUMER_VALIDATION
            if (instanceName.EndsWith(".ConsumerAppearanceQA", StringComparison.Ordinal))
            {
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await Task.Delay(500);
                        if (e.Args is ["--verify-consumer-intro"])
                        {
                            await VerifyConsumerIntroAsync(_shellWindow);
                            _allowShutdown = true;
                            Shutdown();
                            return;
                        }
                        if (e.Args is ["--verify-consumer-panels"])
                        {
                            await VerifyConsumerPanelsAsync(_shellWindow);
                            _allowShutdown = true;
                            Shutdown();
                            return;
                        }
                        if (e.Args is ["--verify-consumer-performance"])
                        {
                            await VerifyConsumerPerformanceAsync(_shellWindow);
                            _allowShutdown = true;
                            Shutdown();
                            return;
                        }
                        var appearanceHome = _shellWindow.FindName("ConsumerHome") as FrameworkElement;
                        for (int wait = 0; wait < 50 && appearanceHome?.IsVisible != true; wait++) await Task.Delay(100);
                        if (appearanceHome?.IsVisible != true)
                            throw new InvalidOperationException("Consumer home was not ready for the appearance check.");
                        if (_shellWindow.Content is not FrameworkElement surface)
                            throw new InvalidOperationException("No consumer visual");
                        surface.UpdateLayout();
                        var face = (System.Windows.Media.FontFamily)Resources["ConsumerSmallFont"];
                        if (!new System.Windows.Media.Typeface(face, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                            .TryGetGlyphTypeface(out var glyph) || !glyph.CharacterToGlyphMap.ContainsKey(1046) ||
                            !glyph.FontUri.ToString().Contains("nunito-regular.ttf", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Bundled Nunito did not resolve");
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight),
                            96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(surface);
                        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using (var stream = System.IO.File.Create(System.IO.Path.Combine(AppPaths.DataDirectory, "appearance-qa.png")))
                            png.Save(stream);
                        _allowShutdown = true;
                        Shutdown();
                    }
                    catch (Exception ex)
                    {
                        System.IO.File.WriteAllText(System.IO.Path.Combine(AppPaths.DataDirectory, "appearance-qa-error.txt"), ex.ToString());
                        _allowShutdown = true;
                        Shutdown(1);
                    }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
#endif
            _startPult = !ConsumerBuild.Enabled && e.Args.Length == 0;
            CursorPreviewRendering.Milestone("bridge-start:start");
            ResumePultAfterScreenView();
            CursorPreviewRendering.Milestone("bridge-start:done");
            if (!ConsumerBuild.Enabled && e.Args.SequenceEqual(new[] { "--requests" })) _shellWindow.ShowWindowsActions();
            if (isolatedBridge) _ = Dispatcher.InvokeAsync(() => _shellWindow?.ShowScreenView());
        }
        catch (Exception exception)
        {
            if (_services?.GetService<LocalLogService>() is { } log)
            {
                try
                {
                    await log.WriteAsync(LocalLogLevel.Error, "startup.failed", new Dictionary<string, object?>
                    {
                        ["exceptionType"] = exception.GetType().Name
                    });
                }
                catch
                {
                    // Startup failure must still shut down if the local logger is unavailable.
                }
            }

            System.Windows.MessageBox.Show("Не удалось запустить OpsDock. Подробности сохранены в локальном журнале, если он доступен.",
                "OpsDock", MessageBoxButton.OK, MessageBoxImage.Error);
            _allowShutdown = true;
            Shutdown(-1);
        }
    }

    internal IAgentController? ConsumerAgent =>
#if OPSDOCK_CONSUMER_VALIDATION
        _startupQaAgent ??
#endif
        _services?.GetService<IAgentController>();

    internal string ConsumerSystemAccent() =>
        _services?.GetService<WindowsThemeProvider>()?.GetCurrentTheme().AccentColor ?? "#38BDF8";

    internal bool SaveConsumerAppearance(ConsumerAppearance value)
    {
        if (_services?.GetService<ThemeManager>() is not { } themes || !value.TrySave()) return false;
        value.Apply(this, themes);
        RefreshConsumerIcon();
        return true;
    }

    private void OnConsumerSystemPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs args)
    {
        if (_exitStarted) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            var current = ConsumerAppearance.Read();
            if (_services?.GetService<ThemeManager>() is { } themes)
            {
                current.Apply(this, themes);
                RefreshConsumerIcon();
            }
        });
    }

    internal bool ConsumerPultEnabled => ConsumerBuild.Enabled && _startupPult is not null;

    internal bool SetConsumerPult(bool enable)
    {
        if (!ConsumerBuild.Enabled || (enable && (_allowShutdown || _exitStarted))) return false;
        if (!enable)
        {
            _startPult = false;
            _startupPult?.Dispose();
            _startupPult = null;
            return true;
        }
        try
        {
            _startupPult ??= new StartupPultHost();
            _startPult = true;
            return true;
        }
        catch
        {
            _startPult = false;
            _startupPult = null;
            return false;
        }
    }

    internal bool TryPausePultForScreenView()
    {
        if (_startupPult is { CanSuspend: false }) return false;
        _startupPult?.Dispose();
        _startupPult = null;
        return true;
    }

    internal void ResumePultAfterScreenView()
    {
        if (_startPult && !_allowShutdown && !_exitStarted && _startupPult is null)
            _startupPult = new StartupPultHost();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exitStarted = true;
        _consumerIconTimer?.Stop();
        ScreenBridgePreview.ShutdownPersistent();
        if (ConsumerBuild.Enabled) Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnConsumerSystemPreferenceChanged;
        _startupPult?.Dispose();
        _startupPult = null;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _originalTrayIcon?.Dispose();
        _originalTrayIcon = null;
        if (_originalTrayHandle != IntPtr.Zero)
        {
            DestroyIcon(_originalTrayHandle);
            _originalTrayHandle = IntPtr.Zero;
        }
        _trayMenu?.Dispose();
        _trayMenu = null;
        _services?.Dispose();
        _services = null;

        if (_ownsMutex && _singleInstanceMutex is not null)
        {
            _singleInstanceMutex.ReleaseMutex();
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    private ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new SqliteConnectionFactory(AppPaths.DatabasePath));
        services.AddSingleton(provider => new SchemaMigrator(provider.GetRequiredService<SqliteConnectionFactory>()));
        services.AddSingleton<IOperationRepository, SqliteOperationRepository>();
        services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
        services.AddSingleton<SqliteSessionRepository>();
        services.AddSingleton<SqliteDiagnosticRepository>();
        services.AddSingleton<SqliteBackupService>();
        services.AddSingleton<IImportStore, SqliteImportStore>();

        services.AddSingleton(_ => CommanderPaths.FromEnvironment());
        services.AddSingleton<CommanderConfigReader>();
        services.AddSingleton<ToolHistoryReader>();
        services.AddSingleton<ToolHistoryImporter>();

        services.AddSingleton<IPowerShellRunner, PowerShellRunner>();
        services.AddSingleton<IAgentProcessDetector, AgentProcessDetector>();
        services.AddSingleton<IAgentController>(provider => new AgentController(
            provider.GetRequiredService<IAgentProcessDetector>(),
            provider.GetRequiredService<IPowerShellRunner>(),
            AppPaths.LauncherPath));
        services.AddSingleton<AgentDiagnosticsService>(provider => new AgentDiagnosticsService(
            provider.GetRequiredService<IAgentProcessDetector>(),
            provider.GetRequiredService<IPowerShellRunner>(),
            provider.GetRequiredService<CommanderPaths>(),
            AppPaths.LauncherPath,
            AppPaths.AgentLogPath));

        services.AddSingleton<UsageAggregator>();
        services.AddSingleton<ActivityTimelineService>();
        services.AddSingleton<PopularToolsService>();

        services.AddSingleton<IWindowsSettingsReader, WindowsRegistrySettingsReader>();
        services.AddSingleton<WindowsThemeProvider>();
        services.AddSingleton<IAutostartRegistry, WindowsAutostartRegistry>();
        services.AddSingleton<AutostartService>(provider => new AutostartService(
            provider.GetRequiredService<IAutostartRegistry>(),
            Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName
                ?? throw new InvalidOperationException("The current executable path could not be resolved.")));

        services.AddSingleton(_ => new LocalLogService(AppPaths.LogDirectory));
        services.AddSingleton<ConsumerUsageService>();
        services.AddSingleton<IDashboardService, DashboardService>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ActivityViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<ThemeManager>();
        services.AddSingleton(provider => new LegacySettingsImporter(
            provider.GetRequiredService<ISettingsRepository>(),
            provider.GetRequiredService<WindowsThemeProvider>(),
            Path.Combine(AppPaths.RootDirectory, "Settings.json")));
#if OPSDOCK_CONSUMER_VALIDATION
        if (_startupQaAgent is { } fake) services.AddSingleton<IAgentController>(fake);
#endif
        services.AddSingleton<ShellWindow>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private System.Windows.Threading.DispatcherTimer? _consumerIconTimer;
    private ConsumerIconState _consumerShareState = ConsumerIconState.Waiting;
    private DateOnly _lastConsumerSeasonDay;

    private void StartConsumerStatus()
    {
        if (!ConsumerBuild.Enabled) return;
        _lastConsumerSeasonDay = DateOnly.FromDateTime(DateTime.Today);
        _consumerIconTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _consumerIconTimer.Tick += (_, _) =>
        {
            var day = DateOnly.FromDateTime(DateTime.Today);
            if (day == _lastConsumerSeasonDay || _exitStarted) return;
            _lastConsumerSeasonDay = day;
            if(_services?.GetService<ThemeManager>() is { } themes)
            {
                ConsumerAppearance.Read().ApplySeason(this,DateTime.Today,themes);
                RefreshConsumerIcon();
            }
        };
        _consumerIconTimer.Start();
        RefreshConsumerIcon();
    }

    internal void ConsumerShareState(ConsumerIconState value)
    {
        if (!ConsumerBuild.Enabled) return;
        _consumerShareState = value;
        RefreshConsumerIcon();
    }

    private void RefreshConsumerIcon()
    {
        if (!ConsumerBuild.Enabled || _exitStarted || _trayIcon is null) return;
        var iconState = ConsumerStatusIcon.Resolve(_consumerShareState, _startupPult?.IsBusy == true, AgentStatus.Unknown);
        _trayIcon.Text = "OpsDock · " + (iconState == ConsumerIconState.Waiting ? ConsumerAppearance.Tr("локальный MCP · готов", "local MCP ready") : ConsumerStatusIcon.Describe(iconState));
    }

    private void InitializeTrayIcon()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("Открыть OpsDock");
        openItem.Click += (_, _) => RestoreWindow();
        var exitItem = new Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitApplication();
        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);
        if (ConsumerBuild.Enabled)
        {
            ConfigureConsumerTrayMenu();
            _trayMenu.Opening += (_, _) => ConfigureConsumerTrayMenu();
            ConsumerTrayRenderer.AttachMotion(_trayMenu);
        }

        if (ConsumerBuild.Enabled)
        {
            using var stream = typeof(App).Assembly.GetManifestResourceStream("OpsDock.App.TrayOriginal.png");
            if (stream is not null)
            {
                using var buffer = new System.IO.MemoryStream();
                stream.CopyTo(buffer);
                byte[] png = buffer.ToArray();
                _originalTrayHandle = CreateIconFromResourceEx(png, (uint)png.Length, true, 0x30000, 32, 32, 0);
                if (_originalTrayHandle != IntPtr.Zero) _originalTrayIcon = Drawing.Icon.FromHandle(_originalTrayHandle);
            }
        }
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _originalTrayIcon ?? Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application,
            Text = ConsumerBuild.Enabled ? "OpsDock" : "OpsDock — Desktop Commander Remote",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreWindow();
        if (ConsumerBuild.Enabled && _shellWindow is not null)
        {
            var taskbar = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(
                "pack://application:,,,/OpsDock.App;component/Assets/OpsDock.Taskbar.ico", UriKind.Absolute));
            taskbar.Freeze();
            _shellWindow.Icon = taskbar;
        }
        StartConsumerStatus();
    }

    private void ConfigureConsumerTrayMenu()
    {
        if (_trayMenu is null) return;
        while (_trayMenu.Items.Count > 0)
        {
            var previous = _trayMenu.Items[0];
            _trayMenu.Items.RemoveAt(0);
            previous.Image?.Dispose();
            previous.Dispose();
        }
        var renderer = new ConsumerTrayRenderer();
        bool highContrast = System.Windows.SystemParameters.HighContrast;
        var foreground = highContrast ? Drawing.SystemColors.MenuText : renderer.TextColor;
        _trayMenu.Renderer = highContrast ? new Forms.ToolStripSystemRenderer() : renderer;
        _trayMenu.ShowImageMargin = true;
        _trayMenu.ShowCheckMargin = false;
        _trayMenu.Padding = highContrast ? new Forms.Padding(5) : new Forms.Padding(9,7,9,9);
        _trayMenu.ImageScalingSize = new Drawing.Size(19,19);
        _trayMenu.BackColor = highContrast ? Drawing.SystemColors.Menu : renderer.SurfaceColor;
        _trayMenu.ForeColor = foreground;
        _trayMenu.DropShadowEnabled = true;
        if (!highContrast)
        {
            _trayMenu.Items.Add(new Forms.ToolStripLabel("OpsDock") { Name = "TrayHeading",
                Padding = new Forms.Padding(14,6,14,6), TextAlign = Drawing.ContentAlignment.MiddleLeft });
        }
        void Add(string ru, string en, string glyph, Action action)
        {
            var item = new Forms.ToolStripMenuItem(ConsumerAppearance.Tr(ru, en))
            {
                Padding = highContrast ? new Forms.Padding(9,5,9,5) : new Forms.Padding(17,7,26,7),
                Image = ConsumerTrayRenderer.FluentGlyph(glyph, foreground),
                ForeColor = foreground
            };
            item.Click += (_, _) => action();
            _trayMenu.Items.Add(item);
        }
        Add("Открыть OpsDock", "Open OpsDock", "\uE80F", RestoreWindow);
        Add("Управление через ChatGPT", "Control with ChatGPT", "\uE7F4", () => { RestoreWindow(); _shellWindow?.OpenSemanticControl(); });
        Add("Локальное голосовое управление", "Local voice control", "\uE720", () => { RestoreWindow(); _shellWindow?.OpenSemanticControl(localVoice:true); });
        Add("Настройки", "Settings", "\uE713", () => { RestoreWindow(); _shellWindow?.OpenConsumerSettings(); });
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        Add("Выход", "Quit", "\uE8BB", CloseConsumerApplication);
        _trayMenu.Items[_trayMenu.Items.Count - 1].Name = "TrayQuit";
    }

    internal void CloseConsumerApplication()
    {
        if(_consumerQuitPending||_allowShutdown||_exitStarted)return;
        _consumerQuitPending=true;
        try
        {
            var visible=Windows.OfType<Window>().Where(w=>w.IsVisible&&w.WindowState!=WindowState.Minimized).ToArray();
            Window? owner=visible.OfType<SemanticSessionOverlay>().FirstOrDefault();
            owner??=visible.OfType<SemanticControlWindow>().FirstOrDefault();
            if(owner is null&&_shellWindow is {IsVisible:true,WindowState:not WindowState.Minimized} shell)owner=shell;
            if(ConsumerDialogs.Confirm(owner, ConsumerAppearance.Tr("Выйти из OpsDock?","Quit OpsDock?"),
                ConsumerAppearance.Tr("Показ и подключение к ассистенту остановятся.","Screen sharing and the assistant connection will stop."),
                ConsumerAppearance.Tr("Выйти","Quit"),topmost:true))ExitApplication();
        }
        finally{_consumerQuitPending=false;}
    }

    private void OnShellWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowShutdown) return;
        if (ConsumerBuild.Enabled && sender is ShellWindow consumer)
        {
            e.Cancel = true;
            ConsumerMotion.ExitWindow(consumer, () =>
            {
                if (_minimizeToTray) consumer.Hide();
                else ExitApplication();
            });
            return;
        }
        if (_minimizeToTray)
        {
            e.Cancel = true;
            _shellWindow?.Hide();
            return;
        }

        e.Cancel = true;
        ExitApplication();
    }

    private void RestoreWindow()
    {
        if (_shellWindow is null) return;
        if (!_shellWindow.IsVisible) _shellWindow.Show();
        if (_shellWindow.WindowState == WindowState.Minimized) _shellWindow.WindowState = WindowState.Normal;
        _shellWindow.Activate();
    }

    private void ExitApplication()
    {
        _allowShutdown = true;
        if (_shellWindow is not null){_shellWindow.CloseSemanticControlForExit();_shellWindow.Close();}
        Shutdown();
    }
}
