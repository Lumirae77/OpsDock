using OpsDock.App;
using Request = OpsDock.App.BoundScreenCommandPipe.ClickRequest;
using Result = OpsDock.App.BoundScreenCommandPipe.ClickResult;

namespace OpsDock.App.Tests;

public sealed class BoundTransportTests
{
    [Theory]
    [InlineData(-3)]
    [InlineData(0)]
    [InlineData(3)]
    public async Task RoundTripPreservesCommandAndReceiverDecision(int wheel)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = new Request(Guid.NewGuid(), 42, 500, 300, wheel);
        Request? received = null;
        await using var endpoint = new BoundScreenCommandPipe(request.FrameId, request.Version, (message, _) =>
        {
            received = message;
            return Task.FromResult(Result.Rejected);
        }, limit.Token);
        Assert.Equal(Result.Rejected, await BoundScreenCommandPipe.SendAsync(endpoint.Name, request, limit.Token));
        await endpoint.Completion.WaitAsync(limit.Token);
        Assert.Equal(request, received);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedFrameCannotReachReceiver(bool changeId)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var id = Guid.NewGuid();
        var called = false;
        await using var endpoint = new BoundScreenCommandPipe(id, 42, (_, _) =>
        {
            called = true;
            return Task.FromResult(Result.DispatchedUnverified);
        }, limit.Token);
        var wrong = new Request(changeId ? Guid.NewGuid() : id, changeId ? 42 : 41, 500, 300, 3);
        Assert.Equal(Result.Rejected, await BoundScreenCommandPipe.SendAsync(endpoint.Name, wrong, limit.Token));
        await endpoint.Completion.WaitAsync(limit.Token);
        Assert.False(called);
    }

    [Fact]
    public async Task StopCancelsPendingScrollDecision()
    {
        using var stop = new CancellationTokenSource();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new Request(Guid.NewGuid(), 42, 500, 300, -3);
        await using var endpoint = new BoundScreenCommandPipe(request.FrameId, request.Version, (_, _) =>
        {
            entered.TrySetResult();
            return decision.Task;
        }, stop.Token);
        var pending = BoundScreenCommandPipe.SendAsync(endpoint.Name, request, limit.Token);
        await entered.Task.WaitAsync(limit.Token);
        await stop.CancelAsync();
        await endpoint.Completion.WaitAsync(limit.Token);
        decision.SetResult(Result.DispatchedUnverified);
        Assert.Equal(Result.Unavailable, await pending.WaitAsync(limit.Token));
    }
}