using OpsDock.ScreenView.Capture;

namespace OpsDock.ScreenView.CaptureChecks;

internal static partial class Program
{
    private static int VerifyWindowControlGrant()
    {
        var target = new BoundWindowIdentity(100, 200, 300);
        bool session = true;
        bool window = true;
        using var a = new WindowControlGrant(target, () => session, () => window);
        Check(a.Allows(target), "The current bound window is allowed");
        Check(!a.Allows(target with { Handle = 101 }), "Another window is rejected");
        Check(!a.Allows(target with { Pid = 201 }), "Another PID is rejected");
        Check(!a.Allows(target with { StartTimeUtcTicks = 301 }), "A reused handle/process is rejected");
        session = false;
        Check(!a.Allows(target), "A stopped session rejects control");
        session = true;
        Check(!a.Allows(target), "Restarting the session does not revive consent");
        using var b = new WindowControlGrant(target, () => session, () => window);
        window = false;
        Check(!b.Allows(target), "A stale window rejects control");
        window = true;
        Check(!b.Allows(target), "Restoring the window does not revive consent");
        using var c = new WindowControlGrant(target, () => session, () => window);
        c.Dispose();
        Check(!c.Allows(target), "Explicit revocation rejects control");
        return 0;

        static void Check(bool success, string label)
        {
            if (!success) throw new InvalidOperationException(label);
            Console.WriteLine("OK " + label);
        }
    }
}