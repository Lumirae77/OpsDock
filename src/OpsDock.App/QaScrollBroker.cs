using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using ClickResult = OpsDock.App.BoundScreenCommandPipe.ClickResult;

namespace OpsDock.App;

// Session-scoped scroll transport for the already authorized Windows user, never a remote
// listener. The viewer owns authorization, focus validation and injection.
internal sealed class QaScrollBroker : IAsyncDisposable
{
    internal readonly record struct Offer(Guid Ticket, long Version, int Width, int Height);
#if OPSDOCK_CONSUMER
    // Enabling the transport does not grant input: the live view requires
    // a delivered full-frame witness and explicit session scroll consent.
    internal static bool Enabled => true;
#else
    internal static bool Enabled => Environment.GetEnvironmentVariable("OPSDOCK_CONTROL_QA_SCROLL") == "1";
#endif
    internal static string SessionName => $"OpsDock.QaScroll.v1.{Process.GetCurrentProcess().SessionId}";
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource stop;
    private readonly CancellationTokenRegistration close;
    private readonly Task worker;
    private readonly Offer offer;
    private int used;
    private int disposed;

    internal QaScrollBroker(string name, long version, int width, int height,
        Func<int, int, int, CancellationToken, Task<ClickResult>> scroll, CancellationToken consent)
    {
        consent.ThrowIfCancellationRequested();
        offer = new(Guid.NewGuid(), version, width, height);
        pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        stop = CancellationTokenSource.CreateLinkedTokenSource(consent);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        close = stop.Token.Register(static p => ((NamedPipeServerStream)p!).Dispose(), pipe);
        worker = ServeAsync(scroll, stop.Token);
    }

    private async Task ServeAsync(Func<int, int, int, CancellationToken, Task<ClickResult>> scroll, CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(stopToken).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(6));
                var token = deadline.Token;
                byte[] op = new byte[1];
                await pipe.ReadExactlyAsync(op, token).ConfigureAwait(false);
                if (op[0] == 1)
                {
                    if (Volatile.Read(ref used) != 0)
                    {
                        await pipe.WriteAsync(new byte[] { 0 }, token).ConfigureAwait(false);
                    }
                    else
                    {
                        var status = new byte[33];
                        status[0] = 1;
                        offer.Ticket.TryWriteBytes(status.AsSpan(1, 16));
                        BinaryPrimitives.WriteInt64LittleEndian(status.AsSpan(17), offer.Version);
                        BinaryPrimitives.WriteInt32LittleEndian(status.AsSpan(25), offer.Width);
                        BinaryPrimitives.WriteInt32LittleEndian(status.AsSpan(29), offer.Height);
                        await pipe.WriteAsync(status, token).ConfigureAwait(false);
                    }
                }
                else if (op[0] == 2)
                {
                    var request = new byte[36];
                    await pipe.ReadExactlyAsync(request, token).ConfigureAwait(false);
                    var ticket = new Guid(request.AsSpan(0, 16));
                    long version = BinaryPrimitives.ReadInt64LittleEndian(request.AsSpan(16));
                    int x = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(24));
                    int y = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(28));
                    int wheel = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(32));
                    var result = ClickResult.Rejected;
                    if (ticket == offer.Ticket && version == offer.Version && x >= 0 && x < offer.Width &&
                        y >= 0 && y < offer.Height && wheel is >= -3 and <= 3 and not 0 &&
                        !token.IsCancellationRequested && Interlocked.Exchange(ref used, 1) == 0)
                        result = await scroll(x, y, wheel, token).ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { (byte)result }, token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally
            {
                try { if (pipe.IsConnected) pipe.Disconnect(); }
                catch (Exception e) when (e is IOException or InvalidOperationException) { }
            }
        }
    }

    internal static async Task<Offer?> GetOfferAsync(string name, CancellationToken token)
    {
        byte[] response = new byte[33];
        if (!await ExchangeAsync(name, new byte[] { 1 }, response, true, token).ConfigureAwait(false))
            return null;
        return new Offer(new Guid(response.AsSpan(1, 16)),
            BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(17)),
            BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(25)),
            BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(29)));
    }

    internal static async Task<ClickResult> SendAsync(string name, Offer offer, int x, int y, int wheel, CancellationToken token)
    {
        byte[] data = new byte[37];
        data[0] = 2;
        offer.Ticket.TryWriteBytes(data.AsSpan(1, 16));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(17), offer.Version);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(25), x);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(29), y);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(33), wheel);
        byte[] result = new byte[1];
        return await ExchangeAsync(name, data, result, false, token).ConfigureAwait(false)
            ? (ClickResult)result[0] : ClickResult.Unavailable;
    }

    private static async Task<bool> ExchangeAsync(string name, byte[] request, byte[] response, bool status, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var ct = timeout.Token;
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(1000, ct).ConfigureAwait(false);
            await client.WriteAsync(request, ct).ConfigureAwait(false);
            await client.ReadExactlyAsync(response.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (!status) return true;
            if (response[0] != 1) return false;
            await client.ReadExactlyAsync(response.AsMemory(1), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        { return false; }
    }

    internal static async Task<int> RunCliAsync(string[] args)
    {
        if (args is ["--opsdock-scroll-status"])
        {
            var offer = await GetOfferAsync(SessionName, CancellationToken.None);
            if (offer is not { } found) return (int)ClickResult.Unavailable;
            using var output = Console.OpenStandardOutput();
            await JsonSerializer.SerializeAsync(output, found);
            return 0;
        }
        if (args is ["--opsdock-scroll", var id, var frame, var xs, var ys, var delta] &&
            Guid.TryParseExact(id, "D", out var ticket) &&
            long.TryParse(frame, NumberStyles.None, CultureInfo.InvariantCulture, out long version) && version > 0 &&
            int.TryParse(xs, NumberStyles.None, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(ys, NumberStyles.None, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(delta, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int wheel) &&
            wheel is >= -3 and <= 3 and not 0)
            return (int)await SendAsync(SessionName, new Offer(ticket, version, 0, 0), x, y, wheel, CancellationToken.None);
        return (int)ClickResult.Malformed;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync().ConfigureAwait(false);
        try { await worker.ConfigureAwait(false); }
        finally { close.Dispose(); stop.Dispose(); }
    }
}