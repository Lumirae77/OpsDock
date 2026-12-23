namespace OpsDock.App.Services;

// Fixed internal browser URLs, not arbitrary URLs or shell commands.
internal static class BrowserExtensionPage
{
    internal static string? InternalUrl(string executable)=>executable.ToLowerInvariant() switch
    {
        "chrome.exe" or "chromium.exe" or "thorium.exe"=>"chrome://extensions/",
        "msedge.exe"=>"edge://extensions/",
        _=>null
    };

    internal static string? PreferredBrowser(string? progId)
    {
        if(string.IsNullOrWhiteSpace(progId))return null;
        return progId.Split('.',2)[0].ToLowerInvariant() switch
        {
            "chromehtml"=>"chrome", "chromiumhtm" or "chromiumhtml"=>"chromium",
            "thoriumhtml" or "thoriumhtm"=>"thorium", "msedgehtm"=>"msedge", _=>null
        };
    }
}
