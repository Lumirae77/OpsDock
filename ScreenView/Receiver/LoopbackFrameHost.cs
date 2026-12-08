using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Isolated transport prototype: an already authorized reader supplies frames.
// The caller owns the consent lifetime. No capture, account or input controls here.
internal sealed class LoopbackFrameHost : IAsyncDisposable
{
    private readonly HttpListener listener;
    private readonly CancellationTokenSource stop;
    private readonly Task run;
    private readonly FrameTool tool;
    private readonly Action? frameDelivered;
    private readonly Action<long>? fullFrameDelivered;
    private readonly Func<long, CancellationToken, FrameToolResult>? videoResponse;
    private int reportedDelivery;
    private readonly string route;
    private readonly int port;
    private readonly Func<CancellationToken, Task>? refreshOverview;
    private readonly CancellationTokenRegistration stopListener;
    internal Uri BaseUri { get; }

    internal LoopbackFrameHost(FrameTool tool, CancellationToken consent, Action? frameDelivered = null, Action<long>? fullFrameDelivered = null,
        Func<long, CancellationToken, FrameToolResult>? videoResponse = null, Func<CancellationToken, Task>? refreshOverview = null)
    {
        consent.ThrowIfCancellationRequested();
        this.tool = tool;
        this.frameDelivered = frameDelivered;
        this.fullFrameDelivered = videoResponse is null ? fullFrameDelivered : null;
        this.videoResponse = videoResponse;
        this.refreshOverview = videoResponse is null ? refreshOverview : null;
        route = "/view-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)) + "/";
        listener = new HttpListener { IgnoreWriteExceptions = false };
        for (int attempt = 0; ; attempt++)
        {
            using var reserve = new TcpListener(IPAddress.Loopback, 0);
            reserve.Start();
            port = ((IPEndPoint)reserve.LocalEndpoint).Port;
            reserve.Stop();
            listener.Prefixes.Clear();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { listener.Start(); break; }
            catch (HttpListenerException) when (attempt < 4) { }
            catch { listener.Close(); throw; }
        }
        stop = CancellationTokenSource.CreateLinkedTokenSource(consent);
        stopListener = stop.Token.Register(static state => ((HttpListener)state!).Close(), listener);
        BaseUri = new Uri($"http://127.0.0.1:{port}{route}");
        run = ServeAsync(stop.Token);
    }

    private async Task ServeAsync(CancellationToken token)
    {
        bool readerClosed = false;
        Task<HttpListenerContext>? pending = null;
        while (!token.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                pending ??= listener.GetContextAsync();
                if (!readerClosed && await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(4), token)).ConfigureAwait(false) != pending)
                {
                    if (token.IsCancellationRequested) { await pending.ConfigureAwait(false); break; }
                    try { await tool.SendHeartbeatAsync(token).ConfigureAwait(false); }
                    catch (IOException) { readerClosed = true; }
                    catch (ObjectDisposedException) { readerClosed = true; }
                    continue;
                }
                context = await pending.ConfigureAwait(false);
                pending = null;
            }
            catch (HttpListenerException) when (token.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            using var response = context.Response;
            try
            {
                var request = context.Request;
                response.Headers["Cache-Control"] = "no-store";
                response.Headers["X-Content-Type-Options"] = "nosniff";
                if (request.HttpMethod != "GET" || request.HasEntityBody ||
                    request.RemoteEndPoint?.Address.Equals(IPAddress.Loopback) != true ||
                    request.Headers["Host"] != $"127.0.0.1:{port}" ||
                    request.Headers["Origin"] != null || request.Headers["Sec-Fetch-Site"] != null ||
                    request.RawUrl is not string path || !path.StartsWith(route, StringComparison.Ordinal) ||
                    !TryVersion(path[route.Length..], out var version))
                { response.StatusCode = 404; continue; }

                // Only an already authorized full-frame read may request a new sample.
                if (version == 0 && refreshOverview is { } refresh)
                    await refresh(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                using var result = videoResponse is { } video
                    ? video(version, token)
                    : await tool.GetLatestAsync(version, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                response.StatusCode = result.Status switch
                {
                    "ok" => 200, "unchanged" or "no_frame" => 204,
                    "closed" => 410, "image_too_large" => 413, _ => 400
                };
                if (result.Status != "ok") continue;
                response.ContentType = "image/png";
                response.ContentLength64 = result.Png.Length;
                response.Headers["X-OpsDock-Frame"] = result.Version.ToString(CultureInfo.InvariantCulture);
                var r = result.Region;
                response.Headers["X-OpsDock-Region"] = FormattableString.Invariant(
                    $"{r.X},{r.Y},{r.Width},{r.Height},{result.SourceWidth},{result.SourceHeight}");
                await response.OutputStream.WriteAsync(result.Png, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && frameDelivered is not null &&
                    Interlocked.Exchange(ref reportedDelivery, 1) == 0) frameDelivered();
                if (!token.IsCancellationRequested && r.X == 0 && r.Y == 0 &&
                    r.Width == result.SourceWidth && r.Height == result.SourceHeight)
                    fullFrameDelivered?.Invoke(result.Version);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { response.Abort(); break; }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
            catch (HttpListenerException) { response.Abort(); }
            catch (IOException) { response.Abort(); }
        }
    }

    private static bool TryVersion(string name, out long version)
    {
        version = 0;
        return Regex.IsMatch(name, @"\A(?:0|[1-9][0-9]{0,18})\.png\z", RegexOptions.CultureInvariant) &&
            long.TryParse(name.AsSpan(0, name.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out version) &&
            version < long.MaxValue;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        try { await run.ConfigureAwait(false); }
        finally { stopListener.Dispose(); stop.Dispose(); }
    }
}
