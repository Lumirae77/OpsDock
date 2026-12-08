using OpsDock.Core.Usage;

namespace OpsDock.AgentBridge.Upstream;

public sealed record CommanderConfigReadResult(
    bool IsAvailable,
    UpstreamUsageStats? UsageStats,
    string? ErrorCode = null);