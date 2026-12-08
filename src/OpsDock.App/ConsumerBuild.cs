namespace OpsDock.App;
internal static class ConsumerBuild
{
#if OPSDOCK_CONSUMER
    internal static bool Enabled => true;
#else
    internal static bool Enabled => false;
#endif
}
