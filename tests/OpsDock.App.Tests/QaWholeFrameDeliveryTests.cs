using System.Net;
using System.Net.Http;
using System.Threading.Channels;
using OpsDock.ScreenView;
using Xunit;

namespace OpsDock.App.Tests;

public sealed class QaWholeFrameDeliveryTests
{
    [Fact]
    public async Task BrowserShareHonorsLateConsentWithoutReconnect()
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = lifetime.Token;
        using var session = new ViewSession(TimeSpan.FromSeconds(15));
        await using var reader = await session.ConnectLocalReaderAsync(token);
        var acknowledged = Channel.CreateUnbounded<long>();
        using var consent = new CancellationTokenSource();
        var delivery = ScreenViewWindow.ControlDeliveryForSource(true, () => consent.IsCancellationRequested,
            version => acknowledged.Writer.TryWrite(version));
        Assert.Null(ScreenViewWindow.ControlDeliveryForSource(false, () => true,
            version => acknowledged.Writer.TryWrite(version)));
        await using var host = new LoopbackFrameHost(new FrameTool(reader), token, fullFrameDelivered: delivery);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var full = new Uri(host.BaseUri, "0.png");
        Assert.True(session.Publish(1, 1, new byte[4]));
        using var initial = await client.GetAsync(full, token);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        Assert.False(acknowledged.Reader.TryRead(out _));
        consent.Cancel();
        Assert.True(session.Publish(1, 1, new byte[4], refreshFullFrame: true));
        using var after = await client.GetAsync(full, token);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        // Ignore an already-in-flight acknowledgement for the first frame; the app
        // separately requires the exact new frame witness before issuing a command.
        var next = long.Parse(after.Headers.GetValues("X-OpsDock-Frame").Single());
        long version;
        do { version = await acknowledged.Reader.ReadAsync(token); } while (version < next);
        Assert.Equal(next, version);
    }

    [Fact]
    public async Task WholeFrameAcknowledgesDeliveryButCropDoesNot()
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = lifetime.Token;
        using var session = new ViewSession(TimeSpan.FromSeconds(15));
        await using var reader = await session.ConnectLocalReaderAsync(token);
        var acknowledged = Channel.CreateUnbounded<long>();
        await using var host = new LoopbackFrameHost(new FrameTool(reader), token,
            fullFrameDelivered: version => acknowledged.Writer.TryWrite(version));
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        byte[] first = new byte[64 * 64 * 4];
        for (int i = 3; i < first.Length; i += 4) first[i] = 255;
        byte[] second = (byte[])first.Clone();
        second[(20 * 64 + 20) * 4] = 120;
        Assert.True(session.Publish(64, 64, first));
        using var full = await client.GetAsync(new Uri(host.BaseUri, "0.png"), token);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        long version = await acknowledged.Reader.ReadAsync(token);
        Assert.Equal(full.Headers.GetValues("X-OpsDock-Frame").Single(), version.ToString());
        Assert.True(session.Publish(64, 64, second));
        using var crop = await client.GetAsync(new Uri(host.BaseUri, version + ".png"), token);
        Assert.Equal(HttpStatusCode.OK, crop.StatusCode);
        Assert.NotEqual("0,0,64,64,64,64", crop.Headers.GetValues("X-OpsDock-Region").Single());
        using var fullAfter = await client.GetAsync(new Uri(host.BaseUri, "0.png"), token);
        Assert.Equal(HttpStatusCode.OK, fullAfter.StatusCode);
        Assert.Equal(version + 1, await acknowledged.Reader.ReadAsync(token));
        Assert.False(acknowledged.Reader.TryRead(out _));
        session.Stop("qa");
        using var gone = await client.GetAsync(new Uri(host.BaseUri, "0.png"), token);
        Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
        Assert.False(acknowledged.Reader.TryRead(out _));
    }
}