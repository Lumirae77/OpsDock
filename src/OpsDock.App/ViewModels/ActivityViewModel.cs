using System.Collections.ObjectModel;
using OpsDock.Core.Activity;

namespace OpsDock.App.ViewModels;

public sealed class ActivityViewModel : ObservableObject
{
    private readonly IOperationRepository _repository;
    private string _toolFilter = string.Empty;
    private string _statusFilter = "Все";
    private DateTime? _fromDate;
    private DateTime? _toDate;
    private int _pageNumber = 1;
    private long _totalCount;
    private bool _isBusy;
    private string? _errorMessage;

    public ObservableCollection<OperationRecord> Operations { get; } = [];
    public IReadOnlyList<string> StatusOptions { get; } = ["Все", "Успешно", "Ошибка", "Неизвестно"];
    public AsyncRelayCommand ApplyFilterCommand { get; }
    public AsyncRelayCommand PreviousPageCommand { get; }
    public AsyncRelayCommand NextPageCommand { get; }

    public ActivityViewModel(IOperationRepository repository)
    {
        _repository = repository;
        ApplyFilterCommand = new AsyncRelayCommand(ApplyFilterAsync, () => !IsBusy);
        PreviousPageCommand = new AsyncRelayCommand(PreviousPageAsync, () => !IsBusy && PageNumber > 1);
        NextPageCommand = new AsyncRelayCommand(NextPageAsync, () => !IsBusy && PageNumber * PageSize < TotalCount);
    }

    private const int PageSize = 25;
    public string ToolFilter { get => _toolFilter; set => SetProperty(ref _toolFilter, value); }
    public string StatusFilter { get => _statusFilter; set => SetProperty(ref _statusFilter, value); }
    public DateTime? FromDate { get => _fromDate; set => SetProperty(ref _fromDate, value); }
    public DateTime? ToDate { get => _toDate; set => SetProperty(ref _toDate, value); }
    public int PageNumber { get => _pageNumber; private set { if (SetProperty(ref _pageNumber, value)) NotifyCommands(); } }
    public long TotalCount { get => _totalCount; private set { if (SetProperty(ref _totalCount, value)) NotifyCommands(); } }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) NotifyCommands(); } }
    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public string PageLabel => $"Страница {PageNumber} · записей: {TotalCount}";

    public Task LoadAsync() => ApplyFilterAsync();

    public async Task ApplyFilterAsync()
    {
        if (IsBusy) return;
        PageNumber = 1;
        await LoadCurrentPageAsync();
    }

    private async Task LoadCurrentPageAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            if (FromDate is not null && ToDate is not null && FromDate.Value.Date > ToDate.Value.Date)
                throw new ArgumentException("Начальная дата не может быть позже конечной.");

            DateTimeOffset? from = FromDate is null ? null : new DateTimeOffset(FromDate.Value.Date, TimeZoneInfo.Local.GetUtcOffset(FromDate.Value.Date));
            DateTimeOffset? to = ToDate is null ? null : new DateTimeOffset(ToDate.Value.Date.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(ToDate.Value.Date));
            var status = StatusFilter switch
            {
                "Успешно" => OperationStatus.Succeeded,
                "Ошибка" => OperationStatus.Failed,
                "Неизвестно" => OperationStatus.Unknown,
                _ => (OperationStatus?)null
            };
            var page = await _repository.GetPageAsync(new OperationQuery(
                PageNumber, PageSize, from, to, string.IsNullOrWhiteSpace(ToolFilter) ? null : ToolFilter.Trim(), status));
            Operations.Clear();
            foreach (var operation in page.Items) Operations.Add(operation);
            TotalCount = page.TotalCount;
            OnPropertyChanged(nameof(PageLabel));
        }
        catch (Exception exception)
        {
            ErrorMessage = "Не удалось загрузить операции: " + exception.Message;
        }
        finally { IsBusy = false; }
    }

    private async Task PreviousPageAsync()
    {
        if (PageNumber <= 1) return;
        PageNumber--;
        await LoadCurrentPageAsync();
    }

    private async Task NextPageAsync()
    {
        if (PageNumber * PageSize >= TotalCount) return;
        PageNumber++;
        await LoadCurrentPageAsync();
    }

    private void NotifyCommands()
    {
        ApplyFilterCommand?.NotifyCanExecuteChanged();
        PreviousPageCommand?.NotifyCanExecuteChanged();
        NextPageCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(PageLabel));
    }
}
