using HeyClaudeListener;
using HeyClaudeListener.Launch;

namespace HeyClaudeListener.Tests;

public class WakeControllerTests
{
    private sealed class FakeProbe : ICallStateProbe
    {
        public bool? Active;
        public bool? IsCallActive() => Active;
    }

    private sealed class FakeLauncher(string name, LaunchResult result, FakeProbe? startsCallOn = null) : IDuetLauncher
    {
        public int Calls;
        public string Name => name;
        public Task<LaunchResult> TryLaunchAsync(CancellationToken ct)
        {
            Calls++;
            if (result.CallStarted && startsCallOn is not null) startsCallOn.Active = true;
            return Task.FromResult(result);
        }
    }

    private DateTime _now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private WakeController Make(FakeProbe probe, params IDuetLauncher[] launchers) =>
        new(() => launchers, probe, now: () => _now);

    [Fact]
    public async Task Wake_starts_call_and_enters_chat()
    {
        var probe = new FakeProbe { Active = false };
        var l = new FakeLauncher("desktop", new(true, true, "ok"), probe);
        var c = Make(probe, l);

        Assert.Equal(WakeOutcome.Started, await c.WakeAsync(WakeSource.WakeWord));
        Assert.Equal(ListenerState.InChat, c.State);
        Assert.False(c.ShouldDetect);
    }

    [Fact]
    public async Task Already_in_call_presses_nothing()
    {
        var probe = new FakeProbe { Active = true };
        var l = new FakeLauncher("desktop", new(true, true, "ok"));
        var c = Make(probe, l);

        Assert.Equal(WakeOutcome.AlreadyInCall, await c.WakeAsync(WakeSource.Network));
        Assert.Equal(0, l.Calls);
        Assert.Equal(ListenerState.InChat, c.State);
    }

    [Fact]
    public async Task Falls_through_to_next_launcher()
    {
        var probe = new FakeProbe { Active = false };
        var bad = new FakeLauncher("desktop", LaunchResult.Fail("no button"));
        var focus = new FakeLauncher("focus", new(true, false, "focused"));
        var c = Make(probe, bad, focus);

        Assert.Equal(WakeOutcome.BroughtUp, await c.WakeAsync(WakeSource.WakeWord));
        Assert.Equal(1, bad.Calls);
        Assert.Equal(1, focus.Calls);
        Assert.Equal(ListenerState.InChat, c.State);
    }

    [Fact]
    public async Task All_launchers_fail_returns_to_listening_and_reports()
    {
        var probe = new FakeProbe { Active = null };
        var c = Make(probe, new FakeLauncher("desktop", LaunchResult.Fail("x")));
        string? toast = null;
        c.LaunchFailed += m => toast = m;

        Assert.Equal(WakeOutcome.Failed, await c.WakeAsync(WakeSource.WakeWord));
        Assert.Equal(ListenerState.Listening, c.State);
        Assert.NotNull(toast);
    }

    [Fact]
    public async Task Busy_while_in_chat()
    {
        var probe = new FakeProbe { Active = false };
        var c = Make(probe, new FakeLauncher("desktop", new(true, true, "ok"), probe));
        await c.WakeAsync(WakeSource.WakeWord);
        _now += TimeSpan.FromSeconds(10);

        Assert.Equal(WakeOutcome.Busy, await c.WakeAsync(WakeSource.Network));
    }

    [Fact]
    public async Task Cooldown_applies_to_wake_word_only()
    {
        var probe = new FakeProbe { Active = null };
        var c = Make(probe, new FakeLauncher("desktop", LaunchResult.Fail("x")));
        await c.WakeAsync(WakeSource.WakeWord);
        _now += TimeSpan.FromSeconds(1);

        Assert.Equal(WakeOutcome.Cooldown, await c.WakeAsync(WakeSource.WakeWord));
        Assert.Equal(WakeOutcome.Failed, await c.WakeAsync(WakeSource.TestButton));
    }

    [Fact]
    public async Task Paused_ignores_wake_word_and_network_but_not_test_button()
    {
        var probe = new FakeProbe { Active = false };
        var c = Make(probe, new FakeLauncher("focus", new(true, false, "ok")));
        c.Pause();

        Assert.Equal(WakeOutcome.Paused, await c.WakeAsync(WakeSource.WakeWord));
        Assert.Equal(WakeOutcome.Paused, await c.WakeAsync(WakeSource.Network));
        Assert.Equal(WakeOutcome.BroughtUp, await c.WakeAsync(WakeSource.TestButton));
    }

    [Fact]
    public async Task Call_end_resumes_listening()
    {
        var probe = new FakeProbe { Active = false };
        var c = Make(probe, new FakeLauncher("desktop", new(true, true, "ok"), probe));
        await c.WakeAsync(WakeSource.WakeWord);

        c.Tick();
        Assert.Equal(ListenerState.InChat, c.State);

        probe.Active = false;
        c.Tick();
        Assert.Equal(ListenerState.Listening, c.State);
    }

    [Fact]
    public async Task Focus_only_waits_for_call_then_gives_up_after_grace()
    {
        var probe = new FakeProbe { Active = false };
        var c = Make(probe, new FakeLauncher("focus", new(true, false, "ok")));
        await c.WakeAsync(WakeSource.WakeWord);

        _now += TimeSpan.FromSeconds(10);
        c.Tick();
        Assert.Equal(ListenerState.InChat, c.State);

        _now += WakeController.NoCallGrace;
        c.Tick();
        Assert.Equal(ListenerState.Listening, c.State);
    }

    [Fact]
    public async Task Focus_only_then_Dan_taps_then_hangs_up()
    {
        var probe = new FakeProbe { Active = false };
        var c = Make(probe, new FakeLauncher("focus", new(true, false, "ok")));
        await c.WakeAsync(WakeSource.WakeWord);

        probe.Active = true;
        _now += TimeSpan.FromMinutes(5);
        c.Tick();
        Assert.Equal(ListenerState.InChat, c.State);

        probe.Active = false;
        c.Tick();
        Assert.Equal(ListenerState.Listening, c.State);
    }

    [Fact]
    public async Task Unknown_call_state_uses_idle_timeout()
    {
        var probe = new FakeProbe { Active = null };
        var c = Make(probe, new FakeLauncher("focus", new(true, false, "ok")));
        c.IdleTimeout = TimeSpan.FromMinutes(10);
        await c.WakeAsync(WakeSource.WakeWord);

        _now += TimeSpan.FromMinutes(9);
        c.Tick();
        Assert.Equal(ListenerState.InChat, c.State);

        _now += TimeSpan.FromMinutes(2);
        c.Tick();
        Assert.Equal(ListenerState.Listening, c.State);
    }

    [Fact]
    public void Call_started_by_hand_pauses_detection()
    {
        var probe = new FakeProbe { Active = true };
        var c = Make(probe);
        c.Tick();
        Assert.Equal(ListenerState.InChat, c.State);
    }

    [Fact]
    public void Mic_loss_and_return()
    {
        var c = Make(new FakeProbe());
        c.SetMicAvailable(false);
        Assert.Equal(ListenerState.NoMicrophone, c.State);
        c.Pause();
        c.Resume();
        Assert.Equal(ListenerState.NoMicrophone, c.State);
        c.SetMicAvailable(true);
        Assert.Equal(ListenerState.Listening, c.State);
    }

    [Fact]
    public void Toggle_pause()
    {
        var c = Make(new FakeProbe());
        c.TogglePause();
        Assert.Equal(ListenerState.Paused, c.State);
        c.TogglePause();
        Assert.Equal(ListenerState.Listening, c.State);
    }
}
