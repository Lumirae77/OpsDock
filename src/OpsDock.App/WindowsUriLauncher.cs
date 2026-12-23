using OpsDock.LaunchOnly;
namespace OpsDock.LaunchOnly.Windows;

// Compiled typed WinRT adapter. QA UI injects FakeLauncher instead; this adapter is not instantiated by the prototype.
// A future reviewed consumer integration must invoke it on the local UI dispatcher from the locally armed grant.
public sealed class WindowsUriLauncher : IUriLauncher
{
    public async Task<bool> OpenAsync(Uri uri, CancellationToken stop)
    {
        if (!LaunchContract.TryUri(uri.AbsoluteUri, out var validated)) return false;
        stop.ThrowIfCancellationRequested();
        // URI object only: no shell/command string, arguments, executable path, or custom protocol.
        var operation = global::Windows.System.Launcher.LaunchUriAsync(validated!);
        // Accepted by Windows is not proof of page render. Cancellation after dispatch may not undo the browser launch.
        return await operation.AsTask(stop).ConfigureAwait(false);
    }
}
