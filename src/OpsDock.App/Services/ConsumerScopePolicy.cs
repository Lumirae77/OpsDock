namespace OpsDock.App.Services;

internal enum ConsumerControlRoute { Semantic, Hybrid, Browser }
internal static class ConsumerScopePolicy
{
    internal static bool ShowAdvanced(bool consumer,bool fixture)=>!consumer||fixture;
    internal static ConsumerControlRoute Choose(bool consumer,bool fixture,string mode,bool local,bool remoteArm,bool webReady,bool browserEnabled,string? processName)
    {
        if(!consumer||fixture||mode!="window"||local||!remoteArm||!webReady)return ConsumerControlRoute.Semantic;
        if(browserEnabled&&processName?.ToLowerInvariant() is "thorium" or "chrome" or "msedge" or "chromium")return ConsumerControlRoute.Browser;
        return ConsumerControlRoute.Hybrid;
    }
}
