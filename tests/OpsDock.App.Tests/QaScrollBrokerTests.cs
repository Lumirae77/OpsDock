using Xunit;

namespace OpsDock.App.Tests;

public sealed class QaScrollBrokerTests
{
    [Fact]
    public void ConsumerOffersScrollWithoutQaFlag()
    {
        if (typeof(OpsDock.App.App).Assembly.GetCustomAttributes(
            typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).SingleOrDefault()
            is not System.Reflection.AssemblyInformationalVersionAttribute version ||
            !version.InformationalVersion.Contains("-consumer-rc", StringComparison.Ordinal))
            return;

        Assert.Null(Environment.GetEnvironmentVariable("OPSDOCK_CONTROL_QA_SCROLL"));
        Assert.True(QaScrollBroker.Enabled);
    }

    [Fact]
    public async Task BrokerOnlyAcceptsCurrentScrollOnceAndClosesOnStop()
    {
        using var lifetime = new CancellationTokenSource();
        var name = "OpsDock.QaScrollTest." + Guid.NewGuid().ToString("N");
        int calls = 0;
        await using var broker = new QaScrollBroker(name, 19, 800, 600,
            (x, y, wheel, token) =>
            {
                Assert.False(token.IsCancellationRequested);
                Assert.Equal((400, 200, -2), (x, y, wheel));
                Interlocked.Increment(ref calls);
                return Task.FromResult(BoundScreenCommandPipe.ClickResult.DispatchedUnverified);
            }, lifetime.Token);
        var offer = await QaScrollBroker.GetOfferAsync(name, CancellationToken.None);
        Assert.NotNull(offer);
        var target = offer.Value;
        Assert.Equal(19, target.Version);
        Assert.Equal(BoundScreenCommandPipe.ClickResult.Rejected,
            await QaScrollBroker.SendAsync(name, target with { Version = 18 }, 400, 200, -2, CancellationToken.None));
        Assert.Equal(BoundScreenCommandPipe.ClickResult.Rejected,
            await QaScrollBroker.SendAsync(name, target with { Ticket = Guid.NewGuid() }, 400, 200, -2, CancellationToken.None));
        Assert.Equal(BoundScreenCommandPipe.ClickResult.Rejected,
            await QaScrollBroker.SendAsync(name, target, 400, 200, 0, CancellationToken.None));
        Assert.Equal(0, calls);
        Assert.Equal(BoundScreenCommandPipe.ClickResult.DispatchedUnverified,
            await QaScrollBroker.SendAsync(name, target, 400, 200, -2, CancellationToken.None));
        Assert.Equal(BoundScreenCommandPipe.ClickResult.Rejected,
            await QaScrollBroker.SendAsync(name, target, 400, 200, -2, CancellationToken.None));
        Assert.Equal(1, calls);
        lifetime.Cancel();
        Assert.Null(await QaScrollBroker.GetOfferAsync(name, CancellationToken.None));
    }
}