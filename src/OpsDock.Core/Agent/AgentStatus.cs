namespace OpsDock.Core.Agent;

public enum AgentStatus
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Faulted,
    Unknown
}

public sealed record AgentCommandResult
{
    private AgentCommandResult(bool isSuccess, AgentStatus status, string? message, string? errorCode)
    {
        IsSuccess = isSuccess;
        Status = status;
        Message = message;
        ErrorCode = errorCode;
    }

    public bool IsSuccess { get; }

    public AgentStatus Status { get; }

    public string? Message { get; }

    public string? ErrorCode { get; }

    public static AgentCommandResult Success(AgentStatus confirmedStatus, string? message = null)
    {
        if (confirmedStatus is not (AgentStatus.Running or AgentStatus.Stopped))
        {
            throw new ArgumentException("A successful command requires a confirmed Running or Stopped state.", nameof(confirmedStatus));
        }

        return new AgentCommandResult(true, confirmedStatus, message, null);
    }

    public static AgentCommandResult Failure(AgentStatus currentStatus, string message, string? errorCode = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("A failed command must include an explanation.", nameof(message));
        }

        return new AgentCommandResult(false, currentStatus, message, errorCode);
    }
}