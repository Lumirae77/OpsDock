namespace OpsDock.AgentBridge.Upstream;

public sealed class CommanderPaths
{
    public CommanderPaths(string userProfilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userProfilePath);
        RootPath = Path.GetFullPath(Path.Combine(userProfilePath, ".claude-server-commander"));
    }

    public string RootPath { get; }

    public string ConfigPath => Path.Combine(RootPath, "config.json");

    public string HistoryPath => Path.Combine(RootPath, "tool-history.jsonl");

    public static CommanderPaths FromEnvironment() => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}