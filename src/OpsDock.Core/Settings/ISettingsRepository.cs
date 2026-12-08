namespace OpsDock.Core.Settings;

public interface ISettingsRepository
{
    Task<AppSettings> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task<bool> HasSavedSettingsAsync(CancellationToken cancellationToken = default);

    Task<bool> HasMigrationMarkerAsync(string marker, CancellationToken cancellationToken = default);

    Task MarkMigrationCompleteAsync(string marker, CancellationToken cancellationToken = default);
}