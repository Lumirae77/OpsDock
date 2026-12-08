using OpsDock.Core.Activity;

namespace OpsDock.AgentBridge.Upstream;

public sealed record ToolHistoryReadEntry(
    OperationRecord? Operation,
    ImportCursor CursorAfter,
    bool IsMalformed = false,
    bool IsCheckpointOnly = false);