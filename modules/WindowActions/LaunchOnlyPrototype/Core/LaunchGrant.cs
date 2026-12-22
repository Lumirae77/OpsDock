using System.Security.Cryptography;
using System.Text.Json;

namespace OpsDock.LaunchOnly;

// Transport adapter must supply authenticated subject + exact local lease. Never parse caller identity from MCP arguments.
public sealed record Caller(string Subject, string Lease, long Epoch);
public sealed record LaunchReply(bool Ok, string Status, bool Retry = false, bool LoadedVerified = false);
public sealed record LaunchStatus(string State, string? AllowedUri = null, long? Epoch = null);
public interface IUriLauncher { Task<bool> OpenAsync(Uri uri, CancellationToken stop); }

public static class LaunchContract
{
    public const string Youtube = "https://www.youtube.com/";
    public const string Yandex = "https://music.yandex.ru/";
    public const string ToolName = "semantic_open_url";
    public static string ToolSchema => """
      {"type":"object","properties":{"url":{"type":"string","enum":["https://www.youtube.com/","https://music.yandex.ru/"]}},"required":["url"],"additionalProperties":false}
      """;
    // Strict lexical equality deliberately rejects alternate spellings, escaping, non-default ports, query, fragments and userinfo.
    public static bool TryUri(string? text, out Uri? uri)
    {
        uri = null;
        if (text is not (Youtube or Yandex)) return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps ||
            !u.IsDefaultPort || u.UserInfo.Length != 0 || u.AbsolutePath != "/" || u.Query.Length != 0 || u.Fragment.Length != 0 ||
            u.AbsoluteUri != text) return false;
        uri = u;
        return true;
    }
    public static bool TryArgs(ReadOnlyMemory<byte> bytes, out Uri? uri)
    {
        uri = null;
        if (bytes.Length is < 2 or > 512) return false;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var x = doc.RootElement;
            if (x.ValueKind != JsonValueKind.Object || x.EnumerateObject().Count() != 1 ||
                !x.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String) return false;
            return TryUri(url.GetString(), out uri);
        }
        catch (JsonException) { return false; }
    }
}

// This single-use gate is local only. It never uses an ordinary window scope and never creates one.
public sealed class LaunchGrant : IDisposable
{
    private readonly object gate = new();
    private readonly IUriLauncher launcher;
    private readonly TimeProvider clock;
    private Grant? current;
    private long epoch;
    private bool disposed;
    private sealed class Grant(Caller caller, Uri uri, DateTimeOffset expires)
    {
        public Caller Caller { get; } = caller;
        public Uri Uri { get; } = uri;
        public DateTimeOffset Expires { get; } = expires;
        public CancellationTokenSource Stop { get; } = new();
        public bool Active;
        public bool Used;
    }
    public LaunchGrant(IUriLauncher launcher, TimeProvider? clock = null)
    { this.launcher = launcher; this.clock = clock ?? TimeProvider.System; }

    // Call ONLY from a visible local user gesture; never expose LocalArm through an MCP route.
    public Caller LocalArm(string authenticatedSubject, string exactUri)
    {
        if (string.IsNullOrWhiteSpace(authenticatedSubject) || authenticatedSubject.Length > 128 ||
            !LaunchContract.TryUri(exactUri, out var uri)) throw new ArgumentException("Invalid local grant");
        Grant? old;
        Caller caller;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            old = current;
            caller = new Caller(authenticatedSubject, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), checked(++epoch));
            current = new Grant(caller, uri!, clock.GetUtcNow().AddMinutes(2));
        }
        Cancel(old);
        return caller;
    }
    private Grant? Authorized(Caller caller) => current is { } g && !g.Stop.IsCancellationRequested &&
        g.Expires > clock.GetUtcNow() && g.Caller == caller ? g : null;
    public LaunchStatus Status(Caller caller)
    {
        lock (gate)
        {
            var g = Authorized(caller);
            return g is null ? new("idle") : new(g.Used ? "used" : g.Active ? "active" : "armed", g.Uri.AbsoluteUri, g.Caller.Epoch);
        }
    }
    public LaunchReply Start(Caller caller)
    {
        lock (gate)
        {
            var g = Authorized(caller);
            if (g is null || g.Used) return new(false, "denied");
            g.Active = true;
            return new(true, "active");
        }
    }
    public async Task<LaunchReply> OpenAsync(Caller caller, ReadOnlyMemory<byte> args, CancellationToken requestStop = default)
    {
        if (!LaunchContract.TryArgs(args, out var uri)) return new(false, "invalid_url");
        Grant g;
        Task<bool> pending;
        CancellationTokenSource linked;
        lock (gate)
        {
            var found = Authorized(caller);
            if (found is null || !found.Active || found.Used || found.Uri != uri || requestStop.IsCancellationRequested)
                return new(false, "denied");
            g = found;
            g.Used = true; // Consume before any dispatch, including exceptions/unknown outcomes.
            linked = CancellationTokenSource.CreateLinkedTokenSource(g.Stop.Token, requestStop);
            linked.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                // The lock linearizes grant revocation and the synchronous start of the typed launcher.
                // The launcher contract must return promptly and must check cancellation before OS dispatch.
                linked.Token.ThrowIfCancellationRequested();
                pending = launcher.OpenAsync(g.Uri, linked.Token);
            }
            catch
            {
                linked.Dispose();
                return new(false, "outcome_unknown");
            }
        }
        try
        {
            bool accepted = await pending.WaitAsync(linked.Token).ConfigureAwait(false);
            lock (gate)
                return ReferenceEquals(Authorized(caller), g) && !linked.IsCancellationRequested
                    ? new(accepted, accepted ? "launch_accepted" : "launch_refused")
                    : new(false, "outcome_unknown");
        }
        catch { _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); return new(false, "outcome_unknown"); }
        finally { linked.Dispose(); }
    }
    public LaunchReply Stop(Caller caller)
    {
        Grant? old;
        lock (gate)
        {
            old = current is { } g && g.Caller == caller ? g : null;
            if (old is null) return new(false, "denied");
            current = null;
        }
        Cancel(old);
        return new(true, "stopped");
    }
    public void LocalStop()
    {
        Grant? old;
        lock (gate) { old = current; current = null; }
        Cancel(old);
    }
    private static void Cancel(Grant? g)
    {
        if (g is null) return;
        try { g.Stop.Cancel(); } catch (AggregateException) { }
        g.Stop.Dispose();
    }
    public void Dispose()
    {
        lock (gate) { disposed = true; }
        LocalStop();
    }
}
