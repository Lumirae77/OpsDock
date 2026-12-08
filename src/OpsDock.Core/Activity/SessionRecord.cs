namespace OpsDock.Core.Activity;

public sealed record SessionRecord(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt = null,
    int OperationCount = 0);