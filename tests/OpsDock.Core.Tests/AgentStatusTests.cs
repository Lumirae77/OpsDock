using OpsDock.Core.Agent;

namespace OpsDock.Core.Tests;

public sealed class AgentStatusTests
{
    [Fact]
    public void AgentStatus_ExposesEveryLifecycleAndUnknownState()
    {
        Assert.Equal(
            new[] { "Stopped", "Starting", "Running", "Stopping", "Faulted", "Unknown" },
            Enum.GetNames<AgentStatus>());
    }

    [Theory]
    [InlineData(AgentStatus.Running)]
    [InlineData(AgentStatus.Stopped)]
    public void SuccessfulCommandResult_RequiresAndRetainsAConfirmedTerminalState(AgentStatus status)
    {
        var result = AgentCommandResult.Success(status, "State confirmed");

        Assert.True(result.IsSuccess);
        Assert.Equal(status, result.Status);
        Assert.Equal("State confirmed", result.Message);
        Assert.Null(result.ErrorCode);
    }

    [Theory]
    [InlineData(AgentStatus.Starting)]
    [InlineData(AgentStatus.Stopping)]
    [InlineData(AgentStatus.Faulted)]
    [InlineData(AgentStatus.Unknown)]
    public void SuccessfulCommandResult_RejectsUnconfirmedOrFaultedState(AgentStatus status)
    {
        Assert.Throws<ArgumentException>(() => AgentCommandResult.Success(status));
    }

    [Fact]
    public void FailedCommandResult_RequiresAnExplanationAndPreservesErrorCode()
    {
        var result = AgentCommandResult.Failure(AgentStatus.Faulted, "Launcher exited with code 1", "launcher_failed");

        Assert.False(result.IsSuccess);
        Assert.Equal(AgentStatus.Faulted, result.Status);
        Assert.Equal("Launcher exited with code 1", result.Message);
        Assert.Equal("launcher_failed", result.ErrorCode);
        Assert.Throws<ArgumentException>(() => AgentCommandResult.Failure(AgentStatus.Unknown, " "));
    }
}