namespace OpsDock.Infrastructure;

public static class AppPaths
{
    private const string DataHomeEnvironmentVariable = "OPSDOCK_DATA_HOME";

    public static string RootDirectory
    {
        get
        {
            var overridePath = Environment.GetEnvironmentVariable(DataHomeEnvironmentVariable);
            return string.IsNullOrWhiteSpace(overridePath)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpsDockV2-ScreenView")
                : Path.GetFullPath(overridePath);
        }
    }

    public static string DataDirectory => Path.Combine(RootDirectory, "data");

    public static string DatabasePath => Path.Combine(DataDirectory, "opsdock.db");

    public static string LogDirectory => Path.Combine(RootDirectory, "logs");

    public static string LauncherPath => Path.Combine(RootDirectory, "Start-DesktopCommander-Agent.cmd");

    public static string AgentLogPath => Path.Combine(RootDirectory, "RemoteAgent.log");
}
