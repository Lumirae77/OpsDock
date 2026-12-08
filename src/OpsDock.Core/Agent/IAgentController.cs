namespace OpsDock.Core.Agent;

public interface IAgentController : IAgentStatusProvider
{
    Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default);

    Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default);

    Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default);
}