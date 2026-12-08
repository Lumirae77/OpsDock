using System.Collections.ObjectModel;
using System.Globalization;
using OpsDock.App.Services;
using OpsDock.Core.Activity;
using OpsDock.Core.Agent;

namespace OpsDock.App.ViewModels;

public sealed class DashboardViewModel : ObservableObject
{
    private readonly IDashboardService _service;
    private AgentStatus _agentStatus = AgentStatus.Unknown;
    private bool _isLoading;
    private bool _isBusy;
    private string? _errorMessage;
    private string _totalOperationsText = "Недоступно";
    private string _successfulOperationsText = "Недоступно";
    private string _failedOperationsText = "Недоступно";
    private string _totalSessionsText = "Недоступно";
    private string _agentStatusText = "Состояние неизвестно";
    private DateTimeOffset? _lastUpdated;
    private ConsumerOperationStats? _consumerStats;

    public DashboardViewModel(IDashboardService service)
    {
        _service = service;
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsBusy && AgentStatus == AgentStatus.Stopped);
        StopCommand = new AsyncRelayCommand(StopAsync, () => !IsBusy && AgentStatus is (AgentStatus.Running or AgentStatus.Starting or AgentStatus.Faulted));
        RestartCommand = new AsyncRelayCommand(RestartAsync, () => !IsBusy && AgentStatus is (AgentStatus.Running or AgentStatus.Starting or AgentStatus.Faulted));
    }

    public AgentStatus AgentStatus
    {
        get => _agentStatus;
        private set
        {
            if (SetProperty(ref _agentStatus, value))
            {
                AgentStatusText = value switch
                {
                    AgentStatus.Running => "Работает",
                    AgentStatus.Starting => "Запускается",
                    AgentStatus.Stopping => "Останавливается",
                    AgentStatus.Stopped => "Остановлен",
                    AgentStatus.Faulted => "Ошибка агента",
                    _ => "Состояние неизвестно"
                };
                NotifyCommands();
            }
        }
    }

    public string AgentStatusText { get => _agentStatusText; private set => SetProperty(ref _agentStatusText, value); }
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) NotifyCommands(); } }
    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public string TotalOperationsText { get => _totalOperationsText; private set => SetProperty(ref _totalOperationsText, value); }
    public string SuccessfulOperationsText { get => _successfulOperationsText; private set => SetProperty(ref _successfulOperationsText, value); }
    public string FailedOperationsText { get => _failedOperationsText; private set => SetProperty(ref _failedOperationsText, value); }
    public string TotalSessionsText { get => _totalSessionsText; private set => SetProperty(ref _totalSessionsText, value); }
    public DateTimeOffset? LastUpdated { get => _lastUpdated; private set => SetProperty(ref _lastUpdated, value); }

    public ConsumerOperationStats? ConsumerStats { get => _consumerStats; private set => SetProperty(ref _consumerStats, value); }

    public ObservableCollection<OperationRecord> RecentOperations { get; } = [];
    public ObservableCollection<PopularToolViewModel> PopularTools { get; } = [];
    public ObservableCollection<TimelineBarViewModel> Timeline { get; } = [];

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand RestartCommand { get; }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        IsLoading = true;
        ErrorMessage = null;
        try { ApplySnapshot(await _service.GetSnapshotAsync()); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentStatus = AgentStatus.Unknown;
            SetUnavailableUsage();
            ErrorMessage = "Не удалось обновить данные: " + exception.Message;
        }
        finally { IsLoading = false; IsBusy = false; }
    }

    public async Task StartAsync()
    {
        if (IsBusy || AgentStatus != AgentStatus.Stopped) return;
        await ExecuteAgentCommandAsync(_service.StartAsync);
    }

    public async Task StopAsync()
    {
        if (IsBusy || AgentStatus != AgentStatus.Running) return;
        await ExecuteAgentCommandAsync(_service.StopAsync);
    }

    public async Task RestartAsync()
    {
        if (IsBusy || AgentStatus != AgentStatus.Running) return;
        await ExecuteAgentCommandAsync(_service.RestartAsync);
    }

    private async Task ExecuteAgentCommandAsync(Func<CancellationToken, Task<OpsDock.Core.Agent.AgentCommandResult>> command)
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await command(CancellationToken.None);
            if (!result.IsSuccess) ErrorMessage = result.Message ?? "Команда не выполнена.";
            ApplySnapshot(await _service.GetSnapshotAsync());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ErrorMessage = "Операция с агентом не завершилась: " + exception.Message;
            AgentStatus = AgentStatus.Unknown;
        }
        finally { IsBusy = false; }
    }

    private void ApplySnapshot(DashboardSnapshot snapshot)
    {
        AgentStatus = snapshot.AgentStatus;
        ConsumerStats = snapshot.ConsumerStats;
        TotalOperationsText = Format(snapshot.Usage?.TotalToolCalls);
        SuccessfulOperationsText = Format(snapshot.Usage?.SuccessfulCalls);
        FailedOperationsText = Format(snapshot.Usage?.FailedCalls);
        TotalSessionsText = Format(snapshot.Usage?.TotalSessions);
        Replace(RecentOperations, snapshot.RecentOperations);
        var maxToolCount = Math.Max(1, snapshot.PopularTools.Select(item => item.CallCount).DefaultIfEmpty(0).Max());
        Replace(PopularTools, snapshot.PopularTools.Select(item =>
            new PopularToolViewModel(item.ToolName, item.CallCount, item.CallCount * 100d / maxToolCount)));
        var max = Math.Max(1, snapshot.Timeline.Select(item => item.TotalCount).DefaultIfEmpty(0).Max());
        Replace(Timeline, snapshot.Timeline.Select(item => new TimelineBarViewModel(
            item.Start.ToLocalTime().ToString("ddd", CultureInfo.CurrentCulture),
            item.TotalCount,
            item.TotalCount == 0 ? 2 : Math.Min(90, Math.Max(5, item.TotalCount * 90d / max)))));
        LastUpdated = snapshot.CapturedAt;
    }

    private void SetUnavailableUsage()
    {
        TotalOperationsText = SuccessfulOperationsText = FailedOperationsText = TotalSessionsText = "Недоступно";
        RecentOperations.Clear();
        PopularTools.Clear();
        Timeline.Clear();
    }

    private static string Format(long? value) => value?.ToString("N0", CultureInfo.CurrentCulture) ?? "Недоступно";
    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values)
    {
        target.Clear();
        foreach (var value in values) target.Add(value);
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }
}

public sealed record PopularToolViewModel(string Name, long Count, double SharePercent);
public sealed record TimelineBarViewModel(string Label, long Count, double Height);
