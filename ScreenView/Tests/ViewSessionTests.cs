using System.IO.Pipes;
using OpsDock.ScreenView;

namespace ScreenView.Tests;

public class ViewSessionTests
{
    [Fact]
    public async Task ChangedPixelsArriveThroughPipeAndNoDuplicateIsSent()
    {
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        byte[] source = Enumerable.Repeat((byte)41, 301 * 201 * 4).ToArray();
        Assert.True(session.Publish(301, 201, source));
        await using var reader = await session.ConnectLocalReaderAsync();
        using var initial = await reader.ReadLatestAsync(0);
        Assert.NotNull(initial);
        Assert.Equal((initial.Version, (long?)null, new PixelRegion(0, 0, 301, 201)), session.LatestChange!.Value);
        Assert.Equal((301, 201), (initial.Width, initial.Height));
        Assert.True(initial.Pixels.SequenceEqual(source));
        byte[] duplicate = source.ToArray();
        Assert.False(session.Publish(301, 201, duplicate));
        Assert.True(duplicate.All(b => b == 0));
        Assert.Null(await reader.ReadLatestAsync(initial.Version));
        Assert.True(reader.HasFrame);
        byte[] changed = source.ToArray();
        changed[^1]++;
        Assert.True(session.Publish(301, 201, changed));
        Assert.True(source.All(b => b == 0));
        using var next = await reader.ReadLatestAsync(initial.Version);
        Assert.NotNull(next);
        Assert.Equal(initial.Version + 1, next.Version);
        Assert.Equal((next.Version, (long?)initial.Version, new PixelRegion(300, 200, 1, 1)), session.LatestChange!.Value);
        Assert.True(next.Pixels.SequenceEqual(changed));
        session.ClearFrame();
        Assert.Null(session.LatestChange);
        Assert.True(changed.All(b => b == 0));
        Assert.Null(await reader.ReadLatestAsync(next.Version));
        Assert.False(reader.HasFrame);
        Assert.True(session.Active);
    }

    [Fact]
    public async Task RegionReaderReceivesOnlyChangedPixelsAcrossRowsAndPipeChunks()
    {
        const int width = 401, height = 201, left = 23, top = 11, cropWidth = 303, cropHeight = 67;
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        Assert.True(session.Publish(width, height, new byte[width * height * 4]));
        await using var reader = await session.ConnectLocalReaderAsync();
        using var first = await reader.ReadLatestRegionAsync(0);
        Assert.NotNull(first);
        Assert.False(first.IsCrop);
        var next = new byte[width * height * 4];
        var expected = new byte[cropWidth * cropHeight * 4];
        for (int i = 0; i < expected.Length; i++) expected[i] = (byte)(1 + i % 251);
        for (int row = 0; row < cropHeight; row++)
            expected.AsSpan(row * cropWidth * 4, cropWidth * 4)
                .CopyTo(next.AsSpan(((top + row) * width + left) * 4));
        Assert.True(session.Publish(width, height, next));
        using var crop = await reader.ReadLatestRegionAsync(first.Version);
        Assert.NotNull(crop);
        Assert.True(crop.IsCrop);
        Assert.Equal(new PixelRegion(left, top, cropWidth, cropHeight), crop.Region);
        Assert.Equal((width, height), (crop.FrameWidth, crop.FrameHeight));
        Assert.Equal(expected, crop.Pixels);
        Assert.Null(await reader.ReadLatestRegionAsync(crop.Version));
        session.Stop("tested_stop");
        await Assert.ThrowsAnyAsync<IOException>(() => reader.ReadLatestRegionAsync(0));
    }

    [Fact]
    public async Task RegionReaderGetsAnOverviewWhenItsBaseWasSkippedOrResized()
    {
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        Assert.True(session.Publish(8, 8, new byte[8 * 8 * 4]));
        await using var reader = await session.ConnectLocalReaderAsync();
        using var first = await reader.ReadLatestRegionAsync(0);
        Assert.NotNull(first);
        var middle = new byte[8 * 8 * 4]; middle[8] = 9;
        var newest = middle.ToArray(); newest[15] = 6;
        Assert.True(session.Publish(8, 8, middle));
        Assert.True(session.Publish(8, 8, newest));
        using var overview = await reader.ReadLatestRegionAsync(first.Version);
        Assert.NotNull(overview);
        Assert.False(overview.IsCrop);
        Assert.Equal(newest, overview.Pixels);
        Assert.True(session.Publish(4, 16, new byte[4 * 16 * 4]));
        using var resized = await reader.ReadLatestRegionAsync(overview.Version);
        Assert.NotNull(resized);
        Assert.False(resized.IsCrop);
        Assert.Equal((4, 16), (resized.FrameWidth, resized.FrameHeight));
    }

    [Theory]
    [InlineData("user_stop")]
    [InlineData("source_closed")]
    [InlineData("session_locked")]
    public async Task StopRevokesMemoryAndNamedPipe(string stopReason)
    {
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        byte[] source = [7, 8, 9, 255];
        session.Publish(1, 1, source);
        await using var reader = await session.ConnectLocalReaderAsync();
        using var before = await reader.ReadLatestAsync(0);
        Assert.NotNull(before);
        session.Stop(stopReason);
        Assert.Equal(stopReason, session.StopReason);
        Assert.True(source.All(b => b == 0));
        session.WithLatest((_, _, _, _) => Assert.Fail("Stopped session exposed stale pixels"));
        await Assert.ThrowsAnyAsync<IOException>(() => reader.ReadLatestAsync(0));
        Assert.False(reader.HasFrame);
        Assert.False(session.Publish(1, 1, [1, 2, 3, 4]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ConnectLocalReaderAsync());
    }

    [Fact]
    public async Task DisconnectOfAnAuthenticatedSubscriberStopsSession()
    {
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Stopped += reason => stopped.TrySetResult(reason);
        await using var reader = await session.ConnectLocalReaderAsync();
        byte[] source = [1, 2, 3, 4];
        session.Publish(1, 1, source);
        await reader.DisposeAsync();
        Assert.Equal("receiver_disconnected", await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(source.All(b => b == 0));
    }

    [Fact]
    public async Task FailedAuthenticationCannotReadPixelsOrStopLocalPreview()
    {
        using var session = new ViewSession(TimeSpan.FromMinutes(1));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] source = [1, 2, 3, 4];
        session.Publish(1, 1, source);
        await using (var unauthorized = new NamedPipeClientStream(".", ViewSession.PipeName(session.Id),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await unauthorized.ConnectAsync(deadline.Token);
            await unauthorized.WriteAsync(new byte[32], deadline.Token);
            var result = new byte[1];
            Assert.Equal(0, await unauthorized.ReadAsync(result, deadline.Token));
        }
        Assert.True(session.Active);
        await using var authorized = await session.ConnectLocalReaderAsync(deadline.Token);
        using var next = await authorized.ReadLatestAsync(0, deadline.Token);
        Assert.NotNull(next);
        Assert.Equal(source, next.Pixels);
    }

    [Fact]
    public async Task TimeoutRevokesPreviewEvenWithNoSubscriber()
    {
        using var session = new ViewSession(TimeSpan.FromMilliseconds(250));
        var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Stopped += reason => stopped.TrySetResult(reason);
        byte[] source = [1, 2, 3, 4];
        session.Publish(1, 1, source);
        Assert.Equal("timeout", await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.True(source.All(b => b == 0));
    }
}
