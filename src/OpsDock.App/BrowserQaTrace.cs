using System.IO;
using OpsDock.Infrastructure;
namespace OpsDock.App;
internal static class BrowserQaTrace
{
    private static readonly object Gate=new();
    internal static void Record(string code)
    {
#if OPSDOCK_CONSUMER_VALIDATION
        if(code is not ("peer_connected" or "web_armed" or "active" or "observed_zero" or "observed_one" or "invoke_dispatched" or "invoke_refused" or "stopped" or "connection_refused"))return;
        try{lock(Gate){var path=Path.Combine(AppPaths.DataDirectory,"browser-mcp-qa-trace.log");if(File.Exists(path)&&new FileInfo(path).Length>=16*1024)return;File.AppendAllText(path,$"{DateTimeOffset.UtcNow:O} {code}{Environment.NewLine}");}}catch(Exception){}
#endif
    }
}
