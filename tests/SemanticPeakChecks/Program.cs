using OpsDock.App;
int opened=0,reads=0,disposed=0,callbacks=0;
var sampled=new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
using(var meter=new CaptureEndpointPeakMonitor(v=>{Interlocked.Increment(ref callbacks);sampled.TrySetResult(v);},
    ()=>{Interlocked.Increment(ref opened);return new Fake(()=>Interlocked.Increment(ref reads),()=>Interlocked.Increment(ref disposed));}))
{
    await Task.Delay(80);
    if(opened!=0||reads!=0||callbacks!=0)throw new Exception("Unconsented meter started");
    meter.Start();meter.Start();
    if(await sampled.Task.WaitAsync(TimeSpan.FromSeconds(2)) != .42)throw new Exception("Did not return actual fake peak");
    meter.Stop();
    int prior=callbacks;
    await Task.Delay(120);
    if(opened!=1||disposed!=1||callbacks!=prior)throw new Exception("Meter survived stop or duplicate start");
}
var missing=new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
using(var meter=new CaptureEndpointPeakMonitor(v=>missing.TrySetResult(v),()=>null))
{
    meter.Start();
    if(await missing.Task.WaitAsync(TimeSpan.FromSeconds(2)) is not null)throw new Exception("Unavailable endpoint fabricated a level");
}
Console.WriteLine("PASS opt-in only, actual sourced level, no duplicate start, Stop/dispose, unavailable is null");
sealed class Fake(Action read,Action dispose):ICapturePeakSource
{
    public bool TryRead(out double peak){read();peak=.42;return true;}
    public void Dispose()=>dispose();
}
