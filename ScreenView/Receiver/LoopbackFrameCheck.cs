using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Media.Imaging;
using OpsDock.ScreenView;

internal static class LoopbackFrameCheck
{
    internal static async Task<int> RunAsync(CancellationToken cancellation = default)
    {
        using var consent = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        consent.CancelAfter(TimeSpan.FromSeconds(35));
        using var session = new ViewSession(TimeSpan.FromSeconds(35));
        await using var reader = await session.ConnectLocalReaderAsync(consent.Token);
        var delivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int deliveredCount = 0;
        await using var host = new LoopbackFrameHost(new FrameTool(reader), consent.Token, () =>
        {
            Interlocked.Increment(ref deliveredCount);
            delivery.TrySetResult();
        });
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        var requestToken = consent.Token;
        // Exceed the pipe's usual 12s inactivity ceiling before any HTTP request.
        await Task.Delay(TimeSpan.FromSeconds(16), requestToken);
        using (var noFrame = await http.GetAsync(new Uri(host.BaseUri, "0.png"), requestToken))
            if (noFrame.StatusCode != HttpStatusCode.NoContent || delivery.Task.IsCompleted) return 1;
        var pixels = new byte[64 * 64 * 4];
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        session.Publish(64, 64, pixels);
        using var first = await http.GetAsync(new Uri(host.BaseUri, "0.png"), requestToken);
        if (first.StatusCode != HttpStatusCode.OK || first.Content.Headers.ContentType?.MediaType != "image/png" ||
            first.Headers.CacheControl?.NoStore != true || !FrameSize(first, 64, 64)) return 2;
        await delivery.Task.WaitAsync(requestToken);
        long before = long.Parse(first.Headers.GetValues("X-OpsDock-Frame").Single(), CultureInfo.InvariantCulture);
        string since = before.ToString(CultureInfo.InvariantCulture) + ".png";
        using (var still = await http.GetAsync(new Uri(host.BaseUri, since), requestToken))
            if (still.StatusCode != HttpStatusCode.NoContent || (await still.Content.ReadAsByteArrayAsync(requestToken)).Length != 0) return 3;
        var modified = new byte[64 * 64 * 4];
        for (int i = 3; i < modified.Length; i += 4) modified[i] = 255;
        for (int y = 12; y <= 20; y++)
            for (int x = 30; x <= 41; x++) modified[(y * 64 + x) * 4] = 83;
        session.Publish(64, 64, modified);
        using var changed = await http.GetAsync(new Uri(host.BaseUri, since), requestToken);
        if (changed.StatusCode != HttpStatusCode.OK || !FrameSize(changed, 12, 9) ||
            changed.Headers.GetValues("X-OpsDock-Region").Single() != "30,12,12,9,64,64") return 4;
        using (var denied = await http.GetAsync(new Uri(host.BaseUri, "/invalid/0.png"), requestToken))
            if (denied.StatusCode != HttpStatusCode.NotFound) return 5;
        using var browser = new HttpRequestMessage(HttpMethod.Get, new Uri(host.BaseUri, "0.png"));
        browser.Headers.Add("Origin", "https://example.invalid");
        using (var denied = await http.SendAsync(browser, requestToken))
            if (denied.StatusCode != HttpStatusCode.NotFound) return 6;
        if (Volatile.Read(ref deliveredCount) != 1) return 9;
        session.Stop("tested_stop");
        using (var revoked = await http.GetAsync(new Uri(host.BaseUri, "0.png"), requestToken))
            if (revoked.StatusCode != HttpStatusCode.Gone) return 7;
        await consent.CancelAsync();
        try { using var afterStop = await http.GetAsync(new Uri(host.BaseUri, "0.png")); return 8; }
        catch (HttpRequestException) { return 0; }
    }

    private static bool FrameSize(HttpResponseMessage response, int w, int h)
    {
        using var bytes = response.Content.ReadAsStream();
        var frame = new PngBitmapDecoder(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return frame.PixelWidth == w && frame.PixelHeight == h;
    }
}
