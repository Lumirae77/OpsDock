using OpsDock.ScreenView.Capture;

namespace OpsDock.App;

// Distinct from a frame ticket: local, explicit, read-only by default and never
// reused across presentations. The caller still checks foreground, pixels and geometry.
internal sealed class BoundClickSessionGrant(BoundWindowIdentity window, bool explicitlyApproved,
    CancellationToken stop, TimeProvider time)
{
    private readonly long issued = time.GetTimestamp();
    private int revoked;
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);

    internal bool Allows(BoundWindowIdentity candidate) =>
        explicitlyApproved && candidate == window && !stop.IsCancellationRequested &&
        Volatile.Read(ref revoked) == 0 && time.GetElapsedTime(issued) < Duration;

    internal void Revoke() => Interlocked.Exchange(ref revoked, 1);
}
internal sealed class BoundPointerSessionGrants
{
    private readonly BoundClickSessionGrant? click;
    private readonly BoundClickSessionGrant? scroll;

    internal BoundPointerSessionGrants(BoundWindowIdentity window, bool allowClick, bool allowScroll,
        CancellationToken stop, TimeProvider time)
    {
        if (allowClick) click = new(window, true, stop, time);
        if (allowScroll) scroll = new(window, true, stop, time);
    }

    internal BoundClickSessionGrant? ForWheel(int wheel) => wheel == 0 ? click : scroll;

    internal void Revoke()
    {
        click?.Revoke();
        scroll?.Revoke();
    }
}