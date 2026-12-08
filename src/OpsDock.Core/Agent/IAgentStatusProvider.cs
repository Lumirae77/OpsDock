namespace OpsDock.Core.Agent;

public interface IAgentStatusProvider
{
    Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}