using OpsDock.VoiceActions;

namespace OpsDock.App;
internal static class MonitorFrame
{
    internal static bool Drop(string requestId,byte[] screenshot,System.Action<bool>? onTransfer=null)=>FrameBuffer.Publish(requestId,screenshot,onTransfer);
    internal static void Clear()=>FrameBuffer.Cancel();
}