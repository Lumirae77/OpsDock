namespace OpsDock.VoiceActions;

public static class BridgeHome
{
    public static string Root
    {
        get
        {
            var value=Environment.GetEnvironmentVariable("OPSDOCK_DATA_HOME");
            return string.IsNullOrWhiteSpace(value)
                ?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpsDockV2-ScreenView")
                :Path.GetFullPath(value);
        }
    }
}
