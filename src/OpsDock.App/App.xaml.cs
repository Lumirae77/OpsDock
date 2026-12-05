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
    private const string MutexName = @"Local\OpsDock.ComputerControl.RC5.StartupPreview";
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private bool _allowShutdown;
    private bool _minimizeToTray = true;
    private ServiceProvider? _services;
    private ShellWindow? _shellWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;

    protected override async void OnStartup(StartupEventArgs e)
    {
        CursorPreviewRendering.BeforeStartup();
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out _ownsMutex);
            if (!_ownsMutex)
            {
                System.Windows.MessageBox.Show("OpsDock уже запущен. Проверьте значок приложения в системном трее.",
                    "OpsDock", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            AgentLauncherProvisioner.Ensure(AppPaths.LauncherPath);
            _services = ConfigureServices();
            await _services.GetRequiredService<SchemaMigrator>().MigrateAsync();
            await _services.GetRequiredService<LegacySettingsImporter>().ImportIfNeededAsync();

            var settings = await _services.GetRequiredService<ISettingsRepository>().GetAsync();
            _minimizeToTray = settings.MinimizeToTray;
            _services.GetRequiredService<ThemeManager>().Apply(this, settings.Theme, settings.AccentColor, settings.UseSystemAccent);
            _shellWindow = _services.GetRequiredService<ShellWindow>();
            _shellWindow.Width = settings.WindowWidth;
            _shellWindow.Height = settings.WindowHeight;
            _services.GetRequiredService<SettingsViewModel>().SettingsSaved += (_, saved) => _minimizeToTray = saved.MinimizeToTray;
            _shellWindow.Closing += OnShellWindowClosing;
            InitializeTrayIcon();
            CursorPreviewRendering.Trace(_shellWindow);
            if(Environment.GetEnvironmentVariable("OPSDOCK_START_MINIMIZED")=="1")
            {
                _shellWindow.ShowActivated=false;
                _shellWindow.WindowState=System.Windows.WindowState.Minimized;
            }
            _shellWindow.Show();
            if(e.Args.Length==0) _startupPult=new StartupPultHost();
            if (e.Args.SequenceEqual(new[] { "--requests" })) _shellWindow.OpenComputerControl(_shellWindow);
            else if (e.Args is ["--visual-calculator-test",var requestId] &&
                     Guid.TryParseExact(requestId,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,requestId);
            else if (e.Args is ["--visual-calculator-gestures",var gestureRequest] &&
                     Guid.TryParseExact(gestureRequest,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,gestureRequest,true);
            else if (e.Args is ["--direct-calculator-layout",var placementRequest] &&
                     Guid.TryParseExact(placementRequest,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,placementRequest,true,true);
            else if (e.Args is ["--visual-notepad-gestures",var editorRequest] &&
                     Guid.TryParseExact(editorRequest,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,editorRequest,false,false,true);
            else if (e.Args is ["--visual-calc-multi",var roundRequest] &&
                     Guid.TryParseExact(roundRequest,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,roundRequest,true,false,false,true);
            else if (e.Args is ["--visual-calc-multi-secondary",var secondRound] &&
                     Guid.TryParseExact(secondRound,"N",out _))
                _shellWindow.OpenComputerControl(_shellWindow,secondRound,true,false,false,true,true);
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

    private StartupPultHost? _startupPult;

    protected override void OnExit(ExitEventArgs e)
    {
        _startupPult?.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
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

    private static ServiceProvider ConfigureServices()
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
        services.AddSingleton<ShellWindow>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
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

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application,
            Text = "OpsDock — Desktop Commander Remote",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreWindow();
    }

    private void OnShellWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowShutdown) return;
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
        if (_shellWindow is not null) _shellWindow.Close();
        Shutdown();
    }
}