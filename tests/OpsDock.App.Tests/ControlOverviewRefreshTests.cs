using System.Net;
using System.Net.Http;
using OpsDock.ScreenView;

namespace OpsDock.App.Tests;

public sealed class ControlOverviewRefreshTests
{
    [Fact]
    public async Task AuthorizedOverviewRequestsFreshPixelsBeforeServingButDeltaDoesNot()
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var session = new ViewSession(TimeSpan.FromSeconds(15));
        await using var reader = await session.ConnectLocalReaderAsync(lifetime.Token);
        Assert.True(session.Publish(1, 1, new byte[4]));
        int requests = 0;
        await using var host = new LoopbackFrameHost(new FrameTool(reader), lifetime.Token, refreshOverview: async token =>
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref requests);
            Assert.True(session.Publish(1, 1, new byte[4], refreshFullFrame: true));
        });
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var rejected = await client.GetAsync(new Uri(host.BaseUri, "/invalid/0.png"), lifetime.Token);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        using var delta = await client.GetAsync(new Uri(host.BaseUri, "1.png"), lifetime.Token);
        Assert.Equal(HttpStatusCode.NoContent, delta.StatusCode);
        Assert.Equal(0, Volatile.Read(ref requests));
        using var fresh = await client.GetAsync(new Uri(host.BaseUri, "0.png"), lifetime.Token);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal("2", fresh.Headers.GetValues("X-OpsDock-Frame").Single());
        Assert.Equal(1, Volatile.Read(ref requests));
    }
    [Theory]
    [InlineData(true, false, false, 1)]
    [InlineData(false, true, false, 0)]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, true, 0)]
    public async Task OnlyAnUnchangedAuthorizedStreamMayRequestOneNativeSnapshot(
        bool unchanged, bool hasPixels, bool revoked, int expectedFallbacks)
    {
        using var lifetime = new CancellationTokenSource();
        var primary = new OpsDock.ScreenView.Capture.CapturePoll(
            hasPixels ? new OpsDock.ScreenView.Capture.CapturePixels(1, 1, new byte[4]) : null, unchanged);
        int fallbackCalls = 0;
        var secondary = new OpsDock.ScreenView.Capture.CapturePoll(new(1, 1, new byte[4]));
        var result = ScreenViewWindow.RefreshControlPixelsAsync(
            _ =>
            {
                if (revoked) lifetime.Cancel();
                return Task.FromResult(primary);
            },
            _ => { fallbackCalls++; return Task.FromResult(secondary); }, lifetime.Token);
        if (revoked)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await result; });
        else
            Assert.Equal(expectedFallbacks == 1 ? secondary : primary, await result);
        Assert.Equal(expectedFallbacks, fallbackCalls);
    }
}
