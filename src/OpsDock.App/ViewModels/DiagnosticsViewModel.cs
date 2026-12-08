using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using OpsDock.AgentBridge.Diagnostics;
using OpsDock.Core.Agent;
using OpsDock.Infrastructure;

namespace OpsDock.App.ViewModels;

public sealed class DiagnosticsViewModel : ObservableObject
{
    private readonly AgentDiagnosticsService _diagnosticsService;
    private bool _isBusy;
    private string? _errorMessage;
    private string? _reportPath;
    private DateTimeOffset? _generatedAt;
    private AgentStatus _agentStatus = AgentStatus.Unknown;
    private bool _nodeAvailable;
    private bool _npxAvailable;
    private bool _launcherAvailable;
    private bool _configAvailable;
    private bool _historyAvailable;
    private bool _agentLogAvailable;

    public ObservableCollection<string> Warnings { get; } = [];
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }

    public DiagnosticsViewModel(AgentDiagnosticsService diagnosticsService)
    {
        _diagnosticsService = diagnosticsService;
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => !IsBusy && GeneratedAt is not null);
    }

    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) { RefreshCommand.NotifyCanExecuteChanged(); ExportCommand.NotifyCanExecuteChanged(); } } }
    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public string? ReportPath { get => _reportPath; private set => SetProperty(ref _reportPath, value); }
    public DateTimeOffset? GeneratedAt { get => _generatedAt; private set { if (SetProperty(ref _generatedAt, value)) ExportCommand.NotifyCanExecuteChanged(); } }
    public AgentStatus AgentStatus { get => _agentStatus; private set => SetProperty(ref _agentStatus, value); }
    public bool NodeAvailable { get => _nodeAvailable; private set => SetProperty(ref _nodeAvailable, value); }
    public bool NpxAvailable { get => _npxAvailable; private set => SetProperty(ref _npxAvailable, value); }
    public bool LauncherAvailable { get => _launcherAvailable; private set => SetProperty(ref _launcherAvailable, value); }
    public bool ConfigAvailable { get => _configAvailable; private set => SetProperty(ref _configAvailable, value); }
    public bool HistoryAvailable { get => _historyAvailable; private set => SetProperty(ref _historyAvailable, value); }
    public bool AgentLogAvailable { get => _agentLogAvailable; private set => SetProperty(ref _agentLogAvailable, value); }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var report = await _diagnosticsService.GetReportAsync();
            AgentStatus = report.ProcessSnapshot.Status;
            NodeAvailable = report.NodeAvailable;
            NpxAvailable = report.NpxAvailable;
            LauncherAvailable = report.LauncherAvailable;
            ConfigAvailable = report.ConfigAvailable;
            HistoryAvailable = report.HistoryAvailable;
            AgentLogAvailable = report.AgentLogAvailable;
            GeneratedAt = report.GeneratedAt;
            Warnings.Clear();
            foreach (var warning in report.Warnings) Warnings.Add(warning);
        }
        catch (Exception exception)
        {
            ErrorMessage = "Не удалось выполнить диагностику: " + exception.Message;
        }
        finally { IsBusy = false; }
    }

    public async Task ExportAsync()
    {
        if (IsBusy || GeneratedAt is null) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var directory = Path.Combine(AppPaths.DataDirectory, "diagnostics");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"OpsDock-Diagnostics-{GeneratedAt.Value:yyyyMMdd-HHmmss}.json");
            var export = new DiagnosticsExport(
                GeneratedAt, AgentStatus.ToString(), NodeAvailable, NpxAvailable, LauncherAvailable,
                ConfigAvailable, HistoryAvailable, AgentLogAvailable, Warnings.ToArray());
            var json = JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(path, json);
            ReportPath = path;
        }
        catch (Exception exception)
        {
            ErrorMessage = "Не удалось сохранить отчёт: " + exception.Message;
        }
        finally { IsBusy = false; }
    }

    private sealed record DiagnosticsExport(
        DateTimeOffset? GeneratedAt,
        string AgentStatus,
        bool NodeAvailable,
        bool NpxAvailable,
        bool LauncherAvailable,
        bool ConfigAvailable,
        bool HistoryAvailable,
        bool AgentLogAvailable,
        IReadOnlyList<string> Warnings);
}
