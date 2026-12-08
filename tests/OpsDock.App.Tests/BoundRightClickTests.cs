using System.Text;
using OpsDock.App;
using Request = OpsDock.App.BoundScreenCommandPipe.ClickRequest;
using Result = OpsDock.App.BoundScreenCommandPipe.ClickResult;

namespace OpsDock.App.Tests;

public sealed class BoundRightClickTests
{
    [Theory]
    [InlineData(",\"right\":true", true)]
    [InlineData("", false)]
    [InlineData(",\"right\":false", null)]
    [InlineData(",\"right\":1", null)]
    [InlineData(",\"right\":true,\"wheel\":1", null)]
    [InlineData(",\"right\":true,\"right\":true", null)]
    public void StrictWireFormat(string suffix, bool? expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":10,\"y\":20" + suffix + "}";
        Assert.Equal(expected, BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data))?.Right);
    }

    [Fact]
    public async Task RightClickRoundTripsWithoutBeingTreatedAsLeft()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = new Request(Guid.NewGuid(), 42, 500, 300, Right: true);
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
}