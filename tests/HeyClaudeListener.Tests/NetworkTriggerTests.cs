using System.Net;
using System.Net.Sockets;
using HeyClaudeListener.Net;
using Serilog.Core;

namespace HeyClaudeListener.Tests;

public sealed class NetworkTriggerTests : IDisposable
{
    private readonly int _port = FreePort();
    private readonly NetworkTrigger _trigger;
    private readonly HttpClient _http = new();
    private WakeOutcome _next = WakeOutcome.Started;
    private int _wakes;

    public NetworkTriggerTests()
    {
        _trigger = new NetworkTrigger(Logger.None, () => "secret-token",
            _ => { Interlocked.Increment(ref _wakes); return Task.FromResult(_next); },
            () => new { state = "Listening", wakePhrases = new[] { "Hey Tron" } });
        _trigger.Start(_port, tryAllInterfaces: false);
    }

    public void Dispose()
    {
        _trigger.Dispose();
        _http.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private Task<HttpResponseMessage> Wake(string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{_port}/wake");
        if (token is not null) req.Headers.Add("X-Wake-Token", token);
        return _http.SendAsync(req);
    }

    [Fact]
    public async Task Health_returns_status_json()
    {
        var r = await _http.GetAsync($"http://localhost:{_port}/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Hey Tron", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Wake_needs_the_token()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Wake(null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Wake("wrong")).StatusCode);
        Assert.Equal(0, _wakes);
    }

    [Fact]
    public async Task Wake_with_token_fires()
    {
        var r = await Wake("secret-token");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Started", await r.Content.ReadAsStringAsync());
        Assert.Equal(1, _wakes);
    }

    [Fact]
    public async Task In_chat_returns_409()
    {
        _next = WakeOutcome.Busy;
        Assert.Equal(HttpStatusCode.Conflict, (await Wake("secret-token")).StatusCode);
        _next = WakeOutcome.AlreadyInCall;
        Assert.Equal(HttpStatusCode.Conflict, (await Wake("secret-token")).StatusCode);
    }

    [Fact]
    public async Task Unknown_path_is_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"http://localhost:{_port}/nope")).StatusCode);
    }
}
