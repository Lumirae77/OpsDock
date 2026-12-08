using System.Net;
using System.Net.Http;
using OpsDock.ScreenView;

namespace OpsDock.App.Tests;

public sealed class VideoFrameTransportTests
{
    [Fact]
    public async Task ReadOnlyImageCannotAuthorizeInputAndStopsWithConsent()
    {
        using var consent = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var session = new ViewSession(TimeSpan.FromSeconds(12));
        await using var reader = await session.ConnectLocalReaderAsync(consent.Token);
        var witness = 0;
        var served = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Known valid 1x1 PNG models the video compositor's immutable complete response.
        const string tile = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a+ZsAAAAASUVORK5CYII=";
        int reads = 0;
        await using var host = new LoopbackFrameHost(new FrameTool(reader), consent.Token,
            () => served.TrySetResult(), _ => Interlocked.Increment(ref witness), (since, token) =>
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref reads);
                return since == 2 ? new("unchanged") : new("ok",2,new PixelRegion(0,0,1,1),1,1,Convert.FromBase64String(tile));
            });
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var uri = new Uri(host.BaseUri,"0.png");
        using (var res = await client.GetAsync(uri,consent.Token))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("2",res.Headers.GetValues("X-OpsDock-Frame").Single());
            Assert.Equal(Convert.FromBase64String(tile), await res.Content.ReadAsByteArrayAsync(consent.Token));
            Assert.True(res.Headers.CacheControl?.NoStore == true);
        }
        await served.Task.WaitAsync(consent.Token);
        Assert.Equal(0, Volatile.Read(ref witness));
        using(var updated = await client.GetAsync(new Uri(host.BaseUri,"2.png"),consent.Token))
            Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        await consent.CancelAsync();
        int before = Volatile.Read(ref reads);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync(uri,deadline.Token));
        Assert.Equal(before,Volatile.Read(ref reads));
    }
}