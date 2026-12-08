namespace OpsDock.ScreenView.Capture;

// This grant is local to one capture and one presentation session. It does not expose
// Windows input or change focus. Callers must also validate the current frame and hit-test.
internal sealed class WindowControlGrant : IDisposable
{
    private readonly BoundWindowIdentity target;
    private readonly Func<bool> sessionIsCurrent;
    private readonly Func<bool> targetIsCurrent;
    private int revoked;

    internal WindowControlGrant(BoundWindowIdentity target, Func<bool> sessionIsCurrent, Func<bool> targetIsCurrent)
    {
        this.target = target;
        this.sessionIsCurrent = sessionIsCurrent;
        this.targetIsCurrent = targetIsCurrent;
    }

    internal bool Allows(BoundWindowIdentity requested)
    {
        if (Volatile.Read(ref revoked) != 0 || requested != target)
            return false;
        if (!sessionIsCurrent() || !targetIsCurrent())
        {
            Dispose();
            return false;
        }
        return Volatile.Read(ref revoked) == 0;
    }

    public void Dispose() => Interlocked.Exchange(ref revoked, 1);
}