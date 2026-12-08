namespace OpsDock.Core.Activity;

public enum OperationStatus
{
    Succeeded,
    Failed,
    Unknown
}

public sealed record OperationRecord
{
    public OperationRecord(
        string sourceFingerprint,
        DateTimeOffset timestamp,
        string toolName,
        OperationStatus status,
        string? summary = null,
        string? sessionId = null,
        long? durationMilliseconds = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFingerprint))
        {
            throw new ArgumentException("A source fingerprint is required for idempotent ingestion.", nameof(sourceFingerprint));
        }

        if (string.IsNullOrWhiteSpace(toolName))
        {
            throw new ArgumentException("A tool name is required.", nameof(toolName));
        }

        if (durationMilliseconds is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMilliseconds), "Duration cannot be negative.");
        }

        SourceFingerprint = sourceFingerprint;
        Timestamp = timestamp;
        ToolName = toolName;
        Status = status;
        Summary = summary;
        SessionId = sessionId;
        DurationMilliseconds = durationMilliseconds;
    }

    public string SourceFingerprint { get; }

    public DateTimeOffset Timestamp { get; }

    public string ToolName { get; }

    public OperationStatus Status { get; }

    public string? Summary { get; }

    public string? SessionId { get; }

    public long? DurationMilliseconds { get; }
}

public sealed record OperationQuery(
    int PageNumber = 1,
    int PageSize = 50,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? ToolName = null,
    OperationStatus? Status = null);

public sealed record OperationPage(
    IReadOnlyList<OperationRecord> Items,
    int PageNumber,
    int PageSize,
    long TotalCount);