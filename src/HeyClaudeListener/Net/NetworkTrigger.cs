using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serilog;

namespace HeyClaudeListener.Net;

/// <summary>
/// Phase 2 hook. Off by default. POST /wake (header X-Wake-Token) fires a wake; GET /health returns status JSON.
/// Receives only commands, never audio.
/// Binding to all interfaces (http://+:port/) needs a URL ACL (admin, one time). Without it this falls back to
/// http://localhost:port/, which works for testing on the PC itself.
/// </summary>
public sealed class NetworkTrigger : IDisposable
{
    private readonly ILogger _log;
    private readonly Func<string> _token;
    private readonly Func<CancellationToken, Task<WakeOutcome>> _wake;
    private readonly Func<object> _health;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public string? Prefix { get; private set; }
    public bool LocalOnly { get; private set; }

    public NetworkTrigger(ILogger log, Func<string> token, Func<CancellationToken, Task<WakeOutcome>> wake, Func<object> health)
    {
        _log = log;
        _token = token;
        _wake = wake;
        _health = health;
    }

    public static string SetupCommands(int port) =>
        $"netsh http add urlacl url=http://+:{port}/ user=\"{Environment.UserDomainName}\\{Environment.UserName}\"\r\n" +
        $"netsh advfirewall firewall add rule name=\"Hey Claude Listener\" dir=in action=allow protocol=TCP localport={port} remoteip=localsubnet";

    /// <summary>Start listening. Tries all interfaces first, then localhost only. Throws if neither works.</summary>
    public void Start(int port, bool tryAllInterfaces = true)
    {
        Stop();
        if (tryAllInterfaces && TryListen($"http://+:{port}/")) LocalOnly = false;
        else if (TryListen($"http://localhost:{port}/")) LocalOnly = true;
        else throw new InvalidOperationException($"Couldn't listen on port {port}. Is something else using it?");

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_listener!, _cts.Token));
        _log.Information("Network trigger listening on {Prefix}{Note}", Prefix,
            LocalOnly ? " (this PC only; run the setup commands as admin to allow the local network)" : "");
    }

    private bool TryListen(string prefix)
    {
        var l = new HttpListener();
        l.Prefixes.Add(prefix);
        try
        {
            l.Start();
            _listener = l;
            Prefix = prefix;
            return true;
        }
        catch (HttpListenerException ex)
        {
            _log.Debug("Can't listen on {Prefix}: {Error}", prefix, ex.Message);
            l.Close();
            return false;
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        _cts = null;
        Prefix = null;
    }

    private async Task LoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; } // stopped
            _ = Task.Run(() => HandleAsync(ctx, ct));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        string path = req.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? "";
        try
        {
            switch (req.HttpMethod, path)
            {
                case ("GET", "/health"):
                    await Reply(ctx, 200, _health()).ConfigureAwait(false);
                    break;

                case ("POST", "/wake"):
                    if (!TokenOk(req.Headers["X-Wake-Token"]))
                    {
                        _log.Warning("Network wake from {Remote} rejected: bad token", req.RemoteEndPoint);
                        await Reply(ctx, 401, new { error = "bad or missing X-Wake-Token" }).ConfigureAwait(false);
                        break;
                    }
                    _log.Information("Network wake from {Remote}", req.RemoteEndPoint);
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        var outcome = await _wake(timeout.Token).ConfigureAwait(false);
                        await Reply(ctx, StatusFor(outcome), new { outcome = outcome.ToString() }).ConfigureAwait(false);
                    }
                    break;

                default:
                    await Reply(ctx, 404, new { error = "use POST /wake or GET /health" }).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Network trigger request failed");
            try { await Reply(ctx, 500, new { error = "internal error" }).ConfigureAwait(false); } catch { }
        }
    }

    /// <summary>HTTP status for each outcome. In a chat (or busy launching) → 409, as the plan says.</summary>
    public static int StatusFor(WakeOutcome o) => o switch
    {
        WakeOutcome.Started or WakeOutcome.BroughtUp => 200,
        WakeOutcome.AlreadyInCall or WakeOutcome.Busy => 409,
        WakeOutcome.Paused => 423,
        WakeOutcome.Cooldown => 429,
        _ => 502,
    };

    private bool TokenOk(string? given)
    {
        string expected = _token();
        if (string.IsNullOrEmpty(given) || string.IsNullOrEmpty(expected)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
    }

    private static async Task Reply(HttpListenerContext ctx, int status, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions { WriteIndented = true });
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.Close();
    }

    public void Dispose() => Stop();
}
