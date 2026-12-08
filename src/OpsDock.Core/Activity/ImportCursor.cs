namespace OpsDock.Core.Activity;

public sealed record ImportCursor(
    string SourceKey,
    long ByteOffset,
    long FileLength,
    DateTimeOffset? LastWriteUtc,
    string? FileIdentity);