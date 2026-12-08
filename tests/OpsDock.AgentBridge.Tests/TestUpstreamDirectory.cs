using Microsoft.Data.Sqlite;
using OpsDock.AgentBridge.Upstream;

namespace OpsDock.AgentBridge.Tests;

internal sealed class TestUpstreamDirectory : IAsyncDisposable
{
    public TestUpstreamDirectory()
    {
        UserProfilePath = Path.Combine(Path.GetTempPath(), $"OpsDock.AgentBridge.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(UserProfilePath);
        Paths = new CommanderPaths(UserProfilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.HistoryPath)!);
    }

    public string UserProfilePath { get; }

    public CommanderPaths Paths { get; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(UserProfilePath)) Directory.Delete(UserProfilePath, recursive: true);
        return ValueTask.CompletedTask;
    }
}